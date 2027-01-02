#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace FreeNorth.Gravacao;

// --teste-qualidade <pasta> [qualidade] [fps]: grava uma cena desenhada aqui (cheia de detalhe e se
// mexendo), sem capturar a tela, pelo mesmo caminho de cor e de codificação das gravações.
internal static class TesteDeQualidade
{
    private const int Largura = 1920, Altura = 1080, Quadros = 240, Passo = 12;

    public static int Rodar(string pasta, Qualidade qualidade, int fps)
    {
        Exception? falha = null;
        var linha = new Thread(() =>
        {
            try { Gravar(pasta, qualidade, fps); }
            catch (Exception e) { falha = e; }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        if (falha is not null) File.WriteAllText(Path.Combine(pasta, "erro.txt"), falha.ToString());
        return falha is null ? 0 : 1;
    }

    private static void Gravar(string pasta, Qualidade qualidade, int fps)
    {
        Directory.CreateDirectory(pasta);
        MediaFactory.MFStartup(false).CheckError();
        var cena = Cena(Largura + Passo * Quadros);
        var quadro = new byte[Largura * Altura * 4];
        var pacotes = new List<Pacote>();
        var bitrate = OpcoesGravador.Bitrate(Largura, Altura, fps, qualidade);

        using var captura = new Captura("", Largura, Altura, fps);
        byte[] sps, pps;
        using (var video = new CodificadorDeVideo(captura.Aparelho, Largura, Altura, fps, bitrate, p => { lock (pacotes) pacotes.Add(p); }, int.Parse(Environment.GetEnvironmentVariable("FN_ESFORCO") ?? "33")))
        {
            var texturas = new ID3D11Texture2D[12];
            for (var i = 0; i < texturas.Length; i++) texturas[i] = captura.CriarDestino();
            var periodo = Relogio.Segundo / fps;
            for (var n = 0; n < Quadros; n++)
            {
                for (var y = 0; y < Altura; y++) Buffer.BlockCopy(cena, (y * (Largura + Passo * Quadros) + n * Passo) * 4, quadro, y * Largura * 4, Largura * 4);
                if (n is 40 or 120 or 200) File.WriteAllBytes(Path.Combine(pasta, $"fonte_{n}.bin"), quadro);
                while (video.Enviados - video.Produzidos >= texturas.Length - 2) Thread.Sleep(1);
                while (!video.Esperar(50)) { }
                captura.CarregarTeste(quadro);
                captura.Converter(texturas[n % texturas.Length], new Vortice.RawRect(0, 0, captura.LarguraMonitor, captura.AlturaMonitor));
                video.Enviar(texturas[n % texturas.Length], n * periodo, periodo);
            }
            Thread.Sleep(500);
            (sps, pps) = (video.Sps!, video.Pps!);
        }

        var formato = new FormatoDoVideo { Largura = Largura, Altura = Altura, Fps = fps, Sps = sps, Pps = pps, Som = false };
        using var escritor = new EscritorMp4(Path.Combine(pasta, "qualidade.mp4"), formato, false);
        foreach (var p in pacotes) escritor.Escrever(true, p.Tempo, p.Chave, p.Dados);
        escritor.Fechar();
        File.WriteAllText(Path.Combine(pasta, "info.txt"), string.Format(CultureInfo.InvariantCulture,
            "bitrate pedido {0:0.0} Mbps, {1} pacotes", bitrate / 1e6, pacotes.Count));
    }

    // --teste-codificador <saida.txt> <altura> <fps> <mbps> <esforco>: quantos quadros por segundo o
    // codificador da placa aguenta, entregando quadros prontos o mais rápido que ele pedir.
    public static int Capacidade(string saida, int altura, int fps, int mbps, int esforco)
    {
        var texto = "";
        var linha = new Thread(() =>
        {
            try
            {
                MediaFactory.MFStartup(false).CheckError();
                var largura = altura * 16 / 9;
                var cena = Cena(Largura + Passo * 16);
                var quadro = new byte[Largura * Altura * 4];
                long bytes = 0, prontos = 0;
                using var captura = new Captura("", largura, altura, fps);
                using var video = new CodificadorDeVideo(captura.Aparelho, largura, altura, fps, mbps * 1_000_000,
                    p => { Interlocked.Add(ref bytes, p.Dados.Length); Interlocked.Increment(ref prontos); }, esforco);
                var texturas = new ID3D11Texture2D[12];
                for (var n = 0; n < texturas.Length; n++)
                {
                    for (var y = 0; y < Altura; y++) Buffer.BlockCopy(cena, (y * (Largura + Passo * 16) + n * Passo) * 4, quadro, y * Largura * 4, Largura * 4);
                    texturas[n] = captura.CriarDestino();
                    captura.CarregarTeste(quadro);
                    captura.Converter(texturas[n], new Vortice.RawRect(0, 0, captura.LarguraMonitor, captura.AlturaMonitor));
                }
                var periodo = Relogio.Segundo / fps;
                var relogio = System.Diagnostics.Stopwatch.StartNew();
                long enviados = 0, noMeio = 0;
                var desde = 0.0;
                while (relogio.Elapsed.TotalSeconds < 5)
                {
                    if (video.Enviados - video.Produzidos >= texturas.Length - 1) { Thread.Sleep(1); continue; }
                    if (!video.Esperar(50)) continue;
                    video.Enviar(texturas[enviados % texturas.Length], enviados * periodo, periodo);
                    enviados++;
                    if (noMeio == 0 && relogio.Elapsed.TotalSeconds > 1) (noMeio, desde) = (Interlocked.Read(ref prontos), relogio.Elapsed.TotalSeconds);
                }
                var ate = relogio.Elapsed.TotalSeconds;
                var feitos = Interlocked.Read(ref prontos);
                texto = string.Format(CultureInfo.InvariantCulture, "{0}p pedindo {1} fps, {2} Mbps, esforco {3}: codificador faz {4:0} fps ({5:0} Mbps no video)",
                    altura, fps, mbps, esforco, (feitos - noMeio) / (ate - desde), Interlocked.Read(ref bytes) * 8.0 / Math.Max(1, feitos) * fps / 1e6);
            }
            catch (Exception e) { texto = $"{altura}p {fps} fps {mbps} Mbps: erro: {e.Message}"; }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        File.AppendAllText(saida, texto + Environment.NewLine);
        return 0;
    }

    // --teste-cursor <pasta>: desenha cursores do Windows numa imagem inventada e salva o recorte.
    public static int Cursores(string pasta)
    {
        Directory.CreateDirectory(pasta);
        var linha = new Thread(() =>
        {
            try
            {
                var fundo = new byte[Largura * Altura * 4];
                for (var y = 0; y < Altura; y++)
                    for (var x = 0; x < Largura; x++)
                    {
                        var i = (y * Largura + x) * 4;
                        fundo[i] = (byte)(x / 2 % 256); fundo[i + 1] = (byte)(y % 256); fundo[i + 2] = (byte)(x < 200 ? 240 : 60); fundo[i + 3] = 255;
                    }
                using var captura = new Captura("", Largura, Altura, 60);
                // seta, mão e cursor de texto, desenhados no próprio quadro NV12
                var formas = new[] { 32512, 32649, 32513 };
                var recortes = new Bitmap(3 * 192, 96, PixelFormat.Format32bppRgb);
                using var destino = captura.CriarDestino();
                for (var n = 0; n < formas.Length; n++)
                {
                    captura.CarregarTeste(fundo);
                    captura.CursorTeste(LoadCursor(IntPtr.Zero, formas[n]), 120, 40);
                    captura.Converter(destino, new Vortice.RawRect(0, 0, Largura, Altura));
                    var nv12 = captura.LerTeste(destino);
                    for (var y = 0; y < 96; y++)
                        for (var x = 0; x < 192; x++)
                        {
                            var luz = (nv12[y * Largura + x] - 16) * 255.0 / 219;
                            var j = Largura * Altura + y / 2 * Largura + (x & ~1);
                            double u = (nv12[j] - 128) * 255.0 / 224, v = (nv12[j + 1] - 128) * 255.0 / 224;
                            recortes.SetPixel(n * 192 + x, y, Color.FromArgb(
                                (int)Math.Clamp(luz + 1.5748 * v, 0, 255), (int)Math.Clamp(luz - 0.1873 * u - 0.4681 * v, 0, 255), (int)Math.Clamp(luz + 1.8556 * u, 0, 255)));
                        }
                }
                recortes.Save(Path.Combine(pasta, "cursores.png"));
            }
            catch (Exception e) { File.WriteAllText(Path.Combine(pasta, "erro.txt"), e.ToString()); }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        return 0;
    }

    // --teste-resolucao <pasta>: um jogo troca a resolução da tela (esticada 4:3) no meio da gravação.
    public static int Resolucao(string pasta)
    {
        Directory.CreateDirectory(pasta);
        var relato = new System.Text.StringBuilder();
        var falhas = 0;
        var linha = new Thread(() =>
        {
            try
            {
                Captura.TelaDeTeste = (l, a) => new byte[l * a * 4];     // não olha a tela de ninguém
                using var captura = new Captura("", Largura, Altura, 60);
                using var destino = captura.CriarDestino();

                static byte[] Lisa(int l, int a, byte azul, byte verde, byte vermelho)
                {
                    var pontos = new byte[l * a * 4];
                    for (var i = 0; i < pontos.Length; i += 4) (pontos[i], pontos[i + 1], pontos[i + 2], pontos[i + 3]) = (azul, verde, vermelho, 255);
                    return pontos;
                }

                // brilho esperado no meio e perto da borda esquerda do vídeo
                void Conferir(string quando, int l, int a, int meio, int borda)
                {
                    captura.Converter(destino, new Vortice.RawRect(0, 0, captura.LarguraMonitor, captura.AlturaMonitor));
                    var nv12 = captura.LerTeste(destino);
                    int noMeio = nv12[Altura / 2 * Largura + Largura / 2], naBorda = nv12[Altura / 2 * Largura + 60];
                    var certo = captura.LarguraMonitor == l && captura.AlturaMonitor == a && Math.Abs(noMeio - meio) <= 4 && Math.Abs(naBorda - borda) <= 4;
                    if (!certo) falhas++;
                    relato.AppendLine($"{(certo ? "OK  " : "ERRO")} {quando}: tela {captura.LarguraMonitor}x{captura.AlturaMonitor}, meio {noMeio} (esperado {meio}), borda {naBorda} (esperado {borda})");
                }

                var (largura, altura) = captura.TamanhoDaImagem;
                captura.CarregarTeste(Lisa(largura, altura, 255, 255, 255));
                Conferir("tela cheia, branca", largura, altura, 235, 235);
                captura.QuadroTeste(Lisa(1280, 960, 0, 0, 255), 1280, 960);
                Conferir("virou 1280x960, vermelha (faixas pretas dos lados)", 1280, 960, 63, 16);
                captura.QuadroTeste(Lisa(1920, 1080, 0, 255, 0), 1920, 1080);
                Conferir("voltou para 1920x1080, verde", 1920, 1080, 173, 173);
            }
            catch (Exception e)
            {
                falhas++;
                relato.AppendLine("ERRO " + e);
            }
            finally { Captura.TelaDeTeste = null; }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        File.WriteAllText(Path.Combine(pasta, "resolucao.txt"), relato.ToString());
        return falhas;
    }

    // --teste-falhas <pasta>: arquivos estragados e erro de disco não podem derrubar nem travar o gravador.
    public static int Falhas(string pasta)
    {
        Directory.CreateDirectory(pasta);
        var relato = new System.Text.StringBuilder();
        var falhas = 0;
        void Conferir(string o, bool certo, string detalhe = "")
        {
            if (!certo) falhas++;
            relato.AppendLine($"{(certo ? "OK  " : "ERRO")} {o} {detalhe}");
        }

        // 1) vídeo pela metade com o índice estragado
        var quebrado = Path.Combine(pasta, "quebrado.mp4");
        File.WriteAllBytes(quebrado + ".parcial", new byte[100]);
        using (var indice = new BinaryWriter(File.Create(quebrado + ".indice")))
        {
            indice.Write("FNI2");
            indice.Write(1920); indice.Write(1080); indice.Write(60);
            indice.Write(false);
            indice.Write(-5);           // tamanho impossível
        }
        try
        {
            var prontos = EscritorMp4.Recuperar(pasta);
            Conferir("índice estragado não derruba a recuperação", prontos.Count == 0);
        }
        catch (Exception e) { Conferir("índice estragado não derruba a recuperação", false, e.GetType().Name); }
        File.Delete(quebrado + ".parcial");
        File.Delete(quebrado + ".indice");

        // 2) um "mp4" sem as caixas que o formato exige
        static byte[] Caixa(string tipo, params byte[][] dentro)
        {
            var corpo = dentro.SelectMany(d => d).ToArray();
            var caixa = new byte[8 + corpo.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(caixa, (uint)caixa.Length);
            System.Text.Encoding.ASCII.GetBytes(tipo).CopyTo(caixa, 4);
            corpo.CopyTo(caixa, 8);
            return caixa;
        }
        var estranho = Path.Combine(pasta, "estranho.mp4");
        File.WriteAllBytes(estranho, Caixa("ftyp", new byte[8]).Concat(Caixa("moov", Caixa("trak", Caixa("tkhd", new byte[84]), Caixa("mdia")))).ToArray());
        try
        {
            LeitorMp4.Abrir(estranho);
            Conferir("vídeo sem as caixas obrigatórias é recusado", false, "abriu");
        }
        catch (InvalidDataException) { Conferir("vídeo sem as caixas obrigatórias é recusado", true); }
        catch (Exception e) { Conferir("vídeo sem as caixas obrigatórias é recusado", false, e.GetType().Name); }

        // 2b) números absurdos no índice (escala de tempo zero): recusa do mesmo jeito, sem outro erro
        static byte[] N(params uint[] valores) => valores
            .SelectMany(v => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }).ToArray();
        var semEscala = Path.Combine(pasta, "sem-escala.mp4");
        var stbl = Caixa("stbl", Caixa("stsd", new byte[8]), Caixa("stsz", N(0, 10, 1)), Caixa("stco", N(0, 1, 40)),
            Caixa("stsc", N(0, 1, 1, 1, 1)), Caixa("stts", N(0, 1, 1, 1024)));
        var mdia = Caixa("mdia", Caixa("mdhd", N(0, 0, 0, 0, 0, 0)), Caixa("hdlr", N(0, 0), "soun"u8.ToArray(), new byte[14]), Caixa("minf", stbl));
        File.WriteAllBytes(semEscala, Caixa("ftyp", new byte[8]).Concat(Caixa("moov", Caixa("trak", Caixa("tkhd", new byte[84]), mdia))).ToArray());
        try
        {
            LeitorMp4.Abrir(semEscala);
            Conferir("vídeo com escala de tempo zero é recusado", false, "abriu");
        }
        catch (InvalidDataException) { Conferir("vídeo com escala de tempo zero é recusado", true); }
        catch (Exception e) { Conferir("vídeo com escala de tempo zero é recusado", false, e.GetType().Name); }

        // 3) erro de disco no meio de uma gravação: desligar não pode ficar esperando
        var linha = new Thread(() =>
        {
            try
            {
                Captura.TelaDeTeste = (l, a) => new byte[l * a * 4];
                var onde = Path.Combine(pasta, "disco");
                Directory.CreateDirectory(onde);
                var pedido = new Pedido
                {
                    Opcoes = new OpcoesGravador { Fonte = FonteVideo.Tela, Altura = 720, Fps = 30, Som = OrigemSom.Nenhum, Microfone = false, Pasta = onde, Clipes = ModoClipes.Desligados },
                };
                var avisouFalha = false;
                var sessao = new Sessao(pedido, r => { if (r.Tipo == "falha") avisouFalha = true; });
                Thread.Sleep(300);
                sessao.Iniciar("teste");
                Thread.Sleep(1500);
                sessao.FalharEscrita();
                Thread.Sleep(500);
                var relogio = System.Diagnostics.Stopwatch.StartNew();
                sessao.Dispose();
                Conferir("avisa que não conseguiu escrever", avisouFalha);
                Conferir("desliga rápido depois do erro", relogio.Elapsed.TotalSeconds < 8, $"({relogio.Elapsed.TotalSeconds:0.0} s)");
            }
            catch (Exception e) { Conferir("erro de disco", false, e.ToString()); }
            finally { Captura.TelaDeTeste = null; }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();

        File.WriteAllText(Path.Combine(pasta, "falhas.txt"), relato.ToString());
        return falhas;
    }

    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] private static extern IntPtr LoadCursor(IntPtr modulo, int qual);

    // Parecida com um jogo no que pesa para o codificador: textura miúda, linhas finas, texto e cor forte.
    private static byte[] Cena(int largura)
    {
        using var imagem = new Bitmap(largura, Altura, PixelFormat.Format32bppRgb);
        var sorte = new Random(11);
        using (var g = Graphics.FromImage(imagem))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var fundo = new LinearGradientBrush(new Rectangle(0, 0, 900, Altura), Color.FromArgb(70, 130, 200), Color.FromArgb(40, 90, 40), 90f))
                g.FillRectangle(fundo, 0, 0, largura, Altura);
            for (var i = 0; i < 90000; i++)      // capim
            {
                int x = sorte.Next(largura), y = Altura / 2 + sorte.Next(Altura / 2);
                using var caneta = new Pen(Color.FromArgb(40 + sorte.Next(60), 90 + sorte.Next(120), 30 + sorte.Next(50)), 1);
                g.DrawLine(caneta, x, y, x + sorte.Next(-4, 5), y - 4 - sorte.Next(14));
            }
            for (var x = 0; x < largura; x += 230)
            {
                using var bloco = new SolidBrush(Color.FromArgb(sorte.Next(256), sorte.Next(256), sorte.Next(256)));
                g.FillRectangle(bloco, x, 300 + sorte.Next(200), 90 + sorte.Next(80), 120 + sorte.Next(160));
                for (var k = 0; k < 14; k++) g.DrawLine(Pens.Black, x + k * 5, 180, x + k * 5, 290);
                using var fonte = new Font("Segoe UI", 11 + sorte.Next(14), FontStyle.Bold);
                g.DrawString("Free North 123 AaBb", fonte, Brushes.White, x, 40 + sorte.Next(100));
                g.DrawString("vida 87%  moedas 4.512", fonte, Brushes.Red, x + 20, 140);
                g.FillEllipse(Brushes.Gold, x + 140, 520, 60, 60);
            }
        }
        var travado = imagem.LockBits(new Rectangle(0, 0, largura, Altura), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var dados = new byte[largura * Altura * 4];
        for (var y = 0; y < Altura; y++) Marshal.Copy(travado.Scan0 + y * travado.Stride, dados, y * largura * 4, largura * 4);
        imagem.UnlockBits(travado);
        return dados;
    }
}
#endif
