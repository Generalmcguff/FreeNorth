#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Vortice.MediaFoundation;

namespace FreeNorth.Gravacao;

// Motion blur: mede o rastro de uma barra que anda, confere o corte e quanto processador a cópia gasta.
internal static class TesteDeBorrao
{
    // quanto demora e quanto processador gasta num vídeo de verdade
    public static int Medir(string fonte, string pasta)
    {
        var texto = new StringBuilder();
        var linha = new Thread(() =>
        {
            try
            {
                MediaFactory.MFStartup(false).CheckError();
                Directory.CreateDirectory(pasta);
                foreach (var velho in Directory.GetFiles(pasta, "video*.mp4")) File.Delete(velho);
                var original = Path.Combine(pasta, "video.mp4");
                File.Copy(fonte, original);
                var dados = Editor.Examinar(original);
                texto.AppendLine($"original: {dados.Segundos:0.0}s, {dados.Fps} fps, {dados.Largura}x{dados.Altura}, {dados.Bytes / 1e6:0} MB");
                var inteiro = new[] { new Trecho(0, dados.Segundos) };
                foreach (var (nome, nivel, forca) in new[]
                {
                    ("comprimir sem blur", Compactacao.Leve, Desfoque.Nenhum), ("blur leve", Compactacao.Nao, Desfoque.Leve),
                    ("blur forte", Compactacao.Nao, Desfoque.Forte),
                })
                {
                    var processo = Process.GetCurrentProcess();
                    var cpu = processo.TotalProcessorTime;
                    var relogio = Stopwatch.StartNew();
                    var pedido = new PedidoDeEdicao(inteiro, Array.Empty<int>(), nivel, forca);
                    var saida = Editor.Salvar(original, pedido, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
                    var levou = relogio.Elapsed.TotalSeconds;
                    processo.Refresh();
                    var gasto = (processo.TotalProcessorTime - cpu).TotalSeconds;
                    texto.AppendLine($"{nome}: {levou:0.0}s ({dados.Segundos / levou:0.0}x o tempo do vídeo), processador {gasto:0.0}s " +
                        $"({gasto / levou / Environment.ProcessorCount:P1} do PC), saiu {new FileInfo(saida).Length / 1e6:0} MB (estimado {Editor.Estimar(dados, pedido) / 1e6:0})");
                }
            }
            catch (Exception e) { texto.AppendLine("ERRO " + e); }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        File.WriteAllText(Path.Combine(pasta, "tempo.txt"), texto.ToString());
        return 0;
    }

    public static int Rodar(string pasta)
    {
        var texto = new StringBuilder();
        var erros = 0;
        var linha = new Thread(() =>
        {
            try { erros = Testar(pasta, texto); }
            catch (Exception e) { texto.AppendLine("ERRO " + e); erros = 1; }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        texto.AppendLine("erros: " + erros);
        File.WriteAllText(Path.Combine(pasta, "blur.txt"), texto.ToString());
        return erros;
    }

    private static int Testar(string pasta, StringBuilder texto)
    {
        MediaFactory.MFStartup(false).CheckError();
        Directory.CreateDirectory(pasta);
        foreach (var velho in Directory.GetFiles(pasta, "*.mp4")) File.Delete(velho);
        var erros = 0;
        void Conferir(string nome, bool certo)
        {
            if (!certo) erros++;
            texto.AppendLine((certo ? "ok    " : "FALHA ") + nome);
        }

        foreach (var fps in new[] { 144, 60 })
        {
            var original = Path.Combine(pasta, $"barra{fps}.mp4");
            TesteDeTrilhas.Gerar(original, 3, 40, fps);
            var antes = 0;
            foreach (var forca in new[] { Desfoque.Nenhum, Desfoque.Leve, Desfoque.Medio, Desfoque.Forte })
            {
                var (saida, segundos, cpu) = Salvar(original, new[] { new Trecho(0, 3) }, forca);
                var lido = LeitorMp4.Abrir(saida);
                var duracao = lido.Duracao / 1e7;
                var taxa = lido.Video.Amostras.Count / duracao;
                var largura = Rastro(saida, 1.5, Path.Combine(pasta, $"{fps}-{forca}.png")).Largura;
                texto.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "   {0} fps {1}: {2:0.0} quadros/s, {3:0.00}s de vídeo, rastro {4} px, levou {5:0.0}s, processador {6:0.0}s",
                    fps, forca, taxa, duracao, largura, segundos, cpu));
                if (forca != Desfoque.Nenhum)
                {
                    Conferir($"{fps} {forca}: rastro maior que antes ({largura} > {antes})", largura > antes);
                    Conferir($"{fps} {forca}: sai em 60 fps", Math.Abs(taxa - 60) < 1.5);
                    Conferir($"{fps} {forca}: mesma duração", Math.Abs(duracao - 3) < 0.05);
                }
                antes = largura;
            }

            // 0 a 1 s e 2 a 3 s: o quadro logo depois do corte não pode trazer a barra de antes
            var (cortado, _, _) = Salvar(original, new[] { new Trecho(0, 1), new Trecho(2, 3) }, Desfoque.Forte);
            var (depois, esquerda) = Rastro(cortado, 1.0, Path.Combine(pasta, $"{fps}-corte.png"));
            var barraAntiga = (1920 - 40) / 3;        // onde a barra estava em 1 s
            Conferir($"{fps} corte: sem rastro do trecho apagado (começa em {esquerda}, {depois} px)", esquerda > barraAntiga + 300 && depois < 60);
        }
        return erros;
    }

    private static (string Saida, double Segundos, double Cpu) Salvar(string original, Trecho[] trechos, Desfoque forca)
    {
        var processo = Process.GetCurrentProcess();
        var cpu = processo.TotalProcessorTime;
        var relogio = Stopwatch.StartNew();
        var saida = Editor.Salvar(original, new PedidoDeEdicao(trechos, Array.Empty<int>(), Compactacao.Nao, forca), _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();
        processo.Refresh();
        return (saida, relogio.Elapsed.TotalSeconds, (processo.TotalProcessorTime - cpu).TotalSeconds);
    }

    // Quantas colunas a barra clara ocupa no quadro daquele segundo, e onde começa. A média de muitas linhas
    // apaga o chuvisco do fundo e deixa aparecer até a ponta fraca do rastro.
    private static (int Largura, int Esquerda) Rastro(string caminho, double segundo, string png)
    {
        using var atributos = MediaFactory.MFCreateAttributes(1);
        atributos.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
        using var leitor = MediaFactory.MFCreateSourceReaderFromURL(caminho, atributos);
        using (var tipo = MediaFactory.MFCreateMediaType())
        {
            tipo.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            tipo.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
            leitor.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, tipo);
        }
        using var atual = leitor.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
        var tamanho = atual.GetUInt64(MediaTypeAttributeKeys.FrameSize);
        var (largura, altura) = ((int)(tamanho >> 32), (int)tamanho);
        while (true)
        {
            using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out var tempo);
            if ((avisos & SourceReaderFlag.EndOfStream) != 0) return (0, 0);
            if (amostra is null || tempo < (long)(segundo * Relogio.Segundo) - 10_000) continue;
            using var junto = amostra.ConvertToContiguousBuffer();
            junto.Lock(out var ponteiro, out _, out _);
            var pontos = new byte[largura * altura * 4];
            Marshal.Copy(ponteiro, pontos, 0, pontos.Length);
            junto.Unlock();

            var perfil = new double[largura];
            for (var y = 400; y < 1000; y++)
                for (var x = 0; x < largura; x++)
                    perfil[x] += pontos[(y * largura + x) * 4 + 1] / 600.0;
            var fundo = perfil.OrderBy(v => v).ElementAt(largura / 2);
            var claras = Enumerable.Range(0, largura).Where(x => perfil[x] > fundo + 20).ToList();

            using var imagem = new Bitmap(largura, altura, PixelFormat.Format32bppRgb);
            var travado = imagem.LockBits(new Rectangle(0, 0, largura, altura), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            Marshal.Copy(pontos, 0, travado.Scan0, pontos.Length);
            imagem.UnlockBits(travado);
            var meio = claras.Count > 0 ? claras[claras.Count / 2] : largura / 2;
            using var recorte = imagem.Clone(new Rectangle(Math.Clamp(meio - 150, 0, largura - 300), 480, 300, 120), PixelFormat.Format32bppRgb);
            recorte.Save(png);
            return (claras.Count, claras.Count > 0 ? claras[0] : 0);
        }
    }
}
#endif
