using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using FreeNorth.Nucleo;

namespace FreeNorth.Gravacao;

// Junta jogo/sistema e microfone. Cada pedaço entra na posição do relógio em que foi captado,
// então o silêncio (o Windows não manda nada quando nada toca) não desalinha o som do vídeo.
internal sealed class Misturador
{
    public const int Taxa = 48000;
    private const int Capacidade = Taxa * 4;
    private readonly float[] anel = new float[Capacidade * 2];
    private readonly object trava = new();
    private long entregue;
    private volatile bool soou;

    public Misturador(long comecaEm = 0) => entregue = comecaEm;

    public long Entregue { get { lock (trava) return entregue; } }
    public bool Soou => soou;

    public void Somar(long posicao, float[] amostras, int quadros)
    {
        for (var i = 0; !soou && i < quadros * 2; i++)
            if (Math.Abs(amostras[i]) > 0.002f) soou = true;
        lock (trava)
        {
            for (var i = 0; i < quadros; i++)
            {
                var quadro = posicao + i;
                if (quadro < entregue || quadro >= entregue + Capacidade) continue;
                var onde = (int)(quadro % Capacidade) * 2;
                anel[onde] += amostras[i * 2];
                anel[onde + 1] += amostras[i * 2 + 1];
            }
        }
    }

    // Entrega tudo até a posição pedida, em 16 bits.
    public short[] Retirar(long ate)
    {
        lock (trava)
        {
            var quadros = (int)Math.Clamp(ate - entregue, 0, Capacidade);
            var saida = new short[quadros * 2];
            for (var i = 0; i < quadros; i++)
            {
                var onde = (int)((entregue + i) % Capacidade) * 2;
                saida[i * 2] = (short)(Math.Clamp(anel[onde], -1f, 1f) * 32767);
                saida[i * 2 + 1] = (short)(Math.Clamp(anel[onde + 1], -1f, 1f) * 32767);
                anel[onde] = anel[onde + 1] = 0;
            }
            entregue += quadros;
            return saida;
        }
    }
}

// Lê uma fonte de som numa linha própria e põe no misturador.
internal sealed class FonteDeSom : IDisposable
{
    private readonly Thread linha;
    private readonly ManualResetEventSlim parar = new();
    private readonly ManualResetEventSlim aberta = new();
    private Exception? falha;

    public long QuadrosRecebidos { get; private set; }
    private volatile bool mudo;
    public bool Mudo { get => mudo; set => mudo = value; }

    private FonteDeSom(string nome, Func<IAudioClient> abrir, uint opcoes, Action<long, float[], int> entregar, long inicio)
    {
        linha = new Thread(() => Rodar(nome, abrir, opcoes, entregar, inicio)) { IsBackground = true, Name = nome, Priority = ThreadPriority.AboveNormal };
        linha.Start();
        aberta.Wait(5000);
        if (falha is not null) throw new InvalidOperationException($"{nome}: {falha.Message}", falha);
    }

    private const uint Comum = AudioWindows.ComEvento | AudioWindows.Converter | AudioWindows.BoaConversao;

    // Tudo o que sai pelos alto-falantes ou fones.
    public static FonteDeSom Sistema(Action<long, float[], int> entregar, long inicio) => new("Som do PC", () =>
    {
        AudioWindows.Enumerador().GetDefaultAudioEndpoint(0 /* saída */, 0, out var saida);
        return AudioWindows.Cliente(saida);
    }, Comum | AudioWindows.Loopback, entregar, inicio);

    public static FonteDeSom Processo(int pid, string nome, Action<long, float[], int> entregar, long inicio) =>
        new("Som de " + nome, () => AudioWindows.ClienteDoProcesso(pid), Comum | AudioWindows.Loopback, entregar, inicio);

    public static FonteDeSom Microfone(string id, Action<long, float[], int> entregar, long inicio) => new("Microfone", () =>
    {
        var aparelhos = AudioWindows.Enumerador();
        IMMDevice microfone;
        if (id.Length > 0) aparelhos.GetDevice(id, out microfone);
        else aparelhos.GetDefaultAudioEndpoint(1 /* entrada */, 0, out microfone);
        return AudioWindows.Cliente(microfone);
    }, Comum, entregar, inicio);

    private void Rodar(string nome, Func<IAudioClient> abrir, uint opcoes, Action<long, float[], int> entregar, long inicio)
    {
        IAudioClient? cliente = null;
        using var chegou = new AutoResetEvent(false);
        try
        {
            IAudioCaptureClient captura;
            try
            {
                cliente = abrir();
                var formato = FormatoDeOnda.Flutuante48k;
                cliente.Initialize(0 /* compartilhado */, opcoes, Relogio.Segundo / 5, 0, ref formato, IntPtr.Zero);
                cliente.SetEventHandle(chegou.SafeWaitHandle.DangerousGetHandle());
                var id = typeof(IAudioCaptureClient).GUID;
                cliente.GetService(ref id, out var servico);
                captura = (IAudioCaptureClient)servico;
                cliente.Start();
            }
            catch (Exception e)
            {
                falha = e;
                return;
            }
            finally
            {
                aberta.Set();
            }

            var amostras = Array.Empty<float>();
            long esperado = long.MinValue / 2;
            while (!parar.IsSet)
            {
                chegou.WaitOne(20);
                while (true)
                {
                    captura.GetNextPacketSize(out var proximo);
                    if (proximo == 0) break;
                    captura.GetBuffer(out var dados, out var quadros, out var avisos, out _, out var momento);

                    var posicao = (avisos & 4) != 0 || momento == 0
                        ? esperado
                        : ((long)momento - inicio) / 100 * Misturador.Taxa / (Relogio.Segundo / 100);
                    // Pequenas variações do relógio viram continuação direta, sem estalos.
                    if (Math.Abs(posicao - esperado) < Misturador.Taxa / 50) posicao = esperado;
                    esperado = posicao + quadros;

                    if ((avisos & 2) == 0 && !mudo)     // 2 = silêncio
                    {
                        if (amostras.Length < quadros * 2) amostras = new float[quadros * 2];
                        Marshal.Copy(dados, amostras, 0, (int)quadros * 2);
                        entregar(posicao, amostras, (int)quadros);
                    }
                    QuadrosRecebidos += quadros;
                    captura.ReleaseBuffer(quadros);
                }
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            // o aparelho saiu no meio (fone desconectado): o vídeo continua sem essa fonte
            Registro.Anotar($"{nome}: {e.Message}");
        }
        finally
        {
            try { cliente?.Stop(); }
            catch (COMException) { }
            if (cliente is not null) Marshal.ReleaseComObject(cliente);
        }
    }

    public void Dispose()
    {
        parar.Set();
        linha.Join(2000);
    }
}
