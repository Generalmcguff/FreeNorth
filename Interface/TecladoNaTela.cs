using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FreeNorth.Gravacao;
using Forms = System.Windows.Forms;
using FreeNorth.Nucleo;

namespace FreeNorth.Interface;

// O keypad por cima do jogo. O clique atravessa e ele não sai nos vídeos (no vídeo o gravador desenha o dele).
public sealed class TecladoNaTela : Window
{
    private readonly App app;
    private readonly DispatcherTimer vigia = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer teclas = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    private readonly Image imagem = new() { Stretch = Stretch.Fill };
    private DesenhoDasTeclas? desenho;
    private WriteableBitmap? quadro;
    private string montagem = "";
    private DateTime previaAte;
    private IntPtr alca;

    public TecladoNaTela(App app)
    {
        this.app = app;
        Title = "Free North - keypad";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = new SolidColorBrush(SobreOJogo.Fundo);
        Content = imagem;

        vigia.Tick += (_, _) => Conferir();
        teclas.Tick += (_, _) =>
        {
            if (desenho?.Ler(true) == true) Pintar();
        };
        vigia.Start();
        Closed += (_, _) =>
        {
            vigia.Stop();
            teclas.Stop();
            desenho?.Dispose();
        };
    }

    private OpcoesTeclas Opcoes => app.Config.Gravador.Teclado;

    // mostra por alguns segundos, para a pessoa ver onde ficou
    public void Previa(int segundos)
    {
        previaAte = DateTime.Now.AddSeconds(segundos);
        Conferir();
    }

    public void Conferir()
    {
        var mostrar = DateTime.Now < previaAte || Opcoes.Modo == ModoTeclas.TelaEVideo && app.Motor.JogoNaFrente();
        if (!mostrar)
        {
            teclas.Stop();
            if (IsVisible) Hide();
            return;
        }

        var monitor = Forms.Screen.FromHandle(GetForegroundWindow()).Bounds;
        var agora = JsonSerializer.Serialize(Opcoes) + monitor.Height + Idioma.Atual;
        var mudou = agora != montagem;
        if (mudou)
        {
            montagem = agora;
            desenho?.Dispose();
            desenho = new DesenhoDasTeclas(Opcoes, monitor.Height, opaco: true);
            quadro = new WriteableBitmap(desenho.Largura, desenho.Altura, 96, 96, PixelFormats.Pbgra32, null);
            imagem.Source = quadro;
            Pintar();
        }

        var apareceu = !IsVisible;
        if (apareceu) Show();
        if (mudou || apareceu) Arrumar();
#if AUTOTESTE
        if (ForaDaTela)
        {
            SetWindowPos(alca, IntPtr.Zero, -4000, -4000, 0, 0, 0x1 | 0x10 | 0x4);
            teclas.Start();
            return;
        }
#endif
        SobreOJogo.Posicionar(this, Opcoes.X, Opcoes.Y, monitor.Height / 40);
        teclas.Start();
    }

#if AUTOTESTE
    internal static bool ForaDaTela;        // os testes não põem nada na frente de quem usa o PC
#endif

    // tamanho em pontos da tela, recorte nas teclas e a transparência escolhida
    private void Arrumar()
    {
        var escala = VisualTreeHelper.GetDpi(this);
        imagem.Width = desenho!.Largura / escala.DpiScaleX;
        imagem.Height = desenho.Altura / escala.DpiScaleY;
        UpdateLayout();
        using (var tintas = System.Drawing.Graphics.FromHwnd(alca))
        using (var forma = desenho.Forma())
            SetWindowRgn(alca, forma.GetHrgn(tintas), true);          // a região passa a ser da janela
        SetLayeredWindowAttributes(alca, 0, (byte)(255 * Math.Clamp(Opcoes.Opacidade, 20, 100) / 100), 2);
    }

    private void Pintar() =>
        quadro!.WritePixels(new Int32Rect(0, 0, desenho!.Largura, desenho.Altura), desenho.Pontos, desenho.Largura * 4, 0);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        alca = new WindowInteropHelper(this).Handle;
        SobreOJogo.Discreta(this, true);                  // sem foco, fora do Alt+Tab, o clique passa
        SobreOJogo.EsconderDasGravacoes(this);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr janela, IntPtr regiao, bool redesenhar);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr janela, uint cor, byte opacidade, uint modo);
#if AUTOTESTE
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr janela, IntPtr depois, int x, int y, int largura, int altura, uint flags);
#endif
}
