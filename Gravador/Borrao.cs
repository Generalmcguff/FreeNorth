using System;
using System.Collections.Generic;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FreeNorth.Gravacao;

// Motion blur como o de uma câmera: a placa de vídeo mede para onde cada parte da imagem andou desde o quadro
// anterior e borra o quadro nessa direção. Nenhum quadro é jogado fora nem misturado com outro, então o vídeo
// continua tão fluido quanto o original. O processador não toca nos pontos da imagem.
internal sealed class Borrao : IDisposable
{
    // 100% = obturador aberto por 1/24 s: rastro bem forte, igual em 30, 60 ou 144 fps
    private const double ObturadorMaximo = 1.0 / 24;

    private readonly ID3D11Device aparelho;
    private readonly ID3D11DeviceContext contexto;
    private readonly ID3D11VertexShader vertices;
    private readonly ID3D11PixelShader reduzir, buscar, mediana, marcar, borrar;
    private readonly ID3D11Buffer constantes;
    private readonly ID3D11SamplerState linear;
    private readonly int largura, altura;
    private readonly float quadrosDeRastro;

    // os três últimos quadros: a imagem e uma versão pequena dela (1/4, 1/8 e 1/16)
    private sealed class Quadro : IDisposable
    {
        public required ID3D11Texture2D Imagem, Pequena;
        public required ID3D11ShaderResourceView Brilho, Cor, Niveis;
        public required ID3D11RenderTargetView AlvoPequena;
        public bool Reduzido;

        public void Dispose()
        {
            AlvoPequena.Dispose();
            Niveis.Dispose();
            Cor.Dispose();
            Brilho.Dispose();
            Pequena.Dispose();
            Imagem.Dispose();
        }
    }

    private sealed record Campo(ID3D11Texture2D Textura, ID3D11ShaderResourceView Ler, ID3D11RenderTargetView Escrever, int Largura, int Altura);

    private readonly Quadro[] quadros = new Quadro[3];
    private readonly Campo grosso, medio, fino, limpo;
    private readonly Campo parado;     // 1 = detalhe parado por cima do movimento
    private readonly Dictionary<IntPtr, (ID3D11RenderTargetView Brilho, ID3D11RenderTargetView Cor)> planos = new();
    private int novo = -1, guardados;

