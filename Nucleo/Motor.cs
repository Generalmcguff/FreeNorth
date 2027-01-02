using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

public sealed class Amostra
{
    public int T { get; set; }
    public double Cpu { get; set; }
    public double Gpu { get; set; }
    public double RamGb { get; set; }
    public double Fps { get; set; }
}

public sealed class AppUso
{
    public string Nome { get; set; } = "";
    public double Cpu { get; set; }
    public double RamMb { get; set; }
}

public sealed class Partida
{
    public string JogoId { get; set; } = "";
    public string Jogo { get; set; } = "";
    public DateTime Inicio { get; set; }
    public double Segundos { get; set; }
    public double CpuMedia { get; set; }
    public double CpuPico { get; set; }
    public double GpuMedia { get; set; }
    public double GpuPico { get; set; }
    public double RamMedia { get; set; }
    public double RamPico { get; set; }
    public double FpsMedia { get; set; }          // 0 = sem medição
    public double FpsMinimo { get; set; }
    public int Congelados { get; set; }
    public List<Amostra> Serie { get; set; } = new();
    public List<AppUso> Apps { get; set; } = new();
}

public static class Historico
{
    private const string Arquivo = "historico.json";

    public static List<Partida> Ler() => Config.Ler<List<Partida>>(Arquivo);
    public static void Apagar() => Config.Gravar(Arquivo, new List<Partida>());

    public static void Adicionar(Partida partida)
    {
        var lista = Ler();
        lista.Insert(0, partida);
        if (lista.Count > 60) lista.RemoveRange(60, lista.Count - 60);
        Config.Gravar(Arquivo, lista);
    }
}

public sealed class Instantaneo
{
    public double Cpu { get; init; }
    public double Gpu { get; init; }
    public double RamUsada { get; init; }
    public double RamTotal { get; init; } = 1;
    public List<Proc> Processos { get; init; } = new();
    public Jogo? Jogo { get; init; }
    public TimeSpan Duracao { get; init; }
    public double JogoCpu { get; init; }
    public double JogoGpu { get; init; }
    public double JogoRam { get; init; }
    public double? Fps { get; init; }
    public double MemoriaLiberada { get; init; }      // GB, enquanto há apps congelados
    public int Congelados { get; init; }
    public int Rebaixados { get; init; }
    public string[] Notas { get; init; } = Array.Empty<string>();
}

internal sealed class PartidaAtiva
{
    private readonly Stopwatch relogio = Stopwatch.StartNew();
    private readonly DateTime inicio = DateTime.Now;
    private readonly List<Amostra> serie = new();
    private readonly Dictionary<string, (double Cpu, double Ram)> apps = new(StringComparer.OrdinalIgnoreCase);
    private double somaCpu, somaGpu, somaRam, picoCpu, picoGpu, picoRam;
    private int amostras, pular = 1;

    public required Jogo Jogo { get; init; }
    public required PerfilJogo Perfil { get; init; }
    public HashSet<int> Pids { get; set; } = new();
    public List<string> Notas { get; } = new();
    public int Ausencias, VoltasEmFoco, VoltasFora, MaiorCongelados;
    public bool Aplicado, JaPediuParaFechar;
    public double Cpu, Gpu, Ram;
    public double? Fps;
    private double somaFps, menorFps = double.MaxValue;
    private int amostrasFps;
    public TimeSpan Idade => relogio.Elapsed;

    public void AnotarFps(double valor)
    {
        somaFps += valor;
        amostrasFps++;
        menorFps = Math.Min(menorFps, valor);
    }

