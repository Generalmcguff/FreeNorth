using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FreeNorth.Nucleo;

namespace FreeNorth.Gravacao;

internal sealed class FormatoDoVideo
{
    public int Largura, Altura, Fps;
    public byte[] Sps = Array.Empty<byte>(), Pps = Array.Empty<byte>();
    public bool Som;
    public Func<int, string>? NomeDaFaixa;        // trilha de som 0 é a principal
}

// Escreve o .mp4 sem recodificar nada. O índice (moov) vai no final; enquanto grava, um arquivo
// ".indice" guarda o necessário para recuperar o vídeo se o PC desligar no meio.
internal sealed class EscritorMp4 : IDisposable
{
    private readonly record struct Item(long Posicao, int Tamanho, long Tempo, bool Chave);

    private const int EscalaVideo = 90000, TamanhoFtyp = 32, TamanhoCabecalhoDados = 16;

    public string Caminho { get; }
    public long Bytes => fim;
    public double Segundos => video.Count == 0 ? 0 : (double)video[^1].Tempo / Relogio.Segundo;

    private readonly FormatoDoVideo formato;
    private readonly FileStream arquivo;
    private readonly BinaryWriter? indice;
    private readonly List<Item> video = new();
    private readonly SortedDictionary<int, List<Item>> som = new();    // uma lista por trilha
    private readonly Dictionary<int, string> nomes = new();
    private long fim = TamanhoFtyp + TamanhoCabecalhoDados;
    private bool fechado;

