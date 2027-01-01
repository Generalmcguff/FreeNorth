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

    // Foto só desta janela, inclusive o vídeo (que o desenho do WPF não enxerga).
    private static void FotoComVideo(Window janela, string png)
    {
        var alca = new System.Windows.Interop.WindowInteropHelper(janela).Handle;
        GetWindowRect(alca, out var r);
        using var imagem = new System.Drawing.Bitmap(r.Direita - r.Esquerda, r.Baixo - r.Topo);
        using (var desenho = System.Drawing.Graphics.FromImage(imagem))
        {
            var dc = desenho.GetHdc();
            PrintWindow(alca, dc, 2 /* o que está composto, com o vídeo */);
            desenho.ReleaseHdc(dc);
        }
        imagem.Save(png);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Borda4 { public int Esquerda, Topo, Direita, Baixo; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr janela, out Borda4 area);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr janela, IntPtr dc, uint opcoes);

    // --teste-telas <video> <pasta>: abre e fecha o player várias vezes (outro vídeo, tela cheia), com
    // faxina de memória no meio. O Windows chama o programa de volta, e isso não pode cair depois.
    // Como no programa, o player é sempre encerrado (Dispose) ao fechar.
    public static int Telas(string video, string pasta)
    {
        Directory.CreateDirectory(pasta);
        var relatorio = Path.Combine(pasta, "telas.txt");
        File.WriteAllText(relatorio, "");
        var app = Aplicacao();
        app.Dispatcher.BeginInvoke(async () =>
        {
            void Anotar(string linha) => File.AppendAllText(relatorio, linha + Environment.NewLine);
            async Task Faxina()
            {
                for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(100); }
            }
            (Window, TelaDeVideo) Abrir()
            {
                var tela = new TelaDeVideo(video);
                var janela = Janela(tela, 400, 300);
                janela.Show();
                return (janela, tela);
            }

            for (var vez = 1; vez <= 6; vez++)     // um vídeo depois do outro
            {
                Anotar($"um por vez {vez}: abrindo");
                var (janela, tela) = Abrir();
                await Task.Delay(1500);
                await Faxina();
                Anotar($"um por vez {vez}: tocando {tela.Tocando}, em {tela.Posicao:0.00}s");
                tela.Dispose();
                janela.Close();
                await Faxina();
                await Task.Delay(700);
                Anotar($"um por vez {vez}: fechado");
            }

            var (primeira, normal) = Abrir();      // como a tela cheia: duas juntas, fecha uma e continua
            await Task.Delay(1500);
            for (var vez = 1; vez <= 4; vez++)
            {
                Anotar($"tela cheia {vez}: abrindo");
                var (grande, cheia) = Abrir();
                await Task.Delay(1200);
                await Faxina();
                cheia.Dispose();
                grande.Close();
                await Faxina();
                normal.Pausar();
                normal.Posicao = 1;
                normal.Tocar();
                await Task.Delay(900);
                Anotar($"tela cheia {vez}: a de baixo segue em {normal.Posicao:0.00}s");
            }
            normal.Dispose();
            primeira.Close();
            await Faxina();
            await Task.Delay(1500);
            Anotar("fim sem cair");
            app.Shutdown();
        });
        return app.Run();
    }

    // --teste-busca <video> <pasta>: arrasta a agulha num vídeo pesado e mede o que a pessoa sente
    public static int Busca(string video, string pasta)
    {
        var relato = new StringBuilder();
        var app = Aplicacao();
        var tocador = new Tocador(Gravacao.Videos.Um(video), () => { }, _ => { });
        var janela = Janela(tocador, 1064, 680);
        janela.Loaded += async (_, _) =>
        {
            try
            {
                var linha = tocador.Linha;
                for (var i = 0; i < 100 && (tocador.Cortes is null || linha.Total <= 0); i++) await Task.Delay(100);
                await Task.Delay(2500);
                var total = linha.Total;
                var y = linha.MeioDoVideo;
                var relogio = new System.Diagnostics.Stopwatch();
                relato.AppendLine($"duracao {total:0.0}s, miniaturas {linha.MiniaturasProntas}");
                FotoComVideo(janela, Path.Combine(pasta, "video_antes.png"));

                // pulos soltos: quanto demora para a imagem do ponto novo aparecer
                linha.Apertar(new Point(linha.X(0.2), 5));
                await Task.Delay(500);
                var tempos = new List<double>();
                for (var i = 1; i <= 12; i++)
                {
                    relogio.Restart();
                    linha.Mover(new Point(linha.X((i * 7 % 29) + 0.5), 5));
                    while (!tocador.PreviaCerta && relogio.ElapsedMilliseconds < 2000) await Task.Delay(1);
                    tempos.Add(relogio.Elapsed.TotalMilliseconds);
                    await Task.Delay(60);
                }
                tempos.Sort();
                relato.AppendLine($"arrastando, o quadro certo de um ponto nunca visto aparece em: meio {tempos[6]:0} ms, pior {tempos[^1]:0} ms");
                linha.Soltar(new Point(linha.X(3.5), 5));
                await Task.Delay(800);

                // varrer o vídeo inteiro em 1,5 s, sem nada pronto de antes
                tocador.EsquecerPrevia();
                linha.Apertar(new Point(linha.X(0.1), 5));
                await Task.Delay(200);
                var vistas = new HashSet<object>();
                object? anterior = null;
                double ultima = 0, parada = 0;
                var trocas = 0;
                relogio.Restart();
                while (relogio.ElapsedMilliseconds < 1500)
                {
                    linha.Mover(new Point(linha.X(total * relogio.Elapsed.TotalSeconds / 1.5), 5));
                    await Task.Delay(8);
                    var agora = relogio.Elapsed.TotalMilliseconds;
                    if (tocador.PreviaCerta && tocador.Previa is { } imagem && !ReferenceEquals(imagem, anterior))
                    {
                        trocas++;
                        vistas.Add(anterior = imagem);
                        ultima = agora;
                    }
                    parada = Math.Max(parada, agora - ultima);
                }
                relato.AppendLine($"varrendo o video em 1,5 s (nada pronto antes): {trocas} quadros certos mostrados (sao {(int)total} quadros-chave), maior tempo parada {parada:0} ms");

                if (tocador.Previa is BitmapSource previa)
                {
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(previa));
                    using var arquivo = File.Create(Path.Combine(pasta, "previa.png"));
                    png.Save(arquivo);
                }
                Foto(janela, Path.Combine(pasta, "linha.png"));

                relogio.Restart();
                linha.Soltar(new Point(linha.X(12.3), 5));
                while (tocador.Previa is not null && relogio.ElapsedMilliseconds < 3000) await Task.Delay(2);
                relato.AppendLine($"soltou: o video volta em {relogio.Elapsed.TotalMilliseconds:0} ms, agulha {linha.Em:0.0}s");
                await Task.Delay(700);
                if (tocador.Tocando) Clicar(janela, "Tocador_tocar");
                linha.Apertar(new Point(linha.X(6), 5));
                await Task.Delay(300);
                linha.Soltar(new Point(linha.X(12.3), 5));
                await Task.Delay(1500);
                FotoComVideo(janela, Path.Combine(pasta, "video_depois.png"));
                relato.AppendLine($"depois de arrastar parado: previa na frente {tocador.Previa is not null}, agulha {linha.Em:0.0}s, tocando {tocador.Tocando}");
            }
            catch (Exception e) { relato.AppendLine("ERRO " + e); }
            app.Shutdown();
        };
        app.Run(janela);
        File.WriteAllText(Path.Combine(pasta, "busca.txt"), relato.ToString());
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr Mandar(IntPtr janela, int mensagem, IntPtr w, IntPtr l);

    // O que o Windows faria com um clique no meio do botão: 1 chega nele, 2 vira arrasto da janela.
    // (Clicar por código não passa por aqui, e foi assim que um botão inacessível passou nos testes.)
    private static string Mouse(Window janela, string id)
    {
        var botao = Tudo<ButtonBase>(janela).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == id && b.IsVisible);
        if (botao is null) return $"{id}: não está na tela";
        var alca = new System.Windows.Interop.WindowInteropHelper(janela).Handle;
        var respostas = new List<long>();
        foreach (var altura in new[] { 0.15, 0.5, 0.85 })
        {
            var p = botao.PointToScreen(new Point(botao.ActualWidth / 2, botao.ActualHeight * altura));
            var onde = (IntPtr)unchecked((((int)p.Y & 0xFFFF) << 16) | ((int)p.X & 0xFFFF));
            respostas.Add(Mandar(alca, 0x0084 /* onde está o mouse */, IntPtr.Zero, onde).ToInt64());
        }
        var y = botao.TranslatePoint(new Point(0, 0), janela).Y;
        return $"{id}: y {y:0} a {y + botao.ActualHeight:0}, {(respostas.All(r => r == 1) ? "clicável" : "NÃO CLICÁVEL (" + string.Join(",", respostas) + ")")}";
    }

    // --teste-cliques <video> <pasta>: o editor dentro da janela de verdade do programa
    public static int Cliques(string video, string pasta)
    {
        var relato = new StringBuilder();
        var config = Nucleo.Config.Carregar();
        config.Gravador.Clipes = Gravacao.ModoClipes.Desligados;      // o teste não grava a tela de ninguém
        config.Notificar = false;
        config.VersaoVista = Nucleo.Atualizador.Atual.ToString();
        config.Salvar();

        var app = new App
        {
            ParaTeste = async app =>
            {
                try
                {
                    var janela = (MainWindow)typeof(App).GetField("janela", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(app)!;
                    janela.WindowStartupLocation = WindowStartupLocation.Manual;
                    (janela.Left, janela.Top, janela.ShowActivated, janela.ShowInTaskbar) = (-20000, 0, false, false);
                    (janela.Width, janela.Height) = (janela.MinWidth, janela.MinHeight);
                    janela.Show();
                    janela.Tocar(Gravacao.Videos.Um(video));
                    Tocador? tocador = null;
                    for (var i = 0; i < 100 && (tocador?.Cortes is null); i++)
                    {
                        await Task.Delay(100);
                        tocador = Tudo<Tocador>(janela).FirstOrDefault();
                    }
                    await Task.Delay(2000);
                    foreach (var id in new[] { "Tocador_fechar", "Tocador_exportar", "Tocador_tocar", "Edicao_cortar" })
                        relato.AppendLine(Mouse(janela, id));
                    relato.AppendLine("abrir exportar: " + Clicar(janela, "Tocador_exportar"));
                    await Task.Delay(500);
                    relato.AppendLine(Mouse(janela, "Edicao_fechar"));
                    Foto(janela, Path.Combine(pasta, "janela.png"));
                    relato.AppendLine("voltar: " + Clicar(janela, "Tocador_fechar"));
                    await Task.Delay(500);
                    relato.AppendLine("editor fechado: " + !Tudo<Tocador>(janela).Any());
                    relato.AppendLine(Mouse(janela, "Botao_focus"));     // botões da janela, fora do editor
                    Foto(janela, Path.Combine(pasta, "principal.png"));
                }
                catch (Exception e) { relato.AppendLine("ERRO " + e); }
                File.WriteAllText(Path.Combine(pasta, "cliques.txt"), relato.ToString());
                app.Sair();
            },
        };
        app.InitializeComponent();
        app.Run();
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

    // Saltos bruscos de uma amostra para a outra (o som "granulado"). Tons puros e baixos nunca passam disso.
    private static int Estalos(float[] estereo)
    {
        var quantos = 0;
        for (var i = 2400; i + 1 < estereo.Length / 2; i++)
            if (Math.Abs(estereo[(i + 1) * 2] - 2 * estereo[i * 2] + estereo[(i - 1) * 2]) > 0.008f) quantos++;
        return quantos;
    }

    // O som de uma trilha do arquivo, quadro atrás de quadro, como um player toca.
    private static float[] Decodificado(string arquivo, int trilha)
    {
        var amostras = Gravacao.LeitorMp4.Abrir(arquivo).Sons[trilha].Amostras;
        var som = new List<float>();
        using var fonte = File.OpenRead(arquivo);
        using var decodificador = new Gravacao.DecodificadorDeSom();
        foreach (var amostra in amostras)
        {
            var dados = new byte[amostra.Tamanho];
            fonte.Position = amostra.Posicao;
            fonte.ReadExactly(dados);
            decodificador.Decodificar(dados, amostra.Tempo, (_, pcm) => som.AddRange(pcm));
        }
        return som.ToArray();
    }

    // --teste-editor <video> <pasta>: usa o editor como uma pessoa (arrasta, corta, apaga, muta e salva)
    public static int Editor(string caminho, string pasta)
    {
        var relato = new StringBuilder();
        var app = Aplicacao();
        var fechou = false;
        var tocador = new Tocador(Gravacao.Videos.Um(caminho), () => fechou = true, _ => { });
        var janela = Janela(tocador, 1064, 680);      // o menor tamanho da janela do programa
        janela.Loaded += async (_, _) =>
        {
            try
            {
                var linha = tocador.Linha;
                for (var i = 0; i < 100 && (tocador.Cortes is null || linha.Total <= 0); i++) await Task.Delay(100);
                for (var i = 0; i < 60 && !linha.OndasProntas; i++) await Task.Delay(100);
                await Task.Delay(1500);
                relato.AppendLine($"ondas do som prontas: {linha.OndasProntas}");
                var cortes = tocador.Cortes!;
                string Ficam() => string.Join(" ", cortes.Trechos().Select(t => $"{t.Inicio:0.0}-{t.Fim:0.0}"));
                relato.AppendLine($"duracao {linha.Total:0.00}s, miniaturas {linha.MiniaturasProntas}, faixas {string.Join(", ", Tudo<Button>(janela).Select(System.Windows.Automation.AutomationProperties.GetAutomationId).Where(id => id.StartsWith("Edicao_som_")))}");
                Foto(janela, Path.Combine(pasta, "editor1.png"));

                // arrastar pela linha do tempo, na faixa do vídeo
                var y = linha.MeioDoVideo;
                linha.Apertar(new Point(linha.X(linha.Total * 0.2), y));
                for (var p = 0.2; p <= 0.7; p += 0.02)
                {
                    linha.Mover(new Point(linha.X(linha.Total * p), y));
                    await Task.Delay(10);
                }
                relato.AppendLine($"arrastando: agulha em {linha.Em:0.00}s (esperado perto de {linha.Total * 0.7:0.00})");
                linha.Soltar(new Point(linha.X(linha.Total * 0.7), y));
                await Task.Delay(600);
                relato.AppendLine($"soltou: agulha {linha.Em:0.00}s, menu aberto {tocador.Menu}");

                // botão esquerdo: escolhe a faixa e leva a agulha, sem abrir nada
                void Esquerdo(double segundos, double altura)
                {
                    linha.Apertar(new Point(linha.X(segundos), altura));
                    linha.Soltar(new Point(linha.X(segundos), altura));
                }
                string Escolhidas() => string.Join(",", linha.Escolhidas.OrderBy(i => i));
                bool NoMenu(string id)
                {
                    var item = tocador.MenuAberto is { } m ? Tudo<Button>(m).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id) : null;
                    item?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    return item is not null;
                }
                var cronometro = System.Diagnostics.Stopwatch.StartNew();
                Esquerdo(1, y);
                await Task.Delay(900);
                // a 2a trilha deste vídeo só começa nos 4 s: o player não pode pular até ela
                relato.AppendLine($"sem pulo: cliquei em 1,0s tocando, {cronometro.ElapsedMilliseconds} ms depois esta em {tocador.PosicaoDoVideo:0.00}s (certo: perto de {1 + cronometro.Elapsed.TotalSeconds:0.00})");
                var telaDoEditor = Tudo<TelaDeVideo>(janela).First();
                relato.AppendLine($"som no player: {telaDoEditor.SonsNoPlayer} trilhas, o Windows ligaria a {telaDoEditor.SomDoWindows}, o editor ligou a {telaDoEditor.SomDoEditor} (0 = tudo junto)");
                Esquerdo(3, y);
                await Task.Delay(400);
                relato.AppendLine($"esquerdo no video: agulha {linha.Em:0.00}s, menu aberto {tocador.Menu}, escolhidas {Escolhidas()}");
                Esquerdo(3, linha.MeioDaFaixa(1));
                await Task.Delay(400);
                relato.AppendLine($"esquerdo na 2a faixa de som: menu aberto {tocador.Menu}, escolhidas {Escolhidas()}");

                // botão direito: as opções
                linha.BotaoDireito(new Point(linha.X(3), linha.MeioDaFaixa(1)));
                await Task.Delay(400);
                relato.AppendLine($"direito: agulha {linha.Em:0.00}s, menu aberto {tocador.Menu}, tocando {tocador.Tocando}, tem Mutar {tocador.MenuAberto is { } aberta && Tudo<Button>(aberta).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Menu_mutar")}");
                if (tocador.MenuAberto is FrameworkElement aberto)
                {
                    var foto = new RenderTargetBitmap((int)aberto.ActualWidth + 20, (int)aberto.ActualHeight + 20, 96, 96, PixelFormats.Pbgra32);
                    foto.Render(aberto);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(foto));
                    using var arquivo = File.Create(Path.Combine(pasta, "menu.png"));
                    png.Save(arquivo);
                }
                tocador.FecharMenu();
                await Task.Delay(500);
                relato.AppendLine($"fechou o menu sem escolher: tocando {tocador.Tocando}");
                Clicar(janela, "Tocador_tocar");

                // mutar tem de valer na hora, na prévia. A 1a trilha é um tom de 440 Hz e a 2a de 1500 Hz
                static double Tom(float[] som, int hz)
                {
                    double re = 0, im = 0;
                    var n = som.Length / 2;
                    for (var i = 0; i < n; i++)
                    {
                        re += som[i * 2] * Math.Cos(2 * Math.PI * hz * i / 48000);
                        im += som[i * 2] * Math.Sin(2 * Math.PI * hz * i / 48000);
                    }
                    return n == 0 ? 0 : 2 * Math.Sqrt(re * re + im * im) / n;
                }
                async Task Ouvir(string quando)
                {
                    tocador.IrPara(5);
                    await Task.Delay(500);
                    tocador.Som?.Esquecer();
                    Clicar(janela, "Tocador_tocar");
                    await Task.Delay(1600);
                    var som = tocador.Som;
                    var ouvido = som?.Gravado() ?? Array.Empty<float>();
                    relato.AppendLine($"{quando}: player mudo {tocador.PlayerMudo}, previa tocando {som?.Tocando == true} trilhas [{string.Join(",", som?.Trilhas ?? Array.Empty<int>())}], " +
                        $"som {ouvido.Length / 96000.0:0.00}s, 440 Hz {Tom(ouvido, 440):0.0000}, 1500 Hz {Tom(ouvido, 1500):0.0000}, " +
                        $"som - imagem {(som?.Tocando == true ? som.Posicao - tocador.PosicaoDoVideo : 0):0.000}s, falhou {som?.Falhou == true}, estalos {Estalos(ouvido)}");
                    Clicar(janela, "Tocador_tocar");
                    await Task.Delay(300);
                }
                linha.BotaoDireito(new Point(linha.X(5), linha.MeioDaFaixa(1)));
                await Task.Delay(300);
                relato.AppendLine($"menu Mutar: {NoMenu("Menu_mutar")} -> mudas {string.Join(",", cortes.Mudas)}");
                await Ouvir("2a mutada");
                linha.BotaoDireito(new Point(linha.X(5), linha.MeioDaFaixa(1)));
                await Task.Delay(300);
                relato.AppendLine($"menu Voltar o som: {NoMenu("Menu_som")} -> mudas {cortes.Mudas.Count}");
                Clicar(janela, "Edicao_som_1");
                await Ouvir("1a mutada (pelo alto-falante da esquerda)");
                Clicar(janela, "Edicao_som_2");
                await Ouvir("as duas mutadas");
                Clicar(janela, "Edicao_som_1");
                Clicar(janela, "Edicao_som_2");
                await Ouvir("nenhuma mutada");
                Esquerdo(5, linha.MeioDaFaixa(0));

                tocador.IrPara(2); relato.AppendLine("cortar: " + Clicar(janela, "Edicao_cortar"));
                tocador.IrPara(4); Clicar(janela, "Edicao_cortar");
                tocador.IrPara(3); relato.AppendLine($"apagar: {Clicar(janela, "Edicao_apagar")} -> {Ficam()}");
                relato.AppendLine($"desfazer: {Clicar(janela, "Edicao_desfazer")} -> {Ficam()}");
                relato.AppendLine($"refazer: {Clicar(janela, "Edicao_refazer")} -> {Ficam()}");

                // puxar a ponta do fim para dentro
                var fim = linha.X(linha.Total) - 4;
                linha.Apertar(new Point(fim, y));
                linha.Mover(new Point(linha.X(7), y));
                linha.Soltar(new Point(linha.X(7), y));
                relato.AppendLine($"puxar o fim para 7s -> {Ficam()}");
                relato.AppendLine("mutar: " + Clicar(janela, "Edicao_som_1") + $" -> mudas {cortes.Mudas.Count}");

                // parado no meio do arrasto, o player vai até o quadro exato; mexendo, volta a prévia rápida
                linha.Apertar(new Point(linha.X(5), 5));
                linha.Mover(new Point(linha.X(5.43), 5));
                await Task.Delay(800);
                relato.AppendLine($"arrasto parado em 5,43: previa na frente {tocador.Previa is not null}, video em {tocador.PosicaoDoVideo:0.00}s, agulha {linha.Em:0.00}s");
                linha.Mover(new Point(linha.X(6.7), 5));
                await Task.Delay(40);
                relato.AppendLine($"voltou a mexer: previa na frente {tocador.Previa is not null}");
                await Task.Delay(800);
                relato.AppendLine($"parou em 6,70: previa na frente {tocador.Previa is not null}, video em {tocador.PosicaoDoVideo:0.00}s");
                linha.Soltar(new Point(linha.X(6.7), 5));
                await Task.Delay(500);

                // cortar em qualquer ponto, não só de segundo em segundo
                tocador.IrPara(5.37);
                await Task.Delay(500);
                relato.AppendLine($"cortar em 5,37: {Clicar(janela, "Edicao_cortar")} -> pedacos comecam em {string.Join(" ", cortes.Pedacos.Select(p => p.Inicio.ToString("0.00")))}");
                Clicar(janela, "Edicao_desfazer");

                // tocando, o que foi apagado é pulado
                tocador.IrPara(1.5);
                await Task.Delay(600);
                relato.AppendLine($"parado em {linha.Em:0.00}s, tocando {tocador.Tocando}");
                Clicar(janela, "Tocador_tocar");
                var caminhada = new List<string>();
                for (var i = 0; i < 12; i++)
                {
                    await Task.Delay(150);
                    caminhada.Add($"{linha.Em:0.0}");
                }
                relato.AppendLine($"tocando desde 1,5 (pula de 2 para 4): {string.Join(" ", caminhada)}");
                Clicar(janela, "Tocador_tocar");

                linha.Aproximar(0.5, 4);
                await Task.Delay(1500);
                Foto(janela, Path.Combine(pasta, "editor_zoom.png"));
                linha.Aproximar(10, 4);

                relato.AppendLine("abrir exportar: " + Clicar(janela, "Tocador_exportar"));
                await Task.Delay(500);
                Tudo<RadioButton>(janela).First(r => System.Windows.Automation.AutomationProperties.GetAutomationId(r) == "Edicao_nivel_4").IsChecked = true;
                await Task.Delay(800);
                Foto(janela, Path.Combine(pasta, "editor_discord.png"));
                Tudo<RadioButton>(janela).First(r => System.Windows.Automation.AutomationProperties.GetAutomationId(r) == "Edicao_nivel_3").IsChecked = true;
                await Task.Delay(1000);
                // motion blur escolhido pela tela vai junto no salvar
                Tudo<System.Windows.Controls.Primitives.ToggleButton>(janela).First(r => System.Windows.Automation.AutomationProperties.GetAutomationId(r) == "Edicao_blur").IsChecked = true;
                await Task.Delay(500);
                Foto(janela, Path.Combine(pasta, "editor_blur.png"));
                Foto(janela, Path.Combine(pasta, "editor2.png"));
                FotoComVideo(janela, Path.Combine(pasta, "video2.png"));
                // com a prévia tocando, salvar tem de pausá-la
                if (!tocador.Tocando) Clicar(janela, "Tocador_tocar");
                await Task.Delay(700);
                relato.AppendLine($"antes de salvar: previa tocando {tocador.Tocando}");
                relato.AppendLine("salvar: " + Clicar(janela, "Edicao_salvar"));
                await Task.Delay(150);
                relato.AppendLine($"salvando: previa tocando {tocador.Tocando}, salvou {tocador.Salvou}");
                for (var i = 0; i < 200 && !tocador.Salvou; i++) await Task.Delay(100);
                await Task.Delay(500);
                Foto(janela, Path.Combine(pasta, "editor3.png"));
                relato.AppendLine("salvou: " + tocador.Salvou);

                // os arquivos novos: qualquer player do Windows tem de tocar a trilha de tudo junto
                async Task Conferir(string arquivo, string nome)
                {
                    var outra = new TelaDeVideo(arquivo);
                    var vitrine = Janela(outra, 400, 300);
                    vitrine.Show();
                    await Task.Delay(2500);
                    var trilhas = Gravacao.LeitorMp4.Abrir(arquivo).Sons.Select(s => s.Nome).ToList();
                    relato.AppendLine($"{nome}: o editor ve [{string.Join(", ", trilhas)}]; no arquivo {outra.SonsNoPlayer} trilhas e o Windows liga a {outra.SomDoWindows} (a ultima = tudo junto)");
                    outra.Dispose();
                    vitrine.Close();
                    await Task.Delay(500);
                }
                await Conferir(Directory.GetFiles(pasta, "*compactado*.mp4").First(), "compactado sem a 1a");
                var copia = await Gravacao.Editor.Salvar(caminho, new Gravacao.PedidoDeEdicao(new[] { new Gravacao.Trecho(0, 6) }, Array.Empty<int>(), Gravacao.Compactacao.Nao), _ => { }, default);
                await Conferir(copia, "copia so cortada");
                var discord = await Gravacao.Editor.Salvar(caminho, new Gravacao.PedidoDeEdicao(new[] { new Gravacao.Trecho(0.4, 7.3) }, Array.Empty<int>(), Gravacao.Compactacao.Discord), _ => { }, default);
                await Conferir(discord, $"discord ({new FileInfo(discord).Length / 1000000.0:0.00} MB, estalos {Estalos(Decodificado(discord, 0))})");
                relato.AppendLine($"estalos no original (2a trilha, sem misturar): {Estalos(Decodificado(caminho, 2))}");
                relato.AppendLine($"estalos no salvo sem a 1a (som misturado de novo): {Estalos(Decodificado(Directory.GetFiles(pasta, "*compactado*.mp4").First(), 0))}");

                // na menor janela que o programa aceita, nada pode ficar cortado
                (janela.Width, janela.Height) = (980, 600);
                await Task.Delay(1500);
                Foto(janela, Path.Combine(pasta, "editor_menor.png"));
                Clicar(janela, "Edicao_fechar");
                await Task.Delay(1500);
                Foto(janela, Path.Combine(pasta, "editor_menor2.png"));
                FotoComVideo(janela, Path.Combine(pasta, "com_video.png"));
                relato.AppendLine($"fechar: {Clicar(janela, "Tocador_fechar")} -> {fechou}");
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
