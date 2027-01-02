using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Interface;

// A barrinha no topo da tela durante o jogo. É uma janela comum por cima das outras:
// não entra no jogo e não tira o foco dele.
public sealed class Barra : Window
{
    private readonly App app;
    private readonly DispatcherTimer relogio = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly MedidorSistema sistema = new();
    private readonly List<double> historico = new();
    private readonly TextBlock fps = Numero(), ping = Numero(), cpu = Numero();
    private readonly Grafico grafico = new() { Eixos = false, Capacidade = 45, Width = 74, Height = 24, IsHitTestVisible = false };
    private readonly Button congelar, descongelar;
    private readonly Border fundo;
    private readonly StackPanel normal, focus = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock fpsFocus = Numero();
    private readonly Infinito infinito = new() { Margin = new Thickness(10, 0, 4, 0) };
    private bool emFocus;
    private DateTime previaAte;
    private IntPtr alca;
    private long ultimoPing;
    private bool medindoPing, metade;

    public bool Escondida { get; set; }

    public Barra(App app)
    {
        this.app = app;
        Title = "Free North - barra do jogo";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI");

        congelar = Acao(T("Congelar"), "Barra_congelar", true, () => _ = app.Motor.CongelarAgoraAsync());
        descongelar = Acao(T("Descongelar"), "Barra_descongelar", false, () => app.Motor.Desfazer());
        descongelar.Margin = new Thickness(6, 0, 0, 0);

        var linha = new StackPanel { Orientation = Orientation.Horizontal };
        var marca = (FrameworkElement)Ui.Logo(22);
        marca.VerticalAlignment = VerticalAlignment.Center;
        linha.Children.Add(marca);
        linha.Children.Add(Medida(fps, "FPS", 46, "Barra_fps"));
        linha.Children.Add(Divisor());
        linha.Children.Add(Medida(ping, "ms", 40, "Barra_ping"));
        linha.Children.Add(Divisor());
        linha.Children.Add(Medida(cpu, "CPU", 46, "Barra_cpu"));
        var quadro = new Border
        {
            CornerRadius = new CornerRadius(5), Margin = new Thickness(8, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center, Child = grafico,
        };
        quadro.SetResourceReference(Border.BackgroundProperty, "Caixa");
        linha.Children.Add(quadro);
        linha.Children.Add(congelar);
        linha.Children.Add(descongelar);

        normal = linha;
        // no modo Focus só o FPS e o infinito
        focus.Children.Add(Medida(fpsFocus, "FPS", 46, "Barra_fpsFocus"));
        focus.Children.Add(infinito);

        fundo = new Border
        {
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(12, 6, 8, 6),
            Child = linha,
        };
        SobreOJogo.CantosRedondos(this, 14);
        fundo.SetResourceReference(Border.BorderBrushProperty, "BordaVidro");
        Content = fundo;

        relogio.Tick += (_, _) => Passo();
        relogio.Start();
        Closed += (_, _) => relogio.Stop();
    }

    public void Rotular() => (congelar.Content, descongelar.Content) = (T("Congelar"), T("Descongelar"));

    // Mostra a barra por alguns segundos mesmo sem jogo aberto.
    public void Previa(int segundos)
    {
        previaAte = DateTime.Now.AddSeconds(segundos);
        Escondida = false;
    }

    private static TextBlock Numero()
    {
        var texto = Ui.Texto("—", 16, negrito: true);
        texto.TextWrapping = TextWrapping.NoWrap;
        return texto;
    }

    private static StackPanel Medida(TextBlock numero, string unidade, double largura, string id)
    {
        numero.MinWidth = largura - 18;
        numero.TextAlignment = TextAlignment.Right;
        AutomationProperties.SetAutomationId(numero, id);
        var rotulo = Ui.Suave(unidade, 10.5);
        rotulo.Margin = new Thickness(4, 0, 0, 2);
        rotulo.VerticalAlignment = VerticalAlignment.Bottom;
        var grupo = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        grupo.Children.Add(numero);
        grupo.Children.Add(rotulo);
        return grupo;
    }

    private static Border Divisor()
    {
        var divisor = new Border { Width = 1, Height = 18, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        divisor.SetResourceReference(Border.BackgroundProperty, "Borda");
        return divisor;
    }

    private static Button Acao(string texto, string id, bool principal, Action acao)
    {
        var botao = Ui.Botao(texto, acao, principal);
        botao.Padding = new Thickness(11, 5, 11, 5);
        botao.FontSize = 12;
        botao.Focusable = false;
        AutomationProperties.SetAutomationId(botao, id);
        return botao;
    }

    private void Passo()
    {
        // O processador é lido mesmo com a barra escondida, para o gráfico já aparecer cheio.
        metade = !metade;
        if (metade)
        {
            historico.Add(sistema.Cpu());
            if (historico.Count > 45) historico.RemoveAt(0);
        }

        var agoraEmFocus = app.Motor.Foco == EstadoFoco.Ativo;
        if (agoraEmFocus != emFocus)
        {
            emFocus = agoraEmFocus;
            fundo.Child = emFocus ? focus : normal;
            if (emFocus) fundo.Background = new SolidColorBrush(Color.FromRgb(0x17, 0x05, 0x2E));
            else fundo.ClearValue(Border.BackgroundProperty);
            metade = true;          // redesenha já com os números
        }

        var previa = DateTime.Now < previaAte;
        var mostrar = previa || (app.Config.BarraNoJogo && !Escondida && app.Motor.JogoNaFrente());
        if (!mostrar)
        {
            if (IsVisible) Hide();
            return;
        }

        var apareceu = !IsVisible;
        if (apareceu)
        {
            Show();
            UpdateLayout();
        }
        Posicionar();

        if (!metade && !apareceu) return;   // números mudam uma vez por segundo

        if (historico.Count > 0)
        {
            cpu.Text = $"{historico[^1]:0}%";
            grafico.Definir(100, new Serie("CPU", "SerieCpu", historico.ToList(), "%"));
        }

        var quadros = app.Motor.Fps;
        fps.Text = quadros is { } q ? $"{q:0}" : "—";
        fpsFocus.Text = fps.Text;
        if (emFocus)
        {
            infinito.Brilhar();
            return;
        }
        fps.ToolTip = app.Motor.EstadoFps is EstadoFps.SemPermissao or EstadoFps.Falhou ? T("O medidor de FPS não ligou") : null;

        var parados = Reversivel.QuantosCongelados;
        var liberada = app.Motor.MemoriaLiberada;
        congelar.Content = parados == 0 ? T("Congelar") : liberada > 0.05 ? F($"+{liberada:0.0} GB livres") : F($"Congelados {parados}");
        congelar.IsEnabled = parados == 0;

        MedirPing();
    }

    private async void MedirPing()
    {
        if (medindoPing || Environment.TickCount64 - ultimoPing < 2000) return;
        medindoPing = true;
        try
        {
            using var sonda = new Ping();
            var resposta = await sonda.SendPingAsync("1.1.1.1", 1500);
            ping.Text = resposta.Status == IPStatus.Success ? resposta.RoundtripTime.ToString() : "—";
        }
        catch (PingException)
        {
            ping.Text = "—";
        }
        finally
        {
            ultimoPing = Environment.TickCount64;
            medindoPing = false;
        }
    }

    // ---- janela por cima do jogo ----

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        alca = new WindowInteropHelper(this).Handle;
        // não recebe foco e não aparece no Alt+Tab
        SetWindowLongPtr(alca, -20, new IntPtr(GetWindowLongPtr(alca, -20).ToInt64() | 0x08000000 | 0x80));
        AplicarNasGravacoes();
        HwndSource.FromHwnd(alca)?.AddHook((IntPtr _, int mensagem, IntPtr _, IntPtr _, ref bool tratada) =>
        {
            if (mensagem != 0x21 /* WM_MOUSEACTIVATE */) return IntPtr.Zero;
            tratada = true;
            return new IntPtr(3);          // MA_NOACTIVATE: clica sem roubar o foco do jogo
        });
    }

    // A barrinha só sai nos vídeos se a pessoa pedir.
    public void AplicarNasGravacoes()
    {
        if (alca != IntPtr.Zero) SobreOJogo.EsconderDasGravacoes(this, !app.Config.BarraNasGravacoes);
    }

    private void Posicionar()
    {
        var frente = Nativo.GetForegroundWindow();
        var monitor = new MonitorInfo { Tamanho = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(frente == IntPtr.Zero ? alca : frente, 2), ref monitor)) return;
        var largura = (int)Math.Round(ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX);
        var x = monitor.Esquerda + (monitor.Direita - monitor.Esquerda - largura) / 2;
        SetWindowPos(alca, new IntPtr(-1) /* sempre no topo */, x, monitor.Topo + 4, 0, 0, 0x1 | 0x10);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Tamanho, Esquerda, Topo, Direita, Base, AreaEsquerda, AreaTopo, AreaDireita, AreaBase, Flags;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr janela, int indice);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr janela, int indice, IntPtr valor);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr janela, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr janela, IntPtr depois, int x, int y, int largura, int altura, uint flags);
}
