#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using FreeNorth.Paginas;
using Vortice.MediaFoundation;
using Color = System.Drawing.Color;
using Rectangle = System.Drawing.Rectangle;
using Brushes = System.Drawing.Brushes;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using static FreeNorth.Interface.TesteDaTela;

namespace FreeNorth.Gravacao;

// --teste-teclado <pasta>: desenhos do keypad e uma gravação de verdade com ele, sobre uma tela inventada e
// com as teclas simuladas. Não olha a tela nem grava som.
internal static class TesteDoTeclado
{
    private static readonly Color Azul = Color.FromArgb(0x5B, 0x8D, 0xFF);

    public static int Rodar(string pasta)
    {
        Directory.CreateDirectory(pasta);
        var relato = new StringBuilder();
        var falhas = 0;
        void Anotar(string linha)
        {
            relato.AppendLine(linha);
            File.WriteAllText(Path.Combine(pasta, "teclado.txt"), relato.ToString());
        }
        void Conferir(string o, bool certo)
        {
            if (!certo) falhas++;
            Anotar((certo ? "OK    " : "FALHA ") + o);
        }

        try
        {
            Desenhos(pasta, Conferir);
            Folhas(pasta, Conferir);
            Gravar(pasta, new OpcoesTeclas { Modo = ModoTeclas.SoNoVideo }, "canto", Conferir, Anotar);
            Gravar(pasta, new OpcoesTeclas { Modo = ModoTeclas.TelaEVideo, X = 1, Y = 0, Tamanho = 160, Opacidade = 100 }, "em-cima", Conferir, Anotar);
            Gravar(pasta, new OpcoesTeclas { Modo = ModoTeclas.Desligado }, "desligado", Conferir, Anotar);
            Trocar(pasta, Conferir, Anotar);
        }
        catch (Exception e) { Conferir("sem exceção: " + e, false); }

        Captura.TelaDeTeste = null;
        try { NoPrograma(pasta, Conferir, Anotar); }
        catch (Exception e) { Conferir("sem exceção na tela: " + e, false); }
        DesenhoDasTeclas.Simuladas = null;
        Anotar("falhas: " + falhas);
        return falhas;
    }

