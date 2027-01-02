#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FreeNorth.Gravacao;
using FreeNorth.Nucleo;
using static FreeNorth.Interface.TesteDaTela;

namespace FreeNorth.Interface;

// --teste-idioma <video> <pasta>: passa por todas as abas nos quatro idiomas, dentro do programa (janela fora do
// monitor). Procura texto que ficou em português, tradução que falta e texto cortado pelo tamanho.
internal static class TesteDeIdioma
{
    private static readonly string[] Abas =
        { "painel", "jogos", "otimizar", "limpeza", "gravador", "analises", "rede", "apps", "temas", "novidades", "ajustes", "focus-analises", "focus" };

    public static int Rodar(string video, string pasta)
    {
        Directory.CreateDirectory(pasta);
        var copia = Path.Combine(pasta, "idioma.mp4");
        File.Copy(video, copia, true);

        var relato = new StringBuilder();
        var falhas = 0;
        void Anotar(string linha)
        {
            relato.AppendLine(linha);
            File.WriteAllText(Path.Combine(pasta, "idioma.txt"), relato.ToString());
        }
        void Conferir(string o, bool certo)
        {
            if (!certo) falhas++;
            Anotar((certo ? "OK    " : "FALHA ") + o);
        }

        // "Reconhecido: {0} informou..." vira um molde, para pegar frase montada que ficou em português
        static Regex Molde(string frase) => new("^" + Regex.Replace(Regex.Escape(frase), @"\\\{\d[^}]*}", ".+?") + "$", RegexOptions.Singleline);
        var moldes = Idioma.Textos.Where(p => p.Key.Contains('{') && Regex.Replace(p.Key, @"\{[^}]*}", "").Trim().Length >= 8)
            .Select(p => (Portugues: Molde(p.Key), Outros: p.Value.Select(Molde).ToArray())).ToArray();

        var config = Config.Carregar();
        config.Tema = Environment.GetEnvironmentVariable("FN_TEMA") ?? config.Tema;
        config.Gravador.Clipes = ModoClipes.Desligados;      // o teste não grava a tela de ninguém
        config.Gravador.Teclado.Modo = default;
        config.Notificar = false;
        config.BarraNoJogo = false;
        config.Animacoes = false;
        config.Lingua = Lingua.Portugues;
        config.VersaoVista = "1.8.0";                        // para o aviso de novidades aparecer
        config.Salvar();
        Idioma.Atual = Lingua.Portugues;
        Otimizador.Simular = (_, _) => { };

        var app = new App
        {
            ParaTeste = async app =>
            {
                try
                {
                    const BindingFlags dentro = BindingFlags.NonPublic | BindingFlags.Instance;
                    var janela = (MainWindow)typeof(App).GetField("janela", dentro)!.GetValue(app)!;
                    janela.WindowStartupLocation = WindowStartupLocation.Manual;
                    (janela.Left, janela.Top, janela.ShowActivated, janela.ShowInTaskbar) = (-20000, 0, false, false);
                    (janela.Width, janela.Height) = (janela.MinWidth, janela.MinHeight);
                    janela.Show();
                    await Task.Delay(700);

                    var cortesEmPortugues = new HashSet<string>();
                    var erros = Path.Combine(Config.Pasta, "registro.txt");
                    long antes = File.Exists(erros) ? new FileInfo(erros).Length : 0;

                    foreach (var (lingua, sigla, _) in Idioma.Todas)
                    {
                        var nome = sigla.ToLowerInvariant();
                        // o caminho de verdade: marcar a opção na listinha ao lado do Focus
                        janela.Idiomas.Children.OfType<RadioButton>().ElementAt((int)lingua).IsChecked = true;
                        await Task.Delay(500);
                        Anotar($"---- {sigla} ----");
                        Conferir($"{sigla}: idioma trocado e salvo", Idioma.Atual == lingua && Config.Carregar().Lingua == lingua && janela.SiglaIdioma.Text == sigla);
                        if (lingua != Lingua.Portugues)
                            Conferir($"{sigla}: números no jeito do idioma ({CultureInfo.CurrentCulture.Name})", CultureInfo.CurrentCulture.TwoLetterISOLanguageName == nome);

                        var vazou = new SortedSet<string>(StringComparer.Ordinal);
                        var suspeitos = new SortedSet<string>(StringComparer.Ordinal);
                        var cortados = new SortedSet<string>(StringComparer.Ordinal);

                        void Olhar(string onde)
                        {
                            janela.UpdateLayout();
                            foreach (var e in Tudo<FrameworkElement>(janela))
                            {
                                if (!e.IsVisible) continue;
                                var textos = new List<string>();
                                if (e is TextBlock bloco && bloco.Text.Length > 0) textos.Add(bloco.Text);
                                if (e.ToolTip is string dica) textos.Add(dica);
                                foreach (var s in textos)
                                {
                                    if (lingua == Lingua.Portugues) continue;
                                    if (Idioma.Textos.TryGetValue(s, out var t) && t[(int)lingua - 1] != s) vazou.Add($"{onde}: {s}");
                                    else if (moldes.Any(m => m.Portugues.IsMatch(s) && !m.Outros[(int)lingua - 1].IsMatch(s))) vazou.Add($"{onde}: {s}");
                                    else if (s.IndexOfAny(new[] { 'ã', 'õ', 'ç', 'ê' }) >= 0 && s != "Português") suspeitos.Add($"{onde}: {s}");
                                }
                                if (e is TextBlock or ButtonBase && e.ActualWidth > 0 && LayoutInformation.GetLayoutClip(e) is not null)
                                    cortados.Add($"{onde}: {(e is TextBlock b ? b.Text : AutomationProperties.GetAutomationId(e) + " " + (e as ContentControl)?.Content)}");
                            }
                        }

                        Olhar("janela");
                        if (janela.VeuNovidades.Visibility == Visibility.Visible)
                        {
                            Tirar(janela, Path.Combine(pasta, $"{nome}-aviso-novidades.png"));
                            Clicar(janela, "Novidades_entendi");
                            janela.VeuNovidades.Visibility = Visibility.Collapsed;
                        }
                        else if (lingua == Lingua.Portugues) Anotar("o aviso de novidades não abriu");

                        foreach (var aba in Abas)
                        {
                            janela.Ir(aba);
                            await Task.Delay(aba is "rede" or "limpeza" ? 1500 : 500);
                            if (aba == "rede")
                            {
                                var analisar = Tudo<Button>(janela).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "Rede_analisar");
                                for (var i = 0; i < 150 && analisar is { IsEnabled: false }; i++) await Task.Delay(100);
                                await Task.Delay(1500);
                            }
                            Olhar(aba);
                            Pagina(janela, Path.Combine(pasta, $"{nome}-{aba}.png"));
                            if (aba == "painel")
                            {
                                Tirar(janela, Path.Combine(pasta, $"{nome}-janela.png"));
                                Solto((FrameworkElement)janela.ListaIdiomas.Child, double.PositiveInfinity, Path.Combine(pasta, $"{nome}-lista.png"));
                            }
                            if (aba == "jogos")
                            {
                                // o detalhe de cada jogo, com as dicas de ajuste
                                var ladrilhos = Tudo<RadioButton>(janela).Where(r => r.Width == 134).ToArray();
                                foreach (var ladrilho in ladrilhos)
                                {
                                    ladrilho.IsChecked = true;
                                    await Task.Delay(60);
                                    Olhar("jogos");
                                }
                            }
                        }

                        janela.Ir("painel");
                        janela.Tocar(Videos.Um(copia));
                        Tocador? tocador = null;
                        for (var i = 0; i < 100 && tocador?.Cortes is null; i++)
                        {
                            await Task.Delay(100);
                            tocador = Tudo<Tocador>(janela).FirstOrDefault();
                        }
                        await Task.Delay(1200);
                        Conferir($"{sigla}: o botão do idioma some no editor", janela.BotaoIdioma.Visibility == Visibility.Collapsed);
                        Olhar("editor");
                        Tirar(janela, Path.Combine(pasta, $"{nome}-editor.png"));
                        Clicar(janela, "Tocador_exportar");
                        await Task.Delay(700);
                        Olhar("exportar");
                        Tirar(janela, Path.Combine(pasta, $"{nome}-exportar.png"));
                        typeof(MainWindow).GetMethod("FecharTocador", dentro)!.Invoke(janela, null);
                        await Task.Delay(400);
                        Conferir($"{sigla}: o botão do idioma volta depois do editor", janela.BotaoIdioma.Visibility == Visibility.Visible);

                        // o que fica fora da janela
                        var opcoesRapidas = new PainelDoGravador(app);
                        Solto((FrameworkElement)opcoesRapidas.Content, opcoesRapidas.Width, Path.Combine(pasta, $"{nome}-opcoes.png"));
                        opcoesRapidas.Close();
                        var barra = (FrameworkElement)app.Barra.Content;
                        barra.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        barra.Arrange(new Rect(barra.DesiredSize));
                        var botoes = Tudo<Button>(barra).Select(b => b.Content as string).ToArray();
                        Conferir($"{sigla}: barra do jogo: {string.Join(" / ", botoes)}", botoes.Contains(Idioma.T("Congelar")) && botoes.Contains(Idioma.T("Descongelar")));
                        var bandeja = (System.Windows.Forms.ToolStripItem)typeof(Bandeja).GetField("itemSair", dentro)!.GetValue(app.Bandeja)!;
                        Conferir($"{sigla}: menu perto do relógio: {bandeja.Text}", bandeja.Text == Idioma.T("Sair"));
                        Anotar($"tecla de espaço no keypad: {Teclado.Nome(0x20)}; aviso de jogo: {App.AvisoDeJogo}");

                        if (lingua == Lingua.Portugues) foreach (var c in cortados) cortesEmPortugues.Add(c.Split(':')[0]);
                        if (lingua != Lingua.Portugues)
                        {
                            Conferir($"{sigla}: nada ficou em português ({vazou.Count})", vazou.Count == 0);
                            foreach (var v in vazou) Anotar("      ficou em português " + v);
                            foreach (var v in suspeitos.Take(30)) Anotar("      conferir " + v);
                        }
                        Anotar($"      textos cortados: {cortados.Count}");
                        foreach (var c in cortados.Take(25)) Anotar("        " + c);
                    }

                    // de volta ao português
                    janela.Idiomas.Children.OfType<RadioButton>().First().IsChecked = true;
                    await Task.Delay(500);
                    janela.Ir("painel");
                    await Task.Delay(500);
                    Conferir("voltou para o português", Tudo<TextBlock>(janela).Any(t => t.Text == "O que está acontecendo no seu PC agora"));

                    var faltando = Idioma.Faltando.OrderBy(x => x).ToArray();
                    Conferir($"nenhum texto sem tradução ({faltando.Length})", faltando.Length == 0);
                    foreach (var f in faltando) Anotar("      falta: " + f.Replace("\n", "\\n"));
                    var incompletos = Idioma.Textos.Where(p => p.Value.Any(v => v.Length == 0)).Select(p => p.Key).ToArray();
                    Conferir($"{Idioma.Textos.Count} textos, cada um nos quatro idiomas", incompletos.Length == 0 && Idioma.Textos.Count > 800);
                    Conferir("clipes nomeados em outro idioma continuam reconhecidos", Idioma.Variantes("Clipe ").Contains("Clip "));

                    var bytes = File.Exists(erros) ? File.ReadAllBytes(erros) : Array.Empty<byte>();
                    var novos = bytes.Length > antes ? Encoding.UTF8.GetString(bytes, (int)antes, bytes.Length - (int)antes) : "";
                    Conferir("nenhum erro no registro", !novos.Contains("Exception"));
                    if (novos.Length > 0) Anotar(novos);
                }
                catch (Exception e)
                {
                    falhas++;
                    Anotar("ERRO " + e);
                }
                Anotar($"falhas: {falhas}");
                app.Motor.Dispose();
                app.Bandeja.Dispose();
                app.Gravador.Dispose();
                app.Shutdown();
            },
        };
        app.InitializeComponent();
        app.Run();
        return falhas;
    }

    internal static void Tirar(Window janela, string caminho)
    {
        janela.UpdateLayout();
        var imagem = new RenderTargetBitmap((int)janela.ActualWidth, (int)janela.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        imagem.Render(janela);
        Salvar(imagem, caminho);
    }

    // desenha o que não está aberto na tela (a listinha, a janelinha do gravador), sem mostrar nada
    private static void Solto(FrameworkElement peca, double largura, string caminho)
    {
        peca.Measure(new Size(largura, double.PositiveInfinity));
        peca.Arrange(new Rect(peca.DesiredSize));
        peca.UpdateLayout();
        var area = new Rect(peca.DesiredSize);
        var desenho = new DrawingVisual();
        using (var dc = desenho.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0A, 0x0F, 0x1F)), null, area);
            dc.DrawRectangle(new VisualBrush(peca) { Stretch = Stretch.None }, null, area);
        }
        var imagem = new RenderTargetBitmap((int)Math.Ceiling(area.Width), (int)Math.Ceiling(area.Height), 96, 96, PixelFormats.Pbgra32);
        imagem.Render(desenho);
        Salvar(imagem, caminho);
    }

    // a aba inteira, inclusive o que só aparece rolando
    internal static void Pagina(Window janela, string caminho)
    {
        janela.UpdateLayout();
        var aba = Tudo<Paginas.Pagina>(janela).FirstOrDefault();
        if (aba is null || Tudo<ScrollViewer>(aba).FirstOrDefault()?.Content is not FrameworkElement corpo) return;
        var area = new Rect(0, 0, corpo.ActualWidth + corpo.Margin.Left + corpo.Margin.Right, Math.Min(2600, corpo.ActualHeight + corpo.Margin.Top));
        var desenho = new DrawingVisual();
        using (var dc = desenho.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0A, 0x0F, 0x1F)), null, area);
            dc.DrawRectangle(new VisualBrush(corpo) { Stretch = Stretch.None, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area }, null, area);
        }
        var imagem = new RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, PixelFormats.Pbgra32);
        imagem.Render(desenho);
        Salvar(imagem, caminho);
    }

    private static void Salvar(BitmapSource imagem, string caminho)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(imagem));
        using var arquivo = File.Create(caminho);
        png.Save(arquivo);
    }
}
#endif
