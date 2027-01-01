using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FreeNorth.Gravacao;

// Pega a imagem do monitor direto na placa de vídeo, desenha o cursor e converte e redimensiona
// para o formato do codificador. Nada passa pelo processador, por isso quase não pesa no jogo.
internal sealed class Captura : IDisposable
{
    public ID3D11Device Aparelho { get; }
    public string Tela { get; }
    public int Esquerda { get; }
    public int Topo { get; }
    public int LarguraMonitor { get; }
    public int AlturaMonitor { get; }
    public int LarguraSaida { get; }
    public int AlturaSaida { get; }
    public bool TemImagem { get; private set; }

    private readonly IDXGIAdapter1 adaptador;
    private readonly IDXGIOutput1 monitor;
    private readonly ID3D11DeviceContext contexto;
    private IDXGIOutputDuplication? duplicacao;
    private readonly ID3D11VideoDevice video;
    private readonly ID3D11VideoContext1 contextoVideo;
    private readonly ID3D11VideoProcessorEnumerator enumerador;
    private readonly ID3D11VideoProcessor processador;
    private readonly ID3D11Texture2D tela, comCursor;
    private readonly ID3D11VideoProcessorInputView vistaTela, vistaCursor;
    private readonly Dictionary<IntPtr, ID3D11VideoProcessorOutputView> destinos = new();
    private readonly int larguraImagem, alturaImagem;
    private readonly ModeRotation rotacao;

    private bool cursorDesenhado;
    private IntPtr cursorAtual;
    private int cursorX, cursorY, ajusteX, ajusteY;
    private long proximaTentativa;

    public Captura(string nomeTela, int larguraSaida, int alturaSaida, int fps)
    {
        (LarguraSaida, AlturaSaida) = (larguraSaida, alturaSaida);
        (adaptador, monitor) = Escolher(nomeTela);
        var descricao = monitor.Description;
        Tela = descricao.DeviceName;
        var area = descricao.DesktopCoordinates;
        (Esquerda, Topo) = (area.Left, area.Top);
        (LarguraMonitor, AlturaMonitor) = (area.Right - area.Left, area.Bottom - area.Top);
        rotacao = descricao.Rotation;
        var deitada = rotacao is ModeRotation.Rotate90 or ModeRotation.Rotate270;
        (larguraImagem, alturaImagem) = deitada ? (AlturaMonitor, LarguraMonitor) : (LarguraMonitor, AlturaMonitor);

        D3D11.D3D11CreateDevice(adaptador, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out ID3D11Device? aparelho).CheckError();
        Aparelho = aparelho!;
        contexto = Aparelho.ImmediateContext;
        // O codificador usa a mesma placa em outras linhas de execução.
        using (var protecao = Aparelho.QueryInterface<ID3D11Multithread>()) protecao.SetMultithreadProtected(true);
        // Prioridade na placa: o jogo não deixa o gravador esperando.
        using (var dxgi = Aparelho.QueryInterface<IDXGIDevice>()) dxgi.SetGPUThreadPriority(5);

        tela = Textura(ResourceOptionFlags.None);
        comCursor = Textura(ResourceOptionFlags.GdiCompatible);

        video = Aparelho.QueryInterface<ID3D11VideoDevice>();
        contextoVideo = contexto.QueryInterface<ID3D11VideoContext1>();
        var conteudo = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputFrameRate = new Rational((uint)fps, 1),
            InputWidth = (uint)larguraImagem,
            InputHeight = (uint)alturaImagem,
            OutputFrameRate = new Rational((uint)fps, 1),
            OutputWidth = (uint)larguraSaida,
            OutputHeight = (uint)alturaSaida,
            Usage = VideoUsage.PlaybackNormal,
        };
        video.CreateVideoProcessorEnumerator(conteudo, out ID3D11VideoProcessorEnumerator lista).CheckError();
        enumerador = lista;
        processador = video.CreateVideoProcessor(enumerador, 0);

