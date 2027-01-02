using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FreeNorth.Gravacao;
using static FreeNorth.Nucleo.Idioma;
using FreeNorth.Nucleo;

namespace FreeNorth.Interface;

// A linha do tempo, como num editor de vídeo: régua, quadros, uma faixa de som por programa e a agulha.
// Arrastar procura no vídeo; clicar escolhe a faixa (Ctrl junta várias); o botão direito abre as opções;
// puxar as pontas de um trecho apara.
internal sealed class LinhaDoTempo : Grid, IDisposable
{
    private const double Regua = 24, AlturaVideo = 56, Vao = 6, Folga = 4, Visao = 10, Lado = 142, Pega = 11, MenorJanela = 4;
    private const double OndasAte = 20 * 60;      // vídeos mais longos ficam sem ondas: ler o som inteiro pesaria no disco
    private double Celula => AlturaVideo * (dados is { Altura: > 0 } d ? (double)d.Largura / d.Altura : 16.0 / 9);

    private enum Modo { Nada, Apertado, Agulha, Pega, Visao }

    private readonly Folha folha;
    private readonly StackPanel nomes = new() { Width = Lado };
    private readonly Canvas frente = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Grid agulha = new() { Width = 13, Visibility = Visibility.Collapsed };
    private readonly Rectangle sombra = new() { Width = 1, Opacity = 0.35, Visibility = Visibility.Collapsed };
    private readonly Border balao = new() { CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
    private readonly TextBlock hora = new() { FontSize = 11 };

    private Cortes? cortes;
    private DadosDoVideo? dados;
    private Miniaturas? miniaturas;
    private Ondas? ondas;
    private double total, de, ate, em;
    private Modo modo;
    private Point apertou;
    private double bordaNoComeco, borda;
    private bool pontaDoComeco, soltando;
    public const int FaixaDoVideo = -1;
    private readonly HashSet<int> escolhidas = new();     // o vídeo e/ou as trilhas de som (pelo índice)

    public IReadOnlyCollection<int> Escolhidas => escolhidas;

    public event Action<double, bool>? Buscar;        // segundos, aproximado (enquanto arrasta)
    public event Action? ComecouArrasto, SoltouArrasto;
    public event Action<double>? PedirMenu;

    public LinhaDoTempo()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        folha = new Folha(this) { Cursor = Cursors.Hand };
        AutomationProperties.SetAutomationId(folha, "Linha_do_tempo");

        var linha = new Rectangle { Width = 2, HorizontalAlignment = HorizontalAlignment.Center };
        linha.SetResourceReference(Shape.FillProperty, "Texto");
        var cabeca = new Border { Width = 13, Height = 15, CornerRadius = new CornerRadius(3, 3, 7, 7), VerticalAlignment = VerticalAlignment.Top };
        cabeca.SetResourceReference(Border.BackgroundProperty, "Texto");
        agulha.Children.Add(linha);
        agulha.Children.Add(cabeca);
        sombra.SetResourceReference(Shape.FillProperty, "Texto");
        hora.SetResourceReference(TextBlock.ForegroundProperty, "Texto");
        balao.SetResourceReference(Border.BackgroundProperty, "Caixa");
        balao.SetResourceReference(Border.BorderBrushProperty, "Borda");
        balao.Child = hora;
        frente.Children.Add(sombra);
        frente.Children.Add(agulha);
        frente.Children.Add(balao);

        SetColumn(folha, 1);
        SetColumn(frente, 1);
        Children.Add(nomes);
        Children.Add(folha);
        Children.Add(frente);

        folha.SizeChanged += (_, _) => Redesenhar();
        folha.MouseLeftButtonDown += (_, e) => { folha.CaptureMouse(); Apertar(e.GetPosition(folha)); };
        folha.MouseMove += (_, e) => Mover(e.GetPosition(folha));
        folha.MouseLeftButtonUp += (_, e) =>
        {
            var onde = e.GetPosition(folha);
            soltando = true;
            folha.ReleaseMouseCapture();     // antes de abrir o menu, que precisa do mouse
            soltando = false;
            Soltar(onde);
        };
        folha.LostMouseCapture += (_, _) => { if (!soltando && modo != Modo.Nada) Soltar(Mouse.GetPosition(folha)); };
        folha.MouseRightButtonUp += (_, e) => BotaoDireito(e.GetPosition(folha));
        folha.MouseLeave += (_, _) => EsconderSombra();
        MouseWheel += (_, e) =>
        {
            var x = e.GetPosition(folha).X;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) Deslocar(-Math.Sign(e.Delta) * (ate - de) * 0.15);
            else Aproximar(e.Delta > 0 ? 0.8 : 1.25, T(x));
            e.Handled = true;
        };
        MontarNomes();
    }

    // ---- o que o player informa ----

    public double Total
    {
        get => total;
        set
        {
            if (value <= 0 || Math.Abs(value - total) < 0.001) return;
            total = value;
            (de, ate) = (0, value);
            Redesenhar();
        }
    }

    public void Preparar(DadosDoVideo dados, Cortes cortes, string caminho)
    {
        (this.dados, this.cortes) = (dados, cortes);
        miniaturas = new Miniaturas(caminho, Par(90.0 * dados.Largura / dados.Altura), 90, naPlaca: false, guardar: 400);
        miniaturas.Chegou += folha.InvalidateVisual;
        if (dados.Trilhas.Count > 0 && dados.Segundos <= OndasAte)
        {
            ondas = new Ondas(caminho, dados.Trilhas.Select(t => t.Indice).ToList(), dados.Segundos);
            ondas.Chegou += folha.InvalidateVisual;
        }
        Total = dados.Segundos;
        MontarNomes();
        Redesenhar();
    }

    // Onde a agulha está.
    public double Em
    {
        get => em;
        set
        {
            em = Math.Clamp(value, 0, Math.Max(0, total));
            PorAgulha();
        }
    }

    // Tocando com zoom: a janela anda junto com a agulha.
    public void Acompanhar()
    {
        if (modo == Modo.Nada && (em > ate || em < de)) Deslocar(em - de - (ate - de) * 0.05);
    }

    internal int MiniaturasProntas => miniaturas?.Prontas ?? 0;
    internal bool OndasProntas => ondas?.Pronta == true;

    public void Redesenhar()
    {
        Height = Regua + AlturaVideo + Vao + Lanes * (AlturaSom + Folga) + Visao;
        folha.InvalidateVisual();
        PorAgulha();
    }

    public void Dispose()
    {
        miniaturas?.Dispose();
        ondas?.Dispose();
    }

    internal static int Par(double n) => Math.Max(2, (int)n & ~1);

    // ---- nomes das faixas, à esquerda ----

    private int Lanes => dados?.Trilhas.Count ?? 0;
    private double AlturaSom => Lanes > 4 ? 20 : 30;     // muitos programas: faixas finas, para o vídeo não encolher

    public void MontarNomes()
    {
        nomes.Children.Clear();
        nomes.Children.Add(new Border { Height = Regua });
        var video = Cabecalho("\uE714", Idioma.T("Vídeo"));
        video.Height = AlturaVideo;
        video.Margin = new Thickness(10, 0, 0, Vao);
        nomes.Children.Add(video);
        if (dados is null || cortes is null) return;

        foreach (var (indice, original) in dados.Trilhas)
        {
            var nome = Tentar(original);
            var mudo = cortes.Mudas.Contains(indice);
            var botao = new Button
            {
                Content = Cabecalho(mudo ? "\uE74F" : "\uE767", nome), Height = AlturaSom, Margin = new Thickness(0, 0, 8, Folga),
                Padding = new Thickness(10, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
                FontSize = Lanes > 4 ? 10.5 : 12, Opacity = mudo ? 0.55 : 1,
            };
            botao.SetResourceReference(StyleProperty, "BotaoBarra");
            botao.Click += (_, _) => cortes.Mutar(indice);
            botao.ToolTip = mudo ? F($"{nome} está fora do vídeo novo. Clique para voltar.")
                : dados.Separado ? F($"Clique para tirar o som de {nome} do vídeo novo.")
                : Idioma.T("Clique para tirar o som do vídeo novo. Para mutar um programa só, ligue \"Separar o som por programa\" no gravador (vale para as próximas gravações).");
            AutomationProperties.SetAutomationId(botao, "Edicao_som_" + indice);
            if (escolhidas.Contains(indice)) botao.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Realce");
            botao.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (!escolhidas.Contains(indice)) Escolher(indice, false);
                PedirMenu?.Invoke(em);
            };
            nomes.Children.Add(botao);
        }
    }

    private static FrameworkElement Cabecalho(string icone, string nome)
    {
        var desenho = new TextBlock { Text = icone, Width = 20, VerticalAlignment = VerticalAlignment.Center };
        desenho.SetResourceReference(TextBlock.FontFamilyProperty, "Icones");
        desenho.SetResourceReference(TextBlock.ForegroundProperty, "TextoSuave");
        var texto = new TextBlock
        {
            Text = nome, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Lado - 48, VerticalAlignment = VerticalAlignment.Center,
        };
        var linha = new StackPanel { Orientation = Orientation.Horizontal };
        linha.Children.Add(desenho);
        linha.Children.Add(texto);
        return linha;
    }

    // ---- contas de posição ----

    private double Largura => Math.Max(1, folha.ActualWidth);
    internal double X(double t) => (t - de) / Math.Max(0.001, ate - de) * Largura;
    internal double T(double x) => Math.Clamp(de + x / Largura * (ate - de), 0, total);
    internal double MeioDoVideo => Regua + AlturaVideo / 2;
    internal double MeioDaFaixa(int i) => Regua + AlturaVideo + Vao + i * (AlturaSom + Folga) + AlturaSom / 2;
    private bool ComZoom => ate - de < total - 0.01;

    private void PorAgulha()
    {
        var x = X(em);
        agulha.Visibility = total > 0 && x >= -1 && x <= Largura + 1 ? Visibility.Visible : Visibility.Collapsed;
        agulha.Height = Math.Max(0, Height - Visao - 6);
        Canvas.SetTop(agulha, 6);
        Canvas.SetLeft(agulha, x - 6.5);
    }

    public void Aproximar(double fator, double emTorno)
    {
        if (total <= 0) return;
        var janela = Math.Clamp((ate - de) * fator, Math.Min(MenorJanela, total), total);
        var onde = (emTorno - de) / Math.Max(0.001, ate - de);
        de = Math.Clamp(emTorno - janela * onde, 0, total - janela);
        ate = de + janela;
        Redesenhar();
    }

    // O vídeo inteiro na tela de novo.
    public void Ajustar() => Aproximar(double.MaxValue, 0);

    private void Deslocar(double segundos)
    {
        var janela = ate - de;
        de = Math.Clamp(de + segundos, 0, Math.Max(0, total - janela));
        ate = de + janela;
        Redesenhar();
    }

    // ---- mouse ----

    // A ponta de um trecho que fica, debaixo do mouse (só na faixa do vídeo).
    private (double Borda, bool Comeco)? PontaEm(Point p)
    {
        if (cortes is null || p.Y < Regua || p.Y > Regua + AlturaVideo) return null;
        foreach (var trecho in cortes.Trechos())
        {
            var (a, b) = (X(trecho.Inicio), X(trecho.Fim));
            if (p.X >= a - 3 && p.X <= a + Pega) return (trecho.Inicio, true);
            if (p.X <= b + 3 && p.X >= b - Pega) return (trecho.Fim, false);
        }
        return null;
    }

    internal void Apertar(Point p)
    {
        if (total <= 0) return;
        apertou = p;
        if (ComZoom && p.Y >= Height - Visao)
        {
            modo = Modo.Visao;
            Mover(p);
        }
        else if (PontaEm(p) is { } ponta)
        {
            modo = Modo.Pega;
            (bordaNoComeco, pontaDoComeco) = (ponta.Borda, ponta.Comeco);
            borda = bordaNoComeco;
            cortes!.ComecarArrasto();
            ComecouArrasto?.Invoke();
        }
        else if (p.Y < Regua)
        {
            modo = Modo.Agulha;
            ComecouArrasto?.Invoke();
            Buscar?.Invoke(T(p.X), true);
        }
        else modo = Modo.Apertado;      // clique ou arrasto: o movimento decide
    }

    internal void Mover(Point p)
    {
        if (modo == Modo.Apertado && (Math.Abs(p.X - apertou.X) > 4 || Math.Abs(p.Y - apertou.Y) > 4))
        {
            modo = Modo.Agulha;
            ComecouArrasto?.Invoke();
        }
        switch (modo)
        {
            case Modo.Agulha:
                Buscar?.Invoke(T(p.X), true);
                break;
            case Modo.Pega:
                var novo = cortes!.Arrastar(bordaNoComeco, pontaDoComeco, T(p.X));
                if (novo == borda) break;
                borda = novo;
                Buscar?.Invoke(borda, true);
                break;
            case Modo.Visao:
                var janela = ate - de;
                Deslocar(p.X / Largura * total - janela / 2 - de);
                break;
            default:
                folha.Cursor = PontaEm(p) is null ? Cursors.Hand : Cursors.SizeWE;
                break;
        }
        Pairar(p);
    }

    internal void Soltar(Point p)
    {
        var era = modo;
        modo = Modo.Nada;
        switch (era)
        {
            case Modo.Apertado:
                Clique(p);
                break;
            case Modo.Agulha:
                Buscar?.Invoke(T(p.X), false);
                SoltouArrasto?.Invoke();
                break;
            case Modo.Pega:
                cortes!.TerminarArrasto();
                Buscar?.Invoke(borda, false);
                SoltouArrasto?.Invoke();
                if (Math.Abs(p.X - apertou.X) <= 4) Escolher(FaixaDoVideo, false);     // só clicou na ponta
                break;
        }
    }

    // Em qual faixa está esta altura: o vídeo, uma trilha de som ou nenhuma (régua).
    private int? FaixaEm(double y)
    {
        if (y >= Regua && y < Regua + AlturaVideo + Vao / 2) return FaixaDoVideo;
        var i = (int)Math.Floor((y - Regua - AlturaVideo - Vao + Folga / 2) / (AlturaSom + Folga));
        return y >= Regua + AlturaVideo && i >= 0 && i < Lanes ? dados!.Trilhas[i].Indice : null;
    }

    private void Escolher(int? faixa, bool junto)
    {
        if (!junto) escolhidas.Clear();
        if (faixa is { } f && !escolhidas.Add(f)) escolhidas.Remove(f);
        MontarNomes();
        folha.InvalidateVisual();
    }

    // Botão esquerdo: escolhe a faixa e leva a agulha até ali.
    private void Clique(Point p)
    {
        var junto = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        Escolher(FaixaEm(p.Y), junto);
        if (!junto) Buscar?.Invoke(T(p.X), false);
    }

    // Botão direito: as opções do que está escolhido (ou da faixa clicada, se ela estava fora).
    internal void BotaoDireito(Point p)
    {
        if (total <= 0) return;
        if (FaixaEm(p.Y) is { } faixa && !escolhidas.Contains(faixa)) Escolher(faixa, false);
        var t = T(p.X);
        Buscar?.Invoke(cortes?.Encaixar(t) ?? t, false);     // mostra o quadro onde o corte cairia
        EsconderSombra();
        PedirMenu?.Invoke(t);
    }

    private void EsconderSombra() => sombra.Visibility = balao.Visibility = Visibility.Collapsed;

    // O tempo debaixo do mouse.
    private void Pairar(Point p)
    {
        if (total <= 0 || p.X < 0 || p.X > Largura) return;
        sombra.Visibility = balao.Visibility = Visibility.Visible;
        sombra.Height = Math.Max(0, Height - Visao - Regua);
        Canvas.SetTop(sombra, Regua);
        Canvas.SetLeft(sombra, p.X);
        var t = modo == Modo.Pega ? borda : T(p.X);
        hora.Text = Tocador.Cronometro(t);
        Canvas.SetLeft(balao, Math.Clamp(p.X - 27, 0, Math.Max(0, Largura - 56)));
        Canvas.SetTop(balao, 1);
    }

    // ---- desenho ----

    private static readonly Brush Fundo = Fixo(0xFF, 0x16, 0x1C, 0x2F), Fresta = Fixo(0xFF, 0x09, 0x0D, 0x18),
        Apagado = Fixo(0xDC, 0x09, 0x0D, 0x18), Vazio = Fixo(0x0C, 0xFF, 0xFF, 0xFF), SemSom = Fixo(0x14, 0xFF, 0xFF, 0xFF),
        OndaMuda = Fixo(0x66, 0xA3, 0xAF, 0xCC), OndaFora = Fixo(0x2E, 0xA3, 0xAF, 0xCC);
    private static readonly Pen Risco = Fixa(new Pen(Fixo(0x1F, 0xFF, 0xFF, 0xFF), 1));
    private static readonly Pen Marca = Fixa(new Pen(Brushes.White, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

    private static Brush Fixo(byte a, byte r, byte g, byte b)
    {
        var pincel = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        pincel.Freeze();
        return pincel;
    }

    private static Pen Fixa(Pen caneta)
    {
        caneta.Freeze();
        return caneta;
    }

    private Brush Recurso(string nome) => (Brush)FindResource(nome);

    private FormattedText Letras(string texto, Brush cor) => new(texto, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), 10.5, cor, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void Desenhar(DrawingContext d)
    {
        var largura = Largura;
        d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, largura, Math.Max(0, Height)));
        if (total <= 0) return;
        var trechos = cortes?.Trechos() ?? new List<Trecho> { new(0, total) };

        DesenharRegua(d, largura);
        DesenharVideo(d, largura, trechos);
        for (var i = 0; i < Lanes; i++) DesenharSom(d, largura, trechos, i);

        // com zoom: onde esta janela está no vídeo inteiro
        if (!ComZoom) return;
        var baixo = Height - Visao + 4;
        d.DrawRoundedRectangle(Vazio, null, new Rect(0, baixo, largura, 5), 2.5, 2.5);
        d.DrawRoundedRectangle(Recurso("TextoSuave"), null,
            new Rect(de / total * largura, baixo, Math.Max(10, (ate - de) / total * largura), 5), 2.5, 2.5);
    }

    private void DesenharRegua(DrawingContext d, double largura)
    {
        var suave = Recurso("TextoSuave");
        var passo = new double[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600 }
            .FirstOrDefault(s => s / (ate - de) * largura >= 72, 3600);
        var miudo = passo / 5;
        for (var n = (long)Math.Ceiling(de / miudo - 0.001); n * miudo <= ate + 0.001; n++)
        {
            var x = X(n * miudo);
            var grande = n % 5 == 0;
            d.DrawRectangle(grande ? suave : OndaFora, null, new Rect(x, Regua - (grande ? 8 : 5), 1, grande ? 6 : 3));
            if (!grande) continue;
            var letras = Letras(Tocador.Hora(n * miudo), suave);
            if (x + 4 + letras.Width <= largura) d.DrawText(letras, new Point(x + 4, 3));
        }
    }

    private void DesenharVideo(DrawingContext d, double largura, List<Trecho> trechos)
    {
        var faixa = new Rect(0, Regua, largura, AlturaVideo);
        d.PushClip(new RectangleGeometry(faixa, 8, 8));
        d.DrawRectangle(Fundo, null, faixa);
        if (miniaturas is not null && dados is not null)
        {
            var pedir = new List<double>();
            for (var x = 0.0; x < largura; x += Celula)
            {
                var chave = ChaveAte(T(x + Celula / 2));
                pedir.Add(chave);
                if (miniaturas.Perto(chave) is { } imagem) d.DrawImage(imagem, new Rect(x, Regua, Celula, AlturaVideo));
            }
            miniaturas.Pedir(pedir);
        }
        if (cortes is not null)
        {
            var anteriorFica = false;
            foreach (var pedaco in cortes.Pedacos)
            {
                var caixa = Pedaco(pedaco.Inicio, pedaco.Fim, Regua, AlturaVideo);
                if (!pedaco.Fica && caixa.Width > 0)
                {
                    d.DrawRectangle(Apagado, null, caixa);
                    d.PushClip(new RectangleGeometry(caixa));
                    for (var x = caixa.X - caixa.Height; x < caixa.Right; x += 12)
                        d.DrawLine(Risco, new Point(x, caixa.Bottom), new Point(x + caixa.Height, caixa.Y));
                    d.Pop();
                    var letras = Letras(Idioma.T("apagado"), Recurso("TextoSuave"));      // aqui "T" é outra coisa
                    if (caixa.Width > letras.Width + 24)
                    {
                        var meio = new Point(caixa.X + (caixa.Width - letras.Width) / 2, caixa.Y + (caixa.Height - letras.Height) / 2);
                        d.DrawRoundedRectangle(Fresta, null, new Rect(meio.X - 8, meio.Y - 2, letras.Width + 16, letras.Height + 4), 4, 4);
                        d.DrawText(letras, meio);
                    }
                }
                else if (pedaco.Fica && anteriorFica)       // um corte entre dois pedaços que ficam: parecem dois clipes
                    d.DrawRectangle(Fresta, null, new Rect(X(pedaco.Inicio) - 1.5, Regua, 3, AlturaVideo));
                anteriorFica = pedaco.Fica;
            }
        }
        d.Pop();
        if (cortes is null) return;

        // a moldura de cada trecho, com as pontas que dá para puxar
        var destaque = Recurso("Destaque");
        var moldura = new Pen(escolhidas.Contains(FaixaDoVideo) ? Recurso("Texto") : destaque, 2);
        d.PushClip(new RectangleGeometry(new Rect(-2, Regua - 2, largura + 4, AlturaVideo + 4)));
        foreach (var trecho in trechos)
        {
            var (a, b) = (X(trecho.Inicio), X(trecho.Fim));
            if (b < 0 || a > largura) continue;
            d.DrawRoundedRectangle(null, moldura, new Rect(a + 1, Regua + 1, Math.Max(0, b - a - 2), AlturaVideo - 2), 7, 7);
            foreach (var x in new[] { a, b - Pega })
            {
                d.DrawRoundedRectangle(destaque, null, new Rect(x, Regua, Pega, AlturaVideo), 5, 5);
                d.DrawLine(Marca, new Point(x + Pega / 2, Regua + AlturaVideo / 2 - 8), new Point(x + Pega / 2, Regua + AlturaVideo / 2 + 8));
            }
        }
        d.Pop();
    }

    private void DesenharSom(DrawingContext d, double largura, List<Trecho> trechos, int i)
    {
        var y = Regua + AlturaVideo + Vao + i * (AlturaSom + Folga);
        var mudo = cortes!.Mudas.Contains(dados!.Trilhas[i].Indice);
        var contorno = escolhidas.Contains(dados.Trilhas[i].Indice) ? new Pen(Recurso("Texto"), 1.5) : null;
        d.DrawRoundedRectangle(Vazio, null, new Rect(0, y, largura, AlturaSom), 7, 7);
        foreach (var trecho in trechos)
        {
            var caixa = Pedaco(trecho.Inicio, trecho.Fim, y, AlturaSom);
            if (caixa.Width <= 1.5) continue;
            caixa.Inflate(-0.75, -0.75);
            d.DrawRoundedRectangle(mudo ? SemSom : Recurso("DestaqueSuave"), contorno, caixa, 7, 7);
        }
        if (ondas is null) return;

        var (dentro, fora) = (new StreamGeometry(), new StreamGeometry());
        var escala = 1 / Math.Max(0.12, ondas.Maior(i));     // cada faixa usa a altura toda; chiado continua baixinho
        using (var certas = dentro.Open())
        using (var apagadas = fora.Open())
            for (var x = 2.0; x < largura - 2; x += 3)
            {
                var t = T(x);
                // a potência menor que 1 deixa o som baixo aparecer
                var altura = Math.Max(1, Math.Pow(Math.Min(1, ondas.Pico(i, t, T(x + 3)) * escala), 0.65) * (AlturaSom - 6));
                var onde = trechos.Any(r => t >= r.Inicio && t < r.Fim) ? certas : apagadas;
                var topo = y + (AlturaSom - altura) / 2;
                onde.BeginFigure(new Point(x, topo), true, true);
                onde.PolyLineTo(new[] { new Point(x + 2, topo), new Point(x + 2, topo + altura), new Point(x, topo + altura) }, false, false);
            }
        d.DrawGeometry(mudo ? OndaMuda : Recurso("Destaque"), null, dentro);
        d.DrawGeometry(OndaFora, null, fora);
    }

    private Rect Pedaco(double inicio, double fim, double y, double altura)
    {
        var a = Math.Max(0, X(inicio));
        var b = Math.Min(Largura, X(fim));
        return new Rect(a, y, Math.Max(0, b - a), altura);
    }

    // O quadro-chave que vale para este tempo (é o único que dá para tirar sem decodificar vários).
    internal double ChaveAte(double t)
    {
        if (dados is null) return t;
        var chaves = dados.Chaves;
        int de = 0, ate = chaves.Count - 1;
        while (de < ate)
        {
            var meio = (de + ate + 1) / 2;
            if (chaves[meio] <= t) de = meio;
            else ate = meio - 1;
        }
        return chaves.Count == 0 ? 0 : chaves[de];
    }

    private sealed class Folha : FrameworkElement
    {
        private readonly LinhaDoTempo linha;
        public Folha(LinhaDoTempo linha) => this.linha = linha;
        protected override void OnRender(DrawingContext desenho) => linha.Desenhar(desenho);
    }
}
