using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FreeNorth.Interface;

// Pecinhas usadas por todas as telas.
public static class Ui
{
    public static TextBlock Texto(string texto, double tamanho = 14, string cor = "Texto", bool negrito = false)
    {
        var bloco = new TextBlock { Text = texto, FontSize = tamanho, TextWrapping = TextWrapping.Wrap };
        if (negrito) bloco.FontWeight = FontWeights.SemiBold;
        bloco.SetResourceReference(TextBlock.ForegroundProperty, cor);
        return bloco;
    }

    public static TextBlock Suave(string texto, double tamanho = 12.5) => Texto(texto, tamanho, "TextoSuave");

    public static TextBlock Titulo(string texto)
    {
        var bloco = Texto(texto, 15.5, negrito: true);
        bloco.Margin = new Thickness(0, 0, 0, 6);
        return bloco;
    }

    public static TextBlock Icone(string glifo, double tamanho = 16, string cor = "Texto")
    {
        var bloco = Texto(glifo, tamanho, cor);
        bloco.FontFamily = new FontFamily("Segoe MDL2 Assets");
        bloco.VerticalAlignment = VerticalAlignment.Center;
        return bloco;
    }

    public static StackPanel Pilha(params UIElement[] itens)
    {
        var pilha = new StackPanel();
        foreach (var item in itens) pilha.Children.Add(item);
        return pilha;
    }

    public static ContentControl Cartao(UIElement conteudo, double margemTopo = 16)
    {
        var cartao = new ContentControl { Content = conteudo, Margin = new Thickness(0, margemTopo, 0, 0) };
        cartao.SetResourceReference(FrameworkElement.StyleProperty, "Cartao");
        return cartao;
    }

    public static Button Botao(string texto, Action acao, bool principal = true)
    {
        var botao = new Button { Content = texto, VerticalAlignment = VerticalAlignment.Center };
        botao.SetResourceReference(FrameworkElement.StyleProperty, principal ? "Botao" : "BotaoSuave");
        botao.Click += (_, _) => acao();
        return botao;
    }

    public static ToggleButton Chave(bool ligado, Action<bool> mudar)
    {
        var chave = new ToggleButton { IsChecked = ligado };
        chave.SetResourceReference(FrameworkElement.StyleProperty, "Interruptor");
        chave.Checked += (_, _) => mudar(true);
        chave.Unchecked += (_, _) => mudar(false);
        return chave;
    }

    // Uma linha de configuração: texto à esquerda, controle à direita.
    public static FrameworkElement Linha(string titulo, string? descricao, FrameworkElement? direita = null, bool separar = true)
    {
        var painel = new DockPanel { Margin = new Thickness(0, 11, 0, 11) };
        if (direita is not null)
        {
            DockPanel.SetDock(direita, Dock.Right);
            direita.VerticalAlignment = VerticalAlignment.Center;
            direita.Margin = new Thickness(16, 0, 0, 0);
            painel.Children.Add(direita);
        }
        var textos = Pilha(Texto(titulo, 13.5));
        textos.VerticalAlignment = VerticalAlignment.Center;
        if (descricao is not null) textos.Children.Add(Suave(descricao, 12));
        painel.Children.Add(textos);

        if (!separar) return painel;
        var borda = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = painel };
        borda.SetResourceReference(Border.BorderBrushProperty, "Borda");
        return borda;
    }

    public static WrapPanel Segmentos(string[] rotulos, int escolhido, Action<int> aoEscolher)
    {
        var painel = new WrapPanel();
        var grupo = Guid.NewGuid().ToString("N");
        for (var i = 0; i < rotulos.Length; i++)
        {
            var indice = i;
            var opcao = new RadioButton { Content = rotulos[i], GroupName = grupo, IsChecked = i == escolhido };
            opcao.SetResourceReference(FrameworkElement.StyleProperty, "Segmento");
            opcao.Checked += (_, _) => aoEscolher(indice);
            painel.Children.Add(opcao);
        }
        return painel;
    }

    public static Border Selo(string texto, string cor = "TextoSuave")
    {
        var selo = new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6),
            VerticalAlignment = VerticalAlignment.Center, Child = Texto(texto, 11.5, cor),
        };
        selo.SetResourceReference(Border.BackgroundProperty, "Realce");
        return selo;
    }

    public static Ellipse Ponto(string cor, double tamanho = 8)
    {
        var ponto = new Ellipse { Width = tamanho, Height = tamanho, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        ponto.SetResourceReference(Shape.FillProperty, cor);
        return ponto;
    }

    public static Grid Barra(double fracao, string cor)
    {
        fracao = Math.Clamp(fracao, 0, 1);
        var grade = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center };
        grade.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, fracao), GridUnitType.Star) });
        grade.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1 - fracao), GridUnitType.Star) });
        var trilho = new Border { CornerRadius = new CornerRadius(3) };
        trilho.SetResourceReference(Border.BackgroundProperty, "Trilho");
        Grid.SetColumnSpan(trilho, 2);
        var cheio = new Border { CornerRadius = new CornerRadius(3) };
        cheio.SetResourceReference(Border.BackgroundProperty, cor);
        grade.Children.Add(trilho);
        grade.Children.Add(cheio);
        return grade;
    }

    // Lista com marcadores; o texto longo quebra alinhado.
    public static StackPanel Lista(IEnumerable<string> itens)
    {
        var lista = new StackPanel();
        foreach (var item in itens)
        {
            var linha = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            var ponto = Ponto("Destaque", 6);
            ponto.VerticalAlignment = VerticalAlignment.Top;
            ponto.Margin = new Thickness(1, 7, 11, 0);
            DockPanel.SetDock(ponto, Dock.Left);
            linha.Children.Add(ponto);
            linha.Children.Add(Texto(item, 13));
            lista.Children.Add(linha);
        }
        return lista;
    }

    // Colunas de tabela: a primeira estica, as outras têm largura fixa.
    public static Grid Colunas(double[] larguras, params FrameworkElement[] celulas)
    {
        var grade = new Grid();
        for (var i = 0; i < larguras.Length; i++)
            grade.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = larguras[i] <= 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(larguras[i]),
            });
        for (var i = 0; i < celulas.Length; i++)
        {
            Grid.SetColumn(celulas[i], i);
            celulas[i].VerticalAlignment = VerticalAlignment.Center;
            grade.Children.Add(celulas[i]);
        }
        return grade;
    }

    public static string Tempo(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}min"
        : t.TotalMinutes >= 1 ? $"{t.Minutes}min {t.Seconds:00}s"
        : $"{t.Seconds}s";

    public static string Memoria(double mb) => mb >= 1024 ? $"{mb / 1024:0.0} GB" : $"{mb:0} MB";

    public static FrameworkElement Logo(double tamanho)
    {
        var tela = new Canvas { Width = 40, Height = 40 };
        var triangulo = new Path { Data = Geometry.Parse("M 20,4 L 37,34 L 3,34 Z"), StrokeThickness = 2.8, StrokeLineJoin = PenLineJoin.Round };
        triangulo.SetResourceReference(Shape.StrokeProperty, "Destaque");
        var estrela = new Path
        {
            Data = Geometry.Parse("M 20,15 Q 21.2,21.8 27,23.5 Q 21.2,25.2 20,31.5 Q 18.8,25.2 13,23.5 Q 18.8,21.8 20,15 Z"),
            Fill = Brushes.White,
        };
        tela.Children.Add(triangulo);
        tela.Children.Add(estrela);
        return new Viewbox { Width = tamanho, Height = tamanho, Child = tela };
    }
}
