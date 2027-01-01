using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

// Pega a imagem do monitor direto na placa de vídeo, converte e redimensiona para o formato do
// codificador e desenha o cursor. A imagem é convertida direto da que o Windows empresta, sem copiar
// a tela inteira antes (a cópia custava uns 5% de FPS no jogo).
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
    private readonly ID3D11Texture2D tela;                   // cópia da imagem, só quando não dá para converter na hora
    private readonly ID3D11VideoProcessorInputView vistaTela;
    private readonly Dictionary<IntPtr, ID3D11VideoProcessorInputView> fontes = new();
    private readonly Ponteiro ponteiro;
    private readonly uint esperaPorImagem;
    private readonly Dictionary<IntPtr, ID3D11VideoProcessorOutputView> destinos = new();
    private readonly int larguraImagem, alturaImagem;
    private readonly ModeRotation rotacao;

    private long proximaTentativa;
    private ID3D11Texture2D? quadro;        // a imagem do monitor, emprestada pelo Windows até Soltar()
    private bool emprestado;                // há um empréstimo para devolver
    private bool novaSemUso;                // chegou imagem nova que ainda não foi para o vídeo
    private bool copiaValida;               // "tela" tem a imagem atual
    private bool semDireta;                 // a placa não converte direto da imagem emprestada
    private (IntPtr Forma, int X, int Y) cursor;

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

        tela = Textura();
        ponteiro = new Ponteiro(Aparelho);
        // metade do tempo entre dois quadros, no máximo 5 ms
        esperaPorImagem = (uint)Math.Clamp(500 / fps, 1, 5);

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

#if AUTOTESTE
        if (TelaDeTeste is not null) return;
