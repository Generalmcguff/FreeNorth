using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace FreeNorth.Gravacao;

[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioRenderClient
{
    void GetBuffer(uint quadros, out IntPtr dados);
    void ReleaseBuffer(uint quadros, uint avisos);
}

// O som da prévia quando há programas mutados. O player do Windows só toca a trilha "tudo junto",
// então ele fica calado e aqui tocam juntas só as trilhas que ficam, como no vídeo salvo.
internal sealed class SomDaPrevia : IDisposable
{
    private const int AtrasoDoAac = 2112, Quadro = 1024;

    private sealed record Pedido(int[] Trilhas, double De, long Quando);

    private sealed class Faixa
    {
        public required IReadOnlyList<AmostraMp4> Amostras;
        public required DecodificadorDeSom Decodificador;
        public int Proxima;
    }

    private readonly string caminho;
    private readonly AutoResetEvent acordar = new(false);
    private readonly Thread linha;
    private Pedido? pedido;
    private double onde = double.NaN;
    private volatile bool fim, falhou;

    public SomDaPrevia(string caminho)
    {
        this.caminho = caminho;
        linha = new Thread(Rodar) { IsBackground = true, Name = "Som da prévia", Priority = ThreadPriority.AboveNormal };
        linha.Start();
    }

    public bool Tocando => Volatile.Read(ref pedido) is not null;
    public bool Falhou => falhou;
    public IReadOnlyList<int> Trilhas => Volatile.Read(ref pedido)?.Trilhas ?? Array.Empty<int>();

    // Em que segundo do vídeo o som está. NaN enquanto ainda está abrindo.
    public double Posicao => Volatile.Read(ref onde);

    public void Tocar(int[] trilhas, double de)
    {
        Volatile.Write(ref onde, double.NaN);
        Volatile.Write(ref pedido, new Pedido(trilhas, de, Stopwatch.GetTimestamp()));
        acordar.Set();
    }

    public void Parar()
    {
        if (Volatile.Read(ref pedido) is null) return;
        Volatile.Write(ref pedido, null);
        Volatile.Write(ref onde, double.NaN);
        acordar.Set();
    }

    public void Dispose()
    {
        fim = true;
        acordar.Set();
        linha.Join(2000);
    }

#if AUTOTESTE
    private readonly List<float> gravado = new();     // o que iria para os alto-falantes: os testes ficam calados
    internal float[] Gravado()
    {
        lock (gravado) return gravado.ToArray();
    }
    internal void Esquecer()
    {
        lock (gravado) gravado.Clear();
    }
#endif

    private void Rodar()
    {
        IAudioClient? cliente = null;
        var faixas = new List<Faixa>();
        try
        {
            MediaFactory.MFStartup(false).CheckError();
            IReadOnlyList<TrilhaMp4>? sons = null;
            FileStream? arquivo = null;
            IAudioRenderClient? saida = null;
            var capacidade = 0u;
            Pedido? atual = null;
            Misturador? mistura = null;
            long comeco = 0, escritos = 0;
            var pcm = Array.Empty<float>();

            while (!fim)
            {
                var novo = Volatile.Read(ref pedido);
                if (!ReferenceEquals(novo, atual))
                {
                    atual = novo;
                    cliente?.Stop();
                    cliente?.Reset();
                    foreach (var faixa in faixas) faixa.Decodificador.Dispose();
                    faixas.Clear();
                    if (atual is null) continue;

                    sons ??= LeitorMp4.Abrir(caminho).Sons;
                    arquivo ??= new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 14);
                    if (cliente is null)
                    {
                        AudioWindows.Enumerador().GetDefaultAudioEndpoint(0 /* saída */, 0, out var aparelho);
                        cliente = AudioWindows.Cliente(aparelho);
                        var formato = FormatoDeOnda.Flutuante48k;
                        cliente.Initialize(0 /* compartilhado */, AudioWindows.Converter | AudioWindows.BoaConversao,
                            Relogio.Segundo / 10, 0, ref formato, IntPtr.Zero);
                        cliente.GetBufferSize(out capacidade);
                        var id = typeof(IAudioRenderClient).GUID;
                        cliente.GetService(ref id, out var servico);
                        saida = (IAudioRenderClient)servico;
                    }

                    // o vídeo não esperou a gente abrir: começa de onde ele já está
                    var de = atual.De + Stopwatch.GetElapsedTime(atual.Quando).TotalSeconds;
                    comeco = (long)(de * Misturador.Taxa);
                    escritos = 0;
                    mistura = new Misturador(comeco);
                    var antes = (long)((de * Misturador.Taxa - 3 * Quadro) / Misturador.Taxa * Relogio.Segundo);
                    foreach (var trilha in atual.Trilhas.Where(t => t >= 0 && t < sons.Count))
                    {
                        var amostras = sons[trilha].Amostras;
                        var i = 0;
                        while (i < amostras.Count && amostras[i].Tempo < antes) i++;
                        faixas.Add(new Faixa { Amostras = amostras, Decodificador = new DecodificadorDeSom(), Proxima = i });
                    }
                    Encher();
                    cliente.Start();
                }

                if (atual is not null) Encher();
                acordar.WaitOne(atual is null ? Timeout.Infinite : 10);
            }

            // põe no aparelho o que couber
            void Encher()
            {
                cliente!.GetCurrentPadding(out var cheio);
                var livres = (int)(capacidade - cheio);
                Volatile.Write(ref onde, (comeco + Math.Max(0, escritos - cheio)) / (double)Misturador.Taxa);
                if (livres < 240) return;
                var juntos = mistura!;
                var ate = juntos.Entregue + livres;
                foreach (var faixa in faixas)
                {
                    while (faixa.Proxima < faixa.Amostras.Count
                           && faixa.Amostras[faixa.Proxima].Tempo * Misturador.Taxa / Relogio.Segundo - AtrasoDoAac < ate + Quadro)
                    {
                        var amostra = faixa.Amostras[faixa.Proxima++];
                        var dados = new byte[amostra.Tamanho];
                        arquivo!.Position = amostra.Posicao;
                        arquivo.ReadExactly(dados);
                        faixa.Decodificador.Decodificar(dados, amostra.Tempo, (quando, decodificado) =>
                            juntos.Somar(quando * Misturador.Taxa / Relogio.Segundo - AtrasoDoAac, decodificado, decodificado.Length / 2));
                    }
                }
                var prontos = juntos.Retirar(ate);
                var quadros = prontos.Length / 2;
                if (quadros == 0) return;
                if (pcm.Length < prontos.Length) pcm = new float[prontos.Length];
                for (var i = 0; i < prontos.Length; i++) pcm[i] = prontos[i] / 32768f;
#if AUTOTESTE
                lock (gravado) gravado.AddRange(pcm.Take(prontos.Length));
                Array.Clear(pcm);
#endif
                saida!.GetBuffer((uint)quadros, out var destino);
                Marshal.Copy(pcm, 0, destino, prontos.Length);
                saida.ReleaseBuffer((uint)quadros, 0);
                escritos += quadros;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or InvalidCastException or SharpGenException or COMException)
        {
            // sem aparelho de som (ou ele saiu no meio): o editor volta a usar o som do player
            falhou = true;
            Registro.Anotar("Som da prévia: " + e.Message);
        }
        finally
        {
            foreach (var faixa in faixas) faixa.Decodificador.Dispose();
            try { cliente?.Stop(); }
            catch (COMException) { }
            if (cliente is not null) Marshal.ReleaseComObject(cliente);
        }
    }
}
