using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FreeNorth.Gravacao;

namespace FreeNorth.Interface;

// Toca um vídeo gravado dentro do próprio programa.
public sealed class Tocador : DockPanel
{
    private readonly MediaElement tela = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true };
    private readonly DispatcherTimer relogio = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Button botao;
    private readonly TextBlock tempo = Ui.Suave("0:00", 12);
    private readonly Border cheio = new() { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Grid trilho = new() { Height = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    private bool tocando;

    public Tocador(Video video, Action fechar)
    {
        Margin = new Thickness(40, 30, 40, 30);
        Focusable = true;

        var cima = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var sair = Ui.Botao("Fechar", fechar, principal: false);
        System.Windows.Automation.AutomationProperties.SetAutomationId(sair, "Tocador_fechar");
        SetDock(sair, Dock.Right);
        cima.Children.Add(sair);
        var titulo = Ui.Texto(video.Nome, 15, negrito: true);
        titulo.VerticalAlignment = VerticalAlignment.Center;
        cima.Children.Add(titulo);
        SetDock(cima, Dock.Top);
        Children.Add(cima);

        botao = Ui.Botao("Pausar", Alternar);
        botao.MinWidth = 96;
        var pasta = Ui.Botao("Mostrar na pasta", () => Mostrar(video.Caminho), principal: false);
        var fora = Ui.Botao("Abrir no Windows", () =>
        {
            Pausar();
            Process.Start("explorer.exe", $"\"{video.Caminho}\"");   // abre como usuário comum, não como administrador
        }, principal: false);
        pasta.Margin = fora.Margin = new Thickness(8, 0, 0, 0);

        var trilha = new Border { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        trilha.SetResourceReference(Border.BackgroundProperty, "Trilho");
        cheio.Height = 6;
        cheio.SetResourceReference(Border.BackgroundProperty, "Destaque");
        trilho.Children.Add(trilha);
        trilho.Children.Add(cheio);
        trilho.MouseLeftButtonDown += (_, e) => { trilho.CaptureMouse(); Ir(e.GetPosition(trilho).X); };
        trilho.MouseMove += (_, e) => { if (trilho.IsMouseCaptured) Ir(e.GetPosition(trilho).X); };
        trilho.MouseLeftButtonUp += (_, _) => trilho.ReleaseMouseCapture();

        var baixo = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        SetDock(botao, Dock.Left);
        SetDock(fora, Dock.Right);
        SetDock(pasta, Dock.Right);
        SetDock(tempo, Dock.Right);
        tempo.VerticalAlignment = VerticalAlignment.Center;
        tempo.Margin = new Thickness(12, 0, 8, 0);
        baixo.Children.Add(botao);
        baixo.Children.Add(fora);
        baixo.Children.Add(pasta);
        baixo.Children.Add(tempo);
        trilho.Margin = new Thickness(14, 0, 0, 0);
        baixo.Children.Add(trilho);
        SetDock(baixo, Dock.Bottom);
        Children.Add(baixo);

        var fundo = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(10), Child = tela };
        Children.Add(fundo);

        tela.MediaEnded += (_, _) => { Pausar(); tela.Position = TimeSpan.Zero; };
        tela.MediaFailed += (_, e) =>
        {
            Nucleo.Registro.Anotar("Tocar vídeo: " + e.ErrorException?.Message);
            titulo.Text = "Não consegui tocar aqui. Use \"Abrir no Windows\".";
        };
        tela.MouseLeftButtonDown += (_, _) => Alternar();
        relogio.Tick += (_, _) => Atualizar();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) fechar();
            else if (e.Key == Key.Space) Alternar();
            else return;
            e.Handled = true;
        };
        Loaded += (_, _) => { Focus(); tela.Source = new Uri(video.Caminho); Tocar(); };
        Unloaded += (_, _) => { relogio.Stop(); tela.Close(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) Pausar(); };
    }

    public static void Mostrar(string caminho) => Process.Start("explorer.exe", $"/select,\"{caminho}\"");

    private void Tocar()
    {
        tela.Play();
        tocando = true;
        botao.Content = "Pausar";
        relogio.Start();
    }

    private void Pausar()
    {
        tela.Pause();
        tocando = false;
        botao.Content = "Tocar";
        relogio.Stop();
        Atualizar();
    }

    private void Alternar()
    {
        if (tocando) Pausar();
        else Tocar();
    }

    private void Ir(double x)
    {
        if (!tela.NaturalDuration.HasTimeSpan || trilho.ActualWidth <= 0) return;
        tela.Position = tela.NaturalDuration.TimeSpan * Math.Clamp(x / trilho.ActualWidth, 0, 1);
        Atualizar();
    }

    private void Atualizar()
    {
        if (!tela.NaturalDuration.HasTimeSpan) return;
        var total = tela.NaturalDuration.TimeSpan;
        static string Texto(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        tempo.Text = $"{Texto(tela.Position)} / {Texto(total)}";
        cheio.Width = total > TimeSpan.Zero ? trilho.ActualWidth * Math.Clamp(tela.Position / total, 0, 1) : 0;
    }
}
