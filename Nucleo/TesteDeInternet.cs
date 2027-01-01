using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

// PingDescendo e PingSubindo: o ping enquanto a internet está ocupada (NaN = não deu para medir).
public sealed record ResultadoDeInternet(double Ping, double Oscilacao, double Perda, double Download, double Upload,
    double PingDescendo = double.NaN, double PingSubindo = double.NaN);

// Mensagem já escrita para quem usa, que a tela mostra como está.
internal sealed class AvisoDoServidor(string mensagem) : HttpRequestException(mensagem);

public sealed record Andamento(string Etapa, double Fracao, double? Ping = null, double? Download = null, double? Upload = null);

// Teste curto de internet contra os servidores de teste da Cloudflare.
public static class TesteDeInternet
{
    private const string Servidor = "https://speed.cloudflare.com/";
    public const long TetoDownload = 150_000_000, TetoUpload = 50_000_000;

    public static async Task<ResultadoDeInternet> Rodar(IProgress<Andamento> avanco, CancellationToken cancelar,
        long tetoDownload = TetoDownload, long tetoUpload = TetoUpload)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FreeNorth");

        avanco.Report(new Andamento(T("Medindo o ping…"), 0.02));
        var (ping, oscilacao, perda) = await Latencia(http, cancelar);

        avanco.Report(new Andamento(T("Medindo o download…"), 0.12, Ping: ping));
        var pedaco = Math.Min(10_000_000, tetoDownload);
        var (download, pingDescendo) = await ComPing(() => Medir(4, 6, tetoDownload, async (contar, parar) =>
        {
            using var resposta = await http.GetAsync($"{Servidor}__down?bytes={pedaco}", HttpCompletionOption.ResponseHeadersRead, parar);
            Conferir(resposta);
            await using var corpo = await resposta.Content.ReadAsStreamAsync(parar);
            var balde = new byte[64 * 1024];
            for (int lidos; (lidos = await corpo.ReadAsync(balde, parar)) > 0;) contar(lidos);
        }, (fracao, mbps) => avanco.Report(new Andamento(T("Medindo o download…"), 0.12 + 0.48 * fracao, Download: mbps)), cancelar), cancelar);

        avanco.Report(new Andamento(T("Medindo o upload…"), 0.6, Download: download));
        var lote = new byte[(int)Math.Min(2_000_000, tetoUpload)];
        Random.Shared.NextBytes(lote);
        var (upload, pingSubindo) = await ComPing(() => Medir(3, 5, tetoUpload, async (contar, parar) =>
        {
            using var envio = new Contado(lote, contar);
            using var resposta = await http.PostAsync($"{Servidor}__up", envio, parar);
            Conferir(resposta);
        }, (fracao, mbps) => avanco.Report(new Andamento(T("Medindo o upload…"), 0.6 + 0.4 * fracao, Upload: mbps)), cancelar), cancelar);