    public Borrao(ID3D11Device aparelho, int largura, int altura, int fpsDaFonte, int forca)
    {
        (this.aparelho, this.largura, this.altura) = (aparelho, largura, altura);
        contexto = aparelho.ImmediateContext;
        quadrosDeRastro = (float)(Math.Clamp(forca, 1, 100) / 100.0 * ObturadorMaximo * fpsDaFonte);

        vertices = aparelho.CreateVertexShader(Ponteiro.Compilar(Programa, "vs", "vs_5_0"));
        reduzir = Pixel("reduzir");
        buscar = Pixel("buscar");
        mediana = Pixel("mediana");
        marcar = Pixel("marcar");
        borrar = Pixel("borrar");
        constantes = aparelho.CreateBuffer(new BufferDescription(8 * sizeof(float), BindFlags.ConstantBuffer));
        linear = aparelho.CreateSamplerState(SamplerDescription.LinearClamp);

        for (var i = 0; i < quadros.Length; i++)
        {
            var imagem = aparelho.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)largura, Height = (uint)altura, MipLevels = 1, ArraySize = 1, Format = Format.NV12,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            });
            var pequena = aparelho.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)(largura / 4), Height = (uint)(altura / 4), MipLevels = 3, ArraySize = 1, Format = Format.R8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips,
            });
            quadros[i] = new Quadro
            {
                Imagem = imagem, Pequena = pequena,
                Brilho = Plano(imagem, Format.R8_UNorm), Cor = Plano(imagem, Format.R8G8_UNorm),
                Niveis = aparelho.CreateShaderResourceView(pequena),
                AlvoPequena = aparelho.CreateRenderTargetView(pequena),
            };
        }
        grosso = Vetores(16);
        medio = Vetores(8);
        fino = Vetores(4);
        limpo = Vetores(4);
        parado = Vetores(1, Format.R8_UNorm);

        ID3D11PixelShader Pixel(string nome) => aparelho.CreatePixelShader(Ponteiro.Compilar(Programa, nome, "ps_5_0"));

        ID3D11ShaderResourceView Plano(ID3D11Texture2D textura, Format formato) => aparelho.CreateShaderResourceView(textura,
            new ShaderResourceViewDescription
            {
                Format = formato, ViewDimension = ShaderResourceViewDimension.Texture2D,
                Texture2D = new Texture2DShaderResourceView { MipLevels = 1 },
            });

        Campo Vetores(int divisor, Format formato = Format.R16G16B16A16_Float)
        {
            var (l, a) = (Math.Max(1, largura / divisor), Math.Max(1, altura / divisor));
            var textura = aparelho.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)l, Height = (uint)a, MipLevels = 1, ArraySize = 1, Format = formato,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            });
            return new Campo(textura, aparelho.CreateShaderResourceView(textura), aparelho.CreateRenderTargetView(textura), l, a);
        }
    }

    // onde copiar o próximo quadro do original
    public ID3D11Texture2D Guardar()
    {
        novo = (novo + 1) % quadros.Length;
        guardados = Math.Min(quadros.Length, guardados + 1);
        quadros[novo].Reduzido = false;
        return quadros[novo].Imagem;
    }

    // depois de um corte, o quadro de antes não serve para medir o movimento
    public void Esquecer() => guardados = 0;

    // o último quadro guardado, borrado, vai para o destino
    public void Misturar(ID3D11Texture2D destino)
    {
        var atual = quadros[novo];
        var anterior = quadros[(novo + quadros.Length - 1) % quadros.Length];
        // o de antes do anterior só serve para saber o que está mesmo parado
        var maisAtras = guardados < 3 ? anterior : quadros[(novo + quadros.Length - 2) % quadros.Length];

        if (!planos.TryGetValue(destino.NativePointer, out var alvos))
        {
            ID3D11RenderTargetView Plano(Format formato) => aparelho.CreateRenderTargetView(destino,
                new RenderTargetViewDescription { Format = formato, ViewDimension = RenderTargetViewDimension.Texture2D });
            planos[destino.NativePointer] = alvos = (Plano(Format.R8_UNorm), Plano(Format.R8G8_UNorm));
        }

        contexto.IASetInputLayout(null);
        contexto.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        contexto.VSSetShader(vertices);
        contexto.PSSetConstantBuffer(0, constantes);
        contexto.PSSetSampler(0, linear);

        var rastro = guardados < 2 ? 0 : quadrosDeRastro;
        if (rastro > 0)
        {
            Reduzir(atual);
            Reduzir(anterior);
            Buscar(grosso, null, 2, raio: 6, janela: 2);
            Buscar(medio, grosso, 1, raio: 2, janela: 2);
            Buscar(fino, medio, 0, raio: 1, janela: 1);
            Constantes(0, 0, 0, 0, fino.Largura, fino.Altura, 0, 0);
            Pintar(mediana, limpo.Escrever, limpo.Largura, limpo.Altura, null, null, fino.Ler);
            Constantes(0, 0, 0, 0, 1f / largura, 1f / altura, 0, 0);
            Pintar(marcar, parado.Escrever, largura, altura, null, anterior.Brilho, limpo.Ler, atual.Brilho, maisAtras.Brilho);
        }

#if AUTOTESTE
        if (rastro > 0) Medir();
#endif

        var maximo = largura * 0.11f;     // um giro muito rápido não vira uma faixa lisa
        Constantes(rastro, maximo, 1, 0, 1f / largura, 1f / altura, 0, 0);
        Pintar(borrar, alvos.Brilho, largura, altura, atual.Brilho, null, limpo.Ler, null, null, parado.Ler);
        Constantes(rastro, maximo, 2, 0, 1f / largura, 1f / altura, 0, 0);     // o plano de cor tem metade do tamanho
        Pintar(borrar, alvos.Cor, largura / 2, altura / 2, atual.Cor, null, limpo.Ler, null, null, parado.Ler);

        void Reduzir(Quadro quadro)
        {
            if (quadro.Reduzido) return;
            Constantes(1f / largura, 1f / altura, 0, 0, 0, 0, 0, 0);
            Pintar(reduzir, quadro.AlvoPequena, largura / 4, altura / 4, quadro.Brilho);
            contexto.GenerateMips(quadro.Niveis);
            quadro.Reduzido = true;
        }

        void Buscar(Campo saida, Campo? pai, int nivel, int raio, int janela)
        {
            Constantes(nivel, raio, janela, pai is null ? 0 : 1, saida.Largura, saida.Altura, pai?.Largura ?? 1, pai?.Altura ?? 1);
            Pintar(buscar, saida.Escrever, saida.Largura, saida.Altura, atual.Niveis, anterior.Niveis, pai?.Ler);
        }
    }

