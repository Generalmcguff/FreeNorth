using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace FreeNorth.Interface;

// O infinito roxo com estrelas do modo Focus. Nada de animação contínua: por cima de um jogo,
// redesenhar sem parar custaria os FPS que o Focus quer ganhar. As estrelas piscam quando Brilhar é chamado.
public sealed class Infinito : Canvas
{
    private readonly Path[] estrelas;
    private readonly Random sorte = new();

    public Infinito()
    {
        Width = 52;
        Height = 26;
        var laco = new Path
        {
            Data = Geometry.Parse("M 26,13 C 20,4 8,4 8,13 C 8,22 20,22 26,13 C 32,4 44,4 44,13 C 44,22 32,22 26,13 Z"),
            Stroke = new LinearGradientBrush(Temas.Cor("#E9D5FF"), Temas.Cor("#9333EA"), 20),
            StrokeThickness = 3, StrokeLineJoin = PenLineJoin.Round,
            Effect = new DropShadowEffect { Color = Temas.Cor("#A855F7"), BlurRadius = 14, ShadowDepth = 0, Opacity = 1 },
        };
        Children.Add(laco);

        var forma = Geometry.Parse("M 5,0 Q 5.7,4.3 10,5 Q 5.7,5.7 5,10 Q 4.3,5.7 0,5 Q 4.3,4.3 5,0 Z");
        var lugares = new (double X, double Y, double Tamanho)[] { (1, 1, 6), (44, 0, 8), (23, -1, 5), (47, 18, 5), (3, 19, 5), (24, 20, 6) };
        estrelas = new Path[lugares.Length];
        for (var i = 0; i < lugares.Length; i++)
        {
            var (x, y, tamanho) = lugares[i];
            estrelas[i] = new Path { Data = forma, Stretch = Stretch.Uniform, Width = tamanho, Height = tamanho, Fill = Brushes.White, Opacity = i % 2 == 0 ? 1 : 0.35 };
            SetLeft(estrelas[i], x);
            SetTop(estrelas[i], y);
            Children.Add(estrelas[i]);
        }
    }

    public void Brilhar()
    {
        foreach (var estrela in estrelas) estrela.Opacity = 0.2 + sorte.NextDouble() * 0.8;
    }
}