    // A aba do gravador e a janelinha por cima do jogo, dentro do programa (tudo fora do monitor).
    private static void NoPrograma(string pasta, Action<string, bool> conferir, Action<string> anotar)
    {
        var config = Config.Carregar();
        config.Gravador = new OpcoesGravador { Clipes = ModoClipes.Desligados, Som = OrigemSom.Nenhum, Microfone = false, Pasta = Path.Combine(pasta, "canto") };
        config.Notificar = false;
        config.VersaoVista = Atualizador.Atual.ToString();
        config.Salvar();
        DesenhoDasTeclas.Simuladas = new HashSet<int>();
        TecladoNaTela.ForaDaTela = true;

        var app = new App
        {
            ParaTeste = async app =>
            {
                try
                {
                    var janela = (MainWindow)typeof(App).GetField("janela", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(app)!;
                    janela.WindowStartupLocation = WindowStartupLocation.Manual;
                    (janela.Left, janela.Top, janela.ShowActivated, janela.ShowInTaskbar) = (-20000, 0, false, false);
                    janela.Show();
                    var registro = Path.Combine(Config.Pasta, "registro.txt");
                    long antesDoErro = File.Exists(registro) ? new FileInfo(registro).Length : 0;

                    T Achar<T>(string id) where T : FrameworkElement => Tudo<T>(janela).First(x => AutomationProperties.GetAutomationId(x) == id);
                    bool Existe(string id) => Tudo<FrameworkElement>(janela).Any(x => AutomationProperties.GetAutomationId(x) == id);
                    var teclas = app.Config.Gravador.Teclado;
                    async Task Marcar(string id)
                    {
                        Achar<RadioButton>(id).IsChecked = true;
                        await Task.Delay(400);
                    }
                    async Task Apertar(string id)
                    {
                        conferir("clicar em " + id, Clicar(janela, id));
                        await Task.Delay(400);
                    }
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
                    ScrollViewer Rolagem() => Tudo<ScrollViewer>(Tudo<PaginaGravador>(janela).First()).First();
                    async Task Rolar(string id, string foto)
                    {
                        var alvo = Achar<FrameworkElement>(id);
                        var r = Rolagem();
                        r.ScrollToVerticalOffset(r.VerticalOffset + alvo.TranslatePoint(new Point(0, 0), r).Y - 110);
                        await Task.Delay(500);
                        Tirar(foto);
                    }

                    Tudo<RadioButton>(janela).First(r => AutomationProperties.GetAutomationId(r) == "Menu_gravador").IsChecked = true;
                    await Task.Delay(900);
                    conferir("keypad começa desligado e fechado", teclas.Modo == ModoTeclas.Desligado && !Existe("Teclado_miniatura"));
                    await Marcar("Teclado_modo_2");
                    conferir("ligar na tela e no vídeo abre as opções", teclas.Modo == ModoTeclas.TelaEVideo && Existe("Teclado_miniatura"));
                    await Rolar("Teclado_modo_2", "tela-1-cartao");
                    var onde = Rolagem().VerticalOffset;

                    await Marcar("Teclado_canto_2");
                    conferir("canto: embaixo à direita", teclas.X == 1 && teclas.Y == 1);
                    conferir($"a página não pula ao mudar uma opção ({onde:0} -> {Rolagem().VerticalOffset:0})", Math.Abs(Rolagem().VerticalOffset - onde) < 2);
                    await Apertar("Teclado_tecla_" + (int)'G');
                    conferir("pôr a tecla G", teclas.Teclas.Contains('G'));
                    await Apertar("Teclado_tecla_" + (int)'G');
                    conferir("tirar a tecla G", !teclas.Teclas.Contains('G'));
                    await Apertar("Teclado_tecla_" + OpcoesTeclas.Laterais);
                    conferir("pôr os botões laterais do mouse", teclas.Teclas.Contains(OpcoesTeclas.Laterais));

                    await Apertar("Teclado_outra");
                    var outra = Achar<Button>("Teclado_outra");
                    outra.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(outra), 0, Key.Up) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    await Task.Delay(500);
                    conferir("acrescentar outra tecla (seta para cima)", teclas.Teclas.Contains(0x26) && Existe("Teclado_tecla_38"));
                    conferir("as escolhas ficam salvas", Config.Carregar().Gravador.Teclado is { Modo: ModoTeclas.TelaEVideo, X: 1 } salvas && salvas.Teclas.SequenceEqual(teclas.Teclas));
                    DesenhoDasTeclas.Simuladas = new HashSet<int> { 'W', 2 };
                    await Task.Delay(200);
                    await Rolar("Teclado_miniatura", "tela-2-onde-fica");
                    await Rolar("Teclado_tecla_1", "tela-3-teclas");

                    // a janelinha por cima do jogo
                    DesenhoDasTeclas.Simuladas = new HashSet<int>();
                    await Apertar("Teclado_testar");
                    var sobre = app.TecladoNaTela;
                    var alca = new WindowInteropHelper(sobre).Handle;
                    GetWindowRect(alca, out var area);
                    conferir($"a janelinha abre ({area.Direita - area.Esquerda}x{area.Baixo - area.Topo})", sobre.IsVisible && area.Direita - area.Esquerda > 100);
                    var estilo = GetWindowLongPtr(alca, -20).ToInt64();
                    conferir("o clique atravessa, não rouba o foco e fica fora do Alt+Tab", (estilo & 0x20) != 0 && (estilo & 0x08000000) != 0 && (estilo & 0x80) != 0);
                    conferir("não sai nas gravações", GetWindowDisplayAffinity(alca, out var afinidade) && afinidade == 0x11);
                    void TirarSobre(string nome)
                    {
                        var alvo = (FrameworkElement)sobre.Content;
                        alvo.UpdateLayout();
                        var imagem = new RenderTargetBitmap((int)alvo.ActualWidth, (int)alvo.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        imagem.Render(alvo);
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(imagem));
                        using var saida = File.Create(Path.Combine(pasta, nome + ".png"));
                        png.Save(saida);
                    }
                    TirarSobre("tela-4-sobre-solto");
                    DesenhoDasTeclas.Simuladas = new HashSet<int> { 'A', 0x20 };
                    await Task.Delay(300);
                    TirarSobre("tela-5-sobre-apertado");
                    await Task.Delay(8500);
                    conferir("a prévia some sozinha sem jogo aberto", !sobre.IsVisible);

                    await Apertar("Teclado_padrao");
                    conferir("voltar ao padrão", teclas.Teclas.SequenceEqual(OpcoesTeclas.Padrao));

                    // modelos prontos e cada detalhe
                    var escolhidas = teclas.Teclas.ToList();
                    await Rolar("Teclado_modelo_0", "tela-6-modelos");
                    await Marcar("Teclado_modelo_1");
                    conferir("modelo Veloz aplicado sem mexer nas teclas", ModeloDeKeypad.Todos[1].Igual(teclas) && teclas.Teclas.SequenceEqual(escolhidas) && teclas.X == 1);
                    await Rolar("Teclado_modelo_0", "tela-7-veloz");
                    await Marcar("Teclado_modelo_2");
                    conferir("modelo Contorno aplicado", ModeloDeKeypad.Todos[2].Igual(teclas));
                    await Marcar("Teclado_mouse_2");
                    await Marcar("Teclado_estilo_3");
                    await Marcar("Teclado_lado_2");
                    await Marcar("Teclado_giro_2");
                    await Marcar("Teclado_cor_2");
                    await Marcar("Teclado_juntas_1");
                    conferir("juntar as teclas", teclas.Juntas);
                    conferir("cada detalhe muda sozinho", teclas is { Formato: FormaDoMouse.Ergonomico, Estilo: EstiloTeclas.Tatico, Lado: LadoDoMouse.Esquerda, Inclinacao: 2, Cor: "#1FA97A" });
                    conferir("nenhum modelo fica marcado numa mistura", !Tudo<RadioButton>(janela).Any(r => AutomationProperties.GetAutomationId(r).StartsWith("Teclado_modelo_") && r.IsChecked == true));
                    conferir("o visual fica salvo", Config.Carregar().Gravador.Teclado is { Formato: FormaDoMouse.Ergonomico, Estilo: EstiloTeclas.Tatico, Inclinacao: 2, Juntas: true });
                    await Rolar("Teclado_estilo_0", "tela-8-detalhes");
                    await Marcar("Teclado_modo_0");
                    conferir("desligar fecha as opções", teclas.Modo == ModoTeclas.Desligado && !Existe("Teclado_miniatura"));

                    // o gravador de verdade (processo à parte): trocar o keypad não pode religar
                    var onde2 = Path.Combine(pasta, "processo");
                    Directory.CreateDirectory(onde2);
                    foreach (var velho in Directory.GetFiles(onde2, "*.mp4")) File.Delete(velho);
                    Environment.SetEnvironmentVariable("FN_TELA_DE_TESTE", "1");
                    var opcoes = app.Config.Gravador;
                    (opcoes.Fonte, opcoes.Som, opcoes.Microfone, opcoes.Pasta, opcoes.Clipes) = (FonteVideo.Tela, OrigemSom.Nenhum, false, onde2, ModoClipes.Sempre);
                    opcoes.Teclado = new OpcoesTeclas { Modo = ModoTeclas.SoNoVideo };
                    var gravador = app.Gravador;
                    System.Diagnostics.Process? Filho() => (System.Diagnostics.Process?)typeof(ControleGravador)
                        .GetField("filho", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(gravador);
                    string? salvo = null;
                    gravador.Salvou += (caminho, clipe) => { if (!clipe) salvo = caminho; };
                    gravador.Aplicar();
                    gravador.Iniciar();
                    await Task.Delay(3500);
                    var antesDaTroca = Filho()?.Id;
                    (opcoes.Teclado.X, opcoes.Teclado.Y, opcoes.Teclado.Cor) = (1, 0, "#E5484D");
                    gravador.Aplicar();
                    await Task.Delay(2500);
                    gravador.Parar();
                    for (var i = 0; i < 75 && salvo is null; i++) await Task.Delay(200);
                    conferir("o processo do gravador é o mesmo depois da troca", antesDaTroca is not null && Filho()?.Id == antesDaTroca);
                    conferir("o gravador de verdade salvou", salvo is not null);
                    if (salvo is not null)
                    {
                        var (cedo, tarde) = (Quadro(salvo, 1.0), Quadro(salvo, 4.6));
                        var embaixo = new Rectangle(0, 700, 700, 380);
                        var emCima = new Rectangle(1100, 0, 820, 500);
                        var n = (Azuis(cedo, embaixo), Azuis(tarde, embaixo), Vermelhos(tarde, emCima));
                        anotar($"      processo: azul embaixo {n.Item1}, depois {n.Item2}, vermelho em cima {n.Item3}");
                        conferir("no vídeo do gravador de verdade o keypad muda de lugar e de cor", n.Item1 > 1500 && n.Item2 < 50 && n.Item3 > 1500);
                    }
                    var processo = Filho();
                    opcoes.Clipes = ModoClipes.Desligados;
                    gravador.Aplicar();
                    conferir("desligar os clipes fecha o gravador", processo is null || processo.WaitForExit(8000));
                    Environment.SetEnvironmentVariable("FN_TELA_DE_TESTE", null);
                    conferir("nenhum erro no registro", (File.Exists(registro) ? new FileInfo(registro).Length : 0) == antesDoErro);
                }
                catch (Exception e) { conferir("ERRO " + e, false); }
                app.Sair();
            },
        };
        app.InitializeComponent();
        app.Run();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Retangulo { public int Esquerda, Topo, Direita, Baixo; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr janela, out Retangulo area);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr janela, int indice);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr janela, out uint modo);

