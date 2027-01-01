using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

public enum Compactacao { Nao, Leve, Media, Forte, Discord }

// Como a cópia para o Discord vai ser feita. Salto: de quantos em quantos quadros do original um entra.
// SemRecomprimir: o pedaço já cabe do jeito que está.
public sealed record PlanoDiscord(int Largura, int Altura, int Fps, int Salto, int BitsVideo, int BitsSom, bool SemRecomprimir);

// Trechos: o que fica, em segundos e em ordem. Mudas: índices das trilhas de som que não entram na cópia.
public sealed record PedidoDeEdicao(IReadOnlyList<Trecho> Trechos, IReadOnlyCollection<int> Mudas, Compactacao Compactar,
    Desfoque Desfoque = Desfoque.Nenhum);

// Chaves: os segundos dos quadros-chave (o que dá para mostrar na hora). Quadros: os de todos os quadros (onde dá
// para cortar).
public sealed record DadosDoVideo(double Segundos, long Bytes, int Largura, int Altura, IReadOnlyList<(int Indice, string Nome)> Trilhas, bool Separado,
    IReadOnlyList<double> Chaves, IReadOnlyList<double> Quadros, int Fps, long BytesDoVideo);

// Faz uma cópia editada de um vídeo: corta e apaga trechos, tira o som de programas e/ou compacta.
// O original nunca é mexido. O que não muda é copiado byte a byte, sem perder qualidade.
public static class Editor
{
    private const int AtrasoDoAac = 2112;       // amostras que o codificador AAC acrescenta no começo

    public static DadosDoVideo Examinar(string caminho)
    {
        var video = LeitorMp4.Abrir(caminho);
        var sons = video.Sons;
        var separado = sons.Count > 1;
        var trilhas = separado
            ? sons.Select((s, i) => (i, s.Nome)).Skip(1).ToList()
            : sons.Select((s, i) => (i, T("Som do vídeo"))).ToList();
        var imagem = video.Video.Amostras;
        var chaves = imagem.Where(a => a.Chave).Select(a => a.Tempo / (double)Relogio.Segundo).ToList();
        var quadros = imagem.Select(a => a.Tempo / (double)Relogio.Segundo).ToList();
        return new DadosDoVideo(video.Duracao / (double)Relogio.Segundo, new FileInfo(caminho).Length, video.Video.Largura, video.Video.Altura, trilhas, separado,
            chaves, quadros, FpsDe(imagem), imagem.Sum(a => (long)a.Tamanho));
    }

    // A taxa com que o vídeo foi gravado: a duração do quadro do meio (quadros perdidos não contam).
    private static int FpsDe(IReadOnlyList<AmostraMp4> quadros)
    {
        var duracoes = quadros.Select(q => q.Duracao).Where(d => d > 0).OrderBy(d => d).ToList();
        return duracoes.Count == 0 ? 60 : (int)Math.Clamp(Math.Round(Relogio.Segundo / (double)duracoes[duracoes.Count / 2]), 15, 240);
    }

    public const long TetoDiscord = 20_000_000;       // o envio grátis do Discord é de 20 MB
    private const long AlvoDiscord = 19_300_000;      // a folga cobre os picos do codificador
    public const double MaximoDiscord = 8 * 60;       // acima disto a imagem vira borrão

    // A melhor imagem que cabe no limite do Discord para a duração que sobrou. Nulo: comprido demais.
    // Quando a tentativa anterior passou do limite: aperto (menor que 1) pede menos bits; abaixo desce degraus de
    // resolução, para quando o codificador já não consegue gastar menos naquele tamanho.
    public static PlanoDiscord? Planejar(DadosDoVideo dados, PedidoDeEdicao edicao, double aperto = 1, int abaixo = 0)
    {
        var segundos = Math.Max(0.1, edicao.Trechos.Sum(t => t.Duracao));
        if (segundos > MaximoDiscord + 0.5) return null;
        var temSom = dados.Trilhas.Any(t => !edicao.Mudas.Contains(t.Indice));
        var bitsSom = !temSom ? 0 : segundos <= 120 ? 128_000 : 96_000;
        var original = dados.BytesDoVideo * 8 / Math.Max(0.1, dados.Segundos);
        // o que sobra para a imagem, já sem o som e o índice do arquivo
        var indice = 8192 + segundos * (Math.Min(dados.Fps, 72) * 16 + (temSom ? 47 * 12 : 0));
        var sobra = ((AlvoDiscord - indice) * 8 / segundos - bitsSom) * aperto;

        if (aperto >= 1 && abaixo == 0 && edicao.Desfoque == Desfoque.Nenhum && dados.Altura <= 1080 && original * 1.03 <= sobra)
            return new PlanoDiscord(dados.Largura, dados.Altura, dados.Fps, 1, (int)original, bitsSom, true);

        var imagem = Math.Max(150_000, Math.Min(sobra, original * 1.1));
        // da melhor para a pior: fica a primeira em que cada ponto da imagem ainda recebe bits suficientes
        var degraus = new (int Altura, int Fps)[] { (1080, 60), (720, 60), (720, 30), (480, 30), (360, 30) }
            .Select(d =>
            {
                var altura = Math.Min(d.Altura, dados.Altura) & ~1;
                var salto = Math.Max(1, (int)Math.Round(dados.Fps / (double)d.Fps));     // de tantos em tantos, sem tranco
                return new PlanoDiscord((dados.Largura * altura / dados.Altura + 1) & ~1, altura, (int)Math.Round(dados.Fps / (double)salto), salto,
                    (int)imagem, bitsSom, false);
            })
            .Distinct().ToList();
        var i = degraus.FindIndex(d => imagem / ((double)d.Largura * d.Altura * d.Fps) >= 0.055);
        if (i < 0) i = degraus.Count - 1;
        return degraus[Math.Min(degraus.Count - 1, i + abaixo)];
    }

