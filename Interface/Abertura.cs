using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Interface;

// Abertura: primeiro só a logo; depois a janelinha "Procurando atualizações".
public sealed class Abertura : Window
{
    private const double LarguraBarra = 190;

    private readonly Border cartao;
    private readonly ScaleTransform escala = new(0.82, 0.82);
    private readonly TextBlock estado = Ui.Texto("", 13.5);
    private readonly TextBlock versao;
    private readonly Grid andamento = new() { Width = LarguraBarra, Height = 5, Margin = new Thickness(0, 16, 0, 0), ClipToBounds = true };
    private readonly Border cheio = new() { CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TranslateTransform passeio = new();
    private readonly StackPanel corpo;

    public Abertura(string versaoAtual)
    {
        Title = "Free North - abrindo";
        Width = 300;
        Height = 340;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

        cartao = new Border
        {
            CornerRadius = new CornerRadius(20), Opacity = 0, BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush(Temas.Cor("#0B1125"), Temas.Cor("#16224A"), 90),
        };
        cartao.SetResourceReference(Border.BorderBrushProperty, "BordaVidro");

        var marca = (FrameworkElement)Ui.Logo(112);
        marca.RenderTransformOrigin = new Point(0.5, 0.5);
        marca.RenderTransform = escala;
        marca.Effect = new DropShadowEffect { Color = Temas.Cor("#5B8CFF"), BlurRadius = 34, ShadowDepth = 0, Opacity = 0.75 };

        var nome = Ui.Texto("Free North", 22, negrito: true);
        nome.HorizontalAlignment = HorizontalAlignment.Center;
        nome.Margin = new Thickness(0, 14, 0, 0);
        // o nome precisa ser legível sobre qualquer papel de parede, ainda sem o cartão atrás
        nome.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 10, ShadowDepth = 0, Opacity = 1 };

        estado.HorizontalAlignment = HorizontalAlignment.Center;
        estado.TextAlignment = TextAlignment.Center;
        estado.Margin = new Thickness(18, 18, 18, 0);
        AutomationProperties.SetAutomationId(estado, "Abertura_estado");

        var trilho = new Border { CornerRadius = new CornerRadius(2.5) };
        trilho.SetResourceReference(Border.BackgroundProperty, "Trilho");
        cheio.SetResourceReference(Border.BackgroundProperty, "Destaque");
        andamento.Children.Add(trilho);
        andamento.Children.Add(cheio);
        andamento.Visibility = Visibility.Hidden;

        versao = Ui.Suave(T("versão ") + versaoAtual, 11);
        versao.HorizontalAlignment = HorizontalAlignment.Center;
        versao.VerticalAlignment = VerticalAlignment.Bottom;
        versao.Margin = new Thickness(0, 0, 0, 16);
        versao.Opacity = 0;

        corpo = Ui.Pilha(marca, nome, estado, andamento);
        corpo.VerticalAlignment = VerticalAlignment.Center;
        corpo.Opacity = 0;

        var tudo = new Grid();
        tudo.Children.Add(cartao);
        tudo.Children.Add(corpo);
        tudo.Children.Add(versao);
        Content = tudo;
    }

    private static DoubleAnimation Para(double valor, int milissegundos) =>
        new(valor, TimeSpan.FromMilliseconds(milissegundos)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };

    // Dois segundos só com a logo.
    public async Task MostrarLogo()
    {
        corpo.BeginAnimation(OpacityProperty, Para(1, 600));
        escala.BeginAnimation(ScaleTransform.ScaleXProperty, Para(1, 900));
        escala.BeginAnimation(ScaleTransform.ScaleYProperty, Para(1, 900));
        await Task.Delay(2000);
    }

    public void Procurando()
    {
        cartao.BeginAnimation(OpacityProperty, Para(1, 350));
        versao.BeginAnimation(OpacityProperty, Para(1, 350));
        estado.Text = T("Procurando por atualizações...");
        andamento.Visibility = Visibility.Visible;

        cheio.Width = 60;
        cheio.RenderTransform = passeio;
        passeio.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-60, LarguraBarra, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    public void Baixando(string nova)
    {
        passeio.BeginAnimation(TranslateTransform.XProperty, null);
        passeio.X = 0;
        estado.Text = F($"Baixando a versão {nova}");
        cheio.Width = 0;
    }

    public void Progresso(double fracao) => cheio.Width = LarguraBarra * Math.Clamp(fracao, 0, 1);

    public void Dizer(string texto)
    {
        passeio.BeginAnimation(TranslateTransform.XProperty, null);
        andamento.Visibility = Visibility.Hidden;
        estado.Text = texto;
    }

    public async Task Sair()
    {
        BeginAnimation(OpacityProperty, Para(0, 250));
        await Task.Delay(260);
        Close();
    }
}
