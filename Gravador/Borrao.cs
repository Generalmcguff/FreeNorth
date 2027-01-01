using System;
using System.Collections.Generic;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FreeNorth.Gravacao;

public enum Desfoque { Nenhum, Leve, Medio, Forte }

// Motion blur: cada quadro que sai é a média dos últimos quadros do original, numa passada só da placa de
// vídeo. O processador não toca nos pontos da imagem.
internal sealed class Borrao : IDisposable
{
    private const int Maximo = 8;

    private readonly ID3D11Device aparelho;
    private readonly ID3D11DeviceContext contexto;
    private readonly ID3D11VertexShader vertices;
    private readonly ID3D11PixelShader media;
    private readonly ID3D11Buffer constantes;
    private readonly float[] pesos;
    private readonly ID3D11Texture2D[] anel;                 // os últimos quadros do original
    private readonly ID3D11ShaderResourceView[] brilho, cor;
    private readonly Dictionary<IntPtr, (ID3D11RenderTargetView Brilho, ID3D11RenderTargetView Cor)> planos = new();
    private readonly int largura, altura;
    private int novo = -1, guardados;

    // O vídeo sai a 60 fps quando o original é mais rápido: é juntando os quadros a mais que o borrão fica natural.
    public static int FpsDeSaida(int original) => original > 72 ? 60 : original;

    // quantos quadros do original entram em cada quadro do vídeo novo
    public static int Quadros(int original, int saida, Desfoque forca)
    {
        var passo = original / (double)saida;
        var quantos = passo > 1.5 ? (int)Math.Round(passo * (int)forca) : forca switch { Desfoque.Leve => 2, Desfoque.Medio => 3, _ => 5 };
        return Math.Clamp(quantos, 2, Maximo);
    }

    public Borrao(ID3D11Device aparelho, int largura, int altura, int original, int saida, Desfoque forca)
    {
        (this.aparelho, this.largura, this.altura) = (aparelho, largura, altura);
        contexto = aparelho.ImmediateContext;
        var quantos = Quadros(original, saida, forca);
        // juntando quadros de um vídeo mais rápido todos pesam igual, como o obturador de uma câmera;
        // na mesma taxa, o mais novo pesa mais para a imagem não perder a forma
        pesos = new float[quantos];
        for (var i = 0; i < quantos; i++) pesos[i] = original > saida * 1.5 ? 1 : quantos - i;

        vertices = aparelho.CreateVertexShader(Ponteiro.Compilar(Programa, "vs", "vs_4_0"));
        media = aparelho.CreatePixelShader(Ponteiro.Compilar(Programa, "ps", "ps_4_0"));
        constantes = aparelho.CreateBuffer(new BufferDescription(Maximo * sizeof(float), BindFlags.ConstantBuffer));

        var descricao = new Texture2DDescription
        {
            Width = (uint)largura, Height = (uint)altura, MipLevels = 1, ArraySize = 1, Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
        };
        anel = new ID3D11Texture2D[quantos];
        brilho = new ID3D11ShaderResourceView[quantos];
        cor = new ID3D11ShaderResourceView[quantos];
        for (var i = 0; i < quantos; i++)
        {
            anel[i] = aparelho.CreateTexture2D(descricao);
            brilho[i] = Vista(anel[i], Format.R8_UNorm);
            cor[i] = Vista(anel[i], Format.R8G8_UNorm);
        }

        ID3D11ShaderResourceView Vista(ID3D11Texture2D textura, Format formato) => aparelho.CreateShaderResourceView(textura,
            new ShaderResourceViewDescription
            {
                Format = formato, ViewDimension = ShaderResourceViewDimension.Texture2D,
                Texture2D = new Texture2DShaderResourceView { MipLevels = 1 },
            });
    }

    // onde copiar o próximo quadro do original
    public ID3D11Texture2D Guardar()
    {
        novo = (novo + 1) % anel.Length;
        guardados = Math.Min(anel.Length, guardados + 1);
        return anel[novo];
    }

    // depois de um corte, o que veio antes não pode virar rastro
    public void Esquecer() => guardados = 0;

    public void Misturar(ID3D11Texture2D destino)
    {
        var partes = new float[Maximo];
        var soma = 0f;
        for (var i = 0; i < guardados; i++) soma += pesos[i];
        for (var i = 0; i < guardados; i++) partes[i] = pesos[i] / soma;
        contexto.UpdateSubresource(partes, constantes);

        if (!planos.TryGetValue(destino.NativePointer, out var alvos))
        {
            ID3D11RenderTargetView Plano(Format formato) => aparelho.CreateRenderTargetView(destino,
                new RenderTargetViewDescription { Format = formato, ViewDimension = RenderTargetViewDimension.Texture2D });
            planos[destino.NativePointer] = alvos = (Plano(Format.R8_UNorm), Plano(Format.R8G8_UNorm));
        }

        contexto.IASetInputLayout(null);
        contexto.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        contexto.VSSetShader(vertices);
        contexto.PSSetShader(media);
        contexto.PSSetConstantBuffer(0, constantes);
        Pintar(alvos.Brilho, brilho, 1);
        Pintar(alvos.Cor, cor, 2);      // o plano de cor tem metade do tamanho

        void Pintar(ID3D11RenderTargetView alvo, ID3D11ShaderResourceView[] fontes, int metade)
        {
            contexto.OMSetRenderTargets(alvo);
            contexto.RSSetViewport(0, 0, largura / metade, altura / metade);
            for (var i = 0; i < Maximo; i++)
                contexto.PSSetShaderResource((uint)i, i < guardados ? fontes[(novo - i + anel.Length) % anel.Length] : null!);
            contexto.Draw(3, 0);
            for (var i = 0; i < Maximo; i++) contexto.PSSetShaderResource((uint)i, null!);     // solta para a próxima cópia
            contexto.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        }
    }

    private const string Programa = @"
Texture2D t0 : register(t0); Texture2D t1 : register(t1); Texture2D t2 : register(t2); Texture2D t3 : register(t3);
Texture2D t4 : register(t4); Texture2D t5 : register(t5); Texture2D t6 : register(t6); Texture2D t7 : register(t7);
cbuffer c : register(b0) { float4 a; float4 b; };
float4 vs(uint id : SV_VertexID) : SV_Position { float2 uv = float2((id << 1) & 2, id & 2); return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1); }
float4 ps(float4 p : SV_Position) : SV_Target
{
    int3 q = int3(p.xy, 0);
    return t0.Load(q) * a.x + t1.Load(q) * a.y + t2.Load(q) * a.z + t3.Load(q) * a.w
         + t4.Load(q) * b.x + t5.Load(q) * b.y + t6.Load(q) * b.z + t7.Load(q) * b.w;
}";

    public void Dispose()
    {
        foreach (var (a, b) in planos.Values)
        {
            a.Dispose();
            b.Dispose();
        }
        for (var i = 0; i < anel.Length; i++)
        {
            brilho[i].Dispose();
            cor[i].Dispose();
            anel[i].Dispose();
        }
        constantes.Dispose();
        media.Dispose();
        vertices.Dispose();
    }
}
