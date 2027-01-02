using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

internal readonly record struct AmostraMp4(long Posicao, int Tamanho, long Tempo, long Duracao, bool Chave);

internal sealed class TrilhaMp4
{
    public bool Video;
    public string Nome = "";
    public bool Ligada = true;                    // as trilhas separadas por programa vêm desligadas
    public int Largura, Altura;
    public byte[] Sps = Array.Empty<byte>(), Pps = Array.Empty<byte>();
    public List<AmostraMp4> Amostras = new();      // tempo e duração em 100 ns
}

// Lê o índice de um .mp4 para cortar, mutar ou compactar sem refazer o que não precisa.
// Feito para os vídeos do próprio gravador (H.264 sem quadros fora de ordem e AAC).
internal sealed class LeitorMp4
{
    public List<TrilhaMp4> Trilhas { get; } = new();
    public TrilhaMp4 Video => Trilhas.First(t => t.Video);
    public List<TrilhaMp4> Sons => Trilhas.Where(t => !t.Video).ToList();
    public long Duracao => Trilhas.SelectMany(t => t.Amostras.TakeLast(1)).Select(a => a.Tempo + a.Duracao).DefaultIfEmpty(0).Max();

    public static LeitorMp4 Abrir(string caminho)
    {
        using var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var cabeca = new byte[16];
        long onde = 0;
        while (onde + 8 <= arquivo.Length)
        {
            arquivo.Position = onde;
            arquivo.ReadExactly(cabeca, 0, 8);
            long tamanho = BinaryPrimitives.ReadUInt32BigEndian(cabeca), pulo = 8;
            if (tamanho == 1)
            {
                arquivo.ReadExactly(cabeca, 8, 8);
                (tamanho, pulo) = ((long)BinaryPrimitives.ReadUInt64BigEndian(cabeca.AsSpan(8)), 16);
            }
            if (tamanho == 0) tamanho = arquivo.Length - onde;
            if (tamanho < pulo) break;
            if (Tipo(cabeca, 4) == "moov")
            {
                if (tamanho > 64 << 20 || onde + tamanho > arquivo.Length) break;
                var moov = new byte[tamanho - pulo];
                arquivo.ReadExactly(moov);
                var lido = new LeitorMp4();
                try
                {
                    foreach (var (tipo, trak) in Caixas(moov))
                        if (tipo == "trak" && LerTrilha(trak) is { } trilha && !lido.Repetida(trilha)) lido.Trilhas.Add(trilha);
                }
                // NullReference: falta uma caixa que o formato exige (arquivo de outro programa, ou estragado)
                // Arithmetic e OutOfMemory: números absurdos no índice (escala zero, milhões de quadros)
                catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or NullReferenceException
                    or ArithmeticException or OutOfMemoryException)
                {
                    throw new InvalidDataException(T("O índice deste vídeo está estragado."), e);
                }
                if (!lido.Trilhas.Any(t => t.Video && t.Amostras.Count > 0 && t.Sps.Length > 0))
                    throw new InvalidDataException(T("Este vídeo não é um H.264 que o editor saiba abrir."));
                return lido;
            }
            onde += tamanho;
        }
        throw new InvalidDataException(T("Este arquivo não é um MP4 completo."));
    }

    // A trilha "tudo junto" aparece de novo no fim do arquivo (o Windows toca a última): são os mesmos
    // bytes, conta uma vez só.
    private bool Repetida(TrilhaMp4 trilha) => !trilha.Video && trilha.Amostras.Count > 0
        && Trilhas.Any(t => !t.Video && t.Amostras.Count > 0 && t.Amostras[0].Posicao == trilha.Amostras[0].Posicao);

    private static string Tipo(byte[] dados, int desde) => Encoding.Latin1.GetString(dados, desde, 4);

    private static IEnumerable<(string Tipo, byte[] Dados)> Caixas(byte[] dados, int desde = 0)
    {
        var onde = desde;
        while (onde + 8 <= dados.Length)
        {
            var tamanho = (int)BinaryPrimitives.ReadUInt32BigEndian(dados.AsSpan(onde));
            if (tamanho < 8 || tamanho > dados.Length - onde) yield break;
            yield return (Tipo(dados, onde + 4), dados.AsSpan(onde + 8, tamanho - 8).ToArray());
            onde += tamanho;
        }
    }

    private static byte[]? Filha(byte[] pai, string tipo) => Caixas(pai).FirstOrDefault(c => c.Tipo == tipo).Dados;
    private static uint N32(byte[] d, int onde) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(onde));
    private static long N64(byte[] d, int onde) => (long)BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(onde));
    private static int N16(byte[] d, int onde) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(onde));

    private static TrilhaMp4? LerTrilha(byte[] trak)
    {
        var tkhd = Filha(trak, "tkhd");
        var mdia = Filha(trak, "mdia");
        if (tkhd is null || mdia is null) return null;
        var mdhd = Filha(mdia, "mdhd")!;
        var hdlr = Filha(mdia, "hdlr")!;
        var stbl = Filha(Filha(mdia, "minf")!, "stbl")!;

        var especie = Tipo(hdlr, 8);
        if (especie is not ("vide" or "soun")) return null;
        var trilha = new TrilhaMp4
        {
            Video = especie == "vide",
            Ligada = (tkhd[3] & 1) != 0,
            Nome = Encoding.UTF8.GetString(hdlr, 24, hdlr.Length - 24).TrimEnd('\0'),
        };

        var escala = (long)(mdhd[0] == 0 ? N32(mdhd, 12) : N32(mdhd, 20));

        // uma edição vazia no começo = a trilha começa atrasada
        long atraso = 0;
        if (Filha(trak, "edts") is { } edts && Filha(edts, "elst") is { } elst && elst[0] == 0 && N32(elst, 4) > 1 && N32(elst, 12) == uint.MaxValue)
            atraso = N32(elst, 8) * 10_000L;       // em milissegundos, a escala do nosso filme

        var stsd = Filha(stbl, "stsd")!;
        if (trilha.Video)
        {
            var avc1 = Caixas(stsd, 8).FirstOrDefault(c => c.Tipo == "avc1").Dados;
            if (avc1 is null) return null;
            (trilha.Largura, trilha.Altura) = (N16(avc1, 24), N16(avc1, 26));
            var avcC = Caixas(avc1, 78).FirstOrDefault(c => c.Tipo == "avcC").Dados;
            if (avcC is null) return null;
            var tamanhoSps = N16(avcC, 6);
            trilha.Sps = avcC.AsSpan(8, tamanhoSps).ToArray();
            var depois = 8 + tamanhoSps;
            trilha.Pps = avcC.AsSpan(depois + 3, N16(avcC, depois + 1)).ToArray();
            if (Filha(stbl, "ctts") is not null) return null;       // quadros fora de ordem: não é nosso
        }

        var stsz = Filha(stbl, "stsz")!;
        var igual = (int)N32(stsz, 4);
        var quantas = (int)N32(stsz, 8);
        var tamanhos = new int[quantas];
        for (var i = 0; i < quantas; i++) tamanhos[i] = igual != 0 ? igual : (int)N32(stsz, 12 + i * 4);

        var grandes = Filha(stbl, "co64");
        var pequenos = grandes is null ? Filha(stbl, "stco")! : null;
        var tabela = grandes ?? pequenos!;
        var blocos = new long[N32(tabela, 4)];
        for (var i = 0; i < blocos.Length; i++) blocos[i] = grandes is not null ? N64(tabela, 8 + i * 8) : N32(tabela, 8 + i * 4);

        var stsc = Filha(stbl, "stsc")!;
        var posicoes = new long[quantas];
        var amostra = 0;
        var grupos = (int)N32(stsc, 4);
        for (var g = 0; g < grupos; g++)
        {
            var primeiro = (int)N32(stsc, 8 + g * 12) - 1;
            var porBloco = (int)N32(stsc, 12 + g * 12);
            var ultimo = g + 1 < grupos ? (int)N32(stsc, 8 + (g + 1) * 12) - 1 : blocos.Length;
            for (var b = primeiro; b < ultimo; b++)
            {
                var posicao = blocos[b];
                for (var i = 0; i < porBloco && amostra < quantas; i++, amostra++)
                {
                    posicoes[amostra] = posicao;
                    posicao += tamanhos[amostra];
                }
            }
        }

        var chaves = Filha(stbl, "stss") is { } stss
            ? Enumerable.Range(0, (int)N32(stss, 4)).Select(i => (int)N32(stss, 8 + i * 4) - 1).ToHashSet()
            : null;

        var stts = Filha(stbl, "stts")!;
        var numero = 0;
        long acumulado = 0;
        for (var g = 0; g < N32(stts, 4); g++)
        {
            var quantos = N32(stts, 8 + g * 8);
            long duracao = N32(stts, 12 + g * 8);
            for (var i = 0; i < quantos && numero < quantas; i++, numero++)
            {
                var tempo = atraso + acumulado * Relogio.Segundo / escala;
                trilha.Amostras.Add(new AmostraMp4(posicoes[numero], tamanhos[numero], tempo, duracao * Relogio.Segundo / escala,
                    chaves is null || chaves.Contains(numero)));
                acumulado += duracao;
            }
        }
        return trilha;
    }
}