    public void Somar(List<Proc> doJogo, List<Proc> todos)
    {
        Cpu = Math.Min(100, doJogo.Sum(p => p.Cpu));
        Gpu = Math.Min(100, doJogo.Sum(p => p.Gpu));
        Ram = doJogo.Sum(p => p.Memoria) / 1073741824.0;

        amostras++;
        somaCpu += Cpu; somaGpu += Gpu; somaRam += Ram;
        picoCpu = Math.Max(picoCpu, Cpu); picoGpu = Math.Max(picoGpu, Gpu); picoRam = Math.Max(picoRam, Ram);

        if (amostras % pular == 0)
        {
            serie.Add(new Amostra { T = (int)relogio.Elapsed.TotalSeconds, Cpu = Math.Round(Cpu, 1), Gpu = Math.Round(Gpu, 1), RamGb = Math.Round(Ram, 2), Fps = Math.Round(Fps ?? 0) });
            if (serie.Count > 600)
            {
                for (var i = serie.Count - 1; i > 0; i -= 2) serie.RemoveAt(i);
                pular *= 2;
            }
        }

        var outros = todos.Where(p => p.Id > 4 && !Pids.Contains(p.Id) && p.Nome != "Memory Compression" && p.Nome != "Registry");
        foreach (var grupo in outros.GroupBy(p => p.Nome))
        {
            var (cpu, ram) = apps.GetValueOrDefault(grupo.Key);
            apps[grupo.Key] = (cpu + grupo.Sum(p => p.Cpu), Math.Max(ram, grupo.Sum(p => p.Memoria) / 1048576.0));
        }
    }

    public Partida Resumo()
    {
        var n = Math.Max(1, amostras);
        return new Partida
        {
            JogoId = Jogo.Id, Jogo = Jogo.Nome, Inicio = inicio, Segundos = relogio.Elapsed.TotalSeconds,
            CpuMedia = somaCpu / n, CpuPico = picoCpu, GpuMedia = somaGpu / n, GpuPico = picoGpu,
            RamMedia = somaRam / n, RamPico = picoRam, Congelados = MaiorCongelados, Serie = serie,
            FpsMedia = amostrasFps > 0 ? somaFps / amostrasFps : 0, FpsMinimo = amostrasFps > 0 ? menorFps : 0,
            Apps = apps.Select(a => new AppUso { Nome = a.Key, Cpu = a.Value.Cpu / n, RamMb = a.Value.Ram })
                       .OrderByDescending(a => a.Cpu * 200 + a.RamMb)
                       .Take(10)
                       .ToList(),
        };
    }
}

// Observa os jogos, aplica o perfil quando um abre e desfaz quando fecha.
public sealed partial class Motor : IDisposable
{
    private readonly Config config;
    private readonly object trava = new();
    private readonly Amostrador amostrador = new();
    private readonly MedidorSistema sistema = new();
    private readonly MedidorGpu gpu = new();
    private readonly MedidorFps quadros = new();
    private readonly CancellationTokenSource cancelar = new();
    private PartidaAtiva? ativa;
    private bool manual, pausadoPeloUsuario;
    private Task? laco;

    public volatile bool JanelaVisivel = true;
    public Instantaneo Ultimo { get; private set; } = new();

    public event Action<Instantaneo>? Atualizado;
    public event Action<Jogo>? JogoAberto;
    public event Action<Partida>? JogoFechado;

    public double? Fps { get; private set; }
    public EstadoFps EstadoFps => quadros.Estado;

    private double liberada;
    public double MemoriaLiberada => Reversivel.QuantosCongelados > 0 ? liberada : 0;
    public event Action<double>? Liberou;

    // Depois de congelar, tira os apps parados da RAM sem travar quem pediu.
    private void LiberarMemoria()
    {
        liberada = 0;
        if (!config.LiberarMemoria || Reversivel.QuantosCongelados == 0) return;
        Task.Run(() =>
        {
            try
            {
                liberada = Reversivel.LiberarMemoria();
                if (MemoriaLiberada > 0.05) Liberou?.Invoke(liberada);
            }
            catch (Exception e)
            {
                Registro.Anotar("Liberar memória: " + e);
            }
        });
    }

    public Motor(Config config) => this.config = config;

