using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Interface;

public sealed record Serie(string Nome, string Cor, IReadOnlyList<double> Valores, string Unidade);

// Gráfico de linhas com um só eixo; passe o mouse para ler os valores.
public sealed class Grafico : FrameworkElement
{
    private List<Serie> series = new();
    private double maximo = 100;
    private int? foco;

    public bool Eixos { get; init; } = true;
    public int Capacidade { get; init; }          // > 0: a linha entra pela direita, como um monitor
    public double SegundosTotais { get; set; }

    public Grafico()
    {
        MouseMove += AoMover;
        MouseLeave += (_, _) => { foco = null; InvalidateVisual(); };
    }

    public void Definir(double novoMaximo, params Serie[] novas)
    {
        maximo = Math.Max(1, novoMaximo);
        series = novas.ToList();
        InvalidateVisual();
    }

    private Rect Area => Eixos
        ? new Rect(34, 8, Math.Max(1, ActualWidth - 42), Math.Max(1, ActualHeight - 28))
        : new Rect(0, 3, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight - 6));

    private int Pontos => series.Count == 0 ? 0 : series.Max(s => s.Valores.Count);
    private int Colunas => Math.Max(Capacidade, Pontos);

    private Point Ponto(int indice, double valor)
    {
        var area = Area;
        var coluna = indice + Colunas - Pontos;
        var x = area.Left + (Colunas <= 1 ? 0 : area.Width * coluna / (Colunas - 1));
        var y = area.Bottom - area.Height * Math.Clamp(valor / maximo, 0, 1);
        return new Point(x, y);
    }

    private void AoMover(object sender, MouseEventArgs e)
    {
        if (Pontos == 0) return;
        var area = Area;
        var coluna = (int)Math.Round((e.GetPosition(this).X - area.Left) / area.Width * (Colunas - 1));
        foco = Math.Clamp(coluna - (Colunas - Pontos), 0, Pontos - 1);
        InvalidateVisual();
    }

    private Brush Pincel(string chave) => (Brush)FindResource(chave);

    private FormattedText Escrita(string texto, double tamanho, Brush cor) =>
        new(texto, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), tamanho, cor,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext tela)
    {
        tela.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var area = Area;
        var suave = Pincel("TextoSuave");

        if (Eixos)
        {
            var grade = new Pen(Pincel("Borda"), 1);
            for (var i = 0; i <= 4; i++)
            {
                var y = Math.Round(area.Bottom - area.Height * i / 4) + 0.5;
                tela.DrawLine(grade, new Point(area.Left, y), new Point(area.Right, y));
                var rotulo = Escrita((maximo * i / 4).ToString("0.#"), 10.5, suave);
                tela.DrawText(rotulo, new Point(area.Left - rotulo.Width - 7, y - rotulo.Height / 2));
            }
            if (SegundosTotais > 0)
            {
                tela.DrawText(Escrita(T("início"), 10.5, suave), new Point(area.Left, area.Bottom + 4));
                var fim = Escrita(Ui.Tempo(TimeSpan.FromSeconds(SegundosTotais)), 10.5, suave);
                tela.DrawText(fim, new Point(area.Right - fim.Width, area.Bottom + 4));
            }
        }

        foreach (var (serie, pontos) in series.SelectMany(s => Trechos(s).Select(t => (s, t))))
        {
            if (series.Count == 1)
            {
                var sombra = new StreamGeometry();
                using (var contexto = sombra.Open())
                {
                    contexto.BeginFigure(new Point(pontos[0].X, area.Bottom), true, true);
                    contexto.PolyLineTo(pontos, false, false);
                    contexto.LineTo(new Point(pontos[^1].X, area.Bottom), false, false);
                }
                var preenchimento = Pincel(serie.Cor).Clone();
                preenchimento.Opacity = 0.14;
                tela.DrawGeometry(preenchimento, null, sombra);
            }

            var linha = new StreamGeometry();
            using (var contexto = linha.Open())
            {
                contexto.BeginFigure(pontos[0], false, false);
                contexto.PolyLineTo(pontos.Skip(1).ToList(), true, true);
            }
            tela.DrawGeometry(null, new Pen(Pincel(serie.Cor), 2) { LineJoin = PenLineJoin.Round }, linha);
        }

        if (foco is { } indice && indice < Pontos) Dica(tela, area, indice);
    }

    // um valor NaN é uma resposta que não veio: a linha se interrompe ali
    private IEnumerable<List<Point>> Trechos(Serie serie)
    {
        var trecho = new List<Point>();
        for (var i = 0; i < serie.Valores.Count; i++)
        {
            if (!double.IsNaN(serie.Valores[i])) trecho.Add(Ponto(i, serie.Valores[i]));
            else
            {
                if (trecho.Count > 1) yield return trecho;
                trecho = new List<Point>();
            }
        }
        if (trecho.Count > 1) yield return trecho;
    }

    private void Dica(DrawingContext tela, Rect area, int indice)
    {
        var x = Ponto(indice, 0).X;
        tela.DrawLine(new Pen(Pincel("TextoSuave"), 1), new Point(x, area.Top), new Point(x, area.Bottom));

        var linhas = series.Where(s => indice < s.Valores.Count)
            .Select(s => (s.Cor, Texto: Escrita(double.IsNaN(s.Valores[indice]) ? F($"{s.Nome}  sem resposta") : $"{s.Nome}  {s.Valores[indice]:0.#}{s.Unidade}", Eixos ? 12 : 10.5, Pincel("Texto"))))
            .ToList();
        if (linhas.Count == 0) return;

        foreach (var serie in series.Where(s => indice < s.Valores.Count && !double.IsNaN(s.Valores[indice])))
            tela.DrawEllipse(Pincel(serie.Cor), new Pen(Pincel("Caixa"), 2), Ponto(indice, serie.Valores[indice]), 4.5, 4.5);

        var largura = linhas.Max(l => l.Texto.Width) + 30;
        var altura = linhas.Sum(l => l.Texto.Height) + 10;
        var esquerda = x + 10 + largura > area.Right ? x - 10 - largura : x + 10;
        var topo = Math.Max(0, Math.Min(area.Top, ActualHeight - altura));
        tela.DrawRoundedRectangle(Pincel("Caixa"), new Pen(Pincel("Borda"), 1), new Rect(esquerda, topo, largura, altura), 8, 8);

        var y = topo + 5;
        foreach (var (cor, texto) in linhas)
        {
            tela.DrawEllipse(Pincel(cor), null, new Point(esquerda + 12, y + texto.Height / 2), 4, 4);
            tela.DrawText(texto, new Point(esquerda + 22, y));
            y += texto.Height;
        }
    }
}
