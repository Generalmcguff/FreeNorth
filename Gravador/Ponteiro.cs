using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

// Desenha o cursor do mouse direto no quadro que vai para o codificador (NV12: um plano de brilho e
// outro de cor). O desenho dele é copiado para a placa só quando o cursor muda de forma; a cada quadro
// o custo é só o pedacinho onde ele está.
internal sealed class Ponteiro : IDisposable
{
    private const int Maximo = 256;

    private readonly ID3D11Device aparelho;
    private readonly ID3D11DeviceContext contexto;
    private readonly ID3D11Multithread protecao;
    private readonly ID3D11VertexShader vertices;
    private readonly ID3D11PixelShader brilho, cor;
    private readonly ID3D11BlendState mistura;
    private readonly ID3D11SamplerState amostrador;
    private readonly ID3D11RasterizerState recorte;
    private readonly Dictionary<IntPtr, (ID3D11RenderTargetView Brilho, ID3D11RenderTargetView Cor)> planos = new();

    private ID3D11Texture2D? forma;
    private ID3D11ShaderResourceView? vista;
    private int formaLargura, formaAltura, pontaX, pontaY;
    private IntPtr cursor;

    public Ponteiro(ID3D11Device aparelho)
    {
        this.aparelho = aparelho;
        contexto = aparelho.ImmediateContext;
        protecao = aparelho.QueryInterface<ID3D11Multithread>();
        vertices = aparelho.CreateVertexShader(Compilar(Programa, "vs", "vs_4_0"));
        brilho = aparelho.CreatePixelShader(Compilar(Programa, "brilho", "ps_4_0"));
        cor = aparelho.CreatePixelShader(Compilar(Programa, "cor", "ps_4_0"));
        mistura = aparelho.CreateBlendState(BlendDescription.AlphaBlend);
        amostrador = aparelho.CreateSamplerState(SamplerDescription.LinearClamp);
        var tesoura = RasterizerDescription.CullNone;
        tesoura.ScissorEnable = true;
        recorte = aparelho.CreateRasterizerState(tesoura);
    }

    // x, y = posição do mouse em pixels do monitor. O pedaço "origem" do monitor ocupa "area" no quadro.
    public void Desenhar(ID3D11Texture2D destino, IntPtr novo, int x, int y, RawRect origem, RawRect area)
    {
        if (novo != cursor)
        {
            Carregar(novo);
            cursor = novo;
        }
        if (vista is null) return;

        var escalaX = (area.Right - area.Left) / (float)(origem.Right - origem.Left);
        var escalaY = (area.Bottom - area.Top) / (float)(origem.Bottom - origem.Top);
        var esquerda = area.Left + (x - pontaX - origem.Left) * escalaX;
        var topo = area.Top + (y - pontaY - origem.Top) * escalaY;
        var largura = formaLargura * escalaX;
        var altura = formaAltura * escalaY;
        if (esquerda >= area.Right || topo >= area.Bottom || esquerda + largura <= area.Left || topo + altura <= area.Top) return;

        Carimbar(destino, vista, esquerda, topo, largura, altura, area);
    }

    // Põe uma imagem (BGRA já multiplicada pela transparência) num pedaço do quadro, sem sair de "area".
    public void Carimbar(ID3D11Texture2D destino, ID3D11ShaderResourceView imagem, float esquerda, float topo, float largura, float altura, RawRect area)
    {
        var alvos = Planos(destino);
        // a placa é usada também pelo codificador: ninguém mexe no meio do desenho
        protecao.Enter();
        try
        {
            contexto.OMSetBlendState(mistura);
            contexto.RSSetState(recorte);
            contexto.IASetInputLayout(null);
            contexto.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            contexto.VSSetShader(vertices);
            contexto.GSSetShader(null);
            contexto.PSSetShaderResource(0, imagem);
            contexto.PSSetSampler(0, amostrador);

            // o plano de cor tem metade do tamanho do de brilho
            Pintar(alvos.Brilho, brilho, 1);
            Pintar(alvos.Cor, cor, 2);

            contexto.OMSetRenderTargets((ID3D11RenderTargetView)null!);
            contexto.OMSetBlendState(null);
            contexto.RSSetState(null);
        }
        finally { protecao.Leave(); }

        void Pintar(ID3D11RenderTargetView alvo, ID3D11PixelShader tinta, int metade)
        {
            contexto.OMSetRenderTargets(alvo);
            contexto.RSSetViewport(esquerda / metade, topo / metade, largura / metade, altura / metade);
            contexto.RSSetScissorRect(new RawRect(area.Left / metade, area.Top / metade, area.Right / metade, area.Bottom / metade));
            contexto.PSSetShader(tinta);
            contexto.Draw(3, 0);
        }
    }

