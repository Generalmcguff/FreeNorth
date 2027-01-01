using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FreeNorth.Gravacao;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace FreeNorth.Interface;

// Quadros-chave tirados do vídeo numa linha de execução à parte: os pequenos da linha do tempo e a prévia
// enquanto se arrasta. Um quadro-chave sai sozinho em poucos milissegundos; um pulo do player leva 160.
internal sealed class Miniaturas : IDisposable
{
    private readonly string caminho;
    private readonly int largura, altura, guardar;
    private readonly bool naPlaca;
    private readonly Dispatcher tela = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<double, ImageSource> prontas = new();     // só mexido na linha da tela
    private readonly object trava = new();
    private readonly AutoResetEvent haPedido = new(false);
    private Queue<double> fila = new();
    private volatile bool fim;
    private Thread? linha;

    public event Action? Chegou;

    public Miniaturas(string caminho, int largura, int altura, bool naPlaca, int guardar) =>
        (this.caminho, this.largura, this.altura, this.naPlaca, this.guardar) = (caminho, largura, altura, naPlaca, guardar);

    public int Prontas => prontas.Count;
    public void Esquecer() => prontas.Clear();
    public bool Tem(double tempo) => prontas.ContainsKey(tempo);

    // A do tempo pedido ou, enquanto ela não chega, a mais próxima que já existe.
    public ImageSource? Perto(double tempo) =>
        prontas.TryGetValue(tempo, out var certa) ? certa
        : prontas.Count == 0 ? null : prontas.MinBy(p => Math.Abs(p.Key - tempo)).Value;

    // Os tempos (quadros-chave) que aparecem agora. Troca o que ainda estava na fila.
    public void Pedir(IEnumerable<double> tempos)
    {
        var faltam = tempos.Distinct().Where(t => !prontas.ContainsKey(t)).ToList();
        if (faltam.Count == 0 || fim) return;
        lock (trava) fila = new Queue<double>(faltam);
        if (linha is null)
        {
            linha = new Thread(Rodar) { IsBackground = true, Name = "Miniaturas", Priority = ThreadPriority.BelowNormal };
            linha.Start();
        }
        haPedido.Set();
    }

    internal static IMFSourceReader Abrir(string caminho, int largura, int altura, bool naPlaca, out IDisposable? soltar)
    {
        MediaFactory.MFStartup(false).CheckError();
        soltar = null;
        using var atributos = MediaFactory.MFCreateAttributes(3);
        atributos.Set(SourceReaderAttributeKeys.EnableAdvancedVideoProcessing, 1u);
        atributos.Set(new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee"), 1u);     // baixa latência: entrega o primeiro quadro sem juntar vários antes
        if (naPlaca)
        {
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out ID3D11Device? aparelho).CheckError();
            using (var protecao = aparelho!.QueryInterface<ID3D11Multithread>()) protecao.SetMultithreadProtected(true);
            var gerente = MediaFactory.MFCreateDXGIDeviceManager();
            gerente.ResetDevice(aparelho).CheckError();
            atributos.Set(SourceReaderAttributeKeys.D3DManager, gerente);
            soltar = new Soltar(gerente, aparelho);
        }
        var leitor = MediaFactory.MFCreateSourceReaderFromURL(caminho, atributos);
        leitor.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        leitor.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
        using var tipo = MediaFactory.MFCreateMediaType();
        tipo.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        tipo.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
        tipo.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)largura << 32) | (uint)altura);
        leitor.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, tipo);
        return leitor;
    }

    private sealed record Soltar(IDisposable Gerente, IDisposable Aparelho) : IDisposable
    {
        public void Dispose()
        {
            Gerente.Dispose();
            Aparelho.Dispose();
        }
    }

    private void Rodar()
    {
        IDisposable? soltar = null;
        try
        {
            IMFSourceReader leitor;
            try { leitor = Abrir(caminho, largura, altura, naPlaca, out soltar); }
            catch (Exception e) when (naPlaca && e is SharpGenException or COMException)
            {
                leitor = Abrir(caminho, largura, altura, false, out soltar);     // sem a placa, vai no processador
            }
            using (leitor)
            {
                var deCabecaParaBaixo = false;
                using (var atual = leitor.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
                {
                    try { deCabecaParaBaixo = (int)atual.GetUInt32(MediaTypeAttributeKeys.DefaultStride) < 0; }
                    catch (SharpGenException) { }
                }

                while (!fim)
                {
                    haPedido.WaitOne();
                    while (!fim)
                    {
                        double tempo;
                        lock (trava)
                        {
                            if (!fila.TryDequeue(out tempo)) break;
                        }
                        if (Ler(leitor, tempo, largura, altura, deCabecaParaBaixo) is not { } imagem) continue;
                        var quando = tempo;
                        tela.BeginInvoke(() =>
                        {
                            if (fim) return;
                            if (prontas.Count >= guardar) prontas.Clear();     // para não encher a memória: recomeça
                            prontas[quando] = imagem;
                            Chegou?.Invoke();
                        });
                    }
                }
            }
        }
        catch (Exception e) when (e is SharpGenException or COMException or InvalidOperationException)
        {
            Registro.Anotar("Quadros do vídeo: " + e.Message);     // o editor funciona sem eles
        }
        finally { soltar?.Dispose(); }
    }

    internal static ImageSource? Ler(IMFSourceReader leitor, double tempo, int Largura, int Altura, bool deCabecaParaBaixo)
    {
        leitor.SetCurrentPosition((long)((tempo + 0.001) * Relogio.Segundo));
        for (var tentativa = 0; tentativa < 30; tentativa++)
        {
            using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out _);
            if (amostra is null)
            {
                if ((avisos & SourceReaderFlag.EndOfStream) != 0) return null;
                continue;
            }
            var passo = Largura * 4;
            var pontos = new byte[passo * Altura];
            using (var memoria = amostra.ConvertToContiguousBuffer())
            {
                memoria.Lock(out var ponteiro, out _, out var tamanho);
                Marshal.Copy(ponteiro, pontos, 0, Math.Min(tamanho, pontos.Length));
                memoria.Unlock();
            }
            if (deCabecaParaBaixo)
            {
                var certo = new byte[pontos.Length];
                for (var y = 0; y < Altura; y++) Buffer.BlockCopy(pontos, y * passo, certo, (Altura - 1 - y) * passo, passo);
                pontos = certo;
            }
            var imagem = BitmapSource.Create(Largura, Altura, 96, 96, PixelFormats.Bgr32, null, pontos, passo);
            imagem.Freeze();
            return imagem;
        }
        return null;
    }

    public void Dispose()
    {
        fim = true;
        haPedido.Set();
    }
}
