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
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace FreeNorth.Gravacao;

// --teste-trilhas <pasta>: dois programas de mentira (copias do proprio teste) tocam um tom baixo cada;
// so eles sao captados (nada do som do PC, nada de microfone) e a imagem e desenhada aqui, sem capturar a tela.
internal static class TesteDeTrilhas
{
    // --teste-tom <hz> <segundos>
    public static int Tom(int hz, int segundos)
    {
        var dados = new MemoryStream();
        var w = new BinaryWriter(dados);
        const int taxa = 48000;
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + taxa * 2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(taxa); w.Write(taxa * 2); w.Write((short)2); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(taxa * 2);
        for (var i = 0; i < taxa; i++) w.Write((short)(Math.Sin(2 * Math.PI * hz * i / taxa) * 1200));     // bem baixo
        dados.Position = 0;
        using var som = new System.Media.SoundPlayer(dados);
        som.Load();
        som.PlayLooping();
        Thread.Sleep(segundos * 1000);
        som.Stop();
        return 0;
    }

    // --teste-gerar <saida.mp4> <segundos> <mbps>: video 1080p144 pesado e sem som, desenhado aqui, para medir o player
    public static int Gerar(string caminho, int segundos, int mbps, int quadrosPorSegundo = 144)
    {
        var linha = new Thread(() =>
        {
            MediaFactory.MFStartup(false).CheckError();
            const int largura = 1920, altura = 1080;
            var fps = quadrosPorSegundo;
            using var captura = new Captura("", largura, altura, fps);
            var prontos = new byte[24][];
            for (var q = 0; q < prontos.Length; q++)
            {
                prontos[q] = new byte[largura * altura * 4];
                var pixels = MemoryMarshal.Cast<byte, uint>(prontos[q].AsSpan());
                for (var y = 0; y < altura; y++)
                    for (var x = 0; x < largura; x++)
                        pixels[y * largura + x] = ((uint)((x / 6 + q * 3) * 7919 ^ (y / 6) * 104729 ^ q * 31) * 2654435761u >> 9) & 0x7F7F7F;
            }
            var quadro = new byte[largura * altura * 4];
            var formato = new FormatoDoVideo { Largura = largura, Altura = altura, Fps = fps };
            var trava = new object();
            using var escritor = new EscritorMp4(caminho, formato, false);
            using var video = new CodificadorDeVideo(captura.Aparelho, largura, altura, fps, mbps * 1_000_000, p =>
            {
                lock (trava) escritor.Escrever(true, p.Tempo, p.Chave, p.Dados);
            });
            var texturas = new ID3D11Texture2D[12];
            for (var i = 0; i < texturas.Length; i++) texturas[i] = captura.CriarDestino();
            var periodo = Relogio.Segundo / fps;
            var total = fps * segundos;
            for (var n = 0; n < total; n++)
            {
                prontos[n % prontos.Length].CopyTo(quadro, 0);
                var pintura = MemoryMarshal.Cast<byte, uint>(quadro.AsSpan());
                var barra = (int)((long)n * (largura - 40) / total);      // barra branca = em que ponto do video esta
                for (var y = 0; y < altura; y++) pintura.Slice(y * largura + barra, 40).Fill(0xFFFFFFu);
                for (var y = 0; y < 300; y++) pintura.Slice(y * largura, 600).Fill(0x00FF00u);       // verde em cima, à esquerda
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
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        return 0;
    }

    public static int Rodar(string pasta)
    {
        var texto = new StringBuilder();
        var linha = new Thread(() =>
        {
            try { Testar(pasta, texto); }
            catch (Exception e) { texto.AppendLine("ERRO " + e); }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        File.WriteAllText(Path.Combine(pasta, "trilhas.txt"), texto.ToString());
        return 0;
    }

    // --teste-edicao <original.mp4 do teste-trilhas> <pasta>: sem som nenhum, só as edições sobre um vídeo já gravado.
    // Cortes em quadros quebrados: confere a cópia quadro por quadro.
    public static int Edicao(string original, string pasta)
    {
        var texto = new StringBuilder();
        var erros = 0;
        var linha = new Thread(() =>
        {
            try { erros = Cortar(original, pasta, texto); }
            catch (Exception e) { texto.AppendLine("ERRO " + e); erros = 1; }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();
        texto.AppendLine("erros: " + erros);
        File.WriteAllText(Path.Combine(pasta, "edicao.txt"), texto.ToString());
        return erros;
    }

    private static int Cortar(string fonte, string pasta, StringBuilder texto)
    {
        MediaFactory.MFStartup(false).CheckError();
        foreach (var velho in Directory.GetFiles(pasta, "video*.mp4")) File.Delete(velho);
        var original = Path.Combine(pasta, "video.mp4");
        File.Copy(fonte, original);
        var dados = Editor.Examinar(original);
        var quantos = dados.Quadros.Count;
        texto.AppendLine($"original: {quantos} quadros, {dados.Fps} fps, {dados.Chaves.Count} quadros-chave");
        double Em(int quadro) => quadro >= quantos ? dados.Segundos : dados.Quadros[quadro];
        var erros = 0;

        void Conferir(string nome, Compactacao nivel, int[] mudas, params int[] de)     // de: pares [primeiro, fim) em quadros
        {
            var pares = Enumerable.Range(0, de.Length / 2).Select(i => (De: de[i * 2], Ate: Math.Min(quantos, de[i * 2 + 1]))).ToList();
            var esperados = pares.SelectMany(p => Enumerable.Range(p.De, p.Ate - p.De)).ToList();
            var relogio = Stopwatch.StartNew();
            var saida = Editor.Salvar(original, new PedidoDeEdicao(pares.Select(p => new Trecho(Em(p.De), Em(p.Ate))).ToArray(), mudas, nivel), _ => { },
                CancellationToken.None).GetAwaiter().GetResult();
            var levou = relogio.Elapsed.TotalSeconds;
            var lido = LeitorMp4.Abrir(saida);
            var barras = Barras(saida, Enumerable.Range(0, lido.Video.Amostras.Count).ToArray());
            // os primeiros quadros do original têm a barra cortada na beirada: não dá para saber qual é
            var trocados = Enumerable.Range(0, Math.Min(barras.Length, esperados.Count))
                .Where(i => esperados[i] >= 10 && Math.Abs((barras[i] + 3.5) / 7 - esperados[i]) > 1.5).ToList();
            var duracao = lido.Duracao / 1e7;
            var certa = esperados.Count / (double)dados.Fps;
            var ok = lido.Video.Amostras.Count == esperados.Count && trocados.Count == 0 && barras.All(b => b >= 0) && Math.Abs(duracao - certa) < 0.05;
            if (!ok) erros++;
            texto.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} {1}: {2} quadros (esperado {3}), {4:0.000}s (esperado {5:0.000}), {6} trocados, {7} sem barra, {8}, {9:0.0}s para salvar",
                ok ? "ok   " : "FALHA", nome, lido.Video.Amostras.Count, esperados.Count, duracao, certa, trocados.Count, barras.Count(b => b < 0), Editor.UltimoCorte, levou));
            if (trocados.Count > 0)
                texto.AppendLine("      " + string.Join("  ", trocados.Take(6).Select(i => $"{i}: veio {(barras[i] + 3.5) / 7:0}, era {esperados[i]}")));
            Descrever(nome, saida, texto);
        }

        var nenhuma = Array.Empty<int>();
        var primeiro = dados.Trilhas[0].Indice;
        Conferir("comeca no meio de um segundo", Compactacao.Nao, nenhuma, 75, 183);
        Conferir("apaga um pedaco quebrado", Compactacao.Nao, nenhuma, 0, 52, 101, 240);
        Conferir("um quadro antes do quadro-chave", Compactacao.Nao, nenhuma, 29, 95);
        Conferir("pedacinho dentro de um segundo", Compactacao.Nao, nenhuma, 66, 81);
        Conferir("varios pedacos sem um programa", Compactacao.Nao, new[] { primeiro }, 14, 47, 100, 141, 167, 229);
        Conferir("no quadro-chave, sem emenda", Compactacao.Nao, nenhuma, 60, 180);
        Conferir("quebrado e compactado", Compactacao.Forte, nenhuma, 17, 77, 130, 207);
        return erros;
    }

    // --teste-discord <video> <pasta>: salva para o Discord (inteiro e cortado) e confere tamanho, trilhas e duração.
    public static int Discord(string fonte, string pasta)
    {
        var texto = new StringBuilder();
        var erros = 0;
        var linha = new Thread(() =>
        {
            try
            {
                MediaFactory.MFStartup(false).CheckError();
                foreach (var velho in Directory.GetFiles(pasta, "video*.mp4")) File.Delete(velho);
                var original = Path.Combine(pasta, "video.mp4");
                File.Copy(fonte, original);
                var dados = Editor.Examinar(original);
                texto.AppendLine(string.Format(CultureInfo.InvariantCulture, "original: {0:0.0} MB, {1:0.0}s, {2}x{3} {4} fps, {5} trilhas para mutar",
                    dados.Bytes / 1e6, dados.Segundos, dados.Largura, dados.Altura, dados.Fps, dados.Trilhas.Count));

                void Salvar(string nome, double de, double ate, int[] mudas)
                {
                    ate = Math.Min(ate, dados.Segundos);
                    var pedido = new PedidoDeEdicao(new[] { new Trecho(de, ate) }, mudas, Compactacao.Discord);
                    var plano = Editor.Planejar(dados, pedido);
                    var relogio = Stopwatch.StartNew();
                    var saida = Editor.Salvar(original, pedido, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
                    var levou = relogio.Elapsed.TotalSeconds;
                    var lido = LeitorMp4.Abrir(saida);
                    var tamanho = new FileInfo(saida).Length;
                    var duracao = lido.Duracao / 1e7;
                    var quadros = lido.Video.Amostras.Count;
                    var ok = tamanho < Editor.TetoDiscord && lido.Sons.Count <= 1 && Math.Abs(duracao - (ate - de)) < 0.15 && saida.Contains(" (discord)");
                    if (!ok) erros++;
                    texto.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} {1}: {2:0.00} MB (estimado {3:0.00}), {4}x{5}, {6:0.0} quadros/s, {7:0.00}s, {8} trilha(s) de som, {9} tentativa(s), {10:0.0}s para salvar",
                        ok ? "ok   " : "FALHA", nome, tamanho / 1e6, Editor.Estimar(dados, pedido) / 1e6, lido.Video.Largura, lido.Video.Altura, quadros / duracao, duracao, lido.Sons.Count,
                        Editor.TentativasDoDiscord, levou));
                    texto.AppendLine($"      tentativas:{Editor.HistoricoDoDiscord}");
                    Descrever(nome, saida, texto);
                }

                Salvar("inteiro", 0, dados.Segundos, Array.Empty<int>());
                if (dados.Trilhas.Count > 1) Salvar("sem o primeiro programa", 0, dados.Segundos, new[] { dados.Trilhas[0].Indice });
                if (dados.Segundos > 5) Salvar("pedaco de 4 s no meio", 1.5, 5.5, Array.Empty<int>());
            }
            catch (Exception e) { texto.AppendLine("ERRO " + e); erros++; }
        });
        linha.SetApartmentState(ApartmentState.MTA);
        linha.Start();
        linha.Join();

        // as escolhas para cada duração, num vídeo de 1080p 144 fps a 40 Mbps (só a conta, sem gravar)
        var modelo = new DadosDoVideo(900, 4_500_000_000, 1920, 1080, new[] { (0, "Som") }, false, Array.Empty<double>(), Array.Empty<double>(), 144, 4_500_000_000);
        foreach (var segundos in new[] { 3, 10, 15, 30, 60, 90, 120, 180, 300, 480, 500 })
        {
            var plano = Editor.Planejar(modelo, new PedidoDeEdicao(new[] { new Trecho(0, segundos) }, Array.Empty<int>(), Compactacao.Discord));
            texto.AppendLine($"conta {segundos}s: " + (plano is null ? "longo demais" : plano.SemRecomprimir ? "cabe sem recomprimir"
                : $"{plano.Altura}p {plano.Fps} fps, imagem {plano.BitsVideo / 1000} kbps, som {plano.BitsSom / 1000} kbps"));
        }
        texto.AppendLine("erros: " + erros);
        File.WriteAllText(Path.Combine(pasta, "discord.txt"), texto.ToString());
        return erros;
    }

    private static void Testar(string pasta, StringBuilder texto)
    {
        MediaFactory.MFStartup(false).CheckError();
        var aqui = Path.GetDirectoryName(Environment.ProcessPath!)!;
        var tomA = Path.Combine(aqui, "TomA.exe");
        var tomB = Path.Combine(aqui, "TomB.exe");
        File.Copy(Environment.ProcessPath!, tomA, true);
        File.Copy(Environment.ProcessPath!, tomB, true);
        Environment.SetEnvironmentVariable("FN_SO_ESTES", "TomA;TomB");

        var processos = new List<Process> { Process.Start(tomA, new[] { "--teste-tom", "440", "14" }) };
        Thread.Sleep(1200);
        var original = Path.Combine(pasta, "original.mp4");
        try
        {
            Gravar(original, texto, () => processos.Add(Process.Start(tomB, new[] { "--teste-tom", "1500", "8" })));
        }
        finally
        {
            foreach (var p in processos)
            {
                if (!p.WaitForExit(15000)) p.Kill();
                p.Dispose();
            }
        }

        var impressao = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original)));
        Descrever("original", original, texto);