    private (ID3D11RenderTargetView Brilho, ID3D11RenderTargetView Cor) Planos(ID3D11Texture2D destino)
    {
        if (planos.TryGetValue(destino.NativePointer, out var prontos)) return prontos;
        ID3D11RenderTargetView Plano(Format formato) => aparelho.CreateRenderTargetView(destino,
            new RenderTargetViewDescription { Format = formato, ViewDimension = RenderTargetViewDimension.Texture2D });
        return planos[destino.NativePointer] = (Plano(Format.R8_UNorm), Plano(Format.R8G8_UNorm));
    }

    // Desenha o cursor na memória sobre preto e sobre branco: a diferença dá a transparência.
    private void Carregar(IntPtr icone)
    {
        vista?.Dispose();
        forma?.Dispose();
        (vista, forma) = (null, null);

        if (!GetIconInfo(icone, out var partes)) return;
        var medida = new Imagem();
        var temCor = partes.Cor != IntPtr.Zero;
        var lida = GetObject(temCor ? partes.Cor : partes.Mascara, Marshal.SizeOf<Imagem>(), ref medida) != 0;
        (pontaX, pontaY) = (partes.PontoX, partes.PontoY);
        if (partes.Mascara != IntPtr.Zero) DeleteObject(partes.Mascara);
        if (temCor) DeleteObject(partes.Cor);
        if (!lida) return;

        // sem parte colorida, a máscara traz as duas metades uma em cima da outra
        var l = Math.Clamp(medida.Largura, 1, Maximo);
        var a = Math.Clamp(temCor ? medida.Altura : medida.Altura / 2, 1, Maximo);
        var preto = NaMemoria(icone, l, a, 0);
        var branco = NaMemoria(icone, l, a, 255);
        if (preto is null || branco is null) return;

        var pontos = new byte[l * a * 4];
        for (var i = 0; i < pontos.Length; i += 4)
        {
            var diferenca = branco[i + 1] - preto[i + 1];
            if (diferenca < 0)
            {
                pontos[i + 3] = 255;                       // cursor que inverte a cor (o de texto): fica preto
                continue;
            }
            pontos[i] = preto[i];
            pontos[i + 1] = preto[i + 1];
            pontos[i + 2] = preto[i + 2];
            pontos[i + 3] = (byte)(255 - diferenca);
        }

        (formaLargura, formaAltura) = (l, a);
        forma = aparelho.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)l, Height = (uint)a, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
        });
        contexto.UpdateSubresource(pontos, forma, 0, (uint)(l * 4));
        vista = aparelho.CreateShaderResourceView(forma);
    }

    private static byte[]? NaMemoria(IntPtr icone, int l, int a, byte tom)
    {
        var descricao = new Cabecalho { Tamanho = Marshal.SizeOf<Cabecalho>(), Largura = l, Altura = -a, Planos = 1, Bits = 32 };
        var tintas = CreateCompatibleDC(IntPtr.Zero);
        var bitmap = CreateDIBSection(tintas, ref descricao, 0, out var memoria, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero)
        {
            DeleteDC(tintas);
            return null;
        }
        var antigo = SelectObject(tintas, bitmap);
        var dados = new byte[l * a * 4];
        Array.Fill(dados, tom);
        Marshal.Copy(dados, 0, memoria, dados.Length);
        DrawIconEx(tintas, 0, 0, icone, l, a, 0, IntPtr.Zero, 3);
        GdiFlush();
        Marshal.Copy(memoria, dados, 0, dados.Length);
        SelectObject(tintas, antigo);
        DeleteObject(bitmap);
        DeleteDC(tintas);
        return dados;
    }

    // As cores do cursor já vêm multiplicadas pela transparência; a conversão é a mesma do vídeo (BT.709).
    private const string Programa = @"
