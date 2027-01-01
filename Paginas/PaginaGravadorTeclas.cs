using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FreeNorth.Gravacao;
using FreeNorth.Interface;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

// O cartão "Keypad" do gravador: onde fica, tamanho, cor e quais teclas.
public sealed partial class PaginaGravador
{
    private const double MiniLargura = 384, MiniAltura = 216;      // a tela em miniatura, 16:9

    private static readonly (string Nome, string Cor)[] Cores =
    {
        ("Azul", "#5B8DFF"), ("Roxo", "#9B5CFF"), ("Verde", "#1FA97A"), ("Vermelho", "#E5484D"), ("Laranja", "#F08C2E"),
        ("Amarelo", "#B5B23C"), ("Branco", "#F2F4FA"),
    };

    private static readonly int[] Tamanhos = { 75, 100, 130, 160 };
    private static readonly int[] Opacidades = { 60, 80, 100 };

    private DesenhoDasTeclas? desenhoDasTeclas;
    private WriteableBitmap? quadroDasTeclas;
    private DispatcherTimer? leitorDeTeclas;
    private bool capturandoTecla;

    private OpcoesTeclas Keypad => Opcoes.Teclado;

    private UIElement Teclas()
    {
        var pilha = Ui.Pilha(
            Ui.Titulo(T("Keypad (teclas e mouse)")),
            Ui.Suave(T("Mostra o mouse e as teclas acendendo enquanto você joga. Só as teclas escolhidas são lidas, e nada do que você digita é guardado."), 12));
        var modo = Ui.Segmentos(new[] { T("Desligado"), T("Só no vídeo"), T("Na tela e no vídeo") }, (int)Keypad.Modo, i => Mudar(() => Keypad.Modo = (ModoTeclas)i));
        modo.Margin = new Thickness(0, 10, 0, 0);
        for (var i = 0; i < modo.Children.Count; i++) AutomationProperties.SetAutomationId(modo.Children[i], "Teclado_modo_" + i);
        pilha.Children.Add(modo);
        if (Keypad.Modo == ModoTeclas.Desligado) return Ui.Cartao(pilha);
        pilha.Children.Add(Ui.Suave(Keypad.Modo == ModoTeclas.SoNoVideo
            ? T("Nada aparece enquanto você joga: o keypad só está no vídeo gravado.")
            : T("Aparece por cima do jogo (o clique atravessa) e também no vídeo. Em tela cheia exclusiva o Windows não deixa desenhar por cima: use \"tela cheia sem borda\"."), 12));

        pilha.Children.Add(Ui.Linha(T("Modelos prontos"), T("Um clique troca o visual inteiro. Depois dá para mudar cada detalhe abaixo."), separar: false));
        var modelos = new WrapPanel();
        for (var i = 0; i < ModeloDeKeypad.Todos.Length; i++)
        {
            var modelo = ModeloDeKeypad.Todos[i];
            var amostra = new OpcoesTeclas { Teclas = new() { OpcoesTeclas.Mouse, 'Q', 'W', 'E', 'A', 'S', 'D', 0x10 }, Opacidade = 100 };
            modelo.Aplicar(amostra);
            modelos.Children.Add(Ladrilho("modeloDoKeypad", "Teclado_modelo_" + i, modelo.Nome, amostra, 190, 150, modelo.Igual(Keypad),
                () => Mudar(() => modelo.Aplicar(Keypad)), OpcoesTeclas.Mouse, 'W'));
        }
        pilha.Children.Add(modelos);

        // como fica, em tamanho de verdade: acende ao apertar
        desenhoDasTeclas?.Dispose();
        desenhoDasTeclas = new DesenhoDasTeclas(Keypad, 1080);
        quadroDasTeclas = new WriteableBitmap(desenhoDasTeclas.Largura, desenhoDasTeclas.Altura, 96, 96, PixelFormats.Pbgra32, null);
        PintarTeclas();
        var grande = new Image { Source = quadroDasTeclas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
        grande.MaxWidth = desenhoDasTeclas.Largura;
        var palco = new Border
        {
            Child = grande, CornerRadius = new CornerRadius(10), Padding = new Thickness(14),
            Background = new LinearGradientBrush(Color.FromRgb(0x2E, 0x45, 0x5C), Color.FromRgb(0x1B, 0x24, 0x30), 90),
        };
        palco.Margin = new Thickness(0, 6, 0, 0);
        var rotulo = Ui.Suave(T("Como fica (aperte as teclas para ver):"), 12);
        rotulo.Margin = new Thickness(0, 14, 0, 0);
        pilha.Children.Add(rotulo);
        pilha.Children.Add(palco);

        pilha.Children.Add(Ui.Linha(T("Onde fica"), T("Arraste o desenho na tela ao lado, ou escolha um canto."), Miniatura(), separar: false));
        var cantos = new[] { (T("Embaixo à esquerda"), 0.0, 1.0), (T("Embaixo no meio"), 0.5, 1.0), (T("Embaixo à direita"), 1.0, 1.0), (T("Em cima à esquerda"), 0.0, 0.0), (T("Em cima à direita"), 1.0, 0.0) };
        var canto = Ui.Segmentos(cantos.Select(c => c.Item1).ToArray(), Array.FindIndex(cantos, c => Math.Abs(c.Item2 - Keypad.X) < 0.01 && Math.Abs(c.Item3 - Keypad.Y) < 0.01),
            i => Mudar(() => (Keypad.X, Keypad.Y) = (cantos[i].Item2, cantos[i].Item3)));
        for (var i = 0; i < canto.Children.Count; i++) AutomationProperties.SetAutomationId(canto.Children[i], "Teclado_canto_" + i);
        canto.Margin = new Thickness(0, 4, 0, 6);
        pilha.Children.Add(canto);

        var estilo = Ui.Segmentos(new[] { T("Moderno"), T("Contorno"), T("Riscado"), T("Tático"), T("Retrô"), T("Veloz") }, (int)Keypad.Estilo, i => Mudar(() => Keypad.Estilo = (EstiloTeclas)i));
        for (var i = 0; i < estilo.Children.Count; i++) AutomationProperties.SetAutomationId(estilo.Children[i], "Teclado_estilo_" + i);
        pilha.Children.Add(Ui.Linha(T("Estilo das teclas"), T("Cada estilo tem a sua letra."), estilo));

        pilha.Children.Add(Ui.Linha(T("Formato do mouse"), null, separar: false));
        var mouses = new WrapPanel();
        var formatos = new[] { T("Clássico"), T("Gamer"), T("Ergonômico"), T("Só botões") };
        for (var i = 0; i < formatos.Length; i++)
        {
            var formato = (FormaDoMouse)i;
            var amostra = new OpcoesTeclas
            {
                Teclas = new() { OpcoesTeclas.Mouse, OpcoesTeclas.Laterais }, Formato = formato, Estilo = Keypad.Estilo, Cor = Keypad.Cor, Opacidade = 100,
            };
            mouses.Children.Add(Ladrilho("mouseDoKeypad", "Teclado_mouse_" + i, formatos[i], amostra, 110, 104, Keypad.Formato == formato,
                () => Mudar(() => Keypad.Formato = formato), OpcoesTeclas.Mouse));
        }
        pilha.Children.Add(mouses);

        var lado = Ui.Segmentos(new[] { T("À direita"), T("Em cima"), T("À esquerda") }, (int)Keypad.Lado, i => Mudar(() => Keypad.Lado = (LadoDoMouse)i));
        for (var i = 0; i < lado.Children.Count; i++) AutomationProperties.SetAutomationId(lado.Children[i], "Teclado_lado_" + i);
        pilha.Children.Add(Ui.Linha(T("Onde o mouse fica, junto das teclas"), null, lado));
        var giro = Ui.Segmentos(new[] { T("Reto"), T("Itálico"), T("Girado") }, Math.Clamp(Keypad.Inclinacao, 0, 2), i => Mudar(() => Keypad.Inclinacao = i));
        for (var i = 0; i < giro.Children.Count; i++) AutomationProperties.SetAutomationId(giro.Children[i], "Teclado_giro_" + i);
        pilha.Children.Add(Ui.Linha(T("Inclinação das teclas"), null, giro));
        var grade = Ui.Segmentos(new[] { T("Como no teclado"), T("Juntinhas") }, Keypad.Juntas ? 1 : 0, i => Mudar(() => Keypad.Juntas = i == 1));
        for (var i = 0; i < grade.Children.Count; i++) AutomationProperties.SetAutomationId(grade.Children[i], "Teclado_juntas_" + i);
        pilha.Children.Add(Ui.Linha(T("Arrumação das teclas"), T("Juntinhas: sem o desencontro das fileiras."), grade));

        pilha.Children.Add(Ui.Linha(T("Tamanho"), null, Ui.Segmentos(new[] { T("Pequeno"), T("Médio"), T("Grande"), T("Enorme") },
            Math.Max(0, Array.IndexOf(Tamanhos, Keypad.Tamanho)), i => Mudar(() => Keypad.Tamanho = Tamanhos[i]))));
        pilha.Children.Add(Ui.Linha(T("Transparência"), null, Ui.Segmentos(new[] { T("Bem leve"), T("Média"), T("Sólido") },
            Math.Max(0, Array.IndexOf(Opacidades, Keypad.Opacidade)), i => Mudar(() => Keypad.Opacidade = Opacidades[i]))));
        var cores = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < Cores.Length; i++)
        {
            var (nome, cor) = Cores[i];
            var bolinha = new RadioButton
            {
                GroupName = "corDoKeypad", ToolTip = T(nome), IsChecked = cor == Keypad.Cor,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(cor)),
            };
            bolinha.SetResourceReference(StyleProperty, "Amostra");
            bolinha.Checked += (_, _) => Mudar(() => Keypad.Cor = cor);
            AutomationProperties.SetAutomationId(bolinha, "Teclado_cor_" + i);
            AutomationProperties.SetName(bolinha, T(nome));
            cores.Children.Add(bolinha);
        }
        pilha.Children.Add(Ui.Linha(T("Cor da tecla apertada"), null, cores));

