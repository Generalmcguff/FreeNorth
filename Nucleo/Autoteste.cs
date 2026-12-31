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
        if (args[0] == "--teste-fps") return TesteFps(args[1]);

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