    // O jogo aberto é a janela que está na frente agora?
    // Sem a trava: a barrinha pergunta duas vezes por segundo e não pode esperar um congelamento acabar.
    // (Pids é sempre trocado por uma lista nova, nunca alterado.)
    public bool JogoNaFrente()
    {
        var partida = Volatile.Read(ref ativa);
        return partida is not null && partida.Pids.Contains(Janelas.PidEmFoco());
    }

    private void MedirFps()
    {
        lock (trava)
        {
            if (ativa is null)
            {
                Fps = null;
                return;
            }
            Fps = ativa.Fps = quadros.Ler(ativa.Pids);
            // Fora da frente o jogo desenha devagar de propósito: não entra na média.
            if (Fps is { } valor && ativa.Pids.Contains(Janelas.PidEmFoco())) ativa.AnotarFps(valor);
        }
    }

    public void Iniciar() => laco = Task.Run(Rodar);

    private async Task Rodar()
    {
        var volta = 0;
        while (!cancelar.IsCancellationRequested)
        {
            try
            {
                // Com a janela escondida mede a cada 3 s, para quase não pesar no jogo.
                if (volta++ % (JanelaVisivel ? 1 : 3) == 0) Medir();
                MedirFps();
                VigiarFoco();
            }
            catch (Exception e)
            {
                Registro.Anotar("Motor: " + e);
            }

            try { await Task.Delay(1000, cancelar.Token); }
            catch (TaskCanceledException) { break; }
        }
    }

    private void Medir()
    {
        var processos = amostrador.Listar();
        var (usoGpu, porPid) = gpu.Ler();
        foreach (var p in processos)
            if (porPid.TryGetValue(p.Id, out var valor)) p.Gpu = valor;
        var cpu = sistema.Cpu();
        var (usada, total) = MedidorSistema.Memoria();

        Jogo? abriu = null;
        Partida? fechou = null;
        Instantaneo foto;

        lock (trava)
        {
            var jogos = Catalogo.Todos(config);
            var janelas = Janelas.Visiveis();
            if (ativa is null)
            {
                foreach (var jogo in jogos)
                {
                    if (!config.Perfil(jogo.Id).Ativo) continue;
                    var dele = ProcessosDo(jogo, processos, janelas);
                    if (dele.Count == 0) continue;
                    ativa = Comecar(jogo, dele, processos);
                    abriu = jogo;
                    break;
                }
            }
            else
            {
                var dele = processos.Where(p => ativa.Jogo.CombinaNome(p.Nome)).ToList();
                var comJanela = dele.Any(p => janelas.ContainsKey(p.Id));
                ativa.Ausencias = comJanela ? 0 : ativa.Ausencias + 1;
                // Processo sumiu: fecha em 2 medições. Ficou sem janela (alguns jogos continuam
                // em segundo plano depois de fechados): espera um pouco mais.
                if (ativa.Ausencias >= (dele.Count == 0 ? 2 : 8))
                {
                    fechou = Encerrar();
                }
                else if (dele.Count > 0)
                {
                    ativa.Pids = Familia(dele, processos);
                    ativa.MaiorCongelados = Math.Max(ativa.MaiorCongelados, Reversivel.QuantosCongelados);
                    ativa.Somar(processos.Where(p => ativa.Pids.Contains(p.Id)).ToList(), processos);
                }
            }

            foto = new Instantaneo
            {
                Cpu = cpu, Gpu = usoGpu, RamUsada = usada, RamTotal = total, Processos = processos,
                Jogo = ativa?.Jogo, Duracao = ativa?.Idade ?? TimeSpan.Zero,
                JogoCpu = ativa?.Cpu ?? 0, JogoGpu = ativa?.Gpu ?? 0, JogoRam = ativa?.Ram ?? 0, Fps = Fps, MemoriaLiberada = MemoriaLiberada,
                Congelados = Reversivel.QuantosCongelados, Rebaixados = Reversivel.QuantosRebaixados,
                Notas = ativa?.Notas.ToArray() ?? Array.Empty<string>(),
            };
            Ultimo = foto;
        }

        if (abriu is not null) JogoAberto?.Invoke(abriu);
        if (fechou is not null) JogoFechado?.Invoke(fechou);
        Atualizado?.Invoke(foto);
    }