#endif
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
        return principal ?? throw new InvalidOperationException(T("Não encontrei nenhum monitor para gravar."));
    }

    private ID3D11Texture2D Textura()
    {
        var descricao = new Texture2DDescription
        {
            Width = (uint)larguraImagem, Height = (uint)alturaImagem, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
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

    // Traz a imagem mais nova e a segura até Soltar(). Devolve true se há algo novo para o vídeo.
    public bool Pegar(bool mostrarCursor)
    {
#if AUTOTESTE
        if (TelaDeTeste is { } inventada)
        {
            if (TemImagem) return false;                  // tela parada: só a primeira imagem é nova
            CarregarTeste(inventada(larguraImagem, alturaImagem));
            return true;
        }
#endif
        if (duplicacao is null && !Duplicar()) return false;

        var nova = false;
        // A imagem nova pode chegar uns milissegundos depois do pedido: espera um pouco em vez de repetir a anterior.
        var resultado = duplicacao!.AcquireNextFrame(esperaPorImagem, out var info, out var recurso);
        if (resultado.Success)
        {
            emprestado = true;
            using (recurso) quadro = recurso.QueryInterface<ID3D11Texture2D>();
            var medida = quadro.Description;
            if (medida.Width != larguraImagem || medida.Height != alturaImagem) SoltarQuadro();
            else if (info.LastPresentTime != 0 || !TemImagem)
            {
                nova = novaSemUso = TemImagem = true;
                copiaValida = false;
            }
        }
        else if (resultado != Vortice.DXGI.ResultCode.WaitTimeout)
        {
            FecharDuplicacao();
            return false;
        }

        var agora = LerCursor(mostrarCursor);
        var mexeu = agora != cursor;
        cursor = agora;
        return nova || mexeu;
    }

    // Devolve a imagem ao Windows. Se ela era nova e não foi usada (codificador ocupado), guarda uma cópia.
    public void Soltar()
    {
        if (!emprestado) return;
        if (novaSemUso) Copiar();
        SoltarQuadro();
        duplicacao?.ReleaseFrame();
        emprestado = false;
    }

    private void SoltarQuadro()
    {
        quadro?.Dispose();
        quadro = null;
    }

    private void Copiar()
    {
        if (quadro is null) return;
        contexto.CopyResource(tela, quadro);
        copiaValida = true;
        novaSemUso = false;
    }

    private void FecharDuplicacao()
    {
        SoltarQuadro();
        foreach (var vista in fontes.Values) vista.Dispose();
        fontes.Clear();
        duplicacao?.Dispose();
        duplicacao = null;
        emprestado = false;
    }

    // De onde converter agora: da própria imagem emprestada ou, se não der, da cópia.
    private ID3D11VideoProcessorInputView? Fonte()
    {
        if (quadro is not null && !semDireta)
        {
            if (fontes.TryGetValue(quadro.NativePointer, out var pronta)) return pronta;
            try
            {
                var entrada = new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D };
                if (fontes.Count > 8)
                {
                    foreach (var velha in fontes.Values) velha.Dispose();
                    fontes.Clear();
                }
                return fontes[quadro.NativePointer] = video.CreateVideoProcessorInputView(quadro, enumerador, entrada);
            }
            catch (SharpGenException e)
            {
                semDireta = true;
                Registro.Anotar("Converter direto da tela não funciona nesta placa: " + e.Message);
            }
        }
        if (quadro is not null) Copiar();
        return copiaValida ? vistaTela : null;
    }

    private (IntPtr, int, int) LerCursor(bool mostrar)
    {
        var info = new CursorInfo { Tamanho = Marshal.SizeOf<CursorInfo>() };
        var visivel = mostrar && rotacao is ModeRotation.Identity or ModeRotation.Unspecified
            && GetCursorInfo(ref info) && (info.Estado & 1) != 0 && info.Cursor != IntPtr.Zero
            && info.X >= Esquerda - 64 && info.X < Esquerda + LarguraMonitor && info.Y >= Topo - 64 && info.Y < Topo + AlturaMonitor;
        return visivel ? (info.Cursor, info.X - Esquerda, info.Y - Topo) : default;
    }
#if AUTOTESTE
    // Com isto o gravador inteiro roda sem olhar para a tela de ninguém (recebe largura e altura).
    internal static Func<int, int, byte[]>? TelaDeTeste;

    // O teste de qualidade põe uma imagem desenhada no lugar da captura.
    public void CarregarTeste(byte[] bgra)
    {
        contexto.UpdateSubresource(bgra, tela, 0, (uint)(larguraImagem * 4));
        TemImagem = copiaValida = true;
        novaSemUso = false;
    }

    // Põe um cursor do Windows numa posição da imagem de teste; ele entra no próximo Converter.
    public void CursorTeste(IntPtr forma, int x, int y) => cursor = (forma, x, y);

    // Lê um quadro convertido (NV12) de volta da placa: brilho e, depois, a cor.
    public byte[] LerTeste(ID3D11Texture2D destino)
    {
        var descricao = destino.Description;
        descricao.Usage = ResourceUsage.Staging;
        descricao.BindFlags = BindFlags.None;
        descricao.CPUAccessFlags = CpuAccessFlags.Read;
        using var copia = Aparelho.CreateTexture2D(descricao);
        contexto.CopyResource(copia, destino);
        var mapa = contexto.Map(copia, 0, MapMode.Read);
        var dados = new byte[LarguraSaida * AlturaSaida * 3 / 2];
        for (var y = 0; y < AlturaSaida * 3 / 2; y++) Marshal.Copy(mapa.DataPointer + y * (int)mapa.RowPitch, dados, y * LarguraSaida, LarguraSaida);
        contexto.Unmap(copia, 0);
        return dados;
    }
#endif
    // ---- keypad: desenhado por cima de uma cópia do quadro limpo ----

    public void Enviar(byte[] bgra, ID3D11Texture2D textura, int passo) => contexto.UpdateSubresource(bgra, textura, 0, (uint)passo);

    public void CopiarQuadro(ID3D11Texture2D origem, ID3D11Texture2D destino) => contexto.CopyResource(destino, origem);

    public void Carimbar(ID3D11Texture2D destino, ID3D11ShaderResourceView imagem, int x, int y, int largura, int altura) =>
        ponteiro.Carimbar(destino, imagem, x, y, largura, altura, new RawRect(0, 0, LarguraSaida, AlturaSaida));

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
    // false = não há imagem à mão agora (o quadro anterior continua valendo).
    public bool Converter(ID3D11Texture2D destino, RawRect origem)
    {
        if (Fonte() is not { } fonte) return false;
        if (!destinos.TryGetValue(destino.NativePointer, out var vista))
        {
            var descricao = new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D };
            destinos[destino.NativePointer] = vista = video.CreateVideoProcessorOutputView(destino, enumerador, descricao);
        }

        if (rotacao is not (ModeRotation.Identity or ModeRotation.Unspecified))
            origem = new RawRect(0, 0, larguraImagem, alturaImagem);

        var area = Encaixar(origem.Right - origem.Left, origem.Bottom - origem.Top);
        contextoVideo.VideoProcessorSetStreamSourceRect(processador, 0, true, origem);
        contextoVideo.VideoProcessorSetStreamDestRect(processador, 0, true, area);
        var fluxo = new VideoProcessorStream { Enable = true, InputSurface = fonte };
        contextoVideo.VideoProcessorBlt(processador, vista, 0, 1, new[] { fluxo }).CheckError();
        if (cursor.Forma != IntPtr.Zero) ponteiro.Desenhar(destino, cursor.Forma, cursor.X, cursor.Y, origem, area);
        novaSemUso = false;
        return true;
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
        FecharDuplicacao();
        foreach (var vista in destinos.Values) vista.Dispose();
        ponteiro.Dispose();
        vistaTela.Dispose();
        processador.Dispose();
        enumerador.Dispose();
        contextoVideo.Dispose();
        video.Dispose();
        tela.Dispose();
        contexto.Dispose();
        Aparelho.Dispose();
        monitor.Dispose();
        adaptador.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Tamanho, Estado; public IntPtr Cursor; public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
}
