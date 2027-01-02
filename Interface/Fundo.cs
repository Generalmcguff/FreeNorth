using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace FreeNorth.Interface;

// O cenário animado atrás do programa. Para quando um jogo está aberto ou a janela não é a da frente.
public sealed class Fundo : Canvas
{
    private string tema = "liquid";
    private Color destaque = Colors.CornflowerBlue;
    private bool animar = true, pausado;
    private DispatcherTimer? cadente;
    private readonly List<AnimationClock> relogios = new();

    public bool Miniatura { get; set; }

    // Pausar congela o desenho onde está; voltar continua dali, sem montar o cenário de novo.
    public bool Pausado
    {
        get => pausado;
        set
        {
            if (pausado == value) return;
            pausado = value;
            foreach (var relogio in relogios)
            {
                if (value) relogio.Controller!.Pause();
                else relogio.Controller!.Resume();
            }
            if (value) cadente?.Stop();
            else cadente?.Start();
        }
    }

    public Fundo()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        SizeChanged += (_, _) => Montar();
        Unloaded += (_, _) => cadente?.Stop();
        Loaded += (_, _) => { if (!pausado) cadente?.Start(); };
    }

    public void Configurar(string novoTema, Color novoDestaque, bool novoAnimar)
    {
        tema = novoTema;
        destaque = novoDestaque;
        animar = novoAnimar;
        Montar();
    }

    private void Montar()
    {
        Children.Clear();
        cadente?.Stop();
        cadente = null;
        foreach (var relogio in relogios) relogio.Controller!.Remove();
        relogios.Clear();
        var largura = double.IsNaN(Width) ? ActualWidth : Width;
        var altura = double.IsNaN(Height) ? ActualHeight : Height;
        if (largura < 4 || altura < 4) return;

        var cores = Temas.Atual(tema);
        Children.Add(new Rectangle
        {
            Width = largura, Height = altura,
            Fill = new LinearGradientBrush(Temas.Cor(cores.Topo), Temas.Cor(cores.Base), 90),
        });

        var sorte = new Random(7);      // sementes fixas: o céu não muda a cada redesenho
        switch (tema)
        {
            case "liquid":
                Manchas(largura, altura);
                break;
            case "estrelas":
                Estrelas(largura, altura, sorte, Miniatura ? 45 : 200);
                Montanhas(largura, altura);
                Cadente(largura, altura);
                break;
            case "aurora":
                Estrelas(largura, altura, sorte, Miniatura ? 16 : 70);
                Aurora(largura, altura);
                Montanhas(largura, altura);
                break;
        }
    }

    private static DoubleAnimation Vaivem(double de, double ate, double segundos, double fase = 0)
    {
        var animacao = new DoubleAnimation(de, ate, TimeSpan.FromSeconds(segundos))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = TimeSpan.FromSeconds(-fase),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Timeline.SetDesiredFrameRate(animacao, 20);
        return animacao;
    }

    private void Animar(IAnimatable alvo, DependencyProperty propriedade, AnimationTimeline animacao)
    {
        if (!animar) return;
        var relogio = animacao.CreateClock();
        alvo.ApplyAnimationClock(propriedade, relogio);
        relogios.Add(relogio);
        if (pausado) relogio.Controller!.Pause();
    }

    private void Manchas(double largura, double altura)
    {
        var itens = new (Color Cor, double X, double Y, double Raio, double Dx, double Dy, double Tempo)[]
        {
            (destaque, 0.10, 0.12, 0.60, 0.22, 0.14, 19),
            (Temas.Cor("#8B5CF6"), 0.82, 0.02, 0.52, -0.18, 0.24, 23),
            (Temas.Cor("#14B8C4"), 0.68, 0.90, 0.58, -0.22, -0.18, 27),
            (Temas.Cor("#3B5BDB"), 0.20, 0.92, 0.46, 0.28, -0.12, 31),
        };
        var maior = Math.Max(largura, altura);
        foreach (var m in itens)
        {
            var diametro = m.Raio * maior;
            var pincel = new RadialGradientBrush();
            pincel.GradientStops.Add(new GradientStop(Color.FromArgb(0x80, m.Cor.R, m.Cor.G, m.Cor.B), 0));
            pincel.GradientStops.Add(new GradientStop(Color.FromArgb(0x34, m.Cor.R, m.Cor.G, m.Cor.B), 0.5));
            pincel.GradientStops.Add(new GradientStop(Color.FromArgb(0, m.Cor.R, m.Cor.G, m.Cor.B), 1));
            var bola = new Ellipse { Width = diametro, Height = diametro, Fill = pincel };
            var x = m.X * largura - diametro / 2;
            var y = m.Y * altura - diametro / 2;
            SetLeft(bola, x);
            SetTop(bola, y);
            Children.Add(bola);
            Animar(bola, LeftProperty, Vaivem(x, x + m.Dx * largura, m.Tempo));
            Animar(bola, TopProperty, Vaivem(y, y + m.Dy * altura, m.Tempo * 1.2));
        }
    }

    // Nenhuma estrela tem transparência própria (cada uma viraria uma camada para a placa de vídeo): o
    // brilho está no pincel. As que piscam dividem alguns pincéis animados, cada um no seu ritmo.
    private void Estrelas(double largura, double altura, Random sorte, int quantas)
    {
        var azul = Temas.Cor("#BFD4FF");
        var forma = Geometry.Parse("M 5,0 Q 5.6,4.4 10,5 Q 5.6,5.6 5,10 Q 4.4,5.6 0,5 Q 4.4,4.4 5,0 Z");

        var ritmos = new SolidColorBrush[12];
        for (var i = 0; i < ritmos.Length; i++)
        {
            ritmos[i] = new SolidColorBrush(i % 5 == 0 ? azul : Colors.White) { Opacity = 0.75 };
            Animar(ritmos[i], Brush.OpacityProperty, Vaivem(0.1, 1, 1.1 + sorte.NextDouble() * 2.8, sorte.NextDouble() * 6));
        }
        var paradas = new Dictionary<(bool Azulada, int Nivel), SolidColorBrush>();
        SolidColorBrush Parada(bool azulada, double brilho)
        {
            var nivel = (int)Math.Round(brilho * 10);
            if (!paradas.TryGetValue((azulada, nivel), out var pincel))
            {
                paradas[(azulada, nivel)] = pincel = new SolidColorBrush(azulada ? azul : Colors.White) { Opacity = nivel / 10.0 };
                pincel.Freeze();
            }
            return pincel;
        }

        var piscando = 0;
        for (var i = 0; i < quantas; i++)
        {
            var grande = i % 19 == 0;
            var tamanho = grande ? 7 + sorte.NextDouble() * 6 : 0.9 + sorte.NextDouble() * 1.8;
            var x = sorte.NextDouble() * largura;
            var y = sorte.NextDouble() * altura * 0.92;
            var brilho = 0.35 + sorte.NextDouble() * 0.6;
            var pisca = grande || sorte.NextDouble() < 0.6;
            var cor = pisca && animar ? ritmos[piscando++ % ritmos.Length] : Parada(!grande && i % 5 == 0, brilho);

            Shape estrela = grande
                ? new Path { Data = forma, Stretch = Stretch.Uniform, Width = tamanho, Height = tamanho, Fill = cor }
                : new Ellipse { Width = tamanho, Height = tamanho, Fill = cor };
            SetLeft(estrela, x);
            SetTop(estrela, y);
            Children.Add(estrela);
        }
    }


    private void Cadente(double largura, double altura)
    {
        if (!animar || Miniatura) return;
        var mover = new TranslateTransform();
        var rastro = new Rectangle
        {
            Width = 130, Height = 1.6, Opacity = 0,
            Fill = new LinearGradientBrush(Color.FromArgb(0, 255, 255, 255), Colors.White, 0),
            RenderTransform = new TransformGroup { Children = { new RotateTransform(24), mover } },
        };
        Children.Add(rastro);

        var sorte = new Random();
        var relogio = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        relogio.Tick += (_, _) =>
        {
            SetLeft(rastro, sorte.NextDouble() * largura * 0.65);
            SetTop(rastro, sorte.NextDouble() * altura * 0.35);
            var tempo = TimeSpan.FromSeconds(0.9);
            var brilho = new DoubleAnimationUsingKeyFrames
            {
                Duration = tempo,
                KeyFrames =
                {
                    new LinearDoubleKeyFrame(0.95, KeyTime.FromPercent(0.25)),
                    new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)),
                },
            };
            var (andarX, andarY) = (new DoubleAnimation(0, 300, tempo), new DoubleAnimation(0, 134, tempo));
            foreach (var passo in new Timeline[] { brilho, andarX, andarY }) Timeline.SetDesiredFrameRate(passo, 30);
            mover.BeginAnimation(TranslateTransform.XProperty, andarX);
            mover.BeginAnimation(TranslateTransform.YProperty, andarY);
            rastro.BeginAnimation(OpacityProperty, brilho);
            relogio.Interval = TimeSpan.FromSeconds(4 + sorte.NextDouble() * 7);
        };
        cadente = relogio;
        if (!pausado) relogio.Start();
    }

    private void Montanhas(double largura, double altura)
    {
        Serra(largura, altura, altura * 0.20, "#8C1C2858",
            (0, .55), (.12, .18), (.22, .48), (.36, 0), (.50, .52), (.66, .22), (.80, .58), (.90, .30), (1, .52));
        Serra(largura, altura, altura * 0.12, "#E6050914",
            (0, .30), (.14, .65), (.28, .20), (.44, .75), (.58, .35), (.74, .80), (.88, .25), (1, .60));
    }

    private void Serra(double largura, double altura, double tamanho, string cor, params (double X, double Y)[] picos)
    {
        var serra = new Polygon { Fill = new SolidColorBrush(Temas.Cor(cor)) };
        foreach (var (x, y) in picos) serra.Points.Add(new Point(x * largura, altura - tamanho + y * tamanho));
        serra.Points.Add(new Point(largura, altura));
        serra.Points.Add(new Point(0, altura));
        Children.Add(serra);
    }

    private void Aurora(double largura, double altura)
    {
        var faixas = new (Color Cor, double Y, double Alto, double Desvio, double Tempo)[]
        {
            (Temas.Cor("#19C98A"), 0.10, 0.34, 0.12, 15),
            (Temas.Cor("#22B8CF"), 0.24, 0.30, -0.10, 19),
            (destaque, 0.04, 0.26, 0.08, 23),
        };
        foreach (var f in faixas)
        {
            var y = f.Y * altura;
            var h = f.Alto * altura;
            var onda = altura * 0.12;
            var figura = new PathFigure { StartPoint = new Point(-0.2 * largura, y), IsClosed = true };
            figura.Segments.Add(new BezierSegment(new Point(0.2 * largura, y - onda), new Point(0.45 * largura, y + onda), new Point(0.7 * largura, y), true));
            figura.Segments.Add(new BezierSegment(new Point(0.9 * largura, y - onda), new Point(1.05 * largura, y), new Point(1.2 * largura, y - onda / 3), true));
            figura.Segments.Add(new LineSegment(new Point(1.2 * largura, y + h), true));
            figura.Segments.Add(new BezierSegment(new Point(0.8 * largura, y + h - onda), new Point(0.4 * largura, y + h + onda), new Point(-0.2 * largura, y + h), true));

            var pincel = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            pincel.GradientStops.Add(new GradientStop(Color.FromArgb(0, f.Cor.R, f.Cor.G, f.Cor.B), 0));
            pincel.GradientStops.Add(new GradientStop(Color.FromArgb(0x52, f.Cor.R, f.Cor.G, f.Cor.B), 0.65));
            pincel.GradientStops.Add(new GradientStop(Color.FromArgb(0, f.Cor.R, f.Cor.G, f.Cor.B), 1));

            var mover = new TranslateTransform();
            var faixa = new Path { Data = new PathGeometry(new[] { figura }), Fill = pincel, RenderTransform = mover };
            Children.Add(faixa);
            Animar(mover, TranslateTransform.XProperty, Vaivem(0, f.Desvio * largura, f.Tempo));
            Animar(pincel, Brush.OpacityProperty, Vaivem(0.55, 1, f.Tempo / 3));
        }
    }
}
