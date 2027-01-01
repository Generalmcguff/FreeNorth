using System;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace FreeNorth.Gravacao;

// O keypad dentro do vídeo: a imagem só é refeita e mandada para a placa quando uma tecla muda; em cada
// quadro a placa de vídeo só carimba o pedacinho.
internal sealed class TecladoNoVideo : IDisposable
{
    private readonly Captura captura;
    private readonly DesenhoDasTeclas desenho;
    private readonly ID3D11Texture2D textura;
    private readonly ID3D11ShaderResourceView vista;
    private readonly int x, y;
    private bool enviado;

    public TecladoNoVideo(Captura captura, OpcoesTeclas opcoes)
    {
        this.captura = captura;
        desenho = new DesenhoDasTeclas(opcoes, captura.AlturaSaida);
        (x, y) = desenho.Lugar(opcoes.X, opcoes.Y, captura.LarguraSaida, captura.AlturaSaida);
        textura = captura.Aparelho.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)desenho.Largura, Height = (uint)desenho.Altura, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
        });
        vista = captura.Aparelho.CreateShaderResourceView(textura);
    }

    // permitido = false apaga todas (jogo fora da frente: o que se digita em outro lugar não aparece)
    public bool Atualizar(bool permitido)
    {
        if (!desenho.Ler(permitido) && enviado) return false;
        captura.Enviar(desenho.Pontos, textura, desenho.Largura * 4);
        enviado = true;
        return true;
    }

    public void Desenhar(ID3D11Texture2D destino) => captura.Carimbar(destino, vista, x, y, desenho.Largura, desenho.Altura);

    public void Dispose()
    {
        vista.Dispose();
        textura.Dispose();
        desenho.Dispose();
    }
}