    // Quanto a cópia deve ocupar, para a pessoa escolher antes de salvar.
    public static long Estimar(DadosDoVideo dados, PedidoDeEdicao edicao)
    {
        if (edicao.Compactar == Compactacao.Discord)
        {
            if (Planejar(dados, edicao) is not { } plano) return 0;
            return Math.Min(AlvoDiscord, (long)((plano.BitsVideo + plano.BitsSom) / 8.0 * edicao.Trechos.Sum(t => t.Duracao)));
        }
        var parte = Math.Clamp(edicao.Trechos.Sum(t => t.Duracao) / Math.Max(0.1, dados.Segundos), 0, 1);
        var fator = edicao.Compactar switch { Compactacao.Leve => 0.55, Compactacao.Media => 0.33, Compactacao.Forte => 0.18, _ => 1.0 };
        // com motion blur a imagem é refeita, e com menos quadros por segundo ela pesa menos
        if (edicao.Desfoque != Desfoque.Nenhum) fator *= Math.Sqrt(Borrao.FpsDeSaida(dados.Fps) / (double)dados.Fps);
        return (long)(dados.Bytes * parte * fator);
    }

    public static Task<string> Salvar(string origem, PedidoDeEdicao edicao, Action<double> progresso, CancellationToken cancelar)
    {
        var resultado = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        // linha própria em apartamento livre, que é o que o áudio e o vídeo do Windows pedem
        var linha = new Thread(() =>
        {
            try
            {
                resultado.SetResult(edicao.Compactar == Compactacao.Discord
                    ? ParaODiscord(origem, edicao, progresso, cancelar) : Processar(origem, edicao, null, progresso, cancelar));
            }
            catch (OperationCanceledException) { resultado.SetCanceled(); }
            catch (Exception e) { resultado.SetException(e); }
        }) { IsBackground = true, Name = "Editar vídeo", Priority = ThreadPriority.BelowNormal };
        linha.Start();
        return resultado.Task;
    }

    // Salva, confere o tamanho e, se passou do limite, tenta de novo com a imagem mais apertada.
    private static string ParaODiscord(string origem, PedidoDeEdicao edicao, Action<double> progresso, CancellationToken cancelar)
    {
        var dados = Examinar(origem);
        var aperto = 1.0;
        var abaixo = 0;
        for (var tentativa = 1; ; tentativa++)
        {
            var plano = Planejar(dados, edicao, aperto, abaixo)
                ?? throw new InvalidDataException(T("comprido demais para caber em 20 MB. Deixe no máximo 8 minutos."));
            var destino = Processar(origem, edicao, plano, progresso, cancelar);
#if AUTOTESTE
            TentativasDoDiscord = tentativa;
#endif
            var tamanho = new FileInfo(destino).Length;
#if AUTOTESTE
            HistoricoDoDiscord = (tentativa == 1 ? "" : HistoricoDoDiscord) +
                $" [{plano.Altura}p{plano.Fps} pedi {plano.BitsVideo / 1000} kbps, saiu {tamanho / 1000000.0:0.00} MB]";
#endif
            if (tamanho < TetoDiscord) return destino;
            File.Delete(destino);      // acabou de ser criado aqui
            if (tentativa >= 5) throw new InvalidDataException(T("não consegui deixar abaixo de 20 MB. Corte um pedaço menor."));
            var sobrou = tamanho / (double)AlvoDiscord;
            if (plano.SemRecomprimir) aperto = 0.99;              // copiar não coube: agora recomprime
            else
            {
                if (sobrou > 1.25) abaixo++;                      // muito acima: nesta resolução o codificador não gasta menos
                if (sobrou <= 1.25 || tentativa >= 3) aperto *= Math.Min(0.92, 0.95 / sobrou);
            }
        }
    }

