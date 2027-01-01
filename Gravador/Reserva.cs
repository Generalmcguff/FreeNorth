using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FreeNorth.Nucleo;

namespace FreeNorth.Gravacao;

// Guarda os últimos minutos já comprimidos, em pedaços no disco (uma hora de vídeo não cabe na memória).
// Só a linha que grava mexe aqui; quem copia um clipe só lê os pedaços que reservou.
internal sealed class Reserva : IDisposable
{
    private readonly record struct Item(bool Video, byte Faixa, bool Chave, long Tempo, long Posicao, int Tamanho);

    private sealed class Trecho
    {
        public string Caminho = "";
        public FileStream Arquivo = null!;
        public readonly List<Item> Itens = new();
        public long Inicio, Bytes;
        public int Usos;
    }

    public sealed class Recorte
    {
        private readonly List<(object Trecho, string Caminho, int Quantos)> partes = new();
        internal long Inicio, Fim;
        internal Action<EscritorMp4>? Copiar;
        internal Action? Soltar;
        public double Segundos => Math.Max(0, Fim - Inicio) / (double)Relogio.Segundo;
    }

    private static readonly long TamanhoDoTrecho = 15 * Relogio.Segundo;

    private readonly string pasta;
    private readonly List<Trecho> trechos = new();
    private long janela, ultimoTempo;
    private int numero;

    public long Bytes => trechos.Sum(t => t.Bytes);
    public double Segundos => trechos.Count == 0 ? 0 : Math.Min(janela, ultimoTempo - trechos[0].Inicio) / (double)Relogio.Segundo;

    public Reserva(string pastaDosVideos, int minutos)
    {
        janela = minutos * 60 * Relogio.Segundo;
        pasta = Path.Combine(pastaDosVideos, ".reserva");
        Directory.CreateDirectory(pasta).Attributes |= FileAttributes.Hidden;
        // sobras de uma vez anterior; os que outro gravador estiver usando não deixam apagar
        foreach (var sobra in Directory.GetFiles(pasta, "*.fnr")) Apagar(sobra);
    }

    public void Juntar(Pacote pacote)
    {
        var atual = trechos.Count > 0 ? trechos[^1] : null;
        if (pacote.Video && pacote.Chave && (atual is null || pacote.Tempo - atual.Inicio >= TamanhoDoTrecho))
        {
            atual?.Arquivo.Flush();
            var caminho = Path.Combine(pasta, $"r{Environment.ProcessId}-{++numero}.fnr");
            atual = new Trecho
            {
                Caminho = caminho,
                Arquivo = new FileStream(caminho, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20),
                Inicio = pacote.Tempo,
            };
            trechos.Add(atual);
            Limpar();
        }
        if (atual is null) return;      // o primeiro pedaço começa num quadro-chave

        atual.Itens.Add(new Item(pacote.Video, (byte)pacote.Faixa, pacote.Chave, pacote.Tempo, atual.Bytes, pacote.Dados.Length));
        atual.Arquivo.Write(pacote.Dados);
        atual.Bytes += pacote.Dados.Length;
        if (pacote.Video) ultimoTempo = pacote.Tempo;
    }

    // Joga fora o que já saiu do tempo pedido.
    private void Limpar()
    {
        var limite = trechos[^1].Inicio - janela;
        while (trechos.Count > 1 && trechos[1].Inicio <= limite && Volatile.Read(ref trechos[0].Usos) == 0)
        {
            trechos[0].Arquivo.Dispose();
            Apagar(trechos[0].Caminho);
            trechos.RemoveAt(0);
        }
    }

    // Separa o intervalo pedido, começando no quadro-chave anterior. A cópia pode rodar em outra linha.
    public Recorte? Recortar(long desde, long ate)
    {
        long? inicio = null;
        foreach (var trecho in trechos)
            foreach (var item in trecho.Itens)
            {
                if (!item.Video || !item.Chave || item.Tempo > ate) continue;
                if (inicio is null || item.Tempo <= desde) inicio = item.Tempo;
            }
        if (inicio is not { } comeco) return null;

        var partes = new List<(Trecho Trecho, Item[] Itens)>();
        foreach (var trecho in trechos)
        {
            var itens = trecho.Itens.Where(i => i.Tempo >= comeco && i.Tempo <= ate).ToArray();
            if (itens.Length == 0) continue;
            trecho.Arquivo.Flush();
            Interlocked.Increment(ref trecho.Usos);
            partes.Add((trecho, itens));
        }

        return new Recorte
        {
            Inicio = comeco,
            Fim = ate,
            Copiar = mp4 =>
            {
                var espaco = new byte[1 << 20];
                foreach (var (trecho, itens) in partes)
                {
                    using var leitor = new FileStream(trecho.Caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
                    foreach (var item in itens)
                    {
                        if (espaco.Length < item.Tamanho) espaco = new byte[item.Tamanho * 2];
                        if (leitor.Position != item.Posicao) leitor.Position = item.Posicao;
                        leitor.ReadExactly(espaco, 0, item.Tamanho);
                        mp4.Escrever(item.Video, item.Tempo - comeco, item.Chave, espaco.AsSpan(0, item.Tamanho), item.Faixa);
                    }
                }
            },
            Soltar = () =>
            {
                foreach (var (trecho, _) in partes) Interlocked.Decrement(ref trecho.Usos);
            },
        };
    }

    private static void Apagar(string caminho)
    {
        try { File.Delete(caminho); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Registro.Anotar("Apagar a reserva: " + e.Message);
        }
    }

    public void Dispose()
    {
        foreach (var trecho in trechos)
        {
            trecho.Arquivo.Dispose();
            Apagar(trecho.Caminho);
        }
        trechos.Clear();
    }
}
