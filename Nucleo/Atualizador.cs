using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreeNorth.Nucleo;

public sealed record Novidade(Version Versao, string Endereco, long Tamanho, string Sha256);

// Procura versões novas nos "Releases" do GitHub, baixa, confere e troca o executável.
public static class Atualizador
{
    public const string Repositorio = "Generalmcguff/FreeNorth";
    private const string Arquivo = "FreeNorth.exe";

    private static readonly HttpClient Http = Criar();

    private static HttpClient Criar()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FreeNorth-Atualizador");
        return http;
    }

    public static Version Atual
    {
        get
        {
            var v = typeof(Atualizador).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    // Só o programa publicado (um exe só) troca a si mesmo; a pasta de desenvolvimento não.
    private static bool PodeTrocar => !File.Exists(Path.Combine(AppContext.BaseDirectory, "FreeNorth.dll"));

    // null = já está na última versão, ou não deu para saber (sem internet, por exemplo).
    public static async Task<Novidade?> Procurar()
    {
        if (!PodeTrocar) return null;
        try
        {
            using var prazo = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var texto = await Http.GetStringAsync($"https://api.github.com/repos/{Repositorio}/releases/latest", prazo.Token);
            using var json = JsonDocument.Parse(texto);
            var raiz = json.RootElement;
            if (!Version.TryParse(raiz.GetProperty("tag_name").GetString()?.TrimStart('v', 'V'), out var versao)) return null;
            versao = new Version(versao.Major, versao.Minor, Math.Max(0, versao.Build));
            if (versao <= Atual) return null;

            foreach (var item in raiz.GetProperty("assets").EnumerateArray())
            {
                if (item.GetProperty("name").GetString() != Arquivo) continue;
                // Sem a impressão digital do arquivo não instala.
                if (!item.TryGetProperty("digest", out var digital) || digital.GetString() is not { } soma || !soma.StartsWith("sha256:")) return null;
                return new Novidade(versao, item.GetProperty("browser_download_url").GetString()!, item.GetProperty("size").GetInt64(), soma[7..]);
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            Registro.Anotar("Procurar atualização: " + e.Message);
        }
        return null;
    }

    private static string Novo => Environment.ProcessPath + ".novo";
    private static string Antigo => Environment.ProcessPath + ".antigo";

    public static async Task Baixar(Novidade novidade, IProgress<double> andamento)
    {
        using var resposta = await Http.GetAsync(novidade.Endereco, HttpCompletionOption.ResponseHeadersRead);
        resposta.EnsureSuccessStatusCode();
        await using (var origem = await resposta.Content.ReadAsStreamAsync())
        await using (var destino = File.Create(Novo))
        {
            var bloco = new byte[32768];
            long total = 0;
            int lidos;
            while ((lidos = await origem.ReadAsync(bloco)) > 0)
            {
                await destino.WriteAsync(bloco.AsMemory(0, lidos));
                total += lidos;
                andamento.Report(Math.Min(1, total / (double)Math.Max(1, novidade.Tamanho)));
            }
        }

        string soma;
        await using (var arquivo = File.OpenRead(Novo))
            soma = Convert.ToHexString(await SHA256.HashDataAsync(arquivo));
        if (new FileInfo(Novo).Length != novidade.Tamanho || !soma.Equals(novidade.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(Novo);
            throw new IOException("O arquivo baixado não confere com o publicado.");
        }
    }

    // Troca o exe e abre a versão nova, que espera esta fechar.
    public static void Aplicar(bool naBandeja)
    {
        var atual = Environment.ProcessPath!;
        if (File.Exists(Antigo)) File.Delete(Antigo);
        File.Move(atual, Antigo);                 // o Windows deixa renomear um programa aberto
        try
        {
            File.Move(Novo, atual);
        }
        catch
        {
            File.Move(Antigo, atual);
            throw;
        }

        var inicio = new ProcessStartInfo(atual) { UseShellExecute = false };
        inicio.ArgumentList.Add("--esperar");
        inicio.ArgumentList.Add(Environment.ProcessId.ToString());
        inicio.ArgumentList.Add("--dados");
        inicio.ArgumentList.Add(Config.Pasta);
        if (naBandeja) inicio.ArgumentList.Add("--bandeja");
        Process.Start(inicio);
    }

    public static void LimparSobras()
    {
        foreach (var sobra in new[] { Antigo, Novo })
        {
            try { File.Delete(sobra); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // ainda em uso: sai na próxima vez
            }
        }
    }
}