    private static void Desenhos(string pasta, Action<string, bool> conferir)
    {
        var casos = new (string Nome, OpcoesTeclas Opcoes, int[] Apertadas)[]
        {
            ("padrao", new OpcoesTeclas(), new[] { 'W', 0x10, 1 }.Select(c => (int)c).ToArray()),
            ("completo", new OpcoesTeclas
            {
                Cor = "#E5484D",
                Teclas = new[] { OpcoesTeclas.Mouse, OpcoesTeclas.Laterais }.Concat(Teclado.Conhecidas.Select(t => t.Codigo)).Concat(new[] { 0x26, 0x70, 'M' }).Select(c => (int)c).ToList(),
            }, new[] { 2, 5, 0x26, (int)'M', 0x20 }),
            ("so-mouse", new OpcoesTeclas { Teclas = new() { OpcoesTeclas.Mouse } }, new[] { 4 }),
            ("so-wasd", new OpcoesTeclas { Teclas = new() { 'W', 'A', 'S', 'D' } }, new[] { (int)'A' }),
            ("nada", new OpcoesTeclas { Teclas = new() }, Array.Empty<int>()),
        };
        foreach (var (nome, opcoes, apertadas) in casos)
        {
            DesenhoDasTeclas.Simuladas = new HashSet<int>();
            using var desenho = new DesenhoDasTeclas(opcoes, 1080);
            var antes = (byte[])desenho.Pontos.Clone();
            DesenhoDasTeclas.Simuladas = apertadas.ToHashSet();
            var mudou = desenho.Ler(true);
            conferir($"desenho '{nome}' {desenho.Largura}x{desenho.Altura}: apertar muda a imagem", mudou == apertadas.Length > 0 && antes.SequenceEqual(desenho.Pontos) == (apertadas.Length == 0));
            Salvar(desenho, Path.Combine(pasta, nome + ".png"));
            conferir($"desenho '{nome}': sem permissão, tudo solta", desenho.Ler(false) == apertadas.Length > 0 && antes.SequenceEqual(desenho.Pontos));

            using var opaco = new DesenhoDasTeclas(opcoes, 1080, opaco: true);
            using var forma = opaco.Forma();
            using var tintas = Graphics.FromImage(new Bitmap(1, 1));
            conferir($"desenho '{nome}': recorte da janela cobre as teclas", forma.IsEmpty(tintas) == (opcoes.Teclas.Count == 0));
        }
        using var pequeno = new DesenhoDasTeclas(new OpcoesTeclas { Tamanho = 75 }, 720);
        using var grande = new DesenhoDasTeclas(new OpcoesTeclas { Tamanho = 160 }, 1440);
        conferir($"tamanhos: {pequeno.Largura} < {grande.Largura}", pequeno.Largura < grande.Largura);
        var lugar = grande.Lugar(1, 1, 2560, 1440);
        conferir($"cabe na tela no canto: {lugar}", lugar.X + grande.Largura <= 2560 && lugar.Y + grande.Altura <= 1440);
    }

