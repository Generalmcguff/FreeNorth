using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D11;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

// Uma "ligada" do gravador: captura, codifica e entrega para a reserva e/ou para o arquivo.
internal sealed class Sessao : IDisposable
{
    private readonly OpcoesGravador opcoes;
    private readonly Action<Resposta> responder;
    private readonly BlockingCollection<object> fila = new();     // Pacote ou Action
    private readonly ManualResetEventSlim parar = new();
    private readonly string pasta;
    private readonly long inicio;
    private readonly bool guardarReserva;

    private readonly Captura captura;
    private readonly CodificadorDeVideo video;
    private readonly Sons? sons;
    private Reserva? reserva;

    private Thread? linhaVideo, linhaSom, linhaGravar;

    // o alvo da gravação (janela do jogo) muda sem reiniciar
    private long janela;
    private int pidJogo;
    private string jogo = "";

    // tudo daqui para baixo é só da linha que grava
    private EscritorMp4? gravacao;
    private bool querGravar;
    private long inicioGravacao, fimGravacao = -1, prazoFim;
    private string nomeDaGravacao = "";
    private long ultimoSom, ultimoVideo;
    private int copiando;
    private readonly List<(long Ate, long Prazo, int Minutos, string Nome)> clipes = new();

    private OpcoesTeclas? tecladoNovo;
    private long perdidos, quadros;
    private double fpsMedido;

    public Sessao(Pedido pedido, Action<Resposta> responder)
    {
        opcoes = pedido.Opcoes;
        this.responder = responder;
        (janela, pidJogo, jogo) = (pedido.Janela, pedido.PidJogo, pedido.Jogo);
        guardarReserva = pedido.Reserva;
        pasta = opcoes.PastaEfetiva;
        Directory.CreateDirectory(pasta);

        var altura = opcoes.AlturaEfetiva;
        var largura = altura * 16 / 9;
        var fps = opcoes.FpsEfetivo;
        var bitrate = OpcoesGravador.Bitrate(largura, altura, fps, opcoes.Qualidade);

        foreach (var recuperado in EscritorMp4.Recuperar(pasta))
            responder(new Resposta { Tipo = "recuperado", Texto = recuperado });

        if (guardarReserva)
        {
            var preciso = (long)((bitrate + OpcoesGravador.SomBitsPorSegundo) / 8.0 * opcoes.MinutosDoClipe * 60);
            ExigirEspaco(preciso + (2L << 30), F($"Para guardar {opcoes.MinutosDoClipe} min de clipe"));
        }
        else ExigirEspaco(1L << 30, T("Para gravar"));

        var tela = opcoes.Fonte == FonteVideo.Jogo && janela != 0 ? MonitorDe((IntPtr)janela) : opcoes.Tela;
        captura = new Captura(tela, largura, altura, fps);
        inicio = Relogio.Agora();
        video = new CodificadorDeVideo(captura.Aparelho, largura, altura, fps, bitrate, fila.Add);

        if (opcoes.Som != OrigemSom.Nenhum || opcoes.Microfone)
            sons = new Sons(opcoes, inicio, pidJogo, jogo, fila.Add, Avisar);

        if (guardarReserva) reserva = new Reserva(pasta, opcoes.MinutosDoClipe);

        linhaGravar = new Thread(Gravar) { IsBackground = true, Name = "Gravar" };
        linhaVideo = new Thread(Filmar) { IsBackground = true, Name = "Filmar", Priority = ThreadPriority.Highest };
        linhaGravar.Start();
        linhaVideo.Start();
        if (sons is not null)
        {
            linhaSom = new Thread(Escutar) { IsBackground = true, Name = "Som", Priority = ThreadPriority.AboveNormal };
            linhaSom.Start();
        }
    }

    private bool TemSom => sons is not null;

    private void Avisar(string texto, Exception? e = null)
    {
        if (e is not null) Registro.Anotar($"Gravador: {texto} {e.Message}");
        responder(new Resposta { Tipo = "aviso", Texto = texto });
    }

    public void MudarAlvo(long novaJanela, int novoPid, string novoJogo)
    {
        var mudouPid = novoPid != pidJogo;
        Interlocked.Exchange(ref janela, novaJanela);
        pidJogo = novoPid;
        jogo = novoJogo;
        if (mudouPid) sons?.MudarAlvo(novoPid, novoJogo);
    }

    public void MudarMicrofone(bool mudo) => sons?.MudarMicrofone(mudo);

#if AUTOTESTE
    // como se o disco desse erro no meio da gravação
    internal void FalharEscrita() => fila.Add((Action)(() => throw new IOException("disco cheio (teste)")));
#endif

