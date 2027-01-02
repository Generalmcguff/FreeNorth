using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

// O lado do programa principal: decide quando o gravador precisa estar ligado e conversa com ele.
// Tudo aqui roda na linha da interface.
public sealed class ControleGravador : IDisposable
{
    private readonly Config config;
    private readonly Dispatcher tela = Dispatcher.CurrentDispatcher;
    private Process? filho;
    private string montagem = "";
    private string tecladoEnviado = "";           // com que opções o gravador foi ligado
    private bool falhou;

    private long janela;
    private int pid;
    private string jogo = "";
    private bool gravacaoDeJogo;

    public Resposta Estado { get; private set; } = new();
    public bool Gravando { get; private set; }
    public DateTime InicioGravacao { get; private set; }
    public string Jogo => jogo;

    public event Action? Mudou;
    public event Action<string, bool>? Salvou;      // caminho, é clipe
    public event Action<string>? Avisou;

    public ControleGravador(Config config) => this.config = config;

    private OpcoesGravador Opcoes => config.Gravador;

    private bool QuerReserva => Opcoes.Clipes == ModoClipes.Sempre || Opcoes.Clipes == ModoClipes.NoJogo && pid != 0;

    public bool ReservaLigada => filho is not null && QuerReserva && !falhou;

    // Quanto de memória o gravador está usando agora, em MB.
    public double MemoriaMb
    {
        get
        {
            if (filho is null) return 0;
            try
            {
                filho.Refresh();
                return filho.HasExited ? 0 : filho.WorkingSet64 / 1048576.0;
            }
            catch (InvalidOperationException) { return 0; }
        }
    }

    public bool MicrofoneMudo { get; private set; }

    public void AlternarMicrofone()
    {
        if (Opcoes.MudoNoPc)
        {
            var ids = AudioWindows.MicrofonesDaTecla(Opcoes.MicrofoneId);
            if (ids.Count == 0)
            {
                Avisou?.Invoke(T("Nenhum microfone encontrado."));
                return;
            }
            // vale o estado real: a pessoa pode ter mexido pelo Windows
            var mudar = !(MicrofoneMudo || AudioWindows.EstaMudo(ids[0]) == true);
            if (mudar) Reversivel.MutarMicrofone(ids);
            else
            {
                Reversivel.SoltarMicrofone();
                foreach (var id in ids) AudioWindows.Mutar(id, false);
            }
            MicrofoneMudo = mudar;
        }
        else
        {
            if (!MicrofoneMudo && !Opcoes.Microfone)
            {
                Avisou?.Invoke(T("O microfone não está sendo gravado."));
                return;
            }
            MicrofoneMudo = !MicrofoneMudo;
        }
        Enviar(new Pedido { Tipo = "mudo", Mudo = MicrofoneMudo });
        Avisou?.Invoke(MicrofoneMudo ? T("Microfone mutado") : T("Microfone ligado"));
        Mudou?.Invoke();
    }

    // Mutar um programa vale na hora, sem religar o gravador (religar perderia o que está guardado).
    public void MudarProgramaMudo(string chave, bool mudo)
    {
        Opcoes.ProgramasMudos.RemoveAll(p => p.Equals(chave, StringComparison.OrdinalIgnoreCase));
        if (mudo) Opcoes.ProgramasMudos.Add(chave);
        config.Salvar();
        Enviar(new Pedido { Tipo = "sons", Opcoes = Opcoes });
    }

    // Trocando entre "no PC todo" e "só na gravação" o mudo volta ao começo.
    public void SoltarMudo()
    {
        Reversivel.SoltarMicrofone();
        MicrofoneMudo = false;
        Enviar(new Pedido { Tipo = "mudo", Mudo = false });
        Mudou?.Invoke();
    }

    public void AlternarGravacao()
    {
        if (Gravando) Parar();
        else Iniciar();
    }

