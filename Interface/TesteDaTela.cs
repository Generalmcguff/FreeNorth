#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FreeNorth.Interface;

// Telas montadas numa janela fora do monitor, sem tomar o foco: a foto sai só da própria janela.
internal static class TesteDaTela
{
    public static Application Aplicacao()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/FreeNorth;component/Tema.xaml") });
        return app;
    }

    public static Window Janela(FrameworkElement conteudo, double largura, double altura)
    {
        var fundo = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0F, 0x1E)) };
        fundo.Children.Add(conteudo);
        var janela = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
            Left = -20000, Top = 0, Width = largura, Height = altura, Content = fundo, FontFamily = new FontFamily("Segoe UI"), FontSize = 14,
        };
        janela.SetResourceReference(Control.ForegroundProperty, "Texto");
        return janela;
    }

    public static void Foto(Window janela, string caminho)
    {
        var alvo = (FrameworkElement)janela.Content;
        alvo.UpdateLayout();
        var imagem = new RenderTargetBitmap((int)alvo.ActualWidth, (int)alvo.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        imagem.Render(alvo);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(imagem));
        using var arquivo = File.Create(caminho);
        png.Save(arquivo);
    }

    public static IEnumerable<T> Tudo<T>(DependencyObject raiz) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(raiz); i++)
        {
            var filho = VisualTreeHelper.GetChild(raiz, i);
            if (filho is T achado) yield return achado;
            foreach (var neto in Tudo<T>(filho)) yield return neto;
        }
    }

    public static bool Clicar(Window janela, string id)
    {
        var botao = Tudo<ButtonBase>(janela).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == id);
        if (botao is null || !botao.IsEnabled) return false;
        botao.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return true;
    }

    // --teste-janela <titulo> <segundos>: uma janela fora do monitor, para fingir um jogo ou um programa aberto
    public static int JanelaFalsa(string titulo, int segundos)
    {
        var app = new Application();
        var janela = new Window { Title = titulo, Width = 300, Height = 200, Left = -30000, Top = 0, ShowActivated = false, WindowStyle = WindowStyle.ToolWindow };
        var relogio = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(segundos) };
        relogio.Tick += (_, _) => app.Shutdown();
        relogio.Start();
        app.Run(janela);
        return 0;
    }

    // --teste-focus <pasta> <pid do jogo falso> <pid da vitima> <inteiro|matar>
    public static int Focus(string pasta, int pidJogo, int pidVitima, bool matar)
    {
        var relato = new StringBuilder();
        var arquivo = Path.Combine(pasta, matar ? "focus-matar.txt" : "focus.txt");
        void Anotar(string linha)
        {
            relato.AppendLine(linha);
            File.WriteAllText(arquivo, relato.ToString());
        }
        var tela = Environment.GetEnvironmentVariable("FN_TELA")!;
        File.Delete(tela);

        var config = Nucleo.Config.Carregar();
        config.Adicionados.Clear();
        config.Adicionados.Add(new Nucleo.JogoAdicionado { Nome = "Jogo Falso", Executavel = "JogoFalso.exe" });
        config.Perfis["meu:jogofalso.exe"] = new Nucleo.PerfilJogo { PrioridadeAlta = false, PlanoDesempenho = false, GpuDesempenho = false };
        config.Gravador.Clipes = Gravacao.ModoClipes.Desligados;
        config.Notificar = false;
        config.VersaoVista = Nucleo.Atualizador.Atual.ToString();
        config.Salvar();

        bool Suspenso()
        {
            using var p = System.Diagnostics.Process.GetProcessById(pidVitima);
            return p.Threads.Cast<System.Diagnostics.ProcessThread>().All(t =>
                t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == System.Diagnostics.ThreadWaitReason.Suspended);
        }

        var app = new App
        {
            ParaTeste = async app =>
            {
                try
                {
                    app.Motor.Iniciar();
                    var janela = (MainWindow)typeof(App).GetField("janela", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(app)!;
                    janela.WindowStartupLocation = WindowStartupLocation.Manual;
                    (janela.Left, janela.Top, janela.ShowActivated, janela.ShowInTaskbar) = (-20000, 0, false, false);
                    janela.Show();

                    void Tirar(string nome)
                    {
                        janela.UpdateLayout();
                        var imagem = new RenderTargetBitmap((int)janela.ActualWidth, (int)janela.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        imagem.Render(janela);
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(imagem));
                        using var saida = File.Create(Path.Combine(pasta, nome + ".png"));
                        png.Save(saida);
                    }
                    async Task<bool> Ate(Func<bool> condicao, int segundos)
                    {
                        for (var i = 0; i < segundos * 4 && !condicao(); i++) await Task.Delay(250);
                        return condicao();
                    }

                    Anotar("jogo detectado: " + await Ate(() => app.Motor.Ultimo.Jogo is not null, 20) + " " + app.Motor.Ultimo.Jogo?.Nome);
                    await Task.Delay(1500);
                    app.Barra.Escondida = true;      // a barrinha nao precisa aparecer na tela de quem esta usando

                    if (matar)
                    {
                        app.Motor.AtivarFoco();
                        File.WriteAllText(tela, "1");
                        Anotar("ativo: " + await Ate(() => app.Motor.Foco == Nucleo.EstadoFoco.Ativo, 40));
                        Anotar("vitima suspensa: " + Suspenso());
                        Anotar("PRONTO PARA MATAR");
                        return;
                    }

                    // o que o Focus congelaria neste PC (so lista, nada e congelado)
                    var lista = Nucleo.Protecao.CandidatosFocus(app.Motor.Ultimo.Processos, app.Config, new HashSet<int> { pidJogo });
                    Anotar("SERIAM CONGELADOS: " + string.Join(", ", lista.GroupBy(p => p.Nome).OrderBy(g => g.Key).Select(g => $"{g.Key} x{g.Count()}")));
                    var comum = Nucleo.Protecao.Candidatos(app.Motor.Ultimo.Processos, app.Config, new HashSet<int> { pidJogo });
                    Anotar($"processos: focus={lista.Count} congelar-comum={comum.Count}");
                    Anotar("SERVICOS LIGADOS QUE PARARIAM: " + string.Join(", ", Nucleo.Servicos.DispensaveisNoFocus.Where(Nucleo.Servicos.Rodando)));

                    Tirar("focus0");
                    Anotar("botao focus: " + Clicar(janela, "Botao_focus"));
                    await Task.Delay(1800);
                    Tirar("focus1");
                    Anotar("ativar: " + Clicar(janela, "Focus_ativar") + " estado=" + app.Motor.Foco);
                    await Task.Delay(4000);
                    Anotar("sem tela cheia continua: " + app.Motor.Foco + "  vitima suspensa: " + Suspenso());
                    File.WriteAllText(tela, "1");
                    Anotar("medindo: " + await Ate(() => app.Motor.Foco == Nucleo.EstadoFoco.Medindo, 15));
                    Anotar("ativo: " + await Ate(() => app.Motor.Foco == Nucleo.EstadoFoco.Ativo, 30));
                    await Task.Delay(3000);
                    var s = app.Motor.FocoAtual!;
                    Anotar($"processos={s.Processos} servicos={s.Servicos} gb={s.GbLiberados:0.00} vitima suspensa: {Suspenso()}");
                    Tirar("focus2");
                    await Task.Delay(9000);
                    Tudo<RadioButton>(janela).First(r => AutomationProperties.GetAutomationId(r) == "Menu_focus-analises").IsChecked = true;
                    await Task.Delay(1500);
                    Tirar("focus3");
                    File.Delete(tela);
                    Anotar("saiu da tela cheia, desligou: " + await Ate(() => app.Motor.Foco == Nucleo.EstadoFoco.Desligado, 6));
                    Anotar($"aviso: {app.Motor.AvisoFoco}  vitima suspensa: {Suspenso()}  historico: {Nucleo.HistoricoFoco.Ler().Count}");
                    var h = Nucleo.HistoricoFoco.Ler()[0];
                    Anotar($"medido: antes={h.FpsAntes:0} depois={h.FpsDepois:0} segundos={h.Segundos:0} pontos={h.Serie.Count}");
                    await Task.Delay(1500);
                    var menu = (StackPanel)janela.FindName("MenuFocus");
                    Anotar("tema fechou sozinho: " + (menu.Visibility != Visibility.Visible));
                    Tirar("focus-saiu");
                    Clicar(janela, "Botao_focus");
                    Tudo<RadioButton>(janela).First(r => AutomationProperties.GetAutomationId(r) == "Menu_focus-analises").IsChecked = true;
                    await Task.Delay(1800);
                    Tirar("focus-historico");
                    Clicar(janela, "Botao_focus");
                    await Task.Delay(800);

                    // o botao ao lado do minimizar desliga tudo e volta o tema
                    app.Motor.AtivarFoco();
                    File.WriteAllText(tela, "1");
                    Anotar("ativo de novo: " + await Ate(() => app.Motor.Foco == Nucleo.EstadoFoco.Ativo, 40) + "  suspensa: " + Suspenso());
                    Anotar("abrir tema: " + Clicar(janela, "Botao_focus") + " continua " + app.Motor.Foco);
                    await Task.Delay(800);
                    Anotar("botao focus: " + Clicar(janela, "Botao_focus"));
                    await Task.Delay(1200);
                    Anotar($"estado={app.Motor.Foco}  vitima suspensa: {Suspenso()}");
                    Tirar("focus4");

                    // a barrinha do jogo, desenhada aqui sem aparecer na tela
                    var tipo = typeof(Barra);
                    const System.Reflection.BindingFlags dentro = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    var fundo = (Border)tipo.GetField("fundo", dentro)!.GetValue(app.Barra)!;
                    var focus = (StackPanel)tipo.GetField("focus", dentro)!.GetValue(app.Barra)!;
                    ((TextBlock)tipo.GetField("fpsFocus", dentro)!.GetValue(app.Barra)!).Text = "238";
                    app.Barra.Content = null;
                    fundo.Child = focus;
                    fundo.Background = new SolidColorBrush(Color.FromRgb(0x17, 0x05, 0x2E));
                    var caixa = new Grid();
                    fundo.HorizontalAlignment = HorizontalAlignment.Center;
                    fundo.VerticalAlignment = VerticalAlignment.Center;
                    fundo.LayoutTransform = new ScaleTransform(4, 4);
                    caixa.Children.Add(fundo);
                    var vitrine = Janela(caixa, 640, 260);
                    vitrine.Show();
                    await Task.Delay(500);
                    Foto(vitrine, Path.Combine(pasta, "barra.png"));
                    vitrine.Close();
                    Anotar("FIM");
                }
                catch (Exception e) { Anotar("ERRO " + e); }
                app.Sair();
            },
        };
        app.InitializeComponent();
        app.Run();
        return 0;
    }

    // --teste-editor <video.mp4> <pasta>
    public static int Editor(string caminho, string pasta)
    {
        var relato = new StringBuilder();
        var app = Aplicacao();
        var tocador = new Tocador(Gravacao.Videos.Um(caminho), () => { }, _ => { });
        var janela = Janela(tocador, 1180, 720);
        janela.Loaded += async (_, _) =>
        {
            try
            {
                await Task.Delay(1500);
                relato.AppendLine("editar: " + Clicar(janela, "Tocador_editar"));
                await Task.Delay(1500);
                Foto(janela, Path.Combine(pasta, "editor1.png"));
                relato.AppendLine("inicio: " + Clicar(janela, "Edicao_inicio"));
                await Task.Delay(2500);
                relato.AppendLine("fim: " + Clicar(janela, "Edicao_fim"));
                relato.AppendLine("mutar: " + Clicar(janela, "Edicao_som_1"));
                Tudo<RadioButton>(janela).First(r => "Forte (até 720p)".Equals(r.Content)).IsChecked = true;
                await Task.Delay(300);
                Foto(janela, Path.Combine(pasta, "editor2.png"));
                relato.AppendLine("salvar: " + Clicar(janela, "Edicao_salvar"));
                for (var i = 0; i < 100 && !tocador.Salvou; i++) await Task.Delay(100);
                await Task.Delay(500);
                Foto(janela, Path.Combine(pasta, "editor3.png"));
                relato.AppendLine("salvou: " + tocador.Salvou);
            }
            catch (Exception e) { relato.AppendLine("ERRO " + e); }
            app.Shutdown();
        };
        app.Run(janela);
        File.WriteAllText(Path.Combine(pasta, "editor.txt"), relato.ToString());
        return 0;
    }
}
#endif
