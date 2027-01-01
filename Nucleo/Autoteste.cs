#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace FreeNorth.Nucleo;

// Só existe na versão de teste. Congela apenas o processo cujo PID for passado.
internal static class Autoteste
{
    public static int Rodar(string[] args)
    {
        if (args[0] == "--teste-qualidade")
            return Gravacao.TesteDeQualidade.Rodar(args[1], Enum.Parse<Gravacao.Qualidade>(args[2]), int.Parse(args[3]));
        if (args[0] == "--teste-cursor") return Gravacao.TesteDeQualidade.Cursores(args[1]);
        if (args[0] == "--teste-codificador")
            return Gravacao.TesteDeQualidade.Capacidade(args[1], int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5]));
        if (args[0] == "--teste-fps") return TesteFps(args[1]);
        // procura, baixa ao lado do próprio exe de teste e confere; não troca nada
        if (args[0] == "--teste-atualizador")
        {
            var linha = System.Threading.Tasks.Task.Run(async () =>
            {
                if (await Atualizador.Procurar() is not { } nova) return "nenhuma versão nova";
                await Atualizador.Baixar(nova, new Progress<double>());
                return $"achou {nova.Versao}, {nova.Tamanho} bytes, impressão digital: {(nova.Sha256 is null ? "não" : "sim")}, baixou e conferiu";
            });
            try { File.WriteAllText(args[1], linha.GetAwaiter().GetResult()); }
            catch (Exception e) { File.WriteAllText(args[1], "ERRO " + e.Message); }
            Atualizador.LimparSobras();
            return 0;
        }
        if (args[0] == "--teste-admin") return TesteAdmin(args[1], int.Parse(args[2]), args[3]);

        if (args[0] == "--teste-guardiao")
        {
            Reversivel.Congelar(new[] { Achar(int.Parse(args[1])) });
            Thread.Sleep(Timeout.Infinite);
        }

        var texto = new StringBuilder();
        var amostrador = new Amostrador();
        using var gpu = new MedidorGpu();
        amostrador.Listar();
        gpu.Ler();
        Thread.Sleep(1500);
        var lista = amostrador.Listar();
        var (total, porPid) = gpu.Ler();

        var alvos = Protecao.Candidatos(lista, new Config(), new HashSet<int>());
        texto.AppendLine($"processos={lista.Count} com_caminho={lista.Count(p => p.Caminho != null)} gpu={total:0.0} pids_na_gpu={porPid.Count}");
        texto.AppendLine("SERIAM CONGELADOS: " + string.Join(", ", alvos.GroupBy(p => p.Nome).OrderBy(g => g.Key).Select(g => $"{g.Key} x{g.Count()}")));
        texto.AppendLine("DIAGNOSTICO: " + string.Join(" | ", Diagnostico.Examinar().Select(a => $"{(a.Bom ? "ok" : "AVISO")} {a.Titulo}")));
        texto.AppendLine($"INICIALIZACAO: {Inicializacao.Listar().Count} itens");

        var pid = int.Parse(args[2]);
        var feitos = Reversivel.Congelar(new[] { Achar(pid) });
        texto.AppendLine($"congelados={feitos} suspenso={Suspenso(pid)}");
        Reversivel.Descongelar();
        Thread.Sleep(300);
        texto.AppendLine($"apos_soltar_suspenso={Suspenso(pid)}");

        File.WriteAllText(args[1], texto.ToString());
        return 0;
    }

    // Roda como administrador. Congela só o programa de mentira; instalação e início automático
    // são testados com outros nomes e em pastas de teste, e apagados no fim.
    private static int TesteAdmin(string saida, int pid, string pasta)
    {
        var texto = new StringBuilder();
        void Anotar(string linha)
        {
            texto.AppendLine(linha);
            File.WriteAllText(saida, texto.ToString());
        }

        try
        {
            Anotar($"elevado={Elevacao.Sou}");
            Anotar($"falso_comum={Elevacao.AppComum(pid)}  eu_comum={Elevacao.AppComum(Environment.ProcessId)}");

            var amostrador = new Amostrador();
            var lista = amostrador.Listar();
            var alvos = Protecao.Candidatos(lista, new Config(), new HashSet<int>());
            Anotar("SERIAM CONGELADOS (so lista): " + string.Join(", ", alvos.GroupBy(p => p.Nome).OrderBy(g => g.Key).Select(g => g.Key)));

            using (var medidor = new MedidorFps()) Anotar($"fps={medidor.Iniciar()}");

            (double Conjunto, double Privada) Uso()
            {
                using var p = Process.GetProcessById(pid);
                return (p.WorkingSet64 / 1048576.0, p.PrivateMemorySize64 / 1048576.0);
            }

            var antes = Uso();
            var livreAntes = MedidorSistema.Memoria().Usada;
            var feitos = Reversivel.Congelar(new[] { Achar(pid) });
            Anotar($"congelados={feitos} suspenso={Suspenso(pid)} antes_MB={antes.Conjunto:0} privada_MB={antes.Privada:0}");
            var liberados = Reversivel.LiberarMemoria();
            Anotar($"depois_MB={Uso().Conjunto:0}  liberado_GB={liberados:0.00}  ram_em_uso={livreAntes:0.00}->{MedidorSistema.Memoria().Usada:0.00}");
            Reversivel.Descongelar();
            Thread.Sleep(500);
            Anotar($"suspenso_depois={Suspenso(pid)}");
            File.WriteAllText(Path.Combine(pasta, "conferir.txt"), "1");
            var resposta = Path.Combine(pasta, "conferido.txt");
            for (var i = 0; i < 100 && !File.Exists(resposta); i++) Thread.Sleep(200);
            Thread.Sleep(200);
            Anotar("dados_do_app: " + (File.Exists(resposta) ? File.ReadAllText(resposta) : "SEM RESPOSTA"));

            TesteInstalacao(Anotar, pasta);
        }
        catch (Exception e)
        {
            Anotar("ERRO " + e);
        }
        finally
        {
            Reversivel.RestaurarTudo();
        }
        Anotar("FIM");
        return 0;
    }

    private static void TesteInstalacao(Action<string> anotar, string pasta)
    {
        AutoInicio.Nome = "FreeNorthTeste";
        Instalacao.Nome = "FreeNorthTeste";
        Instalacao.Atalho = "Free North Teste";
        Instalacao.Pasta = Path.Combine(pasta, "novo");
        Instalacao.PastaAntiga = Path.Combine(pasta, "antiga");
        var atalhos = new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs }
            .Select(o => Path.Combine(Environment.GetFolderPath(o), "Free North Teste.lnk")).ToArray();
        try
        {
            Instalacao.Mudar(Environment.ProcessPath!);
            using (var chave = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Instalacao.Chave))
                anotar($"mudar: exe={File.Exists(Instalacao.Exe)} registro={chave?.GetValue("DisplayVersion")} atalhos={atalhos.Count(File.Exists)}");

            // agora como se este exe já estivesse no lugar novo, com sobra no lugar antigo
            Directory.CreateDirectory(Instalacao.PastaAntiga);
            File.WriteAllText(Path.Combine(Instalacao.PastaAntiga, "FreeNorth.exe"), "velho");
            AutoInicio.Apontar(Path.Combine(Instalacao.PastaAntiga, "FreeNorth.exe"));
            Instalacao.Pasta = Path.GetDirectoryName(Environment.ProcessPath)!;
            Instalacao.Arrumar();
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            anotar($"arrumar: sobra_apagada={!Directory.Exists(Instalacao.PastaAntiga)} inicio_aponta={run?.GetValue("FreeNorthTeste")}");
        }
        finally
        {
            AutoInicio.Definir(false);
            Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(Instalacao.Chave, false);
            foreach (var atalho in atalhos) File.Delete(atalho);
            anotar($"limpo: atalhos={atalhos.Count(File.Exists)} inicio={AutoInicio.Ligado}");
        }
    }

    // Mede os próprios quadros (janela que redesenha sem parar) e lista quem mais está desenhando.
    private static int TesteFps(string saida)
    {
        var texto = new StringBuilder();
        using var medidor = new MedidorFps();
        var estado = medidor.Iniciar();
        texto.AppendLine($"estado={estado}");
        if (estado == EstadoFps.Medindo)
        {
            var app = new System.Windows.Application();
            var quadro = new System.Windows.Shapes.Rectangle();
            var desenhos = 0;
            System.Windows.Media.CompositionTarget.Rendering += (_, _) =>
                quadro.Fill = desenhos++ % 2 == 0 ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.DarkBlue;
            var janela = new System.Windows.Window { Title = "Teste de FPS", Width = 260, Height = 130, Content = quadro, Topmost = true };

            var relogio = new Stopwatch();
            var cronometro = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            var passo = 0;
            cronometro.Tick += (_, _) =>
            {
                if (++passo == 1)
                {
                    medidor.Ler(new[] { 0 });
                    desenhos = 0;
                    relogio.Restart();
                    return;
                }
                var doWpf = desenhos / relogio.Elapsed.TotalSeconds;
                foreach (var (pid, reserva, fps) in medidor.Todos())
                {
                    var nome = "?";
                    try { nome = Process.GetProcessById(pid).ProcessName; }
                    catch (ArgumentException) { }
                    texto.AppendLine($"{nome} pid={pid} via={(reserva ? "kernel" : "dxgi/d3d9")} fps={fps:0}");
                }
                texto.AppendLine($"MEDIDO={medidor.Ler(new[] { Environment.ProcessId }):0}  WPF_DESENHOU={doWpf:0}  meu_pid={Environment.ProcessId}");
                app.Shutdown();
            };
            cronometro.Start();
            app.Run(janela);
        }
        File.WriteAllText(saida, texto.ToString());
        return 0;
    }

    private static Proc Achar(int pid) => new Amostrador().Listar().First(p => p.Id == pid);

    private static bool Suspenso(int pid)
    {
        using var processo = Process.GetProcessById(pid);
        return processo.Threads.Cast<ProcessThread>().All(t =>
            t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
    }
}
#endif