    public void Iniciar()
    {
        if (Gravando) return;
        falhou = false;
        Gravando = true;
        gravacaoDeJogo = Opcoes.Fonte == FonteVideo.Jogo && pid != 0;
        InicioGravacao = DateTime.Now;
        Ajustar();
        if (!Gravando)
        {
            Mudou?.Invoke();         // o gravador nem abriu: o aviso do erro já saiu
            return;
        }
        Enviar(new Pedido { Tipo = "gravar", Jogo = jogo });
        Mudou?.Invoke();
        Avisou?.Invoke(Opcoes.Fonte == FonteVideo.Jogo && pid == 0 ? T("Nenhum jogo aberto: gravando a tela") : T("Gravando"));
    }

    public void Parar()
    {
        if (!Gravando) return;
        Gravando = false;
        Enviar(new Pedido { Tipo = "parar" });
        Mudou?.Invoke();
    }

    public void SalvarClipe()
    {
        if (!ReservaLigada)
        {
            Avisou?.Invoke(Opcoes.Clipes == ModoClipes.NoJogo ? T("Os clipes começam a ser guardados quando um jogo abre.")
                : T("Ligue os clipes na aba Gravador para salvar os últimos minutos."));
            return;
        }
        Enviar(new Pedido { Tipo = "clipe", Jogo = jogo, Opcoes = Opcoes });
        Avisou?.Invoke(F($"Salvando os últimos {Opcoes.MinutosDoClipe} min..."));
    }

    // Chamado quando a pessoa muda uma opção.
    public void Aplicar()
    {
        falhou = false;
        config.Salvar();
        Ajustar();
        Mudou?.Invoke();
    }

    // A cada medição do motor: qual é a janela do jogo agora.
    public void AoMedir(Instantaneo foto)
    {
        long novaJanela = 0;
        var novoPid = 0;
        if (foto.Jogo is { } aberto)
        {
            var janelas = Janelas.Visiveis();
            long maior = 0;
            foreach (var processo in foto.Processos.Where(p => aberto.CombinaNome(p.Nome)))
            {
                if (!janelas.TryGetValue(processo.Id, out var lista)) continue;
                foreach (var (alca, _) in lista)
                {
                    var area = GetClientRect(alca, out var r) ? (long)r.Right * r.Bottom : 0;
                    if (alca == (IntPtr)janela) area = long.MaxValue;      // mantém a mesma enquanto existir
                    if (area <= maior) continue;
                    (maior, novaJanela, novoPid) = (area, (long)alca, processo.Id);
                }
            }
            // sem janela por um instante (minimizado, trocando de tela cheia): fica com a anterior
            if (novoPid == 0) (novaJanela, novoPid) = (janela, pid);
        }

        var mudou = novaJanela != janela || novoPid != pid;
        var fechou = pid != 0 && novoPid == 0;
        (janela, pid) = (novaJanela, novoPid);
        jogo = foto.Jogo?.Nome ?? "";

        if (fechou)
        {
            falhou = false;
            if (Gravando && gravacaoDeJogo) Parar();
        }
        else if (mudou) Enviar(new Pedido { Tipo = "alvo", Janela = janela, PidJogo = pid, Jogo = jogo });

        Ajustar();
    }

    private string Montagem() => JsonSerializer.Serialize(new object[]
    {
        Opcoes.PastaEfetiva, Opcoes.Fonte, Opcoes.Tela, Opcoes.Altura, Opcoes.Fps, Opcoes.Qualidade, Opcoes.Som,
        Opcoes.Microfone, Opcoes.MicrofoneId, Opcoes.Cursor, Opcoes.MinutosDoClipe, Opcoes.SepararSom, QuerReserva,
        // pelo nome: o identificador do monitor muda quando um jogo troca a resolução, e religar perderia o guardado
        Opcoes.Fonte == FonteVideo.Jogo && janela != 0 ? System.Windows.Forms.Screen.FromHandle((IntPtr)janela).DeviceName : "",
    });

    // Liga, desliga ou religa o gravador conforme o que é preciso agora.
    private void Ajustar()
    {
        var preciso = Gravando || QuerReserva && !falhou;
        if (!preciso)
        {
            if (filho is not null && !Estado.Salvando && !Estado.Gravando) Desligar();
            return;
        }
        var nova = Montagem();
        if (filho is not null && nova != montagem && !Gravando && !Estado.Gravando && !Estado.Salvando) Desligar();
        if (filho is null) Ligar(nova);
        // o keypad troca com o gravador ligado: religar perderia o que está guardado
        var teclado = JsonSerializer.Serialize(Opcoes.Teclado) + Idioma.Atual;
        if (teclado == tecladoEnviado) return;
        tecladoEnviado = teclado;
        Enviar(new Pedido { Tipo = "teclado", Opcoes = Opcoes });
    }

