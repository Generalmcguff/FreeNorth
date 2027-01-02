using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace FreeNorth.Nucleo;

// Um tipo de sobra que dá para apagar sem perder nada: quem precisar dela faz de novo.
//  Sozinha: pode entrar na limpeza automática.  Idade: só o que está parado há pelo menos isso.
public sealed record Sobra(string Id, bool Sozinha, TimeSpan Idade, string[] Pastas, string? Poupar = null);

public sealed record ArquivoPesado(string Caminho, long Bytes, DateTime Quando);

public static class Faxina
{
    // Só estas pastas, só arquivos velhos e nunca através de um atalho de pasta. Nada de documentos,
    // fotos, downloads, jogos salvos ou a Lixeira.
    public static IReadOnlyList<Sobra> Tipos
    {
        get
        {
            var local = Raiz("local", Environment.SpecialFolder.LocalApplicationData);
            var windows = Raiz("windows", Environment.SpecialFolder.Windows);
            var todos = Raiz("programdata", Environment.SpecialFolder.CommonApplicationData);
            var baixo = Path.Combine(Raiz("usuario", Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
            string[] Em(string raiz, params string[] partes) => partes.Select(p => Path.Combine(raiz, p)).ToArray();
            var um = TimeSpan.FromDays(1);
            var tres = TimeSpan.FromDays(3);
            return new[]
            {
                // ".net" é onde os programas de um arquivo só se abrem: fica
                new Sobra("temp", true, um, Em(local, "Temp"), ".net"),
                new Sobra("windows", true, um, Em(windows, "Temp")),
                new Sobra("erros", true, tres, Em(local, "CrashDumps", @"Microsoft\Windows\WER\ReportArchive", @"Microsoft\Windows\WER\ReportQueue")
                    .Concat(Em(todos, @"Microsoft\Windows\WER\ReportArchive", @"Microsoft\Windows\WER\ReportQueue")).ToArray()),
                new Sobra("roblox", true, tres, Em(local, @"Roblox\logs")),
                // apagar isto faz os jogos engasgarem uma vez enquanto refazem: só quando a pessoa pedir
                new Sobra("shaders", false, TimeSpan.Zero, Em(local, "D3DSCache", @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"AMD\DxCache", @"AMD\DxcCache", @"AMD\VkCache")
                    .Concat(Em(baixo, @"NVIDIA\PerDriverVersion\DXCache")).ToArray()),
            };
        }
    }

    private static string Raiz(string nome, Environment.SpecialFolder pasta)
    {
#if AUTOTESTE
        if (Environment.GetEnvironmentVariable("FN_FAXINA") is { } teste) return Path.Combine(teste, nome);
#endif
        return Environment.GetFolderPath(pasta);
    }

    private static bool EAtalho(DirectoryInfo pasta) => (pasta.Attributes & FileAttributes.ReparsePoint) != 0;

    private static IEnumerable<(FileInfo Arquivo, DirectoryInfo Raiz)> Velhos(Sobra sobra)
    {
        var limite = DateTime.Now - sobra.Idade;
        var opcoes = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var caminho in sobra.Pastas)
        {
            var pasta = new DirectoryInfo(caminho);
            // a própria pasta sendo um atalho para outro lugar: não mexe
            if (!pasta.Exists || EAtalho(pasta)) continue;
            var poupar = sobra.Poupar is null ? null : Path.Combine(pasta.FullName, sobra.Poupar) + Path.DirectorySeparatorChar;
            foreach (var arquivo in pasta.EnumerateFiles("*", opcoes))
            {
                if (arquivo.LastWriteTime > limite || arquivo.CreationTime > limite) continue;
                if (poupar is not null && arquivo.FullName.StartsWith(poupar, StringComparison.OrdinalIgnoreCase)) continue;
                yield return (arquivo, pasta);
            }
        }
    }

    public static (int Arquivos, long Bytes) Medir(Sobra sobra)
    {
        var quantos = 0;
        long bytes = 0;
        try
        {
            foreach (var (arquivo, _) in Velhos(sobra))
            {
                bytes += arquivo.Length;
                quantos++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // uma pasta sumiu no meio da contagem: vale o que deu para ver
        }
        return (quantos, bytes);
    }

    // parar: um jogo abriu no meio, o resto fica para a próxima.
    public static (int Arquivos, long Bytes) Limpar(IEnumerable<Sobra> sobras, Func<bool>? parar = null)
    {
        var quantos = 0;
        long bytes = 0;
#if AUTOTESTE
        // os testes nunca apagam nada de verdade
        if (Environment.GetEnvironmentVariable("FN_FAXINA") is null) return (0, 0);
#endif
        foreach (var sobra in sobras)
        {
            try
            {
                foreach (var (arquivo, raiz) in Velhos(sobra))
                {
                    if (parar?.Invoke() == true) return (quantos, bytes);
                    try
                    {
                        // confere de novo na hora: uma pasta pode ter virado atalho depois da listagem
                        var pasta = arquivo.Directory;
                        while (pasta is not null && pasta.FullName.Length > raiz.FullName.Length && !EAtalho(pasta)) pasta = pasta.Parent;
                        if (pasta is null || EAtalho(pasta)) continue;

                        var tamanho = arquivo.Length;
                        arquivo.Delete();
                        quantos++;
                        bytes += tamanho;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // em uso: fica
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Registro.Anotar($"Limpeza ({sobra.Id}): {e.Message}");
            }
        }
        return (quantos, bytes);
    }

    // As que podem ir sozinhas (ou pelo botão), menos as que a pessoa desligou.
    public static List<Sobra> Escolhidas(Config config) => Tipos.Where(t => t.Sozinha && !config.NaoLimpar.Contains(t.Id)).ToList();

    public static void Anotar(Config config, long bytes)
    {
        config.FaxinaUltima = DateTime.Now;
        config.FaxinaUltimaBytes = bytes;
        config.FaxinaTotal += bytes;
        config.Salvar();
    }

    // ---- arquivos pesados da pessoa: só mostra; quem decide é ela ----

    public static string[] PastasDaPessoa()
    {
        var usuario = Raiz("usuario", Environment.SpecialFolder.UserProfile);
#if AUTOTESTE
        if (Environment.GetEnvironmentVariable("FN_FAXINA") is not null)
            return new[] { Path.Combine(usuario, "Downloads"), Path.Combine(usuario, "Videos") };
#endif
        return new[]
        {
            Path.Combine(usuario, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
    }

    public static List<ArquivoPesado> Pesados(long minimo, int maximo)
    {
        // "só na nuvem" não ocupa o disco, e apagar apagaria da nuvem: fora
        const FileAttributes nuvem = (FileAttributes)(0x400000 | 0x40000) | FileAttributes.Offline;
        var opcoes = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | nuvem };
        var achados = new Dictionary<string, ArquivoPesado>(StringComparer.OrdinalIgnoreCase);
        foreach (var pasta in PastasDaPessoa().Where(p => p.Length > 0 && Directory.Exists(p)))
        {
            try
            {
                foreach (var arquivo in new DirectoryInfo(pasta).EnumerateFiles("*", opcoes))
                    if (arquivo.Length >= minimo) achados[arquivo.FullName] = new ArquivoPesado(arquivo.FullName, arquivo.Length, arquivo.LastWriteTime);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Registro.Anotar("Arquivos pesados: " + e.Message);
            }
        }
        return achados.Values.OrderByDescending(a => a.Bytes).Take(maximo).ToList();
    }
}

// Roda em segundo plano enquanto o Free North está aberto (ou na bandeja): de tempos em tempos limpa as
// sobras, e durante um jogo solta o cache da memória se ela estiver acabando. Tudo desligado até a pessoa ligar.
public sealed class Zelador : IDisposable
{
    private readonly Config config;
    private readonly Func<bool> jogando, gravando;
    private readonly DateTime inicio = DateTime.Now;
    private readonly Timer relogio;
    private DateTime ultimaSolta;
    private int ocupado;

    public MemoriaEmEspera Memoria { get; } = new();

    public Zelador(Config config, Func<bool> jogando, Func<bool> gravando)
    {
        this.config = config;
        this.jogando = jogando;
        this.gravando = gravando;
        relogio = new Timer(_ => Olhar(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    private static long TotalDaMemoria => (long)(MedidorSistema.Memoria().Total * (1L << 30));

    // Quanto de memória livre é "acabando". Sem escolha da pessoa, 1/16 do PC, entre 512 MB e 2 GB:
    // 1 GB é pouco num PC de 32 GB e muito num de 4.
    public static long LimiteDoCache(int escolhidoMb, long total) =>
        escolhidoMb > 0 ? (long)escolhidoMb << 20 : Math.Clamp(total / 16, 512L << 20, 2L << 30);

    public static long LimiteDoCache(int escolhidoMb) => LimiteDoCache(escolhidoMb, TotalDaMemoria);

    // Esperou o PC assentar depois de ligar, passou o intervalo e não há jogo nem gravação.
    public static bool HoraDeLimpar(Config config, DateTime agora, DateTime desde, bool jogando, bool gravando) =>
        config.LimparSozinho && !jogando && !gravando
        && agora - desde >= TimeSpan.FromMinutes(5)
        && (config.FaxinaUltima is not { } ultima || ultima > agora
            || agora - ultima >= TimeSpan.FromHours(Math.Clamp(config.LimparACadaHoras, 1, 24 * 7)));

    private void Olhar()
    {
        if (Interlocked.Exchange(ref ocupado, 1) == 1) return;
        try
        {
            if (config.SoltarCache && jogando() && DateTime.Now - ultimaSolta > TimeSpan.FromMinutes(1)
                && Memoria.Ler() is { } agora && LimiteDoCache(config.SoltarAbaixoMb, TotalDaMemoria) is var limite
                && agora.Livre < limite && agora.EmEspera > limite)
            {
                ultimaSolta = DateTime.Now;
                Paginacao.SoltarEmEspera();
            }

            if (!HoraDeLimpar(config, DateTime.Now, inicio, jogando(), gravando())) return;

            var linha = new Thread(Faxinar) { IsBackground = true, Name = "Limpeza", Priority = ThreadPriority.Lowest };
            linha.Start();
            linha.Join();
        }
        catch (Exception e)
        {
            Registro.Anotar("Limpeza automática: " + e);
        }
        finally
        {
            Volatile.Write(ref ocupado, 0);
        }
    }

    // Numa linha própria, com prioridade de fundo: processador e disco só quando ninguém mais quer.
    internal void Faxinar()
    {
        // uma exceção solta numa linha própria derrubaria o programa inteiro
        try
        {
            SetThreadPriority(GetCurrentThread(), 0x00010000 /* THREAD_MODE_BACKGROUND_BEGIN */);
            var parado = false;
            var (_, bytes) = Faxina.Limpar(Faxina.Escolhidas(config), () => parado |= jogando() || gravando());
            if (!parado) Faxina.Anotar(config, bytes);      // interrompida: tenta de novo depois do jogo
        }
        catch (Exception e)
        {
            Registro.Anotar("Limpeza automática: " + e);
        }
    }

    public void Dispose()
    {
        relogio.Dispose();
        Memoria.Dispose();
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern bool SetThreadPriority(IntPtr linha, int prioridade);
}

// Quanto da memória é cache em espera (o Windows devolve quando precisa, mas às vezes tarde) e quanto está
// livre de verdade. São os mesmos contadores do Monitor de Desempenho.
public sealed class MemoriaEmEspera : IDisposable
{
    private readonly object trava = new();
    private readonly IntPtr consulta;
    private readonly IntPtr[] contadores = new IntPtr[4];
    private bool disponivel;

    public MemoriaEmEspera()
    {
        if (Nativo.PdhOpenQuery(null, IntPtr.Zero, out consulta) != 0) return;
        var nomes = new[] { "Free & Zero Page List Bytes", "Standby Cache Core Bytes", "Standby Cache Normal Priority Bytes", "Standby Cache Reserve Bytes" };
        for (var i = 0; i < nomes.Length; i++)
            if (Nativo.PdhAddEnglishCounter(consulta, @"\Memory\" + nomes[i], IntPtr.Zero, out contadores[i]) != 0) return;
        disponivel = true;
    }

    public (long Livre, long EmEspera)? Ler()
    {
        lock (trava)
        {
            if (!disponivel || Nativo.PdhCollectQueryData(consulta) != 0) return null;
            var valores = new long[contadores.Length];
            for (var i = 0; i < contadores.Length; i++)
            {
                if (Nativo.PdhGetFormattedCounterValue(contadores[i], 0x200 /* double */, IntPtr.Zero, out var valor) != 0 || valor.Status > 1) return null;
                valores[i] = (long)valor.Valor;
            }
            return (valores[0], valores[1] + valores[2] + valores[3]);
        }
    }

    public void Dispose()
    {
        lock (trava)
        {
            disponivel = false;
            if (consulta != IntPtr.Zero) Nativo.PdhCloseQuery(consulta);
        }
    }
}
