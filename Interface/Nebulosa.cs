using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace FreeNorth.Interface;

// O cenário do modo Focus: uma nebulosa roxa passando depressa, da direita para a esquerda.
public sealed class Nebulosa : Canvas
{
    private bool animar = true, parada;

    public bool Animar
    {
        get => animar;
        set { if (animar == value) return; animar = value; Montar(); }
    }

    // Janela escondida ou sem foco: nada se mexe.
    public bool Parada
    {
        get => parada;
        set { if (parada == value) return; parada = value; Montar(); }
    }

    public Nebulosa()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        SizeChanged += (_, _) => Montar();
    }

    private static Color Cor(byte alfa, string hex)
    {
        var cor = Temas.Cor(hex);
        return Color.FromArgb(alfa, cor.R, cor.G, cor.B);
    }

    private void Montar()
    {
        Children.Clear();
        var (largura, altura) = (ActualWidth, ActualHeight);
        if (largura < 4 || altura < 4) return;
        var sorte = new Random(23);
        var mexe = animar && !parada;

        Children.Add(new Rectangle
        {
            Width = largura, Height = altura,
            Fill = new LinearGradientBrush(Temas.Cor("#0B0118"), Temas.Cor("#23064A"), 75),
        });

        // nuvens grandes, em três profundidades: as da frente passam mais depressa
        string[] tons = { "#7C3AED", "#A21CAF", "#6D28D9", "#C026D3", "#9333EA", "#4C1D95" };
        for (var i = 0; i < 11; i++)
        {
            var diametro = largura * (0.34 + sorte.NextDouble() * 0.40);
            var tom = tons[i % tons.Length];
            var pincel = new RadialGradientBrush();
            pincel.GradientStops.Add(new GradientStop(Cor(0xB8, tom), 0));
            pincel.GradientStops.Add(new GradientStop(Cor(0x55, tom), 0.45));
            pincel.GradientStops.Add(new GradientStop(Cor(0, tom), 1));
            var nuvem = new Ellipse
            {
                Width = diametro, Height = diametro * (0.45 + sorte.NextDouble() * 0.25), Fill = pincel,
                CacheMode = new BitmapCache(0.3),       // a nuvem é desenhada uma vez e só arrastada
            };
            SetTop(nuvem, sorte.NextDouble() * altura * 1.1 - nuvem.Height / 2);
            Passar(nuvem, largura, diametro, 5.5 + (i % 3) * 3.5 + sorte.NextDouble() * 2, sorte.NextDouble(), mexe);
        }

        // poeira de estrelas
        for (var i = 0; i < 150; i++)
        {
            var tamanho = 0.8 + sorte.NextDouble() * (i % 17 == 0 ? 3.4 : 1.6);
            var estrela = new Ellipse { Width = tamanho, Height = tamanho, Fill = i % 4 == 0 ? new SolidColorBrush(Temas.Cor("#E9D5FF")) : Brushes.White };
            estrela.Opacity = 0.3 + sorte.NextDouble() * 0.65;
            SetTop(estrela, sorte.NextDouble() * altura);
            Passar(estrela, largura, tamanho, 9 + sorte.NextDouble() * 16, sorte.NextDouble(), mexe);
        }

        // riscos de velocidade
        for (var i = 0; i < 14; i++)
        {
            var comprimento = 70 + sorte.NextDouble() * 220;
            var risco = new Rectangle
            {
                Width = comprimento, Height = 1 + sorte.NextDouble() * 1.4, Opacity = 0.35 + sorte.NextDouble() * 0.4,
                Fill = new LinearGradientBrush(Cor(0xFF, "#F5D0FE"), Cor(0, "#A855F7"), 0),
            };
            SetTop(risco, sorte.NextDouble() * altura);
            Passar(risco, largura, comprimento, 0.9 + sorte.NextDouble() * 1.8, sorte.NextDouble(), mexe);
        }
    }

    private void Passar(FrameworkElement peca, double largura, double tamanho, double segundos, double fase, bool mexe)
    {
        Children.Add(peca);
        SetLeft(peca, largura - fase * (largura + tamanho));
        if (!mexe) return;
        var animacao = new DoubleAnimation(largura, -tamanho, TimeSpan.FromSeconds(segundos))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = TimeSpan.FromSeconds(-fase * segundos),
        };
        Timeline.SetDesiredFrameRate(animacao, 30);
        peca.BeginAnimation(LeftProperty, animacao);
    }
}