    private void Ligar(string nova)
    {
        var inicio = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argumento in new[] { "--gravador", "--dados", Config.Pasta }) inicio.ArgumentList.Add(argumento);

        var processo = new Process { StartInfo = inicio, EnableRaisingEvents = true };
        processo.OutputDataReceived += (_, e) =>
        {
            if (e.Data is { Length: > 0 } linha) tela.BeginInvoke(() => Receber(processo, linha));
        };
        processo.Exited += (_, _) => tela.BeginInvoke(() => AoSair(processo));
        try
        {
            processo.Start();
            processo.BeginOutputReadLine();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Registro.Anotar("Abrir o gravador: " + e.Message);
            falhou = true;
            Gravando = false;
            Avisou?.Invoke(T("Não consegui abrir o gravador."));
            return;
        }

        (filho, montagem, tecladoEnviado) = (processo, nova, JsonSerializer.Serialize(Opcoes.Teclado) + Idioma.Atual);
        Estado = new Resposta();
        Enviar(new Pedido { Tipo = "ligar", Opcoes = Opcoes, Janela = janela, PidJogo = pid, Jogo = jogo, Reserva = QuerReserva });
        if (MicrofoneMudo) Enviar(new Pedido { Tipo = "mudo", Mudo = true });
        if (Gravando) Enviar(new Pedido { Tipo = "gravar", Jogo = jogo });
    }

    private void Desligar()
    {
        Enviar(new Pedido { Tipo = "sair" });
        try { filho?.StandardInput.Close(); }
        catch (IOException) { }
        filho = null;
        Estado = new Resposta();
        Mudou?.Invoke();
    }

    private void Enviar(Pedido pedido)
    {
        if (filho is null) return;
        try
        {
            pedido.Lingua = Idioma.Atual;
            filho.StandardInput.WriteLine(JsonSerializer.Serialize(pedido));
            filho.StandardInput.Flush();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            Registro.Anotar("Falar com o gravador: " + e.Message);
        }
    }

    private void Receber(Process de, string linha)
    {
        Resposta? resposta;
        try { resposta = JsonSerializer.Deserialize<Resposta>(linha); }
        catch (JsonException) { return; }
        if (resposta is null) return;
        var atual = de == filho;

        switch (resposta.Tipo)
        {
            case "estado" when atual:
                Estado = resposta;
                Ajustar();
                break;
            // um gravador já dispensado ainda pode terminar de salvar
            case "salvo":
                if (atual && !resposta.Clipe) Gravando = false;
                Salvou?.Invoke(resposta.Texto, resposta.Clipe);
                break;
            case "recuperado":
                Avisou?.Invoke(T("Recuperei um vídeo que tinha ficado pela metade."));
                break;
            case "aviso":
                Avisou?.Invoke(resposta.Texto);
                break;
            case "falha" when atual:
                falhou = true;
                Gravando = false;
                Desligar();
                Avisou?.Invoke(resposta.Texto);
                break;
        }
        Mudou?.Invoke();
    }

    private void AoSair(Process processo)
    {
        if (processo == filho)
        {
            // saiu sozinho: não fica reabrindo em laço
            filho = null;
            falhou = true;
            if (Gravando) Avisou?.Invoke(T("O gravador fechou sozinho. O que foi gravado será recuperado na próxima vez."));
            Gravando = false;
            Estado = new Resposta();
            Mudou?.Invoke();
        }
        processo.Dispose();
    }

    // Saindo do programa: espera o gravador salvar o que estiver no meio.
    public void Dispose()
    {
        if (filho is not { } processo) return;
        Gravando = false;
        Desligar();
        try
        {
            if (!processo.WaitForExit(8000)) Registro.Anotar("O gravador demorou a fechar.");
        }
        catch (InvalidOperationException) { }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Retangulo { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr janela, out Retangulo area);
}