    private static string NomeLivre(string origem, PedidoDeEdicao edicao)
    {
        var pasta = Path.GetDirectoryName(origem)!;
        var base_ = Path.GetFileNameWithoutExtension(origem) + edicao.Compactar switch
        {
            Compactacao.Nao => edicao.Desfoque == Desfoque.Nenhum ? T(" (editado)") : T(" (motion blur)"),
            Compactacao.Discord => T(" (discord)"),
            _ => T(" (compactado)"),
        };
        var caminho = Path.Combine(pasta, base_ + ".mp4");
        for (var i = 2; File.Exists(caminho) || File.Exists(caminho + ".parcial"); i++) caminho = Path.Combine(pasta, $"{base_} {i}.mp4");
        return caminho;
    }

    // Cópias que ficaram pela metade se o PC desligou no meio. Uma ainda em uso não deixa apagar.
    private static void LimparSobras(string pasta)
    {
        foreach (var sobra in Directory.GetFiles(pasta, "*.parcial"))
        {
            var nome = Path.GetFileName(sobra);
            var nossa = new[] { " (editado)", " (compactado)", " (discord)", " (motion blur)" }.SelectMany(Variantes).Any(nome.Contains);
            if (!nossa || File.Exists(sobra[..^".parcial".Length] + ".indice")) continue;
            try { File.Delete(sobra); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // Um trecho que fica, em 100 ns: de onde vem e onde vai parar na cópia.
    private readonly record struct Parte(long De, long Ate, long Saida)
    {
        public long Duracao => Ate - De;
    }

    private sealed class Item
    {
        public AmostraMp4 Amostra;
        public long Saida;                      // quando toca na cópia
        public Parte Parte;
        public bool Video;
        public int Faixa = -1;                  // trilha copiada para a saída
        public DecodificadorDeSom? Misturar;    // ou decodificada para a mistura
        public Pacote? Pronto;                  // quadro refeito numa emenda
    }

    private const long Fino = Relogio.Segundo / 1000;

    // Cada trecho começa exatamente no quadro pedido, esteja onde estiver.
    private static List<Parte> Partes(IReadOnlyList<AmostraMp4> quadros, IReadOnlyList<Trecho> trechos)
    {
        var intervalos = new List<(long De, long Ate)>();
        foreach (var trecho in trechos.OrderBy(t => t.Inicio))
        {
            var pedido = (long)Math.Round(trecho.Inicio * Relogio.Segundo) - Fino;
            var primeiro = quadros.FirstOrDefault(q => q.Tempo >= pedido);
            if (primeiro.Tamanho == 0) continue;
            var de = primeiro.Tempo;
            var ate = (long)Math.Round(trecho.Fim * Relogio.Segundo);
            if (intervalos.Count > 0 && de <= intervalos[^1].Ate) intervalos[^1] = (intervalos[^1].De, Math.Max(intervalos[^1].Ate, ate));
            else intervalos.Add((de, ate));
        }

        var partes = new List<Parte>();
        var saida = 0L;
        foreach (var (de, ate) in intervalos)
        {
            var ultimo = quadros.LastOrDefault(q => q.Tempo >= de && q.Tempo < ate - Fino);
            if (ultimo.Tamanho == 0) continue;
            var parte = new Parte(de, Math.Min(ate, ultimo.Tempo + ultimo.Duracao), saida);
            partes.Add(parte);
            saida += parte.Duracao;
        }
        return partes;
    }

    // O primeiro quadro-chave daqui para a frente: é dele em diante que dá para copiar sem recomprimir.
    private static long ProximaChave(IReadOnlyList<AmostraMp4> quadros, long de)
    {
        var chave = quadros.FirstOrDefault(q => q.Chave && q.Tempo >= de - Fino);
        return chave.Tamanho == 0 ? long.MaxValue : chave.Tempo;
    }

#if AUTOTESTE
    internal static string UltimoCorte = "";     // como a última cópia foi feita, para os testes
    internal static int TentativasDoDiscord;
    internal static string HistoricoDoDiscord = "";
#endif

    // Sem recomprimir, o vídeo só pode começar num quadro-chave (há um por segundo). Quando o corte cai no meio,
    // só o pedacinho até o próximo é refeito, na placa de vídeo, com o mesmo cabeçalho; o resto é copiado byte a
    // byte. Devolve os quadros refeitos, ou nulo se este codificador não consegue imitar o do vídeo.
    private static List<Pacote>? RefazerEmendas(string origem, LeitorMp4 lido, List<Parte> partes, FormatoDoVideo formato, CancellationToken cancelar)
    {
        var video = lido.Video;
        var emendas = new List<Parte>();
        foreach (var p in partes)
        {
            var chave = ProximaChave(video.Amostras, p.De);
            if (chave > p.De + Fino) emendas.Add(new Parte(p.De, Math.Min(chave, p.Ate), p.Saida));
        }

        var pacotes = new List<Pacote>();
        var nivel = video.Sps[3];
        // o cabeçalho muda com a taxa de quadros: a medida primeiro, depois as que o gravador oferece
        var taxas = new[] { FpsDe(video.Amostras), 144, 120, 80, 72, 60, 30 }.Distinct().ToArray();
        foreach (var emenda in emendas)
        {
            var achou = false;
            foreach (var fps in taxas)
            {
                var feitos = new List<Pacote>();
                var teste = new FormatoDoVideo { Largura = video.Largura, Altura = video.Altura, Fps = fps };
                // o "using" com chaves esvazia o codificador antes de olharmos o que saiu
                using (var refeito = new Compactador(origem, lido, Compactacao.Nao, new List<Parte> { emenda }, teste, p => { lock (feitos) feitos.Add(p); }))
                {
                    refeito.Avancar(long.MaxValue, cancelar);
                    refeito.Terminar(cancelar);
                }
                // o "nível" (4o byte) só diz o quanto o aparelho precisa aguentar: fica o maior
                if (!teste.Pps!.AsSpan().SequenceEqual(video.Pps) || teste.Sps!.Length != video.Sps.Length
                    || !teste.Sps.AsSpan(0, 3).SequenceEqual(video.Sps.AsSpan(0, 3)) || !teste.Sps.AsSpan(4).SequenceEqual(video.Sps.AsSpan(4))) continue;
                nivel = Math.Max(nivel, teste.Sps[3]);
                pacotes.AddRange(feitos.OrderBy(p => p.Tempo));
                taxas = new[] { fps };
                achou = true;
                break;
            }
            if (!achou) return null;
        }
        var sps = (byte[])video.Sps.Clone();
        sps[3] = nivel;
        formato.Sps = sps;
#if AUTOTESTE
        UltimoCorte = $"copiado, com {emendas.Count} emenda(s) de {pacotes.Count} quadros refeitos";
#endif
        return pacotes;
    }

    // Os quadros de som que entram em cada trecho. No arquivo eles tocam um atrás do outro (1024 amostras
    // cada), então a escolha é pela posição na cópia: o som nunca se afasta mais de meio quadro da imagem.
    private static IEnumerable<(AmostraMp4 Amostra, long Saida)> SomCopiado(TrilhaMp4 trilha, List<Parte> partes)
    {
        static long Duram(long quadros) => quadros * 1024 * Relogio.Segundo / Misturador.Taxa;
        var meio = Duram(1) / 2;
        var amostras = trilha.Amostras;
        long? primeiro = null;
        long feitos = 0;
        foreach (var parte in partes)
        {
            var alvo = primeiro is null ? parte.De : parte.De + (primeiro.Value + Duram(feitos) - parte.Saida);
            var i = 0;
            while (i < amostras.Count && amostras[i].Tempo < alvo - meio) i++;
            for (; i < amostras.Count && amostras[i].Tempo < parte.Ate + meio; i++)
            {
                var quando = primeiro is { } p ? p + Duram(feitos) : parte.Saida + Math.Max(0, amostras[i].Tempo - parte.De);
                if (quando >= parte.Saida + parte.Duracao - meio) break;
                primeiro ??= quando;
                feitos++;
                yield return (amostras[i], quando);
            }
        }
    }

    private static string Processar(string origem, PedidoDeEdicao edicao, PlanoDiscord? discord, Action<double> progresso, CancellationToken cancelar)
    {
        MediaFactory.MFStartup(false).CheckError();
        var lido = LeitorMp4.Abrir(origem);
        var quadros = lido.Video.Amostras;
        var partes = Partes(quadros, edicao.Trechos);
        if (partes.Count == 0) throw new InvalidDataException(T("O trecho escolhido está vazio."));
        var duracao = partes.Sum(p => p.Duracao);

        // qual som vai para a saída
        var sons = lido.Sons;
        var mudas = edicao.Mudas.Where(m => m >= 0 && m < sons.Count).ToHashSet();
        var copiar = new List<TrilhaMp4>();           // copiadas, na ordem: a primeira é a que toca
        var misturar = new List<TrilhaMp4>();
        if (discord is not null)
        {
            // uma trilha só, refeita mais leve: a de tudo junto, ou a mistura do que não foi mutado
            if (mudas.Count == 0) misturar.AddRange(sons.Take(1));
            else if (sons.Count > 1) misturar.AddRange(sons.Where((_, i) => i > 0 && !mudas.Contains(i)));
        }
        else if (mudas.Count == 0) copiar.AddRange(sons);
        else if (sons.Count > 1)
        {
            misturar.AddRange(sons.Where((_, i) => i > 0 && !mudas.Contains(i)));
            copiar.AddRange(misturar);                // continuam separadas para editar de novo
        }

        LimparSobras(Path.GetDirectoryName(origem)!);
        var destino = NomeLivre(origem, edicao);
        var nomes = new List<string>();
        if (misturar.Count > 0) nomes.Add(Sons.Principal);
        nomes.AddRange(copiar.Select(t => t.Nome));

        var formato = new FormatoDoVideo
        {
            Largura = lido.Video.Largura, Altura = lido.Video.Altura,
            Fps = (int)Math.Clamp(Math.Round(quadros.Count / Math.Max(0.1, lido.Duracao / (double)Relogio.Segundo)), 24, 144),
            Sps = lido.Video.Sps, Pps = lido.Video.Pps, Som = nomes.Count > 0,
            NomeDaFaixa = n => nomes[n],
        };

        var trava = new object();
        var escritor = new EscritorMp4(destino, formato, false);
        void Escrever(bool video, long tempo, bool chave, byte[] dados, int faixa)
        {
            lock (trava) escritor.Escrever(video, tempo, chave, dados, faixa);
        }

        var decodificadores = new List<DecodificadorDeSom>();
        CodificadorDeSom? codificador = null;
        Compactador? compactador = null;
        var pronto = false;
        try
        {
            var mistura = new Misturador();
            if (misturar.Count > 0)
                codificador = new CodificadorDeSom(p => Escrever(false, p.Tempo, true, p.Dados, 0),
                    bitsPorSegundo: discord?.BitsSom ?? OpcoesGravador.SomBitsPorSegundo);

            var itens = new List<Item>();
            var primeiraCopia = misturar.Count > 0 ? 1 : 0;
            for (var i = 0; i < copiar.Count; i++)
                itens.AddRange(SomCopiado(copiar[i], partes).Select(a => new Item { Amostra = a.Amostra, Saida = a.Saida, Faixa = primeiraCopia + i }));
            foreach (var trilha in misturar)
            {
                var antes = 2 * 1024 * Relogio.Segundo / Misturador.Taxa;      // o decodificador precisa de um pouco antes do corte
                foreach (var parte in partes)
                {
                    // um por trecho: o "antes" deste não pode se intercalar com o fim do anterior
                    var decodificador = new DecodificadorDeSom();
                    decodificadores.Add(decodificador);
                    itens.AddRange(trilha.Amostras.Where(a => a.Tempo >= parte.De - antes && a.Tempo < parte.Ate)
                        .Select(a => new Item { Amostra = a, Saida = parte.Saida + a.Tempo - parte.De, Parte = parte, Misturar = decodificador }));
                }
            }

            var semPerda = edicao.Desfoque == Desfoque.Nenhum && (edicao.Compactar == Compactacao.Nao || discord is { SemRecomprimir: true });
            var emendas = semPerda ? RefazerEmendas(origem, lido, partes, formato, cancelar) : null;
            if (emendas is not null)
            {
                foreach (var parte in partes)
                {
                    var desde = ProximaChave(quadros, parte.De);
                    itens.AddRange(quadros.Where(a => a.Tempo >= desde && a.Tempo < parte.Ate)
                        .Select(a => new Item { Amostra = a, Saida = parte.Saida + a.Tempo - parte.De, Video = true }));
                }
                itens.AddRange(emendas.Select(p => new Item { Pronto = p, Saida = p.Tempo, Video = true }));
            }
            else
            {
                // comprimindo, ou a emenda não serviu (outra placa de vídeo): o vídeo inteiro é refeito
                if (semPerda) formato.Fps = FpsDe(quadros);
#if AUTOTESTE
                UltimoCorte = "recomprimido inteiro";
#endif
                compactador = new Compactador(origem, lido, edicao.Compactar, partes, formato, p => Escrever(true, p.Tempo, p.Chave, p.Dados, 0),
                    discord, edicao.Desfoque);
            }

            using var arquivo = new FileStream(origem, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            byte[] Ler(AmostraMp4 a)
            {
                var dados = new byte[a.Tamanho];
                arquivo.Position = a.Posicao;
                arquivo.ReadExactly(dados);
                return dados;
            }

            var total = (double)Math.Max(1, duracao);
            var ultimoAviso = 0.0;
            void Avancar(long ate)
            {
                cancelar.ThrowIfCancellationRequested();
                var feito = Math.Clamp(ate / total, 0, 1);
                if (feito - ultimoAviso < 0.005) return;
                progresso(ultimoAviso = feito);
            }

            static long Posicao(long tempo) => tempo * Misturador.Taxa / Relogio.Segundo;
            foreach (var item in itens.OrderBy(i => i.Saida))
            {
                compactador?.Avancar(item.Saida, cancelar);
                if (item.Pronto is { } refeito) Escrever(true, item.Saida, refeito.Chave, refeito.Dados, 0);
                else if (item.Video) Escrever(true, item.Saida, item.Amostra.Chave, Ler(item.Amostra), 0);
                else if (item.Misturar is null) Escrever(false, item.Saida, true, Ler(item.Amostra), item.Faixa);
                else
                {
                    var parte = item.Parte;
                    item.Misturar.Decodificar(Ler(item.Amostra), item.Amostra.Tempo, (posicao, amostras) =>
                    {
                        // só o que está dentro do trecho
                        var pulo = (int)Math.Max(0, Posicao(parte.De) - posicao);
                        var ate = (int)Math.Min(amostras.Length / 2, Posicao(parte.Ate) - posicao);
                        if (ate <= pulo) return;
                        var pedaco = amostras.AsSpan(pulo * 2, (ate - pulo) * 2).ToArray();
                        mistura.Somar(Posicao(parte.Saida) + posicao - Posicao(parte.De) + pulo - AtrasoDoAac, pedaco, ate - pulo);
                    });
                    codificador!.Codificar(mistura.Retirar(Posicao(item.Saida) - Misturador.Taxa / 2));
                }
                Avancar(item.Saida);
            }
            if (compactador is not null)
            {
                for (var t = 0L; t < duracao; t += Relogio.Segundo / 2)     // o que faltar do vídeo
                {
                    compactador.Avancar(t, cancelar);
                    Avancar(t);
                }
                compactador.Avancar(duracao, cancelar);
                compactador.Terminar(cancelar);
            }
            if (codificador is not null)
                for (var ate = mistura.Entregue + Misturador.Taxa; mistura.Entregue < Posicao(duracao); ate += Misturador.Taxa)
                    codificador.Codificar(mistura.Retirar(Math.Min(ate, Posicao(duracao))));

            lock (trava)
            {
                if (!escritor.Fechar()) throw new InvalidDataException(T("Não sobrou nada para salvar."));
            }
            pronto = true;
            progresso(1);
            return destino;
        }
        finally
        {
            compactador?.Dispose();
            codificador?.Dispose();
            foreach (var d in decodificadores) d.Dispose();
            if (!pronto) lock (trava) escritor.Abandonar();
        }
    }

    // Decodifica o vídeo original e o comprime de novo, menor, na própria placa de vídeo.
    private sealed class Compactador : IDisposable
    {
        private readonly ID3D11Device aparelho;
        private readonly IMFDXGIDeviceManager gerente;
        private readonly IMFSourceReader leitor;
        private readonly CodificadorDeVideo codificador;
        private readonly ID3D11Texture2D[] texturas = new ID3D11Texture2D[12];
        private readonly FormatoDoVideo formato;
        private readonly List<Parte> partes;
        private readonly long periodo;
        private readonly long proximoDepois;     // só para quando pula quadros: quanto esperar pelo próximo
        private long ultimo = -1, proximo;
        private readonly Borrao? borrao;
        private readonly long meioDaFonte;       // meio quadro do original
        private long grade = -1;                 // com motion blur: o instante do próximo quadro que sai
        private int atual;
        private bool acabou;

        public Compactador(string origem, LeitorMp4 lido, Compactacao nivel, List<Parte> partes, FormatoDoVideo formato, Action<Pacote> entregar,
            PlanoDiscord? discord = null, Desfoque desfoque = Desfoque.Nenhum)
        {
            (this.partes, this.formato) = (partes, formato);
            var video = lido.Video;
            var altura = nivel switch
            {
                Compactacao.Nao => video.Altura,
                Compactacao.Forte => Math.Min(720, video.Altura),
                Compactacao.Media => Math.Min(1080, video.Altura),
                _ => video.Altura,
            };
            var largura = (video.Largura * altura / video.Altura + 1) & ~1;
            var segundos = Math.Max(0.1, lido.Duracao / (double)Relogio.Segundo);
            var original = video.Amostras.Sum(a => (long)a.Tamanho) * 8 / segundos;
            var fator = nivel switch { Compactacao.Nao => 1.25, Compactacao.Leve => 0.55, Compactacao.Media => 0.33, _ => 0.18 };
            var bitrate = (int)Math.Clamp(original * fator, 1_200_000, OpcoesGravador.TetoBits);
            periodo = Relogio.Segundo / formato.Fps;
            if (discord is not null)
            {
                (largura, altura, bitrate, formato.Fps) = (discord.Largura, discord.Altura, discord.BitsVideo, discord.Fps);
                var daFonte = Relogio.Segundo / FpsDe(video.Amostras);
                periodo = daFonte * discord.Salto;
                if (discord.Salto > 1) proximoDepois = periodo - daFonte / 2;
            }
            (formato.Largura, formato.Altura) = (largura, altura);

            var fpsDaFonte = FpsDe(video.Amostras);
            if (desfoque != Desfoque.Nenhum)
            {
                var saida = discord?.Fps ?? Borrao.FpsDeSaida(fpsDaFonte);
                // a imagem borrada comprime melhor: "qualidade original" mira a mesma taxa do original, sem folga
                if (discord is null) bitrate = (int)Math.Max(1_200_000,
                    bitrate * (nivel == Compactacao.Nao ? 0.8 : 1) * Math.Sqrt(Math.Min(1, saida / (double)fpsDaFonte)));
                formato.Fps = saida;
                periodo = Relogio.Segundo / saida;
                meioDaFonte = Relogio.Segundo / fpsDaFonte / 2;
                proximoDepois = 0;
            }

            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out ID3D11Device? criado).CheckError();
            aparelho = criado!;
            using (var protecao = aparelho.QueryInterface<ID3D11Multithread>()) protecao.SetMultithreadProtected(true);
            gerente = MediaFactory.MFCreateDXGIDeviceManager();
            gerente.ResetDevice(aparelho).CheckError();

            using (var atributos = MediaFactory.MFCreateAttributes(2))
            {
                atributos.Set(SourceReaderAttributeKeys.D3DManager, gerente);
                atributos.Set(SourceReaderAttributeKeys.EnableAdvancedVideoProcessing, 1u);
                leitor = MediaFactory.MFCreateSourceReaderFromURL(origem, atributos);
            }
            leitor.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            leitor.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            using (var tipo = MediaFactory.MFCreateMediaType())
            {
                tipo.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                tipo.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                tipo.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)largura << 32) | (uint)altura);
                leitor.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, tipo);
            }
            if (partes[0].De > 0) leitor.SetCurrentPosition(partes[0].De);

            // para o Discord: compressão no máximo e um quadro-chave a cada 4 s, que sobra mais bits para a imagem
            codificador = discord is null
                ? new CodificadorDeVideo(aparelho, largura, altura, formato.Fps, bitrate, entregar)
                : new CodificadorDeVideo(aparelho, largura, altura, formato.Fps, bitrate, entregar, esforco: 100, segundosEntreChaves: 4);
            var descricao = new Texture2DDescription
            {
                Width = (uint)largura, Height = (uint)altura, MipLevels = 1, ArraySize = 1, Format = Vortice.DXGI.Format.NV12,
                SampleDescription = new Vortice.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
            };
            for (var i = 0; i < texturas.Length; i++) texturas[i] = aparelho.CreateTexture2D(descricao);
            if (desfoque != Desfoque.Nenhum)
            {
                borrao = new Borrao(aparelho, largura, altura, fpsDaFonte, formato.Fps, desfoque);
                // se um jogo estiver usando a placa de vídeo, ele passa na frente
                using var dxgi = aparelho.QueryInterface<Vortice.DXGI.IDXGIDevice>();
                dxgi.SetGPUThreadPriority(-2);
            }
        }