        pilha.Children.Add(Ui.Linha(T("Teclas que aparecem"), T("Clique para pôr ou tirar."), separar: false));
        pilha.Children.Add(Chips());

        var testar = Ui.Botao(T("Ver na tela por 8 segundos"), () => Aplicativo.TecladoNaTela.Previa(8), principal: false);
        AutomationProperties.SetAutomationId(testar, "Teclado_testar");
        testar.HorizontalAlignment = HorizontalAlignment.Left;
        testar.Margin = new Thickness(0, 12, 0, 0);
        pilha.Children.Add(testar);

        LerTeclasAoVivo(grande);
        return Ui.Cartao(pilha);
    }

    // um quadro clicável com o desenho e o nome
    private RadioButton Ladrilho(string grupo, string id, string nome, OpcoesTeclas amostra, double largura, double altura, bool marcado, Action escolher, params int[] apertadas)
    {
        using var desenho = new DesenhoDasTeclas(amostra, 720);
        desenho.Marcar(apertadas);
        var imagem = new Image
        {
            Source = BitmapSource.Create(desenho.Largura, desenho.Altura, 96, 96, PixelFormats.Pbgra32, null, desenho.Pontos, desenho.Largura * 4),
            Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
        };
        var palco = new Border
        {
            Width = largura, Height = altura, CornerRadius = new CornerRadius(8), Padding = new Thickness(6), Child = imagem,
            Background = new LinearGradientBrush(Color.FromRgb(0x2E, 0x45, 0x5C), Color.FromRgb(0x1B, 0x24, 0x30), 90),
        };
        var rotulo = Ui.Texto(nome, 12);
        rotulo.HorizontalAlignment = HorizontalAlignment.Center;
        rotulo.Margin = new Thickness(0, 6, 0, 0);
        var botao = new RadioButton { Content = Ui.Pilha(palco, rotulo), GroupName = grupo, IsChecked = marcado, Margin = new Thickness(0, 6, 10, 4) };
        botao.SetResourceReference(StyleProperty, "Ladrilho");
        botao.Checked += (_, _) => escolher();
        AutomationProperties.SetAutomationId(botao, id);
        AutomationProperties.SetName(botao, nome);
        return botao;
    }

    private void PintarTeclas() => quadroDasTeclas!.WritePixels(new Int32Rect(0, 0, desenhoDasTeclas!.Largura, desenhoDasTeclas.Altura),
        desenhoDasTeclas.Pontos, desenhoDasTeclas.Largura * 4, 0);

    // só enquanto o desenho está na frente da pessoa
    private void LerTeclasAoVivo(FrameworkElement onde)
    {
        leitorDeTeclas?.Stop();
        var leitor = leitorDeTeclas = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        leitor.Tick += (_, _) =>
        {
            if (desenhoDasTeclas?.Ler(Janela.IsActive) == true) PintarTeclas();
        };
        onde.Loaded += (_, _) => leitor.Start();
        onde.Unloaded += (_, _) => leitor.Stop();
        onde.IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue) leitor.Start();
            else leitor.Stop();
        };
    }

    // A tela em miniatura: arrasta o desenho para onde quiser.
    private FrameworkElement Miniatura()
    {
        const double escala = MiniLargura / 1920;
        var desenho = new Image
        {
            Source = quadroDasTeclas, Width = desenhoDasTeclas!.Largura * escala, Height = desenhoDasTeclas.Altura * escala, Stretch = Stretch.Fill,
        };
        var tela = new Canvas
        {
            Width = MiniLargura, Height = MiniAltura, ClipToBounds = true, Cursor = Cursors.Hand,
            Background = new LinearGradientBrush(Color.FromRgb(0x2E, 0x45, 0x5C), Color.FromRgb(0x14, 0x1B, 0x24), 90),
        };
        tela.Children.Add(desenho);
        const double folga = MiniAltura / 40;
        double livreX = Math.Max(1, MiniLargura - desenho.Width - 2 * folga), livreY = Math.Max(1, MiniAltura - desenho.Height - 2 * folga);
        void Por()
        {
            Canvas.SetLeft(desenho, folga + livreX * Keypad.X);
            Canvas.SetTop(desenho, folga + livreY * Keypad.Y);
        }
        Por();

        void Arrastar(Point p)
        {
            Keypad.X = Math.Round(Math.Clamp((p.X - desenho.Width / 2 - folga) / livreX, 0, 1), 3);
            Keypad.Y = Math.Round(Math.Clamp((p.Y - desenho.Height / 2 - folga) / livreY, 0, 1), 3);
            Por();
        }
        tela.MouseLeftButtonDown += (_, e) =>
        {
            tela.CaptureMouse();
            Arrastar(e.GetPosition(tela));
        };
        tela.MouseMove += (_, e) =>
        {
            if (tela.IsMouseCaptured) Arrastar(e.GetPosition(tela));
        };
        // o gravador só é avisado quando solta
        tela.MouseLeftButtonUp += (_, _) =>
        {
            if (!tela.IsMouseCaptured) return;
            tela.ReleaseMouseCapture();
            Mudar(() => { });
        };
        AutomationProperties.SetAutomationId(tela, "Teclado_miniatura");

        return new Border { Child = tela, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(0) };
    }

    private UIElement Chips()
    {
        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        // o mouse, os botões laterais, o teclado e as que a pessoa acrescentou
        var todas = new[] { OpcoesTeclas.Mouse, OpcoesTeclas.Laterais }
            .Concat(Teclado.Conhecidas.Select(t => t.Codigo))
            .Concat(Keypad.Teclas)
            .Distinct();
        foreach (var codigo in todas)
        {
            var ligada = Keypad.Teclas.Contains(codigo);
            var chip = Ui.Botao(Teclado.Nome(codigo), () => Mudar(() =>
            {
                if (!Keypad.Teclas.Remove(codigo)) Keypad.Teclas.Add(codigo);
            }), principal: ligada);
            chip.Padding = new Thickness(11, 5, 11, 5);
            chip.MinWidth = 38;
            chip.Margin = new Thickness(0, 0, 6, 6);
            AutomationProperties.SetAutomationId(chip, "Teclado_tecla_" + codigo);
            chips.Children.Add(chip);
        }

        var outra = Ui.Botao(T("+ Outra tecla"), () => { }, principal: false);
        var padrao = Ui.Botao(T("Voltar ao padrão"), () => Mudar(() => Keypad.Teclas = new List<int>(OpcoesTeclas.Padrao)), principal: false);
        AutomationProperties.SetAutomationId(outra, "Teclado_outra");
        AutomationProperties.SetAutomationId(padrao, "Teclado_padrao");
        outra.Click += (_, _) =>
        {
            capturandoTecla = true;
            outra.Content = T("Aperte a tecla... (Esc cancela)");
            outra.Focus();
        };
        outra.PreviewKeyDown += (_, e) =>
        {
            if (!capturandoTecla) return;
            e.Handled = true;
            capturandoTecla = false;
            var tecla = e.Key == Key.System ? e.SystemKey : e.Key;
            // os dois Shift, Ctrl e Alt contam como um
            var codigo = tecla switch
            {
                Key.LeftShift or Key.RightShift => 0x10,
                Key.LeftCtrl or Key.RightCtrl => 0x11,
                Key.LeftAlt or Key.RightAlt => 0x12,
                Key.Escape => 0,
                _ => KeyInterop.VirtualKeyFromKey(tecla),
            };
            if (codigo > 0 && !Keypad.Teclas.Contains(codigo)) Mudar(() => Keypad.Teclas.Add(codigo));
            else Dispatcher.BeginInvoke(AoMostrar);
        };
        foreach (var botao in new[] { outra, padrao })
        {
            botao.Padding = new Thickness(11, 5, 11, 5);
            botao.Margin = new Thickness(0, 0, 6, 6);
            chips.Children.Add(botao);
        }
        return chips;
    }
}