    private static void Salvar(DesenhoDasTeclas desenho, string caminho)
    {
        using var imagem = new Bitmap(desenho.Largura + 40, desenho.Altura + 40, PixelFormat.Format32bppPArgb);
        using var teclas = new Bitmap(desenho.Largura, desenho.Altura, PixelFormat.Format32bppPArgb);
        var travado = teclas.LockBits(new Rectangle(0, 0, teclas.Width, teclas.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        Marshal.Copy(desenho.Pontos, 0, travado.Scan0, desenho.Pontos.Length);
        teclas.UnlockBits(travado);
        using (var g = Graphics.FromImage(imagem))
        {
            using var fundo = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, imagem.Width, imagem.Height), Color.FromArgb(0x5C, 0x7F, 0x66), Color.FromArgb(0x24, 0x2E, 0x3C), 90f);
            g.FillRectangle(fundo, 0, 0, imagem.Width, imagem.Height);
            g.DrawImageUnscaled(teclas, 20, 20);
        }
        imagem.Save(caminho);
    }

    // Uma folha com os modelos prontos e outra com cada estilo em cada inclinação, para olhar.
    private static void Folhas(string pasta, Action<string, bool> conferir)
    {
        var apertadas = new[] { 1, (int)'W', 0x10, 6 };
        DesenhoDasTeclas.Simuladas = apertadas.ToHashSet();
        OpcoesTeclas Completa() => new()
        {
            Opacidade = 100, Teclas = new() { OpcoesTeclas.Mouse, OpcoesTeclas.Laterais, 'Q', 'W', 'E', 'A', 'S', 'D', 0x10, 0x11, 0x20 },
        };
        Folha(Path.Combine(pasta, "modelos.png"), 2, ModeloDeKeypad.Todos.Select(m =>
        {
            var o = Completa();
            m.Aplicar(o);
            return (m.Nome, o);
        }).ToList(), conferir);
        Folha(Path.Combine(pasta, "estilos.png"), 3, (from estilo in Enum.GetValues<EstiloTeclas>()
            from giro in new[] { 0, 1, 2 }
            let o = Completa()
            let __ = o.Juntas = giro == 1
            let _ = (o.Estilo, o.Inclinacao, o.Cor, o.Formato) = (estilo, giro, "#5B8DFF", (FormaDoMouse)giro)
            select ($"{estilo} {giro}", o)).ToList(), conferir);
        foreach (var lado in Enum.GetValues<LadoDoMouse>())
            foreach (var formato in Enum.GetValues<FormaDoMouse>())
                foreach (var giro in new[] { 0, 1, 2 })
                {
                    var o = Completa();
                    (o.Lado, o.Formato, o.Inclinacao, o.Juntas) = (lado, formato, giro, giro == 1);
                    using var d = new DesenhoDasTeclas(o, 1080);
                    // nada pode encostar na beirada: significaria desenho cortado
                    var cortado = false;
                    for (var x = 0; x < d.Largura; x++) cortado |= d.Pontos[x * 4 + 3] > 0 || d.Pontos[((d.Altura - 1) * d.Largura + x) * 4 + 3] > 0;
                    for (var y = 0; y < d.Altura; y++) cortado |= d.Pontos[y * d.Largura * 4 + 3] > 0 || d.Pontos[(y * d.Largura + d.Largura - 1) * 4 + 3] > 0;
                    if (cortado) conferir($"{lado}/{formato}/{giro}: desenho cortado na beirada", false);
                }
        conferir("todos os lados e formatos do mouse cabem na imagem", true);
    }