#if AUTOTESTE
    // para o teste: que parte do campo de movimento bate com o movimento verdadeiro (em pontos por quadro)
    internal static (int X, int Y) Verdade;
    internal static readonly List<double> Acertos = new();
    internal static string Detalhe = "";
    private ID3D11Texture2D? copiaDoCampo;
    private int medidos;

    private void Medir()
    {
        if (Verdade == default || ++medidos % 25 != 0) return;
        copiaDoCampo ??= aparelho.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)limpo.Largura, Height = (uint)limpo.Altura, MipLevels = 1, ArraySize = 1, Format = Format.R16G16B16A16_Float,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        contexto.CopyResource(copiaDoCampo, limpo.Textura);
        var lido = contexto.Map(copiaDoCampo, 0, MapMode.Read);
        var certos = 0;
        double custo = 0;
        var cortados = 0;
        var linha = new short[limpo.Largura * 4];
        for (var y = 0; y < limpo.Altura; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(lido.DataPointer + y * (int)lido.RowPitch, linha, 0, linha.Length);
            for (var x = 0; x < limpo.Largura; x++)
            {
                var vx = (float)BitConverter.Int16BitsToHalf(linha[x * 4]) * 4;
                var vy = (float)BitConverter.Int16BitsToHalf(linha[x * 4 + 1]) * 4;
                if (Math.Abs(vx - Verdade.X) <= 4 && Math.Abs(vy - Verdade.Y) <= 4) certos++;
                var c = (float)BitConverter.Int16BitsToHalf(linha[x * 4 + 2]);
                custo += c;
                if (c > 0.16f) cortados++;
            }
        }
        contexto.Unmap(copiaDoCampo, 0);
        Acertos.Add(certos / (double)(limpo.Largura * limpo.Altura));
        Detalhe = $"custo médio {custo / (limpo.Largura * limpo.Altura):0.000}, acima do corte {cortados / (double)(limpo.Largura * limpo.Altura):P0}, rastro {quadrosDeRastro:0.0} quadros";
    }
#endif

    private void Constantes(params float[] valores) => contexto.UpdateSubresource(valores, constantes);

    private void Pintar(ID3D11PixelShader programa, ID3D11RenderTargetView alvo, int l, int a, params ID3D11ShaderResourceView?[] fontes)
    {
        contexto.OMSetRenderTargets(alvo);
        contexto.RSSetViewport(0, 0, l, a);
        contexto.PSSetShader(programa);
        for (var i = 0; i < fontes.Length; i++) contexto.PSSetShaderResource((uint)i, fontes[i]!);
        contexto.Draw(3, 0);
        for (var i = 0; i < fontes.Length; i++) contexto.PSSetShaderResource((uint)i, null!);     // solta para o próximo passo
        contexto.OMSetRenderTargets((ID3D11RenderTargetView)null!);
    }

    private const string Programa = @"
cbuffer c : register(b0) { float4 p0; float4 p1; };
SamplerState suave : register(s0);
Texture2D A : register(t0);     // quadro atual
Texture2D B : register(t1);     // quadro anterior
Texture2D V : register(t2);     // para onde cada parte andou
Texture2D C : register(t3);     // brilho do quadro atual
Texture2D D : register(t4);     // brilho de dois quadros atrás
Texture2D M : register(t5);     // onde há detalhe parado

float4 vs(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
}

// brilho em 1/4 do tamanho: a média de cada bloco de 4x4
float reduzir(float4 p : SV_Position) : SV_Target
{
    float2 uv = p.xy * 4 * p0.xy;
    float2 d = p0.xy;
    return 0.25 * (A.SampleLevel(suave, uv + float2(-d.x, -d.y), 0).r + A.SampleLevel(suave, uv + float2(d.x, -d.y), 0).r
                 + A.SampleLevel(suave, uv + float2(-d.x, d.y), 0).r + A.SampleLevel(suave, uv + float2(d.x, d.y), 0).r);
}

// quanto o pedaço em volta de q difere do pedaço do quadro anterior que estava v pontos atrás
float Custo(int2 q, float2 v, int nivel, int janela, int2 tamanho)
{
    float soma = 0;
    int2 passo = int2(v);
    [loop] for (int j = -janela; j <= janela; j++)
    [loop] for (int i = -janela; i <= janela; i++)
    {
        int2 a = clamp(q + int2(i, j), 0, tamanho - 1);
        int2 b = clamp(a - passo, 0, tamanho - 1);
        soma += abs(A.Load(int3(a, nivel)).r - B.Load(int3(b, nivel)).r);
    }
    float quantos = (2 * janela + 1) * (2 * janela + 1);
    return soma / quantos + 0.0012 * length(v);     // na dúvida, o que anda menos
}

