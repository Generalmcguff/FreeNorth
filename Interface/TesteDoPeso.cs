#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using FreeNorth.Nucleo;

namespace FreeNorth.Interface;

// --teste-peso <pasta>: quanto o próprio Free North gasta de processador, placa de vídeo e memória,
// com a janela à frente, atrás, coberta por uma tela cheia, minimizada e na bandeja.
internal static class TesteDoPeso
{
    public static int Rodar(string pasta)
    {
        Directory.CreateDirectory(pasta);
        var relato = new StringBuilder();
        var saida = Path.Combine(pasta, "peso.txt");
        void Anotar(string linha)
        {
            relato.AppendLine(linha);
            File.WriteAllText(saida, relato.ToString());
        }

        var programa = new App
        {
            ParaTeste = async app =>
            {
                try
                {
                    // o custo de cada leitura, fora do laço do motor
                    var amostrador = new Amostrador();
                    using var gpu = new MedidorGpu();
                    var config = app.Config;
                    List<Proc> processos = amostrador.Listar();
                    await Task.Run(() =>
                    {
                        void Custo(string nome, int vezes, Action fazer)
                        {
                            fazer();
                            var antes = GC.GetAllocatedBytesForCurrentThread();
                            var relogio = Stopwatch.StartNew();
                            for (var i = 0; i < vezes; i++) fazer();
                            Anotar($"{nome,-28} {relogio.Elapsed.TotalMilliseconds / vezes,7:0.00} ms  {(GC.GetAllocatedBytesForCurrentThread() - antes) / vezes / 1024.0,8:0} KB");
                        }

                        Custo("listar processos", 10, () => processos = amostrador.Listar());
                        Custo("ler placa de video", 10, () => gpu.Ler());
                        Custo("listar janelas", 10, () => Janelas.Visiveis());
                        Custo("catalogo de jogos", 200, () => Catalogo.Todos(config));
                        Custo("quem pode ser congelado", 5, () => Protecao.Candidatos(processos, config, new HashSet<int>()));
                        Custo("diagnostico do pc", 3, () => Diagnostico.Examinar());
                        Anotar($"processos no PC: {processos.Count}");
                    });

                    app.Motor.Iniciar();
                    app.Mostrar();
                    var janela = System.Windows.Application.Current.Windows.OfType<MainWindow>().First();
                    await Task.Delay(6000);

                    async Task Medir(string nome)
                    {
                        await Task.Delay(3000);
                        using var eu = Process.GetCurrentProcess();
                        var cpu = eu.TotalProcessorTime;
                        var lixo = GC.GetTotalAllocatedBytes();
                        var relogio = Stopwatch.StartNew();
                        await Task.Delay(15000);
                        eu.Refresh();
                        var uso = (eu.TotalProcessorTime - cpu).TotalMilliseconds / relogio.Elapsed.TotalMilliseconds * 100;
                        var alocado = (GC.GetTotalAllocatedBytes() - lixo) / 1048576.0 / relogio.Elapsed.TotalSeconds;
                        var memoria = eu.WorkingSet64 / 1048576.0;
                        var privada = eu.PrivateMemorySize64 / 1048576.0;

                        var placa = new List<double>();
                        gpu.Ler();
                        for (var i = 0; i < 6; i++)
                        {
                            await Task.Delay(1000);
                            var (_, porPid) = gpu.Ler();
                            placa.Add(porPid.GetValueOrDefault(Environment.ProcessId));
                        }
                        Anotar($"{nome,-28} CPU {uso,5:0.00}% de um nucleo   placa {placa.Average(),5:0.0}%   memoria {memoria,5:0} MB (privada {privada:0})   lixo {alocado:0.00} MB/s");
                    }

                    async Task EmTodas(string titulo)
                    {
                        Anotar("--- " + titulo);
                        janela.Show();
                        janela.WindowState = WindowState.Normal;
                        janela.Activate();
                        await Medir("janela na frente");

                        var outra = new Window { Width = 320, Height = 200, Left = 40, Top = 40, Title = "outra janela", Background = Brushes.DimGray };
                        outra.Show();
                        outra.Activate();
                        await Medir("outra janela na frente");
                        outra.Close();

                        var cheia = new Window
                        {
                            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, Left = 0, Top = 0,
                            Width = SystemParameters.PrimaryScreenWidth, Height = SystemParameters.PrimaryScreenHeight, Background = Brushes.Black,
                        };
                        cheia.Show();
                        cheia.Activate();
                        await Medir("coberta por tela cheia");
                        cheia.Close();

                        janela.WindowState = WindowState.Minimized;
                        await Medir("minimizada");

                        janela.Hide();
                        await Medir("na bandeja");
                    }

                    await EmTodas("tema liquid");
                    config.Tema = "estrelas";
                    janela.Show();
                    janela.AtualizarTema();
                    await EmTodas("tema estrelas");
                }
                catch (Exception e) { Anotar("ERRO " + e); }
                app.Sair();
            },
        };
        programa.InitializeComponent();
        programa.Run();
        return 0;
    }
}
#endif
