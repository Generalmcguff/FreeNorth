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

// Motion blur: o que anda ganha rastro no rumo do movimento; o parado fica nítido e nenhum quadro some.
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
                    ("comprimir sem blur", Compactacao.Leve, 0), ("blur 30%", Compactacao.Nao, 30),
                    ("blur 100%", Compactacao.Nao, 100),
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

        // um a 144 fps com a câmera girando para o lado, outro a 60 fps olhando para cima
        foreach (var (fps, dx, dy) in new[] { (144, 14, 0), (60, 0, 24) })
        {
            var original = Path.Combine(pasta, $"cena{fps}.mp4");
            Cena(original, fps, dx, dy);
            var antes = Quadro(original, 1.0, Path.Combine(pasta, $"{fps}-original.png"));
            var aoLongo = dx != 0;
            foreach (var forca in new[] { 25, 60, 100 })
            {
                Borrao.Verdade = (-dx, dy);     // a câmera gira para um lado, a imagem anda para o outro
                Borrao.Acertos.Clear();
                var (saida, segundos, cpu) = Salvar(original, new[] { new Trecho(0, 2) }, forca);
                Borrao.Verdade = default;
                texto.AppendLine(string.Format(CultureInfo.InvariantCulture, "   movimento medido certo em {0:P0} da imagem", Borrao.Acertos.DefaultIfEmpty().Average()) + "; " + Borrao.Detalhe);
                (saida, segundos, cpu) = Salvar(original, new[] { new Trecho(0, 3) }, forca);
                var lido = LeitorMp4.Abrir(saida);
                var duracao = lido.Duracao / 1e7;
                var quadros = lido.Video.Amostras.Count;
                var depois = Quadro(saida, 1.0, Path.Combine(pasta, $"{fps}-{forca}.png"));
                // o rastro que uma câmera deixaria: o original borrado em linha, do comprimento que o movimento pede
                var tamanho = (int)Math.Round(forca / 100.0 / 24 * fps * Math.Max(dx, dy));
                var certo = Distancia(depois, antes, tamanho, aoLongo);
                var curto = Distancia(depois, antes, tamanho / 2, aoLongo);
                var longo = Distancia(depois, antes, tamanho * 2, aoLongo);
                var torto = Distancia(depois, antes, tamanho, !aoLongo);
                var mira = Nitidez(depois, Mira, true) / Nitidez(antes, Mira, true);
                var placar = Nitidez(depois, Placar, true) / Nitidez(antes, Placar, true);
                var parado = Quadro(saida, 2.5, forca == 100 ? Path.Combine(pasta, $"{fps}-parado.png") : null);
                var paradoAntes = Quadro(original, 2.5, forca == 100 ? Path.Combine(pasta, $"{fps}-parado-original.png") : null);
                var quieto = Nitidez(parado, Fundo, true) / Nitidez(paradoAntes, Fundo, true);
                texto.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "   {0} fps força {1}%: {2} quadros, {3:0.00}s, mira {4:0.00}, placar {5:0.00}, parado {6:0.00}, levou {7:0.0}s, processador {8:0.0}s",
                    fps, forca, quadros, duracao, mira, placar, quieto, segundos, cpu));
                texto.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "   diferença para o rastro de {0} px: {1:0.0}; de {2} px: {3:0.0}; de {4} px: {5:0.0}; no rumo errado: {6:0.0}",
                    tamanho, certo, tamanho / 2, curto, tamanho * 2, longo, torto));
                Conferir($"{fps} {forca}%: nenhum quadro a menos ({quadros} de {fps * 3})", Math.Abs(quadros - fps * 3) <= 2);
                Conferir($"{fps} {forca}%: mesma duração", Math.Abs(duracao - 3) < 0.05);
                Conferir($"{fps} {forca}%: rastro no rumo do movimento", certo < torto);
                Conferir($"{fps} {forca}%: rastro do tamanho certo ({tamanho} px)", certo < curto && certo < longo);
                Conferir($"{fps} {forca}%: mira continua nítida", mira > 0.8);
                var inteira = MiraInteira(depois);
                Conferir($"{fps} {forca}%: a mira não some no salvar (ponto mais apagado dos braços: {inteira:0} de 255)", inteira > 200);
                Conferir($"{fps} {forca}%: placar continua nítido", placar > 0.8);
                Conferir($"{fps} {forca}%: imagem parada não borra", quieto > 0.85);     // a recompressão sozinha já tira um pouco
            }

            // 0 a 1 s e 2 a 3 s: o primeiro quadro depois do corte não mede movimento contra o trecho apagado
            var (cortado, _, _) = Salvar(original, new[] { new Trecho(0, 1), new Trecho(2, 3) }, 100);
            var naEmenda = Quadro(cortado, 1.0, Path.Combine(pasta, $"{fps}-corte.png"));
            var igual = Quadro(original, 2.0, null);
            var erro = Enumerable.Range(0, naEmenda.Length).Average(i => Math.Abs(naEmenda[i] - igual[i]));
            var inteiro = Nitidez(naEmenda, Fundo, true) / Nitidez(igual, Fundo, true);
            Conferir($"{fps} corte: o quadro da emenda é o do original (diferença {erro:0.0} de 255, nitidez {inteiro:0.00})", erro < 8 && inteiro > 0.85);
        }
        return erros;
    }

    private const int Largura = 1920, Altura = 1080;
    private static readonly Rectangle Fundo = new(600, 680, 700, 260), Mira = new(930, 510, 60, 60), Placar = new(60, 60, 360, 100);

    // Cenário que anda (dx, dy) pontos por quadro nos 2 primeiros segundos e para no terceiro, com uma mira,
    // um placar e umas teclas parados por cima, como num jogo.
    private static void Cena(string caminho, int fps, int dx, int dy)
    {
        using var captura = new Captura("", Largura, Altura, fps);
        var quadro = new byte[Largura * Altura * 4];
        var formato = new FormatoDoVideo { Largura = Largura, Altura = Altura, Fps = fps };
        var trava = new object();
        using var escritor = new EscritorMp4(caminho, formato, false);
        using var video = new CodificadorDeVideo(captura.Aparelho, Largura, Altura, fps, 40_000_000, p =>
        {
            lock (trava) escritor.Escrever(true, p.Tempo, p.Chave, p.Dados);
        });
        var texturas = new Vortice.Direct3D11.ID3D11Texture2D[12];
        for (var i = 0; i < texturas.Length; i++) texturas[i] = captura.CriarDestino();
        var periodo = Relogio.Segundo / fps;

        static uint Sorteio(int x, int y)
        {
            var h = (uint)x * 374761393u ^ (uint)y * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h = (h ^ (h >> 15)) * 2246822519u;
            return h >> 16;
        }
        static uint Cor(int x, int y)
        {
            // blocos grandes e pequenos, parecidos com paredes e chão
            var grande = Sorteio(x >> 7, y >> 7);
            var pequeno = Sorteio(x >> 4, (y >> 4) + 977);
            var r = 40 + (grande & 127) + (pequeno & 63);
            var g = 40 + ((grande >> 5) & 127) + ((pequeno >> 3) & 63);
            var b = 40 + ((grande >> 9) & 127) + ((pequeno >> 6) & 63);
            return (r << 16) | (g << 8) | b;
        }

        for (var n = 0; n < fps * 3; n++)
        {
            var passos = Math.Min(n, fps * 2);
            var pontos = MemoryMarshal.Cast<byte, uint>(quadro.AsSpan()).ToArray();
            System.Threading.Tasks.Parallel.For(0, Altura, y =>
            {
                for (var x = 0; x < Largura; x++) pontos[y * Largura + x] = Cor(x + passos * dx + 100_000, y - passos * dy + 100_000);
            });
            void Pintar(int x, int y, int l, int a, uint cor)
            {
                for (var j = y; j < y + a; j++) pontos.AsSpan(j * Largura + x, l).Fill(cor);
            }
            Pintar(958, 520, 4, 40, 0xFFFFFF);          // mira
            Pintar(940, 538, 40, 4, 0xFFFFFF);
            Pintar(60, 60, 360, 100, 0x101014);         // placar
            for (var i = 0; i < 16; i++) Pintar(76 + i * 21, 80, 9, 60, 0xF0F0F0);
            for (var i = 0; i < 4; i++) Pintar(80 + i * 90, 900, 76, 76, 0x30303A);     // teclas
            MemoryMarshal.AsBytes(pontos.AsSpan()).CopyTo(quadro);

            while (video.Enviados - video.Produzidos >= texturas.Length - 2) Thread.Sleep(1);
            while (!video.Esperar(50)) { }
            captura.CarregarTeste(quadro);
            captura.Converter(texturas[n % texturas.Length], new Vortice.RawRect(0, 0, captura.LarguraMonitor, captura.AlturaMonitor));
            video.Enviar(texturas[n % texturas.Length], n * periodo, periodo);
        }
        while (video.Produzidos < video.Enviados) Thread.Sleep(5);
        lock (trava)
        {
            (formato.Sps, formato.Pps) = (video.Sps!, video.Pps!);
            escritor.Fechar();
        }
        foreach (var textura in texturas) textura.Dispose();
    }

    private static (string Saida, double Segundos, double Cpu) Salvar(string original, Trecho[] trechos, int forca)
    {
        var processo = Process.GetCurrentProcess();
        var cpu = processo.TotalProcessorTime;
        var relogio = Stopwatch.StartNew();
        var saida = Editor.Salvar(original, new PedidoDeEdicao(trechos, Array.Empty<int>(), Compactacao.Nao, forca), _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();
        processo.Refresh();
        return (saida, relogio.Elapsed.TotalSeconds, (processo.TotalProcessorTime - cpu).TotalSeconds);
    }

    // diferença média, na área de fundo, entre o quadro salvo e o original borrado em linha com esse comprimento
    private static double Distancia(byte[] saida, byte[] original, int comprimento, bool deLado)
    {
        var passo = deLado ? 1 : Largura;
        var metade = comprimento / 2;
        double soma = 0;
        for (var y = Fundo.Top; y < Fundo.Bottom; y++)
            for (var x = Fundo.Left; x < Fundo.Right; x++)
            {
                var i = y * Largura + x;
                double ideal = 0;
                for (var k = -metade; k <= metade; k++) ideal += original[i + k * passo];
                soma += Math.Abs(saida[i] - ideal / (2 * metade + 1));
            }
        return soma / (Fundo.Width * Fundo.Height);
    }

    // o brilho médio do pedaço mais apagado da mira branca (braços de 8 em 8 pontos)
    private static double MiraInteira(byte[] brilho)
    {
        double Media(int x0, int y0, int l, int a)
        {
            double soma = 0;
            for (var y = y0; y < y0 + a; y++)
                for (var x = x0; x < x0 + l; x++)
                    soma += brilho[y * Largura + x];
            return soma / (l * a);
        }
        var menor = 255.0;
        for (var i = 0; i < 40; i += 8)
            menor = Math.Min(menor, Math.Min(Media(940 + i, 539, 8, 2), Media(959, 520 + i, 2, 8)));
        return menor;
    }

    // o quanto a imagem muda de um ponto para o vizinho dentro da área: borrão abaixa
    private static double Nitidez(byte[] brilho, Rectangle area, bool deLado)
    {
        var passo = deLado ? 1 : Largura;
        double soma = 0;
        for (var y = area.Top; y < area.Bottom; y++)
            for (var x = area.Left; x < area.Right; x++)
                soma += Math.Abs(brilho[y * Largura + x + passo] - brilho[y * Largura + x]);
        return soma / (area.Width * area.Height);
    }

    // o brilho do quadro daquele segundo; se pedido, salva o quadro inteiro num PNG
    private static byte[] Quadro(string caminho, double segundo, string? png)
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
        while (true)
        {
            using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out var tempo);
            if ((avisos & SourceReaderFlag.EndOfStream) != 0) throw new InvalidOperationException("sem quadro em " + segundo);
            if (amostra is null || tempo < (long)(segundo * Relogio.Segundo) - 10_000) continue;
            using var junto = amostra.ConvertToContiguousBuffer();
            junto.Lock(out var ponteiro, out _, out var tamanho);
            var pontos = new byte[tamanho];
            Marshal.Copy(ponteiro, pontos, 0, pontos.Length);
            junto.Unlock();
            var brilho = new byte[Largura * Altura + Largura];
            for (var y = 0; y < Altura; y++)
                for (var x = 0; x < Largura; x++)
                    brilho[y * Largura + x] = pontos[(y * Largura + x) * 4 + 1];
            if (png is not null)
            {
                using var imagem = new Bitmap(Largura, Altura, PixelFormat.Format32bppRgb);
                var travado = imagem.LockBits(new Rectangle(0, 0, Largura, Altura), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                Marshal.Copy(pontos, 0, travado.Scan0, Largura * Altura * 4);
                imagem.UnlockBits(travado);
                imagem.Save(png);
            }
            return brilho;
        }
    }
}
#endif