    // Só conta como jogo aberto quem tem janela na tela.
    private static List<Proc> ProcessosDo(Jogo jogo, List<Proc> processos, Dictionary<int, List<(IntPtr Janela, string Titulo)>> janelas) =>
        processos.Where(p => jogo.CombinaNome(p.Nome)
            && janelas.TryGetValue(p.Id, out var lista)
            && (jogo.TituloContem is null || lista.Any(j => j.Titulo.Contains(jogo.TituloContem, StringComparison.OrdinalIgnoreCase))))
            .ToList();

    // O jogo, o que ele abriu e o que mora na pasta dele (anti-cheat, relatório de erros...).
    private static HashSet<int> Familia(List<Proc> doJogo, List<Proc> todos)
    {
        var ids = doJogo.Select(p => p.Id).ToHashSet();
        for (var volta = 0; volta < 3; volta++)
            foreach (var p in todos)
                if (ids.Contains(p.Pai) && doJogo.Any(j => j.Criado <= p.Criado)) ids.Add(p.Id);

        foreach (var jogo in doJogo)
        {
            var pasta = Path.GetDirectoryName(jogo.Caminho);
            if (pasta is null || pasta.Split('\\').Length < 3) continue;
            foreach (var p in todos)
                if (p.Caminho?.StartsWith(pasta + "\\", StringComparison.OrdinalIgnoreCase) == true) ids.Add(p.Id);
        }
        return ids;
    }

    private PartidaAtiva Comecar(Jogo jogo, List<Proc> dele, List<Proc> todos)
    {
        var perfil = config.Perfil(jogo.Id);
        var partida = new PartidaAtiva { Jogo = jogo, Perfil = perfil, Pids = Familia(dele, todos) };

        if (perfil.PlanoDesempenho)
            partida.Notas.Add(Reversivel.PlanoAlto() ? "Plano de energia: Alto desempenho" : "Este PC não tem o plano Alto desempenho");

        if (perfil.PrioridadeAlta)
        {
            var subiu = dele.Count(p => Prioridade.Subir(p.Id));
            partida.Notas.Add(subiu > 0 ? "Jogo com prioridade acima do normal" : "O jogo não deixou mudar a prioridade (proteção dele)");
        }

        if (dele[0].Caminho is { } caminho)
        {
            PorJogo.PlacaDeVideo(caminho, perfil.GpuDesempenho, config);
            PorJogo.TelaCheia(caminho, perfil.SemTelaCheiaOtimizada, config);
        }

        if (quadros.Iniciar() != EstadoFps.Medindo)
            partida.Notas.Add("Não consegui ligar o medidor de FPS");

        partida.Somar(dele, todos);
        return partida;
    }

    private Partida Encerrar()
    {
        if (Foco != EstadoFoco.Desligado)
        {
            EncerrarFoco(T("O jogo fechou."));
            FocoMudou?.Invoke();
        }
        var partida = ativa!;
        ativa = null;
        manual = false;
        pausadoPeloUsuario = false;
        quadros.Parar();
        Fps = null;
        Reversivel.RestaurarTudo();
        var resumo = partida.Resumo();
        if (resumo.Segundos >= 15) Historico.Adicionar(resumo);
        return resumo;
    }

    // Congela quando o jogo está na frente; solta quando você sai dele (Alt+Tab).
    private void VigiarFoco()
    {
        lock (trava)
        {
            if (Foco != EstadoFoco.Desligado) return;     // no Focus quem manda é ele
            var foco = Janelas.PidEmFoco();
            if (manual)
            {
                if (Reversivel.EstaCongelado(foco)) DesfazerSemTrava();
                return;
            }
            if (ativa is null) return;

            var modo = ativa.Perfil.Modo ?? config.Fundo;
            if (modo == ModoFundo.NaoMexer || pausadoPeloUsuario)
            {
                if (ativa.Aplicado) { Reversivel.Descongelar(); ativa.Aplicado = false; }
                return;
            }

            if (ativa.Pids.Contains(foco)) { ativa.VoltasEmFoco++; ativa.VoltasFora = 0; }
            else { ativa.VoltasFora++; ativa.VoltasEmFoco = 0; }

            if (!ativa.Aplicado)
            {
                var pronto = config.DescongelarAoSair ? ativa.VoltasEmFoco >= 3 : ativa.Idade.TotalSeconds > 10;
                if (pronto) Aplicar(modo);
            }
            else if (config.DescongelarAoSair && ativa.VoltasFora >= 2)
            {
                Reversivel.Descongelar();
                ativa.Aplicado = false;
            }
        }
    }