    // quem desenha o keypad é a linha que grava: ela troca no próximo quadro
    public void MudarTeclado(OpcoesTeclas novo) => Interlocked.Exchange(ref tecladoNovo, novo);

    public void MudarMudos(IEnumerable<string> programas) => sons?.MudarMudos(programas);

    // ---- imagem ----

    private void Filmar()
    {
        var fps = opcoes.FpsEfetivo;
        var periodo = Relogio.Segundo / fps;
        // o codificador segura alguns quadros antes de devolver: a 144 fps são mais
        var texturas = new ID3D11Texture2D[Math.Max(12, fps / 7)];
        var segundosAbaixo = 0;
        var enviadoEm = new long[texturas.Length];
        using var relogio = new Temporizador();
        TecladoNoVideo? teclas = null;
        ID3D11Texture2D? limpo = null;          // o quadro sem o keypad, para redesenhar quando só uma tecla muda
        var temLimpo = false;
        try
        {
            for (var i = 0; i < texturas.Length; i++) texturas[i] = captura.CriarDestino();
            PorTeclado(opcoes.Teclado);

            var atual = -1;
            var pendente = true;
            var origemAtual = new RawRect();
            long proximo = Relogio.Agora() - inicio, marca = proximo, naMarca = 0;
            long vblank = 0, refresco = 0, reler = 0;

            while (!parar.IsSet)
            {
                // compasso do monitor, relido a cada segundo para não ir escorregando
                if (proximo >= reler) (vblank, refresco, reler) = (Compasso.Ultimo(), Compasso.Periodo(), proximo + Relogio.Segundo);
                relogio.Esperar(Compasso.Alinhar(inicio + proximo, periodo, vblank, refresco) - Relogio.Agora());
                var atraso = Relogio.Agora() - inicio - proximo;
                if (atraso > periodo * 3)
                {
                    var pulos = atraso / periodo;
                    Interlocked.Add(ref perdidos, pulos);
                    proximo += pulos * periodo;
                }

                var trocou = Interlocked.Exchange(ref tecladoNovo, null);
                if (trocou is not null) PorTeclado(trocou);
                var (origem, visivel) = Origem();
                if (visivel && captura.Pegar(opcoes.Cursor)) pendente = true;
                if (visivel && !origem.Equals(origemAtual))
                {
                    origemAtual = origem;
                    pendente = true;
                }
                // gravando "o jogo aberto", as teclas só são lidas com o jogo na frente
                if (teclas?.Atualizar(visivel && (opcoes.Fonte == FonteVideo.Tela || Interlocked.Read(ref janela) != 0)) == true)
                    pendente = true;
                if (trocou is not null) pendente = true;

                if (captura.TemImagem && origemAtual.Right > origemAtual.Left)
                {
                    if (!video.Esperar((int)(periodo * 8 / 100_000))) Interlocked.Increment(ref perdidos);
                    else
                    {
                        if (pendente || atual < 0)
                        {
                            // um quadro que o codificador já devolveu
                            for (var passo = 1; passo <= texturas.Length; passo++)
                            {
                                var j = (Math.Max(0, atual) + passo) % texturas.Length;
                                if (j == atual || enviadoEm[j] > video.Produzidos) continue;
                                if (Montar(texturas[j], origemAtual))
                                {
                                    atual = j;
                                    pendente = false;
                                }
                                break;
                            }
                        }
                        if (atual >= 0)
                        {
                            video.Enviar(texturas[atual], proximo, periodo);
                            enviadoEm[atual] = video.Enviados;
                            Interlocked.Increment(ref quadros);
                        }
                    }
                }

                captura.Soltar();
                if (video.Falha is { } falha) throw new InvalidOperationException(T("O codificador de vídeo parou."), falha);

                if (proximo - marca >= Relogio.Segundo)
                {
                    var agora = Interlocked.Read(ref quadros);
                    fpsMedido = (agora - naMarca) * (double)Relogio.Segundo / (proximo - marca);
                    (marca, naMarca) = (proximo, agora);
                    // avisa uma vez se a placa não está acompanhando o que foi escolhido
                    if (visivel && agora > 0 && fpsMedido < fps * 0.9) segundosAbaixo++;
                    else if (segundosAbaixo < 6) segundosAbaixo = 0;
                    if (segundosAbaixo == 6)
                    {
                        segundosAbaixo = 7;
                        Avisar(F($"Seu PC não está dando conta de {captura.AlturaSaida}p a {fps} fps: o vídeo sai com menos quadros. Escolha menos fps ou uma resolução menor."));
                    }
                }
                proximo += periodo;
            }
        }
        catch (Exception e) when (e is SharpGenException or COMException or InvalidOperationException)
        {
            if (!parar.IsSet)
            {
                Registro.Anotar("Filmar: " + e);
                responder(new Resposta { Tipo = "falha", Texto = T("A gravação parou: ") + e.Message });
            }
        }
        finally
        {
            foreach (var textura in texturas) textura?.Dispose();
            limpo?.Dispose();
            teclas?.Dispose();
        }

        void PorTeclado(OpcoesTeclas escolha)
        {
            if (teclas is null) temLimpo = false;      // o quadro limpo de antes já passou
            teclas?.Dispose();
            teclas = null;
            if (escolha.Modo == ModoTeclas.Desligado) return;
            try
            {
                limpo ??= captura.CriarDestino();
                teclas = new TecladoNoVideo(captura, escolha);
            }
            catch (Exception e) when (e is SharpGenException or COMException or InvalidOperationException or ArgumentException or ExternalException)
            {
                Avisar(T("Não consegui desenhar o keypad neste PC."), e);
            }
        }

        // o quadro que vai para o codificador
        bool Montar(ID3D11Texture2D destino, RawRect origem)
        {
            if (teclas is null) return captura.Converter(destino, origem);
            temLimpo |= captura.Converter(limpo!, origem);
            if (!temLimpo) return false;
            captura.CopiarQuadro(limpo!, destino);
            teclas.Desenhar(destino);
            return true;
        }
    }