        // Comprime os quadros até este ponto (tempo da cópia).
        public void Avancar(long ate, CancellationToken cancelar)
        {
            while (!acabou && ultimo < ate)
            {
                cancelar.ThrowIfCancellationRequested();
                using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out var tempo);
                var parte = partes[atual];
                if ((avisos & SourceReaderFlag.EndOfStream) != 0 || tempo >= parte.Ate - Fino)
                {
                    if (++atual >= partes.Count) acabou = true;
                    else leitor.SetCurrentPosition(partes[atual].De);
                    borrao?.Esquecer();
                    continue;
                }
                if (amostra is null || tempo < parte.De - Fino) continue;
                var saida = parte.Saida + Math.Max(0, tempo - parte.De);
                if (borrao is not null)
                {
                    // todo quadro do original entra na média; só alguns viram quadro do vídeo novo
                    Copiar(amostra, borrao.Guardar());
                    if (grade < 0) grade = parte.Saida;
                    if (saida + meioDaFonte < grade) continue;
                    while (grade + periodo <= saida + meioDaFonte) grade += periodo;     // o original pulou quadros
                    Comprimir(null, grade, cancelar);
                    ultimo = grade;
                    grade += periodo;
                    continue;
                }
                if (proximoDepois > 0)
                {
                    if (saida < proximo) continue;
                    proximo = saida + proximoDepois;
                }
                Comprimir(amostra, saida, cancelar);
                ultimo = saida;
            }
        }

        // amostra nula: o quadro é a média do motion blur
        private void Comprimir(IMFSample? amostra, long tempo, CancellationToken cancelar)
        {
            while (codificador.Enviados - codificador.Produzidos >= texturas.Length - 2 || !codificador.Esperar(20))
            {
                cancelar.ThrowIfCancellationRequested();
                if (codificador.Falha is { } falha) throw new InvalidOperationException(T("O codificador de vídeo parou."), falha);
                Thread.Sleep(1);
            }
            var destino = texturas[codificador.Enviados % texturas.Length];
            if (amostra is null) borrao!.Misturar(destino);
            else Copiar(amostra, destino);
            codificador.Enviar(destino, tempo, periodo);
        }

        // do quadro decodificado (que pode vir com sobra embaixo) para uma textura do tamanho certo
        private void Copiar(IMFSample amostra, ID3D11Texture2D destino)
        {
            using var memoria = amostra.GetBufferByIndex(0);
            using var superficie = memoria.QueryInterface<IMFDXGIBuffer>();
            using var origem = new ID3D11Texture2D(superficie.GetResource(typeof(ID3D11Texture2D).GUID));
            aparelho.ImmediateContext.CopySubresourceRegion(destino, 0, 0, 0, 0, origem, (uint)superficie.SubresourceIndex,
                new Vortice.Mathematics.Box(0, 0, 0, formato.Largura, formato.Altura, 1));
        }

        public void Terminar(CancellationToken cancelar)
        {
            cancelar.ThrowIfCancellationRequested();
            codificador.Esvaziar();
            formato.Sps = codificador.Sps ?? throw new InvalidOperationException(T("O codificador não entregou o vídeo."));
            formato.Pps = codificador.Pps!;
        }

        public void Dispose()
        {
            codificador.Dispose();
            borrao?.Dispose();
            foreach (var textura in texturas) textura?.Dispose();
            leitor.Dispose();
            gerente.Dispose();
            aparelho.Dispose();
        }
    }
}