    public EscritorMp4(string caminho, FormatoDoVideo formato, bool recuperavel)
    {
        Caminho = caminho;
        this.formato = formato;
        arquivo = new FileStream(caminho + ".parcial", FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        arquivo.Write(Caixa("ftyp", Letras("isom"), N32(0x200), Letras("isomiso2avc1mp41")));
        arquivo.Write(Juntar(N32(1), Letras("mdat"), N64(0)));
        if (!recuperavel) return;

        indice = new BinaryWriter(new FileStream(caminho + ".indice", FileMode.Create, FileAccess.Write, FileShare.Read));
        indice.Write("FNI2");
        indice.Write(formato.Largura);
        indice.Write(formato.Altura);
        indice.Write(formato.Fps);
        indice.Write(formato.Som);
        indice.Write(formato.Sps.Length);
        indice.Write(formato.Sps);
        indice.Write(formato.Pps.Length);
        indice.Write(formato.Pps);
    }

    // tempo em 100 ns desde o começo deste arquivo
    public void Escrever(bool ehVideo, long tempo, bool chave, ReadOnlySpan<byte> dados, int faixa = 0)
    {
        arquivo.Write(dados);
        var lista = video;
        if (!ehVideo && !som.TryGetValue(faixa, out lista!))
        {
            som[faixa] = lista = new List<Item>();
            var nome = formato.NomeDaFaixa?.Invoke(faixa) ?? "Som";
            nomes[faixa] = nome;
            // registro do nome da trilha, para a recuperação
            if (indice is not null)
            {
                indice.Write((byte)2);
                indice.Write((byte)faixa);
                indice.Write(nome);
            }
        }
        lista.Add(new Item(fim, dados.Length, tempo, chave));
        if (indice is not null)
        {
            indice.Write((byte)(ehVideo ? 1 : 0));
            indice.Write((byte)faixa);
            indice.Write(chave);
            indice.Write(dados.Length);
            indice.Write(fim);
            indice.Write(tempo);
            if (ehVideo && chave)
            {
                arquivo.Flush();
                indice.Flush();
            }
        }
        fim += dados.Length;
    }

    // Escreve o índice e entrega o arquivo pronto. Sem nenhum quadro, não sobra arquivo.
    public bool Fechar()
    {
        if (fechado) return video.Count > 0;
        fechado = true;
        var temVideo = video.Count > 0;
        if (temVideo) Terminar(arquivo, formato, video, som, nomes, fim);
        arquivo.Dispose();
        indice?.Dispose();

        if (temVideo) File.Move(Caminho + ".parcial", Caminho, true);
        else File.Delete(Caminho + ".parcial");
        File.Delete(Caminho + ".indice");
        return temVideo;
    }

    // Desiste do arquivo (edição cancelada ou com erro).
    public void Abandonar()
    {
        if (fechado) return;
        fechado = true;
        arquivo.Dispose();
        indice?.Dispose();
        File.Delete(Caminho + ".parcial");
        File.Delete(Caminho + ".indice");
    }

    public void Dispose()
    {
        if (fechado) return;
        try { Fechar(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Registro.Anotar("Fechar o vídeo: " + e.Message);
        }
    }

    // Vídeos que ficaram pela metade (queda de energia, programa encerrado à força).
    public static List<string> Recuperar(string pasta)
    {
        var prontos = new List<string>();
        if (!Directory.Exists(pasta)) return prontos;
        foreach (var caminhoIndice in Directory.GetFiles(pasta, "*.mp4.indice"))
        {
            var final = caminhoIndice[..^".indice".Length];
            try
            {
                if (!File.Exists(final + ".parcial"))
                {
                    File.Delete(caminhoIndice);
                    continue;
                }
                var formato = new FormatoDoVideo();
                var video = new List<Item>();
                var som = new SortedDictionary<int, List<Item>>();
                var nomes = new Dictionary<int, string>();
                long fim = TamanhoFtyp + TamanhoCabecalhoDados;
                using (var arquivo = new FileStream(final + ".parcial", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    // FileShare.None acima: se outro gravador ainda escreve, cai no catch e fica quieto.
                    using var leitor = new BinaryReader(File.OpenRead(caminhoIndice));
                    var versao = leitor.ReadString();
                    if (versao is not ("FNI1" or "FNI2")) continue;
                    formato.Largura = leitor.ReadInt32();
                    formato.Altura = leitor.ReadInt32();
                    formato.Fps = leitor.ReadInt32();
                    formato.Som = leitor.ReadBoolean();
                    formato.Sps = leitor.ReadBytes(leitor.ReadInt32());
                    formato.Pps = leitor.ReadBytes(leitor.ReadInt32());
                    try
                    {
                        while (leitor.BaseStream.Position < leitor.BaseStream.Length)
                        {
                            var tipo = leitor.ReadByte();           // 0 som, 1 vídeo, 2 nome de trilha
                            var faixa = versao == "FNI2" ? leitor.ReadByte() : (byte)0;
                            if (tipo == 2)
                            {
                                nomes[faixa] = leitor.ReadString();
                                continue;
                            }
                            var chave = leitor.ReadBoolean();
                            var tamanho = leitor.ReadInt32();
                            var item = new Item(leitor.ReadInt64(), tamanho, leitor.ReadInt64(), chave);
                            if (item.Posicao + item.Tamanho > arquivo.Length) break;
                            if (tipo == 1) video.Add(item);
                            else
                            {
                                if (!som.TryGetValue(faixa, out var lista)) som[faixa] = lista = new List<Item>();
                                lista.Add(item);
                            }
                            fim = item.Posicao + item.Tamanho;
                        }
                    }
                    catch (EndOfStreamException)
                    {
                        // o último registro ficou pela metade
                    }
                    if (video.Count > 0)
                    {
                        arquivo.SetLength(fim);
                        arquivo.Position = fim;
                        Terminar(arquivo, formato, video, som, nomes, fim);
                    }
                }
                if (video.Count > 0)
                {
                    File.Move(final + ".parcial", final, true);
                    prontos.Add(final);
                }
                else File.Delete(final + ".parcial");
                File.Delete(caminhoIndice);
            }
            // qualquer erro: um índice estragado não pode impedir o gravador de ligar
            catch (Exception e)
            {
                Registro.Anotar($"Recuperar {Path.GetFileName(final)}: {e.Message}");
            }
        }
        return prontos;
    }

    private static void Terminar(FileStream arquivo, FormatoDoVideo formato, List<Item> video,
        SortedDictionary<int, List<Item>> som, Dictionary<int, string> nomes, long fim)
    {
        var trilhasDeSom = formato.Som ? som.Where(s => s.Value.Count > 0).ToList() : new();

        // duração de cada quadro, na escala do vídeo
        long Na90k(long tempo) => tempo * 9 / 1000;
        var duracoes = new List<uint>(video.Count);
        for (var i = 0; i + 1 < video.Count; i++) duracoes.Add((uint)Math.Max(1, Na90k(video[i + 1].Tempo) - Na90k(video[i].Tempo)));
        duracoes.Add((uint)(EscalaVideo / Math.Max(1, formato.Fps)));

        var totalVideo = duracoes.Sum(d => (long)d);
        var msVideo = totalVideo * 1000 / EscalaVideo;
        // o som de cada trilha pode começar depois do primeiro quadro (ex.: um programa aberto no meio)
        long Atraso(List<Item> itens) => Math.Max(0, (itens[0].Tempo - video[0].Tempo) / 10_000);
        long Duracao(List<Item> itens) => (long)itens.Count * 1024 * 1000 / Misturador.Taxa;
        var msTotal = trilhasDeSom.Select(s => Atraso(s.Value) + Duracao(s.Value)).Append(msVideo).Max();

        // Com o som separado, o Windows toca sozinho a ÚLTIMA trilha de som (o Discord, o navegador e outros, a
        // primeira). Por isso a de tudo junto entra nas duas pontas, apontando para os mesmos bytes.
        var repetir = trilhasDeSom.Count > 1;
        var trilhas = new List<byte[]>
        {
            Caixa("mvhd", N32(0, 0, 0, 1000, (uint)msTotal, 0x00010000), N16(0x0100, 0), new byte[8], Matriz(), new byte[24],
                N32((uint)(2 + trilhasDeSom.Count + (repetir ? 1 : 0)))),
        };

        var descricaoVideo = Caixa("avc1", new byte[6], N16(1, 0, 0), new byte[12],
            N16((ushort)formato.Largura, (ushort)formato.Altura), N32(0x00480000, 0x00480000, 0), N16(1), new byte[32], N16(0x0018, 0xFFFF),
            Caixa("avcC", AvcC(formato)),
            Caixa("colr", Letras("nclx"), N16(1, 1, 1), new byte[] { 0 }));
        var chaves = video.Select((v, i) => (v.Chave, Numero: (uint)(i + 1))).Where(v => v.Chave).Select(v => v.Numero).ToArray();

        trilhas.Add(Trilha(1, true, formato, (uint)msVideo, EscalaVideo, (uint)totalVideo, descricaoVideo, Repetidos(duracoes),
            Caixa("stss", N32(0, (uint)chaves.Length), N32(chaves)), video, null, "Video"));

        var numero = 2u;
        var aEscrever = trilhasDeSom.Select((s, i) => (Faixa: s.Key, Itens: s.Value, Toca: i == 0)).ToList();
        if (repetir) aEscrever.Add((aEscrever[0].Faixa, aEscrever[0].Itens, false));
        foreach (var (faixa, itens, toca) in aEscrever)
        {
            var descricaoSom = Caixa("mp4a", new byte[6], N16(1), new byte[8], N16(2, 16, 0, 0), N32((uint)Misturador.Taxa << 16),
                Caixa("esds", N32(0), Esds()));
            var (atraso, duracao) = (Atraso(itens), Duracao(itens));
            var edicao = atraso <= 0 ? null : Caixa("edts", Caixa("elst",
                N32(0, 2, (uint)atraso, uint.MaxValue), N16(1, 0), N32((uint)duracao, 0), N16(1, 0)));
            trilhas.Add(Trilha(numero++, false, formato, (uint)(atraso + duracao), Misturador.Taxa, (uint)((long)itens.Count * 1024), descricaoSom,
                Caixa("stts", N32(0, 1, (uint)itens.Count, 1024)), null, itens, edicao,
                nomes.GetValueOrDefault(faixa, "Som"), tocar: toca));
        }

        arquivo.Write(Caixa("moov", trilhas.ToArray()));
        arquivo.Position = TamanhoFtyp + 8;
        arquivo.Write(N64((ulong)(fim - TamanhoFtyp)));
        arquivo.Flush();
    }

    private static byte[] Trilha(uint numero, bool ehVideo, FormatoDoVideo formato, uint duracaoMs, uint escala, uint duracao,
        byte[] descricao, byte[] tempos, byte[]? chaves, List<Item> itens, byte[]? edicao, string nome, bool tocar = true)
    {
        // pedaços seguidos no arquivo formam um bloco só
        var inicios = new List<ulong>();
        var porBloco = new List<uint>();
        long esperado = -1;
        foreach (var item in itens)
        {
            if (item.Posicao != esperado)
            {
                inicios.Add((ulong)item.Posicao);
                porBloco.Add(0);
            }
            porBloco[^1]++;
            esperado = item.Posicao + item.Tamanho;
        }
        var grupos = new List<uint>();
        for (var i = 0; i < porBloco.Count; i++)
            if (i == 0 || porBloco[i] != porBloco[i - 1]) grupos.AddRange(new[] { (uint)(i + 1), porBloco[i], 1u });

        var tabelas = new List<byte[]>
        {
            Caixa("stsd", N32(0, 1), descricao),
            tempos,
            Caixa("stsc", N32(0, (uint)(grupos.Count / 3)), N32(grupos.ToArray())),
            Caixa("stsz", N32(0, 0, (uint)itens.Count), N32(itens.Select(i => (uint)i.Tamanho).ToArray())),
            Caixa("co64", N32(0, (uint)inicios.Count), N64(inicios.ToArray())),
        };
        if (chaves is not null) tabelas.Add(chaves);

        var cabecalho = Caixa("tkhd", N32(tocar ? 7u : 6u, 0, 0, numero, 0, duracaoMs), new byte[8], N16(0, ehVideo ? (ushort)0 : (ushort)1, ehVideo ? (ushort)0 : (ushort)0x0100, 0), Matriz(),
            N32(ehVideo ? (uint)formato.Largura << 16 : 0, ehVideo ? (uint)formato.Altura << 16 : 0));
        var midia = Caixa("mdia",
            Caixa("mdhd", N32(0, 0, 0, escala, duracao), N16(0x55C4, 0)),
            Caixa("hdlr", N32(0, 0), Letras(ehVideo ? "vide" : "soun"), new byte[12], Encoding.UTF8.GetBytes(nome + "\0")),
            Caixa("minf",
                ehVideo ? Caixa("vmhd", N32(1), new byte[8]) : Caixa("smhd", N32(0), new byte[4]),
                Caixa("dinf", Caixa("dref", N32(0, 1), Caixa("url ", N32(1)))),
                Caixa("stbl", tabelas.ToArray())));
        return edicao is null ? Caixa("trak", cabecalho, midia) : Caixa("trak", cabecalho, edicao, midia);
    }

    private static byte[] Repetidos(List<uint> valores)
    {
        var pares = new List<uint>();
        foreach (var valor in valores)
        {
            if (pares.Count > 0 && pares[^1] == valor) pares[^2]++;
            else pares.AddRange(new[] { 1u, valor });
        }
        return Caixa("stts", N32(0, (uint)(pares.Count / 2)), N32(pares.ToArray()));
    }

    private static byte[] AvcC(FormatoDoVideo f)
    {
        var bytes = new List<byte> { 1, f.Sps[1], f.Sps[2], f.Sps[3], 0xFF, 0xE1, (byte)(f.Sps.Length >> 8), (byte)f.Sps.Length };
        bytes.AddRange(f.Sps);
        bytes.AddRange(new byte[] { 1, (byte)(f.Pps.Length >> 8), (byte)f.Pps.Length });
        bytes.AddRange(f.Pps);
        if (f.Sps[1] is 100 or 110 or 122 or 144) bytes.AddRange(new byte[] { 0xFD, 0xF8, 0xF8, 0 });
        return bytes.ToArray();
    }

    // AAC-LC, 48 kHz, estéreo
    private static byte[] Esds()
    {
        var taxa = N32(OpcoesGravador.SomBitsPorSegundo);
        return Juntar(new byte[] { 3, 25, 0, 0, 0, 4, 17, 0x40, 0x15, 0, 0, 0 }, taxa, taxa, new byte[] { 5, 2, 0x11, 0x90, 6, 1, 2 });
    }

    private static byte[] Matriz() => N32(0x00010000, 0, 0, 0, 0x00010000, 0, 0, 0, 0x40000000);
    private static byte[] Letras(string texto) => Encoding.ASCII.GetBytes(texto);

    private static byte[] Juntar(params byte[][] partes)
    {
        var tudo = new byte[partes.Sum(p => p.Length)];
        var onde = 0;
        foreach (var parte in partes)
        {
            parte.CopyTo(tudo, onde);
            onde += parte.Length;
        }
        return tudo;
    }

    private static byte[] Caixa(string tipo, params byte[][] partes)
    {
        var conteudo = Juntar(partes);
        return Juntar(N32((uint)(conteudo.Length + 8)), Letras(tipo), conteudo);
    }

    private static byte[] N16(params ushort[] valores)
    {
        var bytes = new byte[valores.Length * 2];
        for (var i = 0; i < valores.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), valores[i]);
        return bytes;
    }

    private static byte[] N32(params uint[] valores)
    {
        var bytes = new byte[valores.Length * 4];
        for (var i = 0; i < valores.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), valores[i]);
        return bytes;
    }

    private static byte[] N64(params ulong[] valores)
    {
        var bytes = new byte[valores.Length * 8];
        for (var i = 0; i < valores.Length; i++) BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(i * 8), valores[i]);
        return bytes;
    }
}