    // Que pedaço do monitor vai para o vídeo. visivel = false mantém o último quadro.
    private (RawRect, bool) Origem()
    {
        var inteiro = new RawRect(0, 0, captura.LarguraMonitor, captura.AlturaMonitor);
        var alvo = (IntPtr)Interlocked.Read(ref janela);
        if (opcoes.Fonte != FonteVideo.Jogo || alvo == IntPtr.Zero) return (inteiro, true);
        if (!IsWindow(alvo)) return (inteiro, false);     // o jogo está fechando: não mostra a área de trabalho

        // Alt+Tab: não grava o que está por cima do jogo.
        GetWindowThreadProcessId(GetForegroundWindow(), out var pidNaFrente);
        GetWindowThreadProcessId(alvo, out var pidAlvo);
#if AUTOTESTE
        if (Environment.GetEnvironmentVariable("FN_SEMPRE_VISIVEL") == "1") pidNaFrente = pidAlvo;   // teste sem roubar o foco
#endif
        if (IsIconic(alvo) || pidNaFrente != pidAlvo) return (inteiro, false);

        var ponto = new Ponto();
        if (!GetClientRect(alvo, out var cliente) || !ClientToScreen(alvo, ref ponto)) return (inteiro, true);
        var esquerda = Math.Clamp(ponto.X - captura.Esquerda, 0, captura.LarguraMonitor);
        var topo = Math.Clamp(ponto.Y - captura.Topo, 0, captura.AlturaMonitor);
        var direita = Math.Clamp(ponto.X + cliente.Right - captura.Esquerda, 0, captura.LarguraMonitor);
        var base_ = Math.Clamp(ponto.Y + cliente.Bottom - captura.Topo, 0, captura.AlturaMonitor);
        return direita - esquerda < 64 || base_ - topo < 64 ? (inteiro, false) : (new RawRect(esquerda, topo, direita, base_), true);
    }

    // ---- som ----

    private void Escutar()
    {
        try
        {
            while (!parar.IsSet)
            {
                Thread.Sleep(20);
                // 150 ms de folga para as fontes atrasadas chegarem antes de fechar o pedaço
                var ate = (Relogio.Agora() - inicio - Relogio.Segundo * 15 / 100) * Misturador.Taxa / Relogio.Segundo;
                sons!.Codificar(ate);
            }
        }
        catch (Exception e) when (e is SharpGenException or COMException)
        {
            if (!parar.IsSet) Avisar(T("O som parou de gravar."), e);
        }
    }

    // ---- gravar ----

    public void Iniciar(string nomeJogo) => fila.Add((Action)(() =>
    {
        if (gravacao is not null || querGravar) return;
        querGravar = true;
        nomeDaGravacao = NovoNome(nomeJogo.Length > 0 ? nomeJogo : T("Tela"));
        video.PedirQuadroChave();
    }));