        return new ResultadoDeInternet(ping, oscilacao, perda, download, upload, pingDescendo, pingSubindo);
    }

    // mede o ping junto com a transferência: é o que o jogo sente quando alguém baixa algo na casa
    private static async Task<(double Mbps, double Ping)> ComPing(Func<Task<double>> medir, CancellationToken cancelar)
    {
        using var parar = CancellationTokenSource.CreateLinkedTokenSource(cancelar);
        var pings = Task.Run(async () =>
        {
            var tempos = new List<double>();
            try
            {
                using var ping = new Ping();
                await Task.Delay(1000, parar.Token);
                while (!parar.IsCancellationRequested)
                {
                    try
                    {
                        var r = await ping.SendPingAsync("1.1.1.1", 1500);
                        if (r.Status == IPStatus.Success) tempos.Add(r.RoundtripTime);
                    }
                    catch (PingException) { }
                    await Task.Delay(200, parar.Token);
                }
            }
            catch (OperationCanceledException) { }
            tempos.Sort();
            return tempos.Count >= 3 ? tempos[tempos.Count / 2] : double.NaN;
        });
        try
        {
            var velocidade = await medir();
            parar.Cancel();
            return (velocidade, await pings);
        }
        finally { parar.Cancel(); }
    }

    private static void Conferir(HttpResponseMessage resposta)
    {
        if (resposta.IsSuccessStatusCode) return;
        throw new AvisoDoServidor(resposta.StatusCode == HttpStatusCode.TooManyRequests
            ? T("O servidor de teste pediu para esperar um pouco. Tente de novo em alguns minutos.")
            : F($"O servidor de teste respondeu com erro ({(int)resposta.StatusCode})."));
    }

    // Vinte pings; se a rede bloquear ping, mede o tempo de um pedido vazio.
    private static async Task<(double Ping, double Oscilacao, double Perda)> Latencia(HttpClient http, CancellationToken cancelar)
    {
        var tempos = new List<double>();
        const int vezes = 20;
        using (var ping = new Ping())
        {
            for (var i = 0; i < vezes; i++)
            {
                cancelar.ThrowIfCancellationRequested();
                try
                {
                    var r = await ping.SendPingAsync("1.1.1.1", 900);
                    if (r.Status == IPStatus.Success) tempos.Add(r.RoundtripTime);
                }
                catch (PingException) { }
                await Task.Delay(80, cancelar);
            }
        }
        var perda = (vezes - tempos.Count) * 100.0 / vezes;

        if (tempos.Count == 0)
        {
            var relogio = new Stopwatch();
            for (var i = 0; i < 5; i++)
            {
                relogio.Restart();
                using var resposta = await http.GetAsync($"{Servidor}__down?bytes=0", cancelar);
                Conferir(resposta);
                if (i > 0) tempos.Add(relogio.Elapsed.TotalMilliseconds);   // o primeiro paga a abertura da conexão
            }
            perda = 0;
        }

        var oscilacao = tempos.Count > 1 ? tempos.Zip(tempos.Skip(1), (a, b) => Math.Abs(a - b)).Average() : 0;
        return (tempos.Average(), oscilacao, perda);
    }

    // Várias transferências juntas por alguns segundos; o primeiro segundo (a conexão esquentando) não entra na conta.
    private static async Task<double> Medir(int vias, double segundos, long teto,
        Func<Action<int>, CancellationToken, Task> transferir, Action<double, double> mostrar, CancellationToken cancelar)
    {
        long total = 0, reservado = 0;
        using var parar = CancellationTokenSource.CreateLinkedTokenSource(cancelar);
        var relogio = Stopwatch.StartNew();
        Exception? falha = null;

        var tarefas = Enumerable.Range(0, vias).Select(_ => Task.Run(async () =>
        {
            try
            {
                while (!parar.IsCancellationRequested && Interlocked.Read(ref reservado) < teto)
                    await transferir(n =>
                    {
                        Interlocked.Add(ref total, n);
                        if (Interlocked.Add(ref reservado, n) >= teto) parar.Cancel();
                    }, parar.Token);
            }
            catch (OperationCanceledException) when (parar.IsCancellationRequested) { }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
            {
                // cancelar no meio de uma transferência também chega como erro de rede
                if (!parar.IsCancellationRequested) Interlocked.CompareExchange(ref falha, e, null);
            }
        })).ToArray();

        var acabou = Task.WhenAll(tarefas);
        double depoisDe = 0;
        long antes = 0;
        while (!acabou.IsCompleted)
        {
            await Task.WhenAny(acabou, Task.Delay(200));
            var agora = relogio.Elapsed.TotalSeconds;
            if (depoisDe == 0 && agora >= 1) (depoisDe, antes) = (agora, Interlocked.Read(ref total));
            mostrar(Math.Min(1, Math.Max(agora / segundos, (double)Interlocked.Read(ref total) / teto)),
                Mbps(Interlocked.Read(ref total), agora));
            if (agora >= segundos || cancelar.IsCancellationRequested) parar.Cancel();
        }
        await acabou;
        cancelar.ThrowIfCancellationRequested();

        var fim = relogio.Elapsed.TotalSeconds;
        var bytes = Interlocked.Read(ref total);
        if (bytes == 0) throw falha ?? (Exception)new AvisoDoServidor(T("O servidor de teste não respondeu."));
        // teste que bateu no teto antes de esquentar: usa a conta inteira
        return depoisDe > 0 && fim - depoisDe > 1 ? Mbps(bytes - antes, fim - depoisDe) : Mbps(bytes, fim);
    }

    private static double Mbps(long bytes, double segundos) => segundos > 0 ? bytes * 8 / 1e6 / segundos : 0;

    // Corpo de envio que avisa quanto já saiu, de pedacinho em pedacinho.
    private sealed class Contado : HttpContent
    {
        private readonly byte[] dados;
        private readonly Action<int> contar;

        public Contado(byte[] dados, Action<int> contar)
        {
            (this.dados, this.contar) = (dados, contar);
            Headers.ContentType = new("application/octet-stream");
        }

        protected override Task SerializeToStreamAsync(Stream destino, TransportContext? contexto) =>
            SerializeToStreamAsync(destino, contexto, default);

        protected override async Task SerializeToStreamAsync(Stream destino, TransportContext? contexto, CancellationToken cancelar)
        {
            for (var i = 0; i < dados.Length; i += 16 * 1024)
            {
                var n = Math.Min(16 * 1024, dados.Length - i);
                await destino.WriteAsync(dados.AsMemory(i, n), cancelar);
                contar(n);
            }
        }

        protected override bool TryComputeLength(out long tamanho)
        {
            tamanho = dados.Length;
            return true;
        }
    }
}