float4 buscar(float4 p : SV_Position) : SV_Target
{
    int2 q = int2(p.xy);
    int nivel = (int)p0.x, raio = (int)p0.y, janela = (int)p0.z;
    int2 tamanho = int2(p1.xy);
    float2 melhor = 0;
    float custo = Custo(q, melhor, nivel, janela, tamanho);
    if (p0.w > 0.5)
    {
        // parte do que o nível maior achou aqui e nos vizinhos
        int2 pai = int2(p1.zw);
        int2 vizinhos[5] = { int2(0, 0), int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1) };
        [loop] for (int k = 0; k < 5; k++)
        {
            float2 v = round(V.Load(int3(clamp(q / 2 + vizinhos[k], 0, pai - 1), 0)).xy * 2);
            float c = Custo(q, v, nivel, janela, tamanho);
            if (c < custo) { custo = c; melhor = v; }
        }
    }
    float2 centro = melhor;
    [loop] for (int y = -raio; y <= raio; y++)
    [loop] for (int x = -raio; x <= raio; x++)
    {
        float2 v = centro + float2(x, y);
        float c = Custo(q, v, nivel, janela, tamanho);
        if (c < custo) { custo = c; melhor = v; }
    }
    return float4(melhor, custo, 0);
}

// tira os vetores soltos: fica o mais parecido com os 8 vizinhos
float4 mediana(float4 p : SV_Position) : SV_Target
{
    int2 q = int2(p.xy), tamanho = int2(p1.xy);
    float4 v[9];
    [unroll] for (int k = 0; k < 9; k++) v[k] = V.Load(int3(clamp(q + int2(k % 3 - 1, k / 3 - 1), 0, tamanho - 1), 0));
    float menor = 1e9;
    float2 escolhido = v[4].xy;
    [unroll] for (int a = 0; a < 9; a++)
    {
        float soma = 0;
        [unroll] for (int b = 0; b < 9; b++) soma += distance(v[a].xy, v[b].xy);
        if (soma < menor) { menor = soma; escolhido = v[a].xy; }
    }
    return float4(escolhido, v[4].z, 0);
}

// Mira, placar e keypad ficam nítidos: é o ponto que não mudou nos três últimos quadros e que, se andasse
// junto com o que está em volta, teria de ter mudado. Área lisa que anda não muda, mas combina: não entra.
float marcar(float4 p : SV_Position) : SV_Target
{
    float2 um = p1.xy;
    float2 uv = p.xy * um;
    float2 v = V.SampleLevel(suave, uv, 0).xy * 4;     // pontos por quadro
    if (length(v) < 1) return 0;
    float aqui = C.SampleLevel(suave, uv, 0).r;
    float mudou = max(abs(aqui - B.SampleLevel(suave, uv, 0).r), abs(aqui - D.SampleLevel(suave, uv, 0).r));
    float destoa = abs(aqui - B.SampleLevel(suave, uv - v * um, 0).r);
    return (1 - smoothstep(0.03, 0.08, mudou)) * smoothstep(0.04, 0.12, destoa);
}

float4 borrar(float4 p : SV_Position) : SV_Target
{
    float2 onde = p.xy * p0.z;          // posição no quadro inteiro
    float2 um = p1.xy;
    float2 uv = onde * um;
    float4 medido = V.SampleLevel(suave, uv, 0);
    float2 rastro = medido.xy * 4 * p0.x;
    float comprimento = length(rastro);
    if (comprimento > p0.y) { rastro *= p0.y / comprimento; comprimento = p0.y; }
    float4 nitido = A.SampleLevel(suave, uv, 0);
    // parado, ou a imagem trocou de vez (corte, clarão): fica nítido
    if (comprimento < 1 || medido.z > 0.16) return nitido;
    float fica = M.SampleLevel(suave, uv, 0).r;
    if (fica > 0.99) return nitido;

    int n = clamp((int)ceil(comprimento / 2), 2, 48);
    float4 soma = 0;
    float peso = 0;
    [loop] for (int i = 0; i < n; i++)
    {
        float2 ponto = uv + rastro * ((i + 0.5) / n - 0.5) * um;
        // o que está parado pesa pouco, para não vazar no rastro do que anda
        float preso = max(M.SampleLevel(suave, ponto, 0).r, 1 - saturate(length(V.SampleLevel(suave, ponto, 0).xy) * 4));
        float w = 1 - 0.95 * preso;
        soma += A.SampleLevel(suave, ponto, 0) * w;
        peso += w;
    }
    return lerp(soma / peso, nitido, fica);
}";

    public void Dispose()
    {
        foreach (var (a, b) in planos.Values)
        {
            a.Dispose();
            b.Dispose();
        }
        foreach (var quadro in quadros) quadro?.Dispose();
        foreach (var campo in new[] { grosso, medio, fino, limpo, parado })
        {
            campo.Escrever.Dispose();
            campo.Ler.Dispose();
            campo.Textura.Dispose();
        }
#if AUTOTESTE
        copiaDoCampo?.Dispose();
#endif
        linear.Dispose();
        constantes.Dispose();
        reduzir.Dispose();
        buscar.Dispose();
        mediana.Dispose();
        marcar.Dispose();
        borrar.Dispose();
        vertices.Dispose();
    }
}
