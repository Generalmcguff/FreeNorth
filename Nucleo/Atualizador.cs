using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

public sealed record Novidade(Version Versao, string Endereco, long Tamanho, string? Sha256);   // sem Sha256: veio pelo endereço comum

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
            try { return await PelaConsulta(); }
            catch (HttpRequestException e)
            {
                // O GitHub aceita poucas consultas por hora de cada conexão de internet, e várias operadoras
                // dividem a mesma conexão entre muitos clientes. Se ele recusar, segue pelo endereço comum.
                Registro.Anotar("Consulta de atualização: " + e.Message);
                return await PeloEndereco();
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            Registro.Anotar("Procurar atualização: " + e.Message);
        }
        return null;
    }

    private static async Task<Novidade?> PelaConsulta()
    {
#if AUTOTESTE
        if (Environment.GetEnvironmentVariable("FN_SEM_API") == "1") throw new HttpRequestException("teste: consulta recusada");
#endif
        using var prazo = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var texto = await Http.GetStringAsync($"https://api.github.com/repos/{Repositorio}/releases/latest", prazo.Token);
        using var json = JsonDocument.Parse(texto);
        var raiz = json.RootElement;
        if (MaisNova(raiz.GetProperty("tag_name").GetString()) is not { } versao) return null;

        foreach (var item in raiz.GetProperty("assets").EnumerateArray())
        {
            if (item.GetProperty("name").GetString() != Arquivo) continue;
            // Sem a impressão digital do arquivo não instala.
            if (!item.TryGetProperty("digest", out var digital) || digital.GetString() is not { } soma || !soma.StartsWith("sha256:")) return null;
            return new Novidade(versao, item.GetProperty("browser_download_url").GetString()!, item.GetProperty("size").GetInt64(), soma[7..]);
        }
        return null;
    }

    // A página "latest" só aponta para .../releases/tag/v1.2.3; dela saem a versão e o endereço do arquivo.
    private static async Task<Novidade?> PeloEndereco()
    {
        var releases = $"https://github.com/{Repositorio}/releases/";
        using var prazo = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var semSeguir = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        semSeguir.DefaultRequestHeaders.UserAgent.ParseAdd("FreeNorth-Atualizador");
        using var resposta = await semSeguir.GetAsync(releases + "latest", prazo.Token);
        var pagina = resposta.Headers.Location?.ToString() ?? "";
        var marca = pagina.LastIndexOf("/tag/", StringComparison.Ordinal);
        if (marca < 0) return null;
        var etiqueta = pagina[(marca + 5)..];
        if (MaisNova(etiqueta) is not { } versao) return null;

        var endereco = releases + "download/" + etiqueta + "/" + Arquivo;
        using var pedido = new HttpRequestMessage(HttpMethod.Head, endereco);
        using var cabecalho = await Http.SendAsync(pedido, prazo.Token);
        cabecalho.EnsureSuccessStatusCode();
        return cabecalho.Content.Headers.ContentLength is { } tamanho ? new Novidade(versao, endereco, tamanho, null) : null;
    }

    private static Version? MaisNova(string? etiqueta)
    {
        if (!Version.TryParse(etiqueta?.TrimStart('v', 'V'), out var versao)) return null;
        versao = new Version(versao.Major, versao.Minor, Math.Max(0, versao.Build));
        return versao > Atual ? versao : null;
    }

    private static string Novo => Environment.ProcessPath + ".novo";
    private static string Antigo => Environment.ProcessPath + ".antigo";

    public static async Task Baixar(Novidade novidade, IProgress<double> andamento)
    {
        // Conexão que parou no meio desiste (e o programa abre na versão atual); conexão lenta continua.
        var semResposta = TimeSpan.FromSeconds(30);
        using var parado = new CancellationTokenSource(semResposta);
        using var resposta = await Http.GetAsync(novidade.Endereco, HttpCompletionOption.ResponseHeadersRead, parado.Token);
        resposta.EnsureSuccessStatusCode();
        await using (var origem = await resposta.Content.ReadAsStreamAsync(parado.Token))
        await using (var destino = File.Create(Novo))
        {
            var bloco = new byte[32768];
            long total = 0;
            int lidos;
            while ((lidos = await origem.ReadAsync(bloco, parado.Token)) > 0)
            {
                parado.CancelAfter(semResposta);
                await destino.WriteAsync(bloco.AsMemory(0, lidos));
                total += lidos;
                andamento.Report(Math.Min(1, total / (double)Math.Max(1, novidade.Tamanho)));
            }
        }

        var confere = new FileInfo(Novo).Length == novidade.Tamanho;
        if (confere && novidade.Sha256 is { } esperada)
        {
            await using var arquivo = File.OpenRead(Novo);
            confere = Convert.ToHexString(await SHA256.HashDataAsync(arquivo)).Equals(esperada, StringComparison.OrdinalIgnoreCase);
        }
        else if (confere)
        {
            // sem a impressão digital: ao menos tem de ser o Free North daquela versão
            var dados = FileVersionInfo.GetVersionInfo(Novo);
            confere = dados.ProductName == "Free North" && (dados.FileVersion ?? "").StartsWith(novidade.Versao + ".");
        }
        if (!confere)
        {
            File.Delete(Novo);
            throw new IOException(T("O arquivo baixado não confere com o publicado."));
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