    public void Parar() => fila.Add((Action)(() =>
    {
        querGravar = false;
        if (gravacao is null) return;
        fimGravacao = Relogio.Agora() - inicio;
        prazoFim = Relogio.Agora() + Relogio.Segundo;
    }));

    public void SalvarClipe(int minutos, string nomeJogo) => fila.Add((Action)(() =>
    {
        if (reserva is null)
        {
            Avisar(T("Os clipes estão desligados."));
            return;
        }
        var agora = Relogio.Agora();
        clipes.Add((agora - inicio, agora + Relogio.Segundo * 6 / 10, minutos, NovoNome(T("Clipe ") + (nomeJogo.Length > 0 ? nomeJogo : T("Tela")))));
    }));

    private string NovoNome(string titulo)
    {
        // "CS2 / CSGO" vira "CS2 CSGO": sem a barra não pode sobrar espaço dobrado
        var limpo = string.Join(" ", string.Concat(titulo.Split(Path.GetInvalidFileNameChars())).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var baseNome = $"{limpo} {DateTime.Now:yyyy-MM-dd HH-mm-ss}";
        var caminho = Path.Combine(pasta, baseNome + ".mp4");
        for (var i = 2; File.Exists(caminho) || File.Exists(caminho + ".parcial") || clipes.Any(c => c.Nome == caminho); i++)
            caminho = Path.Combine(pasta, $"{baseNome} ({i}).mp4");
        return caminho;
    }

    private FormatoDoVideo Formato() => new()
    {
        Largura = captura.LarguraSaida, Altura = captura.AlturaSaida, Fps = opcoes.FpsEfetivo,
        Sps = video.Sps!, Pps = video.Pps!, Som = TemSom,
        NomeDaFaixa = sons is null ? null : sons.NomeDaFaixa,
    };

    private void Gravar()
    {
        var proximoEstado = 0L;
        var proximoEspaco = 0L;
        try
        {
            while (!fila.IsCompleted)
            {
                if (fila.TryTake(out var item, 50))
                {
                    if (item is Pacote pacote) Receber(pacote);
                    else ((Action)item)();
                }

                var agora = Relogio.Agora();
                if (fimGravacao >= 0 && (agora >= prazoFim || !TemSom && ultimoVideo >= fimGravacao || TemSom && ultimoSom >= fimGravacao)) Concluir();

                for (var i = clipes.Count - 1; i >= 0; i--)
                {
                    var (ate, prazo, minutos, nome) = clipes[i];
                    if (agora < prazo && !(TemSom && ultimoSom >= ate)) continue;
                    clipes.RemoveAt(i);
                    Copiar(ate, minutos, nome);
                }

                if (gravacao is not null && agora >= proximoEspaco)
                {
                    proximoEspaco = agora + 5 * Relogio.Segundo;
                    if (Livre() < 1L << 30)
                    {
                        Avisar(T("O disco está quase cheio. Gravação encerrada."));
                        Concluir();
                    }
                }

                if (agora >= proximoEstado)
                {
                    proximoEstado = agora + Relogio.Segundo / 2;
                    responder(Estado());
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!parar.IsSet)
            {
                Registro.Anotar("Gravar: " + e);
                responder(new Resposta { Tipo = "falha", Texto = T("Não consegui escrever o vídeo: ") + e.Message });
            }
        }
    }

    private void Receber(Pacote pacote)
    {
        if (pacote.Video) ultimoVideo = pacote.Tempo;
        else if (pacote.Faixa == 0) ultimoSom = pacote.Tempo;

        reserva?.Juntar(pacote);

        if (querGravar && pacote.Video && pacote.Chave && video.Sps is not null && video.Pps is not null)
        {
            querGravar = false;
            gravacao = new EscritorMp4(nomeDaGravacao, Formato(), true);
            inicioGravacao = pacote.Tempo;
            fimGravacao = -1;
        }
        if (gravacao is not null && pacote.Tempo >= inicioGravacao && (fimGravacao < 0 || pacote.Tempo <= fimGravacao))
            gravacao.Escrever(pacote.Video, pacote.Tempo - inicioGravacao, pacote.Chave, pacote.Dados, pacote.Faixa);
    }

    private void Concluir()
    {
        var pronto = gravacao;
        gravacao = null;
        fimGravacao = -1;
        if (pronto is null) return;
        if (pronto.Fechar()) responder(new Resposta { Tipo = "salvo", Texto = pronto.Caminho });
        responder(Estado());
    }

    private void Copiar(long ate, int minutos, string nome)
    {
        var recorte = reserva!.Recortar(ate - minutos * 60 * Relogio.Segundo, ate);
        if (recorte is null || video.Sps is null || video.Pps is null)
        {
            Avisar(T("Ainda não há nada guardado para salvar."));
            return;
        }
        var formato = Formato();
        Interlocked.Increment(ref copiando);
        Task.Run(() =>
        {
            EscritorMp4? mp4 = null;
            try
            {
                mp4 = new EscritorMp4(nome, formato, false);
                recorte.Copiar!(mp4);
                if (mp4.Fechar()) responder(new Resposta { Tipo = "salvo", Texto = nome, Clipe = true });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Avisar(T("Não consegui salvar o clipe: ") + e.Message, e);
                try { mp4?.Abandonar(); }      // não deixa o pedaço ocupando o disco
                catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
            }
            finally
            {
                recorte.Soltar!();
                Interlocked.Decrement(ref copiando);
            }
        });
    }

    private Resposta Estado() => new()
    {
        Tipo = "estado",
        Ligado = true,
        Gravando = gravacao is not null || querGravar,
        SegundosGravados = gravacao?.Segundos ?? 0,
        SegundosGuardados = reserva?.Segundos ?? 0,
        BytesReserva = reserva?.Bytes ?? 0,
        Fps = fpsMedido,
        Perdidos = Interlocked.Read(ref perdidos),
        Largura = captura.LarguraSaida,
        Altura = captura.AlturaSaida,
        Salvando = Volatile.Read(ref copiando) > 0 || clipes.Count > 0,
    };

    private long Livre()
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(pasta))!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException) { return long.MaxValue; }   // pasta de rede
    }

    private void ExigirEspaco(long preciso, string para)
    {
        var livre = Livre();
        if (livre < preciso)
            throw new InvalidOperationException(F($"{para} faltam {(preciso - livre) / 1073741824.0:0.0} GB no disco. Escolha outra pasta ou um tempo menor."));
    }

    private static string MonitorDe(IntPtr janela)
    {
        var info = new InfoMonitor { Tamanho = Marshal.SizeOf<InfoMonitor>(), Nome = "" };
        return GetMonitorInfo(MonitorFromWindow(janela, 2), ref info) ? info.Nome : "";
    }

    // Fecha na ordem: imagem e som param, o que falta é escrito, e só então os arquivos fecham.
    public void Dispose()
    {
        // uma gravação em andamento é salva antes de desligar
        if (linhaGravar is not null && !fila.IsAddingCompleted)
        {
            Parar();
            var limite = Relogio.Agora() + 2 * Relogio.Segundo;
            // se a linha que grava morreu (disco cheio, pendrive tirado), só falta esperar as cópias de clipe
            while ((linhaGravar.IsAlive && (gravacao is not null || clipes.Count > 0) || Volatile.Read(ref copiando) > 0)
                && Relogio.Agora() < limite + 60 * Relogio.Segundo)
                Thread.Sleep(50);
        }
        parar.Set();
        linhaVideo?.Join(3000);
        linhaSom?.Join(2000);
        sons?.Dispose();
        video.Dispose();
        fila.CompleteAdding();
        linhaGravar?.Join(5000);
        gravacao?.Dispose();
        reserva?.Dispose();
        captura.Dispose();
    }

    // Espera com precisão de milissegundo sem gastar processador.
    private sealed class Temporizador : IDisposable
    {
        private readonly IntPtr alca = CreateWaitableTimerEx(IntPtr.Zero, null, 2 /* alta resolução */, 0x1F0003);

        public void Esperar(long duracao)
        {
            if (duracao <= 0) return;
            var quando = -duracao;
            if (alca != IntPtr.Zero && SetWaitableTimer(alca, ref quando, 0, IntPtr.Zero, IntPtr.Zero, false))
                WaitForSingleObject(alca, 1000);
            else Thread.Sleep((int)(duracao / 10_000));
        }

        public void Dispose()
        {
            if (alca != IntPtr.Zero) CloseHandle(alca);
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWaitableTimerEx(IntPtr seguranca, string? nome, uint opcoes, uint acesso);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(IntPtr alca, ref long quando, int periodo, IntPtr rotina, IntPtr argumento, bool acordar);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr alca, uint milissegundos);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr alca);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Ponto { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Retangulo { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct InfoMonitor
    {
        public int Tamanho;
        public Retangulo Area, Util;
        public int Opcoes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Nome;
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr janela);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr janela);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr janela, out int pid);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr janela, out Retangulo area);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr janela, ref Ponto ponto);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr janela, uint opcoes);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref InfoMonitor info);
}