// AAC de volta para amostras, pelo decodificador que já vem no Windows.
internal sealed class DecodificadorDeSom : IDisposable
{
    private readonly IMFTransform transformacao;
    private readonly int tamanhoSaida;

    public DecodificadorDeSom()
    {
        var aac = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Audio, GuidSubtype = AudioFormatGuids.Aac };
        var pcm = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Audio, GuidSubtype = AudioFormatGuids.Pcm };
        using var lista = MediaFactory.MFTEnumEx(TransformCategoryGuids.AudioDecoder,
            (uint)(EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagSortandfilter), aac, pcm);
        foreach (var ativador in lista)
        {
            transformacao = ativador.ActivateObject<IMFTransform>();
            break;
        }
        if (transformacao is null) throw new InvalidOperationException(T("Este Windows não tem o decodificador de som AAC."));

        using (var entrada = MediaFactory.MFCreateMediaType())
        {
            entrada.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            entrada.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
            entrada.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)Misturador.Taxa);
            entrada.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u);
            entrada.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
            entrada.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
            // o resto do cabeçalho HEAAC mais o AudioSpecificConfig (AAC-LC, 48 kHz, estéreo)
            entrada.SetBlob(MediaTypeAttributeKeys.UserData, new byte[] { 0, 0, 0x29, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x11, 0x90 });
            transformacao.SetInputType(0, entrada, 0);
        }
        for (var i = 0; ; i++)
        {
            using var tipo = transformacao.GetOutputAvailableType(0, i);
            if (tipo.GetGUID(MediaTypeAttributeKeys.Subtype) != AudioFormatGuids.Pcm) continue;
            transformacao.SetOutputType(0, tipo, 0);
            break;
        }
        tamanhoSaida = Math.Max(16384, transformacao.GetOutputStreamInfo(0).Size);
        transformacao.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
    }

    private long proxima = long.MinValue / 2;

    // entregar: em que amostra (48 kHz) o pedaço entra e as amostras estéreo em ponto flutuante
    public void Decodificar(byte[] dados, long tempo, Action<long, float[]> entregar)
    {
        using var memoria = MediaFactory.MFCreateMemoryBuffer(dados.Length);
        memoria.Lock(out var ponteiro, out _, out _);
        Marshal.Copy(dados, 0, ponteiro, dados.Length);
        memoria.Unlock();
        memoria.CurrentLength = dados.Length;

        using var amostra = MediaFactory.MFCreateSample();
        amostra.AddBuffer(memoria);
        amostra.SampleTime = tempo;
        transformacao.ProcessInput(0, amostra, 0);

        while (true)
        {
            using var destino = MediaFactory.MFCreateSample();
            using var espaco = MediaFactory.MFCreateMemoryBuffer(tamanhoSaida);
            destino.AddBuffer(espaco);
            var saida = new OutputDataBuffer { StreamID = 0, Sample = destino };
            var resultado = transformacao.ProcessOutput(ProcessOutputFlags.None, 1, ref saida, out _);
            saida.Events?.Dispose();
            if (resultado == Vortice.MediaFoundation.ResultCode.TransformNeedMoreInput) break;
            resultado.CheckError();

            using var junto = destino.ConvertToContiguousBuffer();
            junto.Lock(out var origem, out _, out var tamanho);
            var inteiros = new short[tamanho / 2];
            Marshal.Copy(origem, inteiros, 0, inteiros.Length);
            junto.Unlock();
            var flutuantes = new float[inteiros.Length];
            for (var i = 0; i < inteiros.Length; i++) flutuantes[i] = inteiros[i] / 32768f;
            if (flutuantes.Length == 0) continue;
            // O relógio vem arredondado: convertido direto, o bloco entraria uma amostra fora do lugar (um
            // estalo). Vizinho de 10 ms é continuação; só um salto de verdade muda de lugar.
            var posicao = (long)Math.Round(destino.SampleTime * (double)Misturador.Taxa / Relogio.Segundo);
            if (Math.Abs(posicao - proxima) < Misturador.Taxa / 100) posicao = proxima;
            proxima = posicao + flutuantes.Length / 2;
            entregar(posicao, flutuantes);
        }
    }

    public void Dispose() => transformacao.Dispose();
}