    private static void Folha(string caminho, int colunas, List<(string Nome, OpcoesTeclas Opcoes)> casos, Action<string, bool> conferir)
    {
        const int celula = 640, alturaCelula = 480;
        using var folha = new Bitmap(colunas * celula, (casos.Count + colunas - 1) / colunas * alturaCelula, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(folha))
        {
            g.Clear(Color.FromArgb(0x33, 0x45, 0x50));
            using var fonte = new System.Drawing.Font("Segoe UI", 18, System.Drawing.FontStyle.Bold);
            for (var i = 0; i < casos.Count; i++)
            {
                using var d = new DesenhoDasTeclas(casos[i].Opcoes, 1080);
                d.Ler(true);
                using var teclas = new Bitmap(d.Largura, d.Altura, PixelFormat.Format32bppPArgb);
                var travado = teclas.LockBits(new Rectangle(0, 0, d.Largura, d.Altura), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                Marshal.Copy(d.Pontos, 0, travado.Scan0, d.Pontos.Length);
                teclas.UnlockBits(travado);
                int x = i % colunas * celula, y = i / colunas * alturaCelula;
                g.DrawString(casos[i].Nome, fonte, Brushes.White, x + 12, y + 6);
                g.DrawImage(teclas, x + 12, y + 40, d.Largura, d.Altura);
                if (d.Largura > celula - 12 || d.Altura > alturaCelula - 40) conferir($"'{casos[i].Nome}' grande demais para a folha: {d.Largura}x{d.Altura}", false);
            }
        }
        folha.Save(caminho);
    }

    // Trocar o keypad no meio de uma gravação: ele muda de lugar no vídeo, sem religar o gravador.
    private static void Trocar(string pasta, Action<string, bool> conferir, Action<string> anotar)
    {
        var onde = Path.Combine(pasta, "troca");
        Directory.CreateDirectory(onde);
        foreach (var velho in Directory.GetFiles(onde, "*.mp4")) File.Delete(velho);
        Captura.TelaDeTeste = Cena;
        DesenhoDasTeclas.Simuladas = new HashSet<int> { 'W', 1 };

        var antes = new OpcoesTeclas { Modo = ModoTeclas.SoNoVideo };
        var depois = new OpcoesTeclas { Modo = ModoTeclas.SoNoVideo, X = 1, Y = 0, Cor = "#E5484D", Estilo = EstiloTeclas.Riscado, Inclinacao = 2 };
        string? salvo = null;
        using var pronto = new ManualResetEventSlim();
        var pedido = new Pedido
        {
            Opcoes = new OpcoesGravador
            {
                Fonte = FonteVideo.Tela, Altura = 1080, Fps = 60, Som = OrigemSom.Nenhum, Microfone = false, Pasta = onde,
                Clipes = ModoClipes.Desligados, Teclado = antes,
            },
        };
        var linha = new Thread(() =>
        {
            using var sessao = new Sessao(pedido, r =>
            {
                if (r.Tipo == "salvo") { salvo = r.Texto; pronto.Set(); }
                if (r.Tipo == "falha") pronto.Set();
            });
            Thread.Sleep(300);
            sessao.Iniciar("teste");
            Thread.Sleep(1500);
            sessao.MudarTeclado(depois);
            Thread.Sleep(1500);
            sessao.MudarTeclado(new OpcoesTeclas { Modo = ModoTeclas.Desligado });
            Thread.Sleep(1500);
            sessao.MudarTeclado(antes);
            Thread.Sleep(1500);
            sessao.Parar();
            pronto.Wait(15000);
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();

        conferir("gravação com troca salva", salvo is not null);
        if (salvo is null) return;
        var embaixo = new Rectangle(0, 700, 700, 380);
        var emCima = new Rectangle(1100, 0, 820, 500);
        var (a, b, c, d) = (Quadro(salvo, 0.9), Quadro(salvo, 2.4), Quadro(salvo, 3.9), Quadro(salvo, 5.4));
        b.Save(Path.Combine(pasta, "troca-2-em-cima.png"));
        var numeros = new[]
        {
            Azuis(a, embaixo), Azuis(b, embaixo), Vermelhos(b, emCima), Azuis(c, embaixo) + Vermelhos(c, emCima), Azuis(d, embaixo),
        };
        anotar("      troca: " + string.Join(", ", numeros));
        conferir("começa azul embaixo", numeros[0] > 1500);
        conferir("passa para cima, vermelho, e some de baixo", numeros[1] < 50 && numeros[2] > 1500);
        conferir("desligado no meio: some", numeros[3] < 50);
        conferir("ligado de novo: volta", numeros[4] > 1500);
    }

    private static int Vermelhos(Bitmap imagem, Rectangle area)
    {
        var quantos = 0;
        for (var y = area.Top; y < Math.Min(area.Bottom, imagem.Height); y++)
            for (var x = area.Left; x < Math.Min(area.Right, imagem.Width); x++)
            {
                var c = imagem.GetPixel(x, y);
                if (c.R > 180 && c.G < 120 && c.B < 120) quantos++;
            }
        return quantos;
    }

    public static void Inventar()
    {
        Captura.TelaDeTeste = Cena;
        DesenhoDasTeclas.Simuladas = new HashSet<int> { 'W', 1 };
    }

    // A tela inventada: um degradê parado, para qualquer mudança no vídeo só poder vir do keypad.
    private static byte[] Cena(int largura, int altura)
    {
        var dados = new byte[largura * altura * 4];
        for (var y = 0; y < altura; y++)
            for (var x = 0; x < largura; x++)
            {
                var i = (y * largura + x) * 4;
                dados[i] = (byte)(40 + x * 60 / largura); dados[i + 1] = (byte)(90 + y * 60 / altura); dados[i + 2] = 50; dados[i + 3] = 255;
            }
        return dados;
    }

    private static void Gravar(string pasta, OpcoesTeclas teclado, string nome, Action<string, bool> conferir, Action<string> anotar)
    {
        var onde = Path.Combine(pasta, nome);
        Directory.CreateDirectory(onde);
        foreach (var velho in Directory.GetFiles(onde, "*.mp4")) File.Delete(velho);
        Captura.TelaDeTeste = Cena;
        DesenhoDasTeclas.Simuladas = new HashSet<int>();

        var avisos = new List<string>();
        string? salvo = null;
        using var pronto = new ManualResetEventSlim();
        var pedido = new Pedido
        {
            Opcoes = new OpcoesGravador
            {
                Fonte = FonteVideo.Tela, Altura = 1080, Fps = 60, Som = OrigemSom.Nenhum, Microfone = false, Pasta = onde,
                Clipes = ModoClipes.Desligados, Teclado = teclado,
            },
        };
        // como no gravador de verdade, a sessão é criada fora da linha da janela
        var linha = new Thread(() =>
        {
            using var sessao = new Sessao(pedido, r =>
            {
                lock (avisos) avisos.Add(r.Tipo + " " + r.Texto);
                if (r.Tipo == "salvo") { salvo = r.Texto; pronto.Set(); }
                if (r.Tipo == "falha") pronto.Set();
            });
            Thread.Sleep(300);
            sessao.Iniciar("teste");
            Thread.Sleep(1500);
            DesenhoDasTeclas.Simuladas = new HashSet<int> { 'W', 1 };
            Thread.Sleep(1500);
            DesenhoDasTeclas.Simuladas = new HashSet<int> { 0x20 };
            Thread.Sleep(1500);
            DesenhoDasTeclas.Simuladas = new HashSet<int>();
            Thread.Sleep(1000);
            sessao.Parar();
            pronto.Wait(15000);
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();

        conferir($"gravação '{nome}' salva, sem falha", salvo is not null && !avisos.Any(a => a.StartsWith("falha")));
        foreach (var a in avisos) anotar("      " + a);
        if (salvo is null) return;

        // onde cada tecla fica no vídeo
        using var desenho = new DesenhoDasTeclas(teclado, 1080);
        var (x, y) = desenho.Lugar(teclado.X, teclado.Y, 1920, 1080);
        var antes = Quadro(salvo, 0.8);
        var comW = Quadro(salvo, 2.6);
        var comEspaco = Quadro(salvo, 4.1);
        var depois = Quadro(salvo, 5.3);
        antes.Save(Path.Combine(pasta, nome + "-1-solto.png"));
        comW.Save(Path.Combine(pasta, nome + "-2-w-e-clique.png"));
        comEspaco.Save(Path.Combine(pasta, nome + "-3-espaco.png"));

        var area = new Rectangle(x, y, desenho.Largura, desenho.Altura);
        var azuisAntes = Azuis(antes, area);
        var azuisW = Azuis(comW, area);
        var azuisEspaco = Azuis(comEspaco, area);
        var azuisDepois = Azuis(depois, area);
        var fora = Azuis(comW, new Rectangle(700, 400, 400, 200));
        anotar($"      pontos azuis: solto {azuisAntes}, W+clique {azuisW}, espaço {azuisEspaco}, depois {azuisDepois}, meio da tela {fora}");
        if (teclado.Modo == ModoTeclas.Desligado)
            conferir("keypad desligado: nada aparece no vídeo", azuisW == 0 && azuisEspaco == 0);
        else
        {
            conferir($"'{nome}': solto sem azul, W+clique e espaço acendem", azuisAntes < 50 && azuisW > 1500 && azuisEspaco > 1500 && azuisDepois < 50);
            conferir($"'{nome}': o resto da imagem não muda", fora == 0);
        }
    }

    private static int Azuis(Bitmap imagem, Rectangle area)
    {
        var quantos = 0;
        for (var y = area.Top; y < Math.Min(area.Bottom, imagem.Height); y += 1)
            for (var x = area.Left; x < Math.Min(area.Right, imagem.Width); x += 1)
            {
                var c = imagem.GetPixel(x, y);
                if (Math.Abs(c.R - Azul.R) < 45 && Math.Abs(c.G - Azul.G) < 45 && c.B > 200) quantos++;
            }
        return quantos;
    }

    private static Bitmap Quadro(string caminho, double segundo)
    {
        MediaFactory.MFStartup(true);
        using var atributos = MediaFactory.MFCreateAttributes(1);
        atributos.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
        using var leitor = MediaFactory.MFCreateSourceReaderFromURL(caminho, atributos);
        using (var tipo = MediaFactory.MFCreateMediaType())
        {
            tipo.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            tipo.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
            leitor.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, tipo);
        }
        using var atual = leitor.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
        var tamanho = atual.GetUInt64(MediaTypeAttributeKeys.FrameSize);
        var (largura, altura) = ((int)(tamanho >> 32), (int)tamanho);
        Bitmap? ultimo = null;
        while (true)
        {
            using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out var tempo);
            if ((avisos & SourceReaderFlag.EndOfStream) != 0) return ultimo ?? new Bitmap(largura, altura);
            if (amostra is null || tempo < (long)(segundo * Relogio.Segundo) - 10_000) continue;
            using var junto = amostra.ConvertToContiguousBuffer();
            junto.Lock(out var ponteiro, out _, out _);
            var pontos = new byte[largura * altura * 4];
            Marshal.Copy(ponteiro, pontos, 0, pontos.Length);
            junto.Unlock();
            ultimo = new Bitmap(largura, altura, PixelFormat.Format32bppRgb);
            var travado = ultimo.LockBits(new Rectangle(0, 0, largura, altura), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            Marshal.Copy(pontos, 0, travado.Scan0, pontos.Length);
            ultimo.UnlockBits(travado);
            return ultimo;
        }
    }
}
#endif