Texture2D t : register(t0);
SamplerState s : register(s0);
struct V { float4 p : SV_Position; float2 uv : TEXCOORD; };
V vs(uint id : SV_VertexID) { V o; o.uv = float2((id << 1) & 2, id & 2); o.p = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1); return o; }
static const float3 peso = float3(0.2126, 0.7152, 0.0722);
float4 brilho(V i) : SV_Target
{
    if (i.uv.x > 1 || i.uv.y > 1) discard;
    float4 c = t.Sample(s, i.uv);
    return float4(dot(c.rgb, peso) * 219.0 / 255.0 + c.a * 16.0 / 255.0, 0, 0, c.a);
}
float4 cor(V i) : SV_Target
{
    if (i.uv.x > 1 || i.uv.y > 1) discard;
    float4 c = t.Sample(s, i.uv);
    float y = dot(c.rgb, peso);
    float2 uv = float2((c.b - y) / 1.8556, (c.r - y) / 1.5748) * 224.0 / 255.0 + c.a * 128.0 / 255.0;
    return float4(uv, 0, c.a);
}";

    internal static byte[] Compilar(string programa, string entrada, string alvo)
    {
        var fonte = Encoding.ASCII.GetBytes(programa);
        var resultado = D3DCompile(fonte, fonte.Length, null, IntPtr.Zero, IntPtr.Zero, entrada, alvo, 0, 0, out var codigo, out var erros);
        if (erros != IntPtr.Zero) new Blob(erros).Dispose();
        if (resultado < 0) throw new InvalidOperationException(F($"A placa de vídeo não aceitou o desenho (0x{resultado:X8})."));
        using var pronto = new Blob(codigo);
        var bytes = new byte[(int)(nuint)pronto.BufferSize];
        Marshal.Copy(pronto.BufferPointer, bytes, 0, bytes.Length);
        return bytes;
    }

    public void Dispose()
    {
        foreach (var (a, b) in planos.Values)
        {
            a.Dispose();
            b.Dispose();
        }
        vista?.Dispose();
        forma?.Dispose();
        recorte.Dispose();
        amostrador.Dispose();
        mistura.Dispose();
        cor.Dispose();
        brilho.Dispose();
        vertices.Dispose();
        protecao.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public int Icone, PontoX, PontoY; public IntPtr Mascara, Cor; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Imagem { public int Tipo, Largura, Altura, BytesPorLinha; public short Planos, Bits; public IntPtr Dados; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Cabecalho { public int Tamanho, Largura, Altura; public short Planos, Bits; public int Compressao, Bytes, PorMetroX, PorMetroY, Cores, Importantes; }

    [DllImport("d3dcompiler_47.dll")]
    private static extern int D3DCompile(byte[] fonte, nint tamanho, string? nome, IntPtr definicoes, IntPtr incluir, string entrada, string alvo, uint opcoes1, uint opcoes2, out IntPtr codigo, out IntPtr erros);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icone, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr tintas, int x, int y, IntPtr icone, int largura, int altura, int passo, IntPtr pincel, int opcoes);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObject(IntPtr objeto, int tamanho, ref Imagem imagem);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr tintas);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr tintas, ref Cabecalho descricao, uint uso, out IntPtr memoria, IntPtr secao, uint inicio);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr tintas, IntPtr objeto);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr tintas);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr objeto);
}
