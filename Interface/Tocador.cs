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
    private readonly TelaDeVideo tela;
    private readonly DispatcherTimer relogio = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Button botao;
    private readonly TextBlock tempo = Ui.Suave("0:00", 12);
    private readonly Border cheio = new() { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Grid trilho = new() { Height = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    private readonly Border selecao = new()     // o trecho que o corte vai manter
    {
        Height = 14, HorizontalAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(3, 0, 3, 0),
        Visibility = Visibility.Collapsed, IsHitTestVisible = false,
    };
    private readonly PainelDeEdicao painel;

    public bool Salvou => painel.Salvou;

    public Tocador(Video video, Action fechar, Action<Video> abrir)
    {
        Margin = new Thickness(40, 30, 40, 30);
        Focusable = true;
        tela = new TelaDeVideo(video.Caminho);

        var cima = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var sair = Ui.Botao("Fechar", fechar, principal: false);
        System.Windows.Automation.AutomationProperties.SetAutomationId(sair, "Tocador_fechar");
        SetDock(sair, Dock.Right);
        cima.Children.Add(sair);
        var titulo = Ui.Texto(video.Nome, 15, negrito: true);
        titulo.VerticalAlignment = VerticalAlignment.Center;
        cima.Children.Add(titulo);
        painel = new PainelDeEdicao(video, () => tela.Posicao, caminho => abrir(Videos.Um(caminho)));
        painel.Mudou += () =>
        {
            sair.Content = painel.Salvando ? "Cancelar e fechar" : "Fechar";
            Marcar();
        };
        SetDock(cima, Dock.Top);
        Children.Add(cima);

        botao = Ui.Botao("Pausar", Alternar);
        botao.MinWidth = 96;
        var grande = Ui.Botao("Tela cheia", () => TelaCheia(video.Caminho), principal: false);
        System.Windows.Automation.AutomationProperties.SetAutomationId(grande, "Tocador_telaCheia");
        grande.ToolTip = "Ver no tamanho real (Esc volta)";
        var pasta = Ui.Botao("Mostrar na pasta", () => Mostrar(video.Caminho), principal: false);
        var fora = Ui.Botao("Abrir no Windows", () =>
        {
            Pausar();
            Process.Start("explorer.exe", $"\"{video.Caminho}\"");   // abre como usuário comum, não como administrador
        }, principal: false);
        var editar = Ui.Botao("Editar", () =>
        {
            painel.Visibility = painel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (painel.Visibility == Visibility.Visible) painel.Preparar();
            Marcar();
        });
        System.Windows.Automation.AutomationProperties.SetAutomationId(editar, "Tocador_editar");
        editar.ToolTip = "Cortar, mutar programas e compactar";
        editar.Margin = grande.Margin = pasta.Margin = fora.Margin = new Thickness(8, 0, 0, 0);

        var trilha = new Border { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        trilha.SetResourceReference(Border.BackgroundProperty, "Trilho");
        cheio.Height = 6;
        cheio.SetResourceReference(Border.BackgroundProperty, "Destaque");
        trilho.Children.Add(trilha);
        trilho.Children.Add(cheio);
        selecao.SetResourceReference(Border.BackgroundProperty, "DestaqueSuave");
        selecao.SetResourceReference(Border.BorderBrushProperty, "Texto");
        trilho.Children.Add(selecao);
        trilho.SizeChanged += (_, _) => Marcar();
        trilho.MouseLeftButtonDown += (_, e) => { trilho.CaptureMouse(); Ir(e.GetPosition(trilho).X); };
        trilho.MouseMove += (_, e) => { if (trilho.IsMouseCaptured) Ir(e.GetPosition(trilho).X); };
        trilho.MouseLeftButtonUp += (_, _) => trilho.ReleaseMouseCapture();

        var baixo = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        SetDock(botao, Dock.Left);
        SetDock(fora, Dock.Right);
        SetDock(pasta, Dock.Right);
        SetDock(grande, Dock.Right);
        SetDock(editar, Dock.Right);
        SetDock(tempo, Dock.Right);
        tempo.VerticalAlignment = VerticalAlignment.Center;
        tempo.Margin = new Thickness(12, 0, 8, 0);
        baixo.Children.Add(botao);
        baixo.Children.Add(fora);
        baixo.Children.Add(pasta);
        baixo.Children.Add(grande);
        baixo.Children.Add(editar);
        baixo.Children.Add(tempo);
        trilho.Margin = new Thickness(14, 0, 0, 0);
        baixo.Children.Add(trilho);
        SetDock(baixo, Dock.Bottom);
        Children.Add(baixo);
        SetDock(painel, Dock.Bottom);
        Children.Add(painel);

        Children.Add(new Border { Background = Brushes.Black, Child = tela });

        tela.Clicou += Alternar;
        tela.ClicouDuas += () => TelaCheia(video.Caminho);
        tela.Terminou += () => { Pausar(); tela.Posicao = 0; };
        tela.Falhou += () => titulo.Text = "Não consegui tocar aqui. Use \"Abrir no Windows\".";
        relogio.Tick += (_, _) => Atualizar();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { if (!painel.Salvando) fechar(); }     // não joga fora o que está salvando
            else if (e.Key == Key.Space) Alternar();
            else return;
            e.Handled = true;
        };
        Loaded += (_, _) => { Focus(); relogio.Start(); };
        Unloaded += (_, _) => { relogio.Stop(); painel.Cancelar(); tela.Dispose(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) Pausar(); };
    }

    private void Marcar()
    {
        var mostrar = painel.Visibility == Visibility.Visible && painel.Total > 0;
        selecao.Visibility = mostrar ? Visibility.Visible : Visibility.Collapsed;
        if (!mostrar) return;
        selecao.Margin = new Thickness(trilho.ActualWidth * painel.Inicio / painel.Total, 0, 0, 0);
        selecao.Width = Math.Max(6, trilho.ActualWidth * (painel.Fim - painel.Inicio) / painel.Total);
    }

    internal static string Hora(double segundos)
    {
        var t = TimeSpan.FromSeconds(segundos);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    public static void Mostrar(string caminho) => Process.Start("explorer.exe", $"/select,\"{caminho}\"");

    // O vídeo no monitor inteiro, sem reduzir. Volta para cá no mesmo ponto.
    private void TelaCheia(string caminho)
    {
        var aqui = tela.Posicao;
        Pausar();
        var grande = new TelaDeVideo(caminho) { ComecarEm = aqui };
        var janela = new Window
        {
            Title = "Free North - vídeo", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowState = WindowState.Maximized, Background = Brushes.Black, ShowInTaskbar = false,
            Owner = Window.GetWindow(this), Content = grande,
        };
        void Trocar()
        {
            if (grande.Tocando) grande.Pausar();
            else grande.Tocar();
        }
        grande.Clicou += Trocar;
        grande.ClicouDuas += janela.Close;
        janela.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) janela.Close();
            else if (e.Key == Key.Space) Trocar();
            else if (e.Key == Key.Left) grande.Posicao = Math.Max(0, grande.Posicao - 5);
            else if (e.Key == Key.Right) grande.Posicao = Math.Min(grande.Duracao, grande.Posicao + 5);
            else return;
            e.Handled = true;
        };
        janela.Closing += (_, _) =>
        {
            tela.Posicao = grande.Posicao;
            grande.Dispose();
            Atualizar();
        };
        janela.Show();
    }

    private void Pausar()
    {
        tela.Pausar();
        botao.Content = "Tocar";
    }

    private void Alternar()
    {
        if (tela.Tocando) Pausar();
        else tela.Tocar();
        Atualizar();
    }

    private void Ir(double x)
    {
        if (tela.Duracao <= 0 || trilho.ActualWidth <= 0) return;
        tela.Posicao = tela.Duracao * Math.Clamp(x / trilho.ActualWidth, 0, 1);
        Atualizar();
    }

    private void Atualizar()
    {
        botao.Content = tela.Tocando ? "Pausar" : "Tocar";
        var total = tela.Duracao;
        if (total <= 0) return;
        tempo.Text = $"{Hora(tela.Posicao)} / {Hora(total)}";
        cheio.Width = trilho.ActualWidth * Math.Clamp(tela.Posicao / total, 0, 1);
    }
}
