using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace FreeNorth.Interface;

// O que as janelinhas por cima do jogo precisam do Windows.
internal static class SobreOJogo
{
    public static readonly Color Fundo = Color.FromRgb(0x0B, 0x10, 0x22);

    // O Windows só esconde das gravações janelas sem transparência por pixel; então a janela é
    // opaca e os cantos redondos são recortados. Chamar no construtor, antes de a janela abrir.
    public static void CantosRedondos(Window janela, double raio)
    {
        janela.Background = new SolidColorBrush(Fundo);
        janela.SizeChanged += (_, _) =>
        {
            var alca = new WindowInteropHelper(janela).Handle;
            if (alca == IntPtr.Zero) return;
            var escala = VisualTreeHelper.GetDpi(janela);
            var diametro = (int)Math.Round(raio * 2 * escala.DpiScaleX);
            SetWindowRgn(alca, CreateRoundRectRgn(0, 0, (int)Math.Round(janela.ActualWidth * escala.DpiScaleX) + 1,
                (int)Math.Round(janela.ActualHeight * escala.DpiScaleY) + 1, diametro, diametro), true);
        };
    }

    // Aparece na tela, mas não sai nas gravações nem nos clipes (Windows 10 2004 ou mais novo).
    public static bool EsconderDasGravacoes(Window janela, bool esconder = true)
    {
#if AUTOTESTE
        // nos testes de tela é preciso conseguir fotografar estas janelas
        if (Environment.GetEnvironmentVariable("FN_FOTOGRAFAR") == "1") return true;
#endif
        return SetWindowDisplayAffinity(new WindowInteropHelper(janela).Handle, esconder ? 0x11u : 0u);
    }

    // Fora do Alt+Tab; sem roubar o foco e, se pedido, deixando o clique passar.
    public static void Discreta(Window janela, bool atravessa)
    {
        var alca = new WindowInteropHelper(janela).Handle;
        var estilo = GetWindowLongPtr(alca, -20).ToInt64() | 0x80L | 0x08000000L | (atravessa ? 0x80020L : 0L);
        SetWindowLongPtr(alca, -20, new IntPtr(estilo));
        if (atravessa) SetLayeredWindowAttributes(alca, 0, 235, 2);     // uma janela em camadas precisa disto para aparecer
    }

    // Põe a janela no monitor em uso. fx/fy: 0 = começo, 0.5 = meio, 1 = fim.
    public static void Posicionar(Window janela, double fx, double fy, int margem, bool ativar = false)
    {
        var alca = new WindowInteropHelper(janela).Handle;
        var frente = GetForegroundWindow();
        var monitor = new Monitor { Tamanho = Marshal.SizeOf<Monitor>() };
        if (!GetMonitorInfo(MonitorFromWindow(frente == IntPtr.Zero ? alca : frente, 2), ref monitor)) return;
        var escala = VisualTreeHelper.GetDpi(janela);
        var largura = (int)Math.Round(janela.ActualWidth * escala.DpiScaleX);
        var altura = (int)Math.Round(janela.ActualHeight * escala.DpiScaleY);
        var x = monitor.Esquerda + margem + (int)((monitor.Direita - monitor.Esquerda - largura - 2 * margem) * fx);
        var y = monitor.Topo + margem + (int)((monitor.Base - monitor.Topo - altura - 2 * margem) * fy);
        SetWindowPos(alca, new IntPtr(-1), x, y, 0, 0, ativar ? 0x1u : 0x1u | 0x10u);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Monitor
    {
        public int Tamanho, Esquerda, Topo, Direita, Base, AreaEsquerda, AreaTopo, AreaDireita, AreaBase, Flags;
    }

    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr janela, uint cor, byte opacidade, uint modo);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr janela, IntPtr regiao, bool redesenhar);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int esquerda, int topo, int direita, int baixo, int largura, int altura);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr janela, uint modo);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr janela, int indice);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr janela, int indice, IntPtr valor);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr janela, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref Monitor info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr janela, IntPtr depois, int x, int y, int largura, int altura, uint flags);
}
