#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using FreeNorth.Gravacao;

namespace FreeNorth.Interface;

// A barrinha do jogo sai ou não nas gravações? Põe um fundo magenta no topo da tela, a barrinha de verdade
// por cima e captura como o gravador captura. Só o pedaço em cima do magenta é lido; o resto da tela não.
internal static class TesteDaBarra
{
    public static int Rodar(string pasta)
    {
        Directory.CreateDirectory(pasta);
        var texto = new StringBuilder();
        var falhas = 0;
        void Conferir(string oque, bool ok)
        {
            if (!ok) falhas++;
            texto.AppendLine((ok ? "ok    " : "FALHA ") + oque);
        }

        var app = new App
        {
            ParaTeste = async app =>
            {
                Window? fundo = null;
                JogoDeMentira? jogo = null;
                try
                {
                    fundo = new Window
                    {
                        WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                        Topmost = true, Background = Brushes.Magenta, Width = 760, Height = 130, Top = 0,
                        Left = (SystemParameters.PrimaryScreenWidth - 760) / 2,
                    };
                    // um quadradinho piscando embaixo, longe da barrinha, para o Windows redesenhar a tela o tempo todo
                    var pisca = new System.Windows.Shapes.Rectangle
                    {
                        Width = 10, Height = 10, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Bottom,
                        HorizontalAlignment = HorizontalAlignment.Left,
                    };
                    pisca.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
                    { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
                    fundo.Content = pisca;
                    fundo.Show();
                    await Task.Delay(600);

                    foreach (var (nome, naGravacao, noJogo) in new[]
                    {
                        ("escondida", false, false), ("aparecendo", true, false), ("escondida-de-novo", false, false),
                        ("jogo-escondida", false, true), ("jogo-aparecendo", true, true), ("jogo-sumiu-e-voltou", false, true), ("jogo-mudou-de-tamanho", false, true),
                    })
                    {
                        if (noJogo && jogo is null)
                        {
                            // como um jogo em tela cheia sem borda: a tela inteira desenhada pela placa, quadro atrás de quadro
                            jogo = new JogoDeMentira();
                            await Task.Delay(2500);
                        }
                        if (nome == "jogo-sumiu-e-voltou")
                        {
                            // como quando o jogo sai da frente e volta
                            app.Barra.Hide();
                            await Task.Delay(700);
                        }
                        if (nome == "jogo-mudou-de-tamanho") ((System.Windows.Controls.Border)app.Barra.Content).Padding = new Thickness(40, 6, 40, 6);
                        app.Config.BarraNasGravacoes = naGravacao;
                        app.Barra.Previa(30);
                        app.Barra.AplicarNasGravacoes();
                        await Task.Delay(1800);
                        var alca = new System.Windows.Interop.WindowInteropHelper(app.Barra).Handle;
                        GetWindowRect(alca, out var area);
                        GetWindowDisplayAffinity(alca, out var afinidade);
                        texto.AppendLine($"-- {nome}: barra em {area.Esquerda},{area.Topo} {area.Direita - area.Esquerda}x{area.Baixo - area.Topo}, afinidade 0x{afinidade:X}, visível {app.Barra.IsVisible}");
                        var (magenta, escuro, outro) = await Task.Run(() => Olhar(area, Path.Combine(pasta, nome + ".png")));
                        texto.AppendLine($"   na captura, dentro da barra: {magenta:P0} fundo magenta, {escuro:P0} escuro, {outro:P0} outras cores");
                        if (naGravacao) Conferir($"{nome}: a barrinha sai na gravação, com o que está escrito nela", magenta < 0.1 && outro > 0.02);
                        else Conferir($"{nome}: a gravação vê o que está atrás, sem barrinha nenhuma", magenta > 0.98);
                    }
                }
                catch (Exception e) { falhas++; texto.AppendLine("ERRO " + e); }
                jogo?.Dispose();
                fundo?.Close();
                texto.AppendLine($"falhas: {falhas}");
                File.WriteAllText(Path.Combine(pasta, "barra.txt"), texto.ToString());
                app.Sair();
            },
        };
        app.InitializeComponent();
        app.Run();
        return falhas == 0 ? 0 : 1;
    }

    // captura o pedaço da tela onde a barrinha está e conta as cores dentro dela
    private static (double Magenta, double Escuro, double Outro) Olhar(Retangulo area, string png)
    {
        const int folga = 12;
        var (x, y) = (area.Esquerda - folga, Math.Max(0, area.Topo - 4));
        var (largura, altura) = ((area.Direita - area.Esquerda + 2 * folga) & ~1, (area.Baixo - area.Topo + folga) & ~1);
        using var captura = new Captura("", largura, altura, 30);
        using var destino = captura.CriarDestino();
        // como o gravador: continua pegando e fica com o quadro mais novo
        var pronto = false;
        var ate = Environment.TickCount64 + 1500;
        while (Environment.TickCount64 < ate)
        {
            if (captura.Pegar(false)) pronto |= captura.Converter(destino, new Vortice.RawRect(x, y, x + largura, y + altura));
            captura.Soltar();
            System.Threading.Thread.Sleep(15);
        }
        if (!pronto) throw new InvalidOperationException("a captura não entregou imagem");
        var dados = captura.LerTeste(destino);

        var pontos = new byte[largura * altura * 4];
        int magenta = 0, escuro = 0, outro = 0, total = 0;
        for (var j = 0; j < altura; j++)
            for (var i = 0; i < largura; i++)
            {
                var brilho = (dados[j * largura + i] - 16) * 1.164;
                var cor = largura * altura + j / 2 * largura + (i & ~1);
                var (u, v) = (dados[cor] - 128, dados[cor + 1] - 128);
                byte Cortar(double n) => (byte)Math.Clamp(n, 0, 255);
                var (r, g, b) = (Cortar(brilho + 1.793 * v), Cortar(brilho - 0.213 * u - 0.533 * v), Cortar(brilho + 2.112 * u));
                var p = (j * largura + i) * 4;
                (pontos[p], pontos[p + 1], pontos[p + 2]) = (b, g, r);
                // só o miolo da barra, longe dos cantos redondos
                var (telaX, telaY) = (x + i, y + j);
                if (telaX < area.Esquerda + 14 || telaX >= area.Direita - 14 || telaY < area.Topo + 4 || telaY >= area.Baixo - 4) continue;
                total++;
                if (r > 200 && g < 70 && b > 200) magenta++;
                else if (r < 60 && g < 60 && b < 80) escuro++;
                else outro++;
            }
        using var imagem = new System.Drawing.Bitmap(largura, altura, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        var travado = imagem.LockBits(new System.Drawing.Rectangle(0, 0, largura, altura), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        Marshal.Copy(pontos, 0, travado.Scan0, pontos.Length);
        imagem.UnlockBits(travado);
        imagem.Save(png);
        total = Math.Max(1, total);
        return (magenta / (double)total, escuro / (double)total, outro / (double)total);
    }

    // uma janela do tamanho da tela, pintada de magenta pela placa de vídeo sem parar
    private sealed class JogoDeMentira : IDisposable
    {
        private readonly System.Windows.Forms.Form janela;
        private readonly System.Threading.Thread desenho;
        private volatile bool fim;

        public JogoDeMentira()
        {
            var tela = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            janela = new System.Windows.Forms.Form
            {
                FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                Bounds = tela, ShowInTaskbar = false, Text = "Free North - jogo de mentira",
            };
            janela.Show();
            janela.Activate();
            var alca = janela.Handle;
            desenho = new System.Threading.Thread(() =>
            {
                Vortice.Direct3D11.D3D11.D3D11CreateDevice(null, Vortice.Direct3D.DriverType.Hardware, Vortice.Direct3D11.DeviceCreationFlags.BgraSupport,
                    new[] { Vortice.Direct3D.FeatureLevel.Level_11_0 }, out Vortice.Direct3D11.ID3D11Device? criado).CheckError();
                using var aparelho = criado!;
                using var fabrica = Vortice.DXGI.DXGI.CreateDXGIFactory1<Vortice.DXGI.IDXGIFactory2>();
                using var troca = fabrica.CreateSwapChainForHwnd(aparelho, alca, new Vortice.DXGI.SwapChainDescription1
                {
                    Width = (uint)tela.Width, Height = (uint)tela.Height, Format = Vortice.DXGI.Format.B8G8R8A8_UNorm, BufferCount = 2,
                    BufferUsage = Vortice.DXGI.Usage.RenderTargetOutput, SwapEffect = Vortice.DXGI.SwapEffect.FlipDiscard,
                    SampleDescription = new Vortice.DXGI.SampleDescription(1, 0), AlphaMode = Vortice.DXGI.AlphaMode.Ignore,
                });
                var quadro = 0;
                while (!fim)
                {
                    using var atras = troca.GetBuffer<Vortice.Direct3D11.ID3D11Texture2D>(0);
                    using var alvo = aparelho.CreateRenderTargetView(atras);
                    aparelho.ImmediateContext.ClearRenderTargetView(alvo, new Vortice.Mathematics.Color4(1, 0, quadro++ % 2 == 0 ? 1f : 0.98f, 1));
                    troca.Present(1, Vortice.DXGI.PresentFlags.None);
                }
            })
            { IsBackground = true };
            desenho.Start();
        }

        public void Dispose()
        {
            fim = true;
            desenho.Join(3000);
            janela.Close();
            janela.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Retangulo { public int Esquerda, Topo, Direita, Baixo; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr janela, out Retangulo area);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr janela, out uint afinidade);
}
#endif