        var dados = Editor.Examinar(original);
        texto.AppendLine("trilhas para mutar: " + string.Join(", ", dados.Trilhas.Select(t => $"{t.Indice}={t.Nome}")));
        var nenhuma = Array.Empty<int>();
        static Trecho[] Ficam(params double[] de) => Enumerable.Range(0, de.Length / 2).Select(i => new Trecho(de[i * 2], de[i * 2 + 1])).ToArray();
        void Editar(string nome, PedidoDeEdicao edicao, params int[] olhar)     // olhar: quadros da cópia a conferir
        {
            var relogio = Stopwatch.StartNew();
            var avisos = 0;
            var saida = Editor.Salvar(original, edicao, _ => avisos++, CancellationToken.None).GetAwaiter().GetResult();
            texto.AppendLine($"-- {nome}: {Path.GetFileName(saida)} em {relogio.Elapsed.TotalSeconds:0.0}s, {avisos} avisos de progresso, estimado {Editor.Estimar(dados, edicao)} bytes");
            Descrever(nome, saida, texto);
            Quadro(saida, Path.Combine(pasta, nome + ".png"), texto);
            if (olhar.Length == 0) return;
            // a barra do desenho anda 7 pontos por quadro: a posição dela diz de que quadro do original ele veio
            var partes = edicao.Trechos.SelectMany(t => Enumerable.Range((int)Math.Round(t.Inicio * 30), (int)Math.Round(t.Duracao * 30))).ToList();
            var barras = Barras(saida, olhar);
            for (var i = 0; i < olhar.Length; i++)
            {
                var veio = (barras[i] + 3.5) / 7;
                var esperado = partes[Math.Min(olhar[i], partes.Count - 1)];
                texto.AppendLine($"   quadro {olhar[i]} da copia = quadro {veio:0} do original (esperado {esperado}) {(Math.Abs(veio - esperado) <= 1.5 ? "ok" : "ERRADO")}");
            }
        }
        Quadro(original, Path.Combine(pasta, "original.png"), texto);
        Descrever("clipe", Path.Combine(pasta, "clipe.mp4"), texto);
        texto.AppendLine("cortes possiveis: " + string.Join(" ", dados.Chaves.Select(c => c.ToString("0.00", CultureInfo.InvariantCulture))));
        var inteiro = Ficam(0, dados.Segundos);
        Editar("cortar 2 a 6s", new PedidoDeEdicao(Ficam(2, 6), nenhuma, Compactacao.Nao), 0, 60);
        Editar("apagar o meio", new PedidoDeEdicao(Ficam(0, 2, 4, 6), nenhuma, Compactacao.Nao), 30, 60, 75, 110);
        Editar("tres pedacos sem um programa", new PedidoDeEdicao(Ficam(1, 2, 4, 5, 6, 8), new[] { dados.Trilhas[0].Indice }, Compactacao.Nao), 15, 45, 100);
        Editar("apagar o meio compactando", new PedidoDeEdicao(Ficam(0, 2, 4, 6), nenhuma, Compactacao.Forte), 30, 75, 110);
        Editar("mutar o primeiro programa", new PedidoDeEdicao(inteiro, new[] { dados.Trilhas[0].Indice }, Compactacao.Nao));
        Editar("compactar forte", new PedidoDeEdicao(inteiro, nenhuma, Compactacao.Forte));
        Editar("tudo junto", new PedidoDeEdicao(Ficam(3, 7), new[] { dados.Trilhas[^1].Indice }, Compactacao.Media));
        Editar("motion blur leve", new PedidoDeEdicao(inteiro, nenhuma, Compactacao.Nao, Desfoque.Leve));
        Editar("motion blur forte com corte", new PedidoDeEdicao(Ficam(0, 2, 4, 6), nenhuma, Compactacao.Nao, Desfoque.Forte));
        texto.AppendLine("original intacto: " + (impressao == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original)))));

        // cancelar no meio não pode deixar arquivo para trás
        var antes = Directory.GetFiles(pasta).Length;
        using var cancela = new CancellationTokenSource();
        try
        {
            Editor.Salvar(original, new PedidoDeEdicao(inteiro, nenhuma, Compactacao.Forte), _ => cancela.Cancel(), cancela.Token).GetAwaiter().GetResult();
            texto.AppendLine("cancelar: NAO cancelou");
        }
        catch (OperationCanceledException) { texto.AppendLine($"cancelar: ok, sobrou {Directory.GetFiles(pasta).Length - antes} arquivo"); }
    }

    // Grava 8 s: cena desenhada a 30 fps e o som dos dois programas de mentira (o segundo entra aos 3 s).
    private static void Gravar(string caminho, StringBuilder texto, Action abrirSegundo)
    {
        const int largura = 1920, altura = 1080, fps = 30, segundos = 8;
        var opcoes = new OpcoesGravador { Som = OrigemSom.Tudo, SepararSom = true, Microfone = false };
        opcoes.ProgramasMudos.Add("__teste__");      // com algo mutado, a saída inteira do Windows nunca é aberta

        using var captura = new Captura("", largura, altura, fps);
        var pacotes = new List<Pacote>();
        void Juntar(Pacote p) { lock (pacotes) pacotes.Add(p); }
        var inicio = Relogio.Agora();
        byte[] sps, pps;
        string[] nomes;
        using (var sons = new Sons(opcoes, inicio, 0, "", Juntar, (aviso, e) => texto.AppendLine($"aviso: {aviso} {e?.Message}")))
        using (var video = new CodificadorDeVideo(captura.Aparelho, largura, altura, fps, 20_000_000, Juntar))
        {
            var texturas = new ID3D11Texture2D[12];
            for (var i = 0; i < texturas.Length; i++) texturas[i] = captura.CriarDestino();
            var quadro = new byte[largura * altura * 4];
            var sorte = new Random(3);
            var periodo = Relogio.Segundo / fps;
            var segundo = false;
            for (var n = 0; n < fps * segundos; n++)
            {
                if (!segundo && n >= fps * 3) { segundo = true; abrirSegundo(); }
                // barra que anda sobre um xadrez: dá para ver se a imagem saiu inteira e no lugar
                for (var y = 0; y < altura; y += 4)
                    for (var x = 0; x < largura; x += 4)
                    {
                        var barra = Math.Abs(x - n * 7 % largura) < 60;
                        var claro = (x / 120 + y / 120) % 2 == 0;
                        var cor = barra ? 0x00E04040u : claro ? 0x003060A0u : 0x00102030u + (uint)sorte.Next(40);
                        for (var dy = 0; dy < 4; dy++)
                            for (var dx = 0; dx < 4; dx++) BitConverter.TryWriteBytes(quadro.AsSpan(((y + dy) * largura + x + dx) * 4), cor);
                    }
                while (Relogio.Agora() - inicio < n * periodo) Thread.Sleep(2);
                sons.Codificar((Relogio.Agora() - inicio - Relogio.Segundo * 15 / 100) * Misturador.Taxa / Relogio.Segundo);
                while (video.Enviados - video.Produzidos >= texturas.Length - 2) Thread.Sleep(1);
                while (!video.Esperar(50)) { }
                captura.CarregarTeste(quadro);
                captura.Converter(texturas[n % texturas.Length], new Vortice.RawRect(0, 0, captura.LarguraMonitor, captura.AlturaMonitor));
                video.Enviar(texturas[n % texturas.Length], n * periodo, periodo);
            }
            Thread.Sleep(300);
            sons.Codificar((Relogio.Agora() - inicio - Relogio.Segundo * 15 / 100) * Misturador.Taxa / Relogio.Segundo);
            (sps, pps) = (video.Sps!, video.Pps!);
            nomes = Enumerable.Range(0, 10).Select(sons.NomeDaFaixa).ToArray();
        }

        var formato = new FormatoDoVideo { Largura = largura, Altura = altura, Fps = fps, Sps = sps, Pps = pps, Som = true, NomeDaFaixa = n => nomes[n] };
        using var escritor = new EscritorMp4(caminho, formato, true);
        foreach (var p in pacotes.OrderBy(p => p.Tempo)) escritor.Escrever(p.Video, p.Tempo, p.Chave, p.Dados, p.Faixa);
        texto.AppendLine("gravado: " + escritor.Fechar());

        // o mesmo material pelo caminho dos clipes: guarda em disco e recorta do segundo 2 ao 7
        var pasta = Path.GetDirectoryName(caminho)!;
        using var reserva = new Reserva(pasta, 1);
        foreach (var p in pacotes.OrderBy(p => p.Tempo)) reserva.Juntar(p);
        var recorte = reserva.Recortar(Relogio.Segundo * 2, Relogio.Segundo * 7)!;
        using var clipe = new EscritorMp4(Path.Combine(pasta, "clipe.mp4"), formato, false);
        recorte.Copiar!(clipe);
        texto.AppendLine("clipe salvo: " + clipe.Fechar());
        recorte.Soltar!();
    }

    private static void Descrever(string nome, string caminho, StringBuilder texto)
    {
        var lido = LeitorMp4.Abrir(caminho);
        var video = lido.Video;
        texto.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0}: {1} bytes, {2:0.00}s, video {3}x{4} {5} quadros, {6} chaves",
            nome, new FileInfo(caminho).Length, lido.Duracao / 1e7, video.Largura, video.Altura, video.Amostras.Count, video.Amostras.Count(a => a.Chave)));
        using var arquivo = File.OpenRead(caminho);
        foreach (var trilha in lido.Sons)
        {
            using var decodificador = new DecodificadorDeSom();
            var amostras = new List<float>();
            foreach (var a in trilha.Amostras)
            {
                var dados = new byte[a.Tamanho];
                arquivo.Position = a.Posicao;
                arquivo.ReadExactly(dados);
                decodificador.Decodificar(dados, a.Tempo, (_, pcm) => { for (var i = 0; i < pcm.Length; i += 2) amostras.Add(pcm[i]); });
            }
            // presença de cada tom, por segundo: A = 440 Hz, B = 1500 Hz, . = nada
            var mapa = new StringBuilder();
            for (var desde = 0; desde + 24000 <= amostras.Count; desde += 24000)
            {
                var a = Forca(amostras, desde, 24000, 440) > 0.005;
                var b = Forca(amostras, desde, 24000, 1500) > 0.005;
                mapa.Append(a && b ? 'X' : a ? 'A' : b ? 'B' : '.');
            }
            texto.AppendLine(string.Format(CultureInfo.InvariantCulture, "   trilha '{0}' ligada={1} comeca {2:0.00}s dura {3:0.00}s [{4}]",
                trilha.Nome, trilha.Ligada, trilha.Amostras[0].Tempo / 1e7, amostras.Count / 48000.0, mapa));
        }
    }

    private static double Forca(List<float> amostras, int desde, int quantas, int hz)
    {
        double re = 0, im = 0;
        for (var i = 0; i < quantas; i++)
        {
            var angulo = 2 * Math.PI * hz * i / 48000;
            re += amostras[desde + i] * Math.Cos(angulo);
            im += amostras[desde + i] * Math.Sin(angulo);
        }
        return 2 * Math.Sqrt(re * re + im * im) / quantas;
    }

    // Onde está a barra vermelha (o centro dela) em cada quadro pedido.
    private static int[] Barras(string caminho, int[] quais)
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
        var barras = Enumerable.Repeat(-1, quais.Length).ToArray();
        var quadros = 0;
        while (quadros <= quais.Max())
        {
            using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out _);
            if ((avisos & SourceReaderFlag.EndOfStream) != 0) break;
            if (amostra is null) continue;
            var qual = Array.IndexOf(quais, quadros++);
            if (qual < 0) continue;
            using var junto = amostra.ConvertToContiguousBuffer();
            junto.Lock(out var ponteiro, out _, out _);
            var linha = new byte[largura * 4];
            Marshal.Copy(ponteiro + altura / 2 * largura * 4, linha, 0, linha.Length);
            junto.Unlock();
            var vermelhos = Enumerable.Range(0, largura).Where(x => linha[x * 4 + 2] > 170 && linha[x * 4 + 1] < 130).ToList();
            if (vermelhos.Count > 0) barras[qual] = (int)(vermelhos.Average() * 1920 / largura);     // o desenho original tem 1920
        }
        return barras;
    }

    // Decodifica o quadro de 1 s pelo leitor do Windows e salva, para olhar.
    private static void Quadro(string caminho, string png, StringBuilder texto)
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
        var quadros = 0;
        while (true)
        {
            using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out var tempo);
            if ((avisos & SourceReaderFlag.EndOfStream) != 0) break;
            if (amostra is null) continue;
            quadros++;
            if (quadros != 31) continue;
            using var junto = amostra.ConvertToContiguousBuffer();
            junto.Lock(out var ponteiro, out _, out var bytes);
            var passo = largura * 4;
            texto.AppendLine($"   quadro {largura}x{altura}, {bytes} bytes");
            using var imagem = new Bitmap(largura, altura, PixelFormat.Format32bppRgb);
            var travado = imagem.LockBits(new Rectangle(0, 0, largura, altura), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            var linha = new byte[largura * 4];
            for (var y = 0; y < altura; y++)
            {
                Marshal.Copy(ponteiro + y * passo, linha, 0, linha.Length);
                Marshal.Copy(linha, 0, travado.Scan0 + y * travado.Stride, linha.Length);
            }
            imagem.UnlockBits(travado);
            junto.Unlock();
            using var menor = new Bitmap(imagem, 640, 360);
            menor.Save(png);
        }
        texto.AppendLine($"   o Windows decodificou {quadros} quadros de {Path.GetFileName(caminho)}");
    }
}
#endif