        var entrada = new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D };
        vistaTela = video.CreateVideoProcessorInputView(tela, enumerador, entrada);
        vistaCursor = video.CreateVideoProcessorInputView(comCursor, enumerador, entrada);

        contextoVideo.VideoProcessorSetStreamFrameFormat(processador, 0, VideoFrameFormat.Progressive);
        contextoVideo.VideoProcessorSetStreamAutoProcessingMode(processador, 0, false);   // sem "melhorias" do driver
        contextoVideo.VideoProcessorSetStreamColorSpace1(processador, 0, ColorSpaceType.RgbFullG22NoneP709);
        contextoVideo.VideoProcessorSetOutputColorSpace1(processador, ColorSpaceType.YcbcrStudioG22LeftP709);
        contextoVideo.VideoProcessorSetOutputBackgroundColor(processador, false, new VideoColor { Rgba = new VideoColorRgba { A = 1 } });
        if (rotacao is ModeRotation.Rotate90 or ModeRotation.Rotate180 or ModeRotation.Rotate270)
            contextoVideo.VideoProcessorSetStreamRotation(processador, 0, true, rotacao switch
            {
                ModeRotation.Rotate90 => VideoProcessorRotation.Rotation90,
                ModeRotation.Rotate180 => VideoProcessorRotation.Rotation180,
                _ => VideoProcessorRotation.Rotation270,
            });

        Duplicar();
    }

    // O monitor pedido; sem pedido (ou se ele sumiu), o principal.
    private static (IDXGIAdapter1, IDXGIOutput1) Escolher(string nome)
    {
        using var fabrica = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        (IDXGIAdapter1, IDXGIOutput1)? principal = null;
        for (uint a = 0; fabrica.EnumAdapters1(a, out var placa).Success; a++)
        {
            for (uint s = 0; placa.EnumOutputs(s, out var saida).Success; s++)
            {
                var descricao = saida.Description;
                var par = (placa, saida.QueryInterface<IDXGIOutput1>());
                saida.Dispose();
                if (descricao.DeviceName.Equals(nome, StringComparison.OrdinalIgnoreCase)) return par;
                if (descricao.DesktopCoordinates is { Left: 0, Top: 0 } || principal is null) principal = par;
            }
        }
        return principal ?? throw new InvalidOperationException("Não encontrei nenhum monitor para gravar.");
    }

    private ID3D11Texture2D Textura(ResourceOptionFlags opcoes)
    {
        var descricao = new Texture2DDescription
        {
            Width = (uint)larguraImagem, Height = (uint)alturaImagem, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource, MiscFlags = opcoes,
        };
        return Aparelho.CreateTexture2D(descricao);
    }

    private bool Duplicar()
    {
        if (Relogio.Agora() < proximaTentativa) return false;
        try
        {
            duplicacao = monitor.DuplicateOutput(Aparelho);
            return true;
        }
        catch (SharpGenException e)
        {
            // tela bloqueada, pedido de permissão aberto, troca de resolução: tenta de novo já já
            proximaTentativa = Relogio.Agora() + Relogio.Segundo / 2;
            Registro.Anotar("Capturar a tela: " + e.Message);
            return false;
        }
    }

    // Traz a imagem mais nova. Devolve true se algo mudou desde a última vez.
    public bool Atualizar(bool mostrarCursor)
    {
        if (duplicacao is null && !Duplicar()) return false;

        var mudou = false;
        var resultado = duplicacao!.AcquireNextFrame(0, out var quadro, out var recurso);
        if (resultado.Success)
        {
            using (recurso)
            {
                if (quadro.LastPresentTime != 0 || !TemImagem)
                {
                    using var textura = recurso.QueryInterface<ID3D11Texture2D>();
                    var medida = textura.Description;
                    if (medida.Width == larguraImagem && medida.Height == alturaImagem)
                    {
                        contexto.CopyResource(tela, textura);
                        TemImagem = true;
                        mudou = true;
                    }
                }
            }
            duplicacao.ReleaseFrame();
        }
        else if (resultado != Vortice.DXGI.ResultCode.WaitTimeout)
        {
            duplicacao.Dispose();
            duplicacao = null;
            return false;
        }

        return Cursor(mostrarCursor, mudou) || mudou;
    }

    private bool Cursor(bool mostrar, bool telaMudou)
    {
        var info = new CursorInfo { Tamanho = Marshal.SizeOf<CursorInfo>() };
        var visivel = mostrar && rotacao is ModeRotation.Identity or ModeRotation.Unspecified
            && GetCursorInfo(ref info) && (info.Estado & 1) != 0 && info.Cursor != IntPtr.Zero
            && info.X >= Esquerda - 64 && info.X < Esquerda + LarguraMonitor && info.Y >= Topo - 64 && info.Y < Topo + AlturaMonitor;
        if (!visivel)
        {
            if (!cursorDesenhado) return false;
            cursorDesenhado = false;
            return true;
        }
        if (cursorDesenhado && !telaMudou && info.Cursor == cursorAtual && info.X == cursorX && info.Y == cursorY) return false;

        if (info.Cursor != cursorAtual && GetIconInfo(info.Cursor, out var desenho))
        {
            (ajusteX, ajusteY) = (desenho.PontoX, desenho.PontoY);
            if (desenho.Mascara != IntPtr.Zero) DeleteObject(desenho.Mascara);
            if (desenho.Cor != IntPtr.Zero) DeleteObject(desenho.Cor);
        }
        (cursorAtual, cursorX, cursorY) = (info.Cursor, info.X, info.Y);

        contexto.CopyResource(comCursor, tela);
        using var superficie = comCursor.QueryInterface<IDXGISurface1>();
        var tintas = superficie.GetDC(false);
        DrawIconEx(tintas, info.X - Esquerda - ajusteX, info.Y - Topo - ajusteY, info.Cursor, 0, 0, 0, IntPtr.Zero, 3);
        superficie.ReleaseDC(null);
        cursorDesenhado = true;
        return true;
    }

    // Quadro vazio no formato do codificador.
    public ID3D11Texture2D CriarDestino()
    {
        var descricao = new Texture2DDescription
        {
            Width = (uint)LarguraSaida, Height = (uint)AlturaSaida, MipLevels = 1, ArraySize = 1,
            Format = Format.NV12, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.VideoEncoder,
        };
        try { return Aparelho.CreateTexture2D(descricao); }
        catch (SharpGenException)
        {
            descricao.BindFlags = BindFlags.RenderTarget;
            return Aparelho.CreateTexture2D(descricao);
        }
    }

    // origem = pedaço do monitor (em pixels dele) que vai para o vídeo, sem distorcer.
    public void Converter(ID3D11Texture2D destino, RawRect origem)
    {
        if (!destinos.TryGetValue(destino.NativePointer, out var vista))
        {
            var descricao = new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D };
            destinos[destino.NativePointer] = vista = video.CreateVideoProcessorOutputView(destino, enumerador, descricao);
        }

        if (rotacao is not (ModeRotation.Identity or ModeRotation.Unspecified))
            origem = new RawRect(0, 0, larguraImagem, alturaImagem);

        contextoVideo.VideoProcessorSetStreamSourceRect(processador, 0, true, origem);
        contextoVideo.VideoProcessorSetStreamDestRect(processador, 0, true, Encaixar(origem.Right - origem.Left, origem.Bottom - origem.Top));
        var fluxo = new VideoProcessorStream { Enable = true, InputSurface = cursorDesenhado ? vistaCursor : vistaTela };
        contextoVideo.VideoProcessorBlt(processador, vista, 0, 1, new[] { fluxo }).CheckError();
    }

    // Centralizado com faixas pretas quando o formato não é o mesmo.
    private RawRect Encaixar(int largura, int altura)
    {
        if (rotacao is ModeRotation.Rotate90 or ModeRotation.Rotate270) (largura, altura) = (LarguraMonitor, AlturaMonitor);
        var escala = Math.Min((double)LarguraSaida / largura, (double)AlturaSaida / altura);
        var l = Math.Min(LarguraSaida, (int)Math.Round(largura * escala / 2) * 2);
        var a = Math.Min(AlturaSaida, (int)Math.Round(altura * escala / 2) * 2);
        var x = (LarguraSaida - l) / 2 & ~1;
        var y = (AlturaSaida - a) / 2 & ~1;
        return new RawRect(x, y, x + l, y + a);
    }

    public void Dispose()
    {
        duplicacao?.Dispose();
        foreach (var vista in destinos.Values) vista.Dispose();
        vistaTela.Dispose();
        vistaCursor.Dispose();
        processador.Dispose();
        enumerador.Dispose();
        contextoVideo.Dispose();
        video.Dispose();
        tela.Dispose();
        comCursor.Dispose();
        contexto.Dispose();
        Aparelho.Dispose();
        monitor.Dispose();
        adaptador.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Tamanho, Estado; public IntPtr Cursor; public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public int Icone, PontoX, PontoY; public IntPtr Mascara, Cor; }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icone, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr tintas, int x, int y, IntPtr icone, int largura, int altura, int passo, IntPtr pincel, int opcoes);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr objeto);
}