    private void Aplicar(ModoFundo modo)
    {
        var partida = ativa!;
        var alvos = Protecao.Candidatos(Ultimo.Processos, config, partida.Pids);
#if AUTOTESTE
        if (Environment.GetEnvironmentVariable("FN_FOCO_SO") is not null) alvos.Clear();     // teste do Focus: só ele congela
#endif
        switch (modo)
        {
            case ModoFundo.Congelar:
                Reversivel.Congelar(alvos);
                break;
            case ModoFundo.Economia:
                Reversivel.Rebaixar(alvos);
                break;
            case ModoFundo.Fechar:
                var janelas = Janelas.Visiveis();
                var comJanela = alvos.Where(p => janelas.ContainsKey(p.Id)).ToList();
                if (!partida.JaPediuParaFechar)
                {
                    foreach (var p in comJanela)
                        foreach (var (janela, _) in janelas[p.Id]) Janelas.PedirParaFechar(janela);
                    partida.JaPediuParaFechar = true;
                }
                // Quem tem janela fica de fora: pode estar perguntando se você quer salvar.
                var nomes = comJanela.Select(p => p.Nome).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Reversivel.Congelar(alvos.Where(p => !nomes.Contains(p.Nome)));
                break;
        }
        if (modo != ModoFundo.Economia) LiberarMemoria();
        partida.Aplicado = true;
    }

    public List<Proc> Alvos() => Protecao.Candidatos(Ultimo.Processos, config, Volatile.Read(ref ativa)?.Pids ?? new HashSet<int>());

    // Congelar leva alguns segundos: quem pede pela tela não pode ficar esperando na linha dela.
    public Task<int> CongelarAgoraAsync() => Task.Run(CongelarAgora);

    public int CongelarAgora()
    {
        lock (trava)
        {
            if (Foco != EstadoFoco.Desligado) return 0;
            var alvos = Protecao.Candidatos(Ultimo.Processos, config, ativa?.Pids ?? new HashSet<int>());
            Reversivel.PlanoAlto();
            var feitos = Reversivel.Congelar(alvos);
            LiberarMemoria();
            manual = true;
            return feitos;
        }
    }

    public void Desfazer()
    {
        lock (trava) DesfazerSemTrava();
    }

    private void DesfazerSemTrava()
    {
        if (Foco != EstadoFoco.Desligado)
        {
            EncerrarFoco(T("Desligado pelo atalho."));
            FocoMudou?.Invoke();
        }
        Reversivel.Descongelar();
        if (ativa is null || !ativa.Perfil.PlanoDesempenho) Reversivel.RestaurarPlano();
        manual = false;
        if (ativa is null) return;
        ativa.Aplicado = false;
        pausadoPeloUsuario = true;      // não congela de novo até o jogo fechar
    }

    public void Dispose()
    {
        cancelar.Cancel();
        try { laco?.Wait(3000); }
        catch (AggregateException e) { Registro.Anotar("Parar motor: " + e.Message); }
        lock (trava)
        {
            EncerrarFoco("");
            if (ativa is not null)
            {
                var resumo = ativa.Resumo();
                if (resumo.Segundos >= 15) Historico.Adicionar(resumo);
                ativa = null;
            }
            Reversivel.RestaurarTudo();
        }
        quadros.Dispose();
        gpu.Dispose();
    }
}
