using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FreeNorth.Nucleo;

public enum SituacaoRoblox { Desligado, NaoInstalado, Aplicado, EsperandoFechar, SemArquivo, Falhou }

// Um ajuste de desempenho: as FastFlags que ele liga.
public sealed record AjusteRoblox(string Id, params (string Bandeira, string Valor)[] Bandeiras);

// Desbloqueio de FPS e ajustes de desempenho do Roblox, só com arquivos que o próprio jogo lê:
//  - o "FramerateCap" nas configurações do Roblox (o limite de quadros);
//  - as FastFlags que o Roblox libera para o jogador (desde setembro de 2025 ele ignora as outras).
// Nada é injetado no jogo, e desligar devolve o que estava antes.
public static class Roblox
{
    // O Free North gravava esta até a 1.11.0; ela não está na lista liberada e o jogo a ignora.
    private const string BandeiraAntiga = "DFIntTaskSchedulerTargetFps";
    public const int SemLimite = 9999;
    public static readonly int[] Limites = { 144, 240, 360, 500, SemLimite };

    public static readonly AjusteRoblox[] Ajustes =
    {
        new("grama", ("FIntFRMMaxGrassDistance", "0"), ("FIntFRMMinGrassDistance", "0")),
        new("texturas", ("DFFlagTextureQualityOverrideEnabled", "True"), ("DFIntTextureQualityOverride", "1")),
        new("bordas", ("FIntDebugForceMSAASamples", "1")),
        new("detalhe", ("DFIntCSGLevelOfDetailSwitchingDistance", "0"), ("DFIntCSGLevelOfDetailSwitchingDistanceL12", "0"),
            ("DFIntCSGLevelOfDetailSwitchingDistanceL23", "0"), ("DFIntCSGLevelOfDetailSwitchingDistanceL34", "0")),
        new("qualidade", ("DFIntDebugFRMQualityLevelOverride", "1")),
        new("ceu", ("FFlagDebugSkyGray", "True")),
        new("luz", ("DFFlagDebugPauseVoxelizer", "True")),
    };

    // Os conjuntos prontos. O céu e a luz mudam muito o visual: ficam para a pessoa escolher.
    public static readonly string[] Equilibrado = { "grama", "texturas", "bordas" };
    public static readonly string[] Maximo = { "grama", "texturas", "bordas", "detalhe", "qualidade" };

    private static readonly Regex Limite = new(@"(<int name=""FramerateCap"">)(-?\d+)(</int>)");
    private static readonly Regex SecaoDoJogador = new(@"<Item class=""UserGameSettings""[^>]*>\s*<Properties>");

    public static string PastaDoRoblox =>
#if AUTOTESTE
        Environment.GetEnvironmentVariable("FN_ROBLOX") ??     // os testes mexem numa cópia
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox");

    private static bool Aberto()
    {
#if AUTOTESTE
        if (Environment.GetEnvironmentVariable("FN_ROBLOX") is not null) return false;
#endif
        var processos = Process.GetProcessesByName("RobloxPlayerBeta");
        foreach (var p in processos) p.Dispose();
        return processos.Length > 0;
    }

    // Há onde gravar os ajustes? (o Roblox da Microsoft Store não deixa)
    public static bool Instalado
    {
        get
        {
            try { return PastasDeFlags().Any(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    // Põe o que a pessoa escolheu, ou desfaz. Pode ser chamado a qualquer hora: só escreve o que mudou.
    // A resposta é sobre o limite de FPS.
    public static SituacaoRoblox Aplicar(Config config)
    {
        var temBandeiras = config.RobloxAjustes.Count > 0 || config.RobloxAntes.Count > 0;
        if (!config.RobloxFps && !config.RobloxMexido && !temBandeiras) return SituacaoRoblox.Desligado;
        if (!Directory.Exists(PastaDoRoblox)) return SituacaoRoblox.NaoInstalado;
        try
        {
            var ligado = config.RobloxFps;
            if (temBandeiras || config.RobloxMexido) Bandeirar(config);
            if (!ligado && !config.RobloxMexido) return SituacaoRoblox.Desligado;

            if (ligado && !config.RobloxMexido)
            {
                config.RobloxMexido = true;
                config.Salvar();
            }

            // Aberto, o Roblox regrava as configurações ao fechar: só mexe com ele fechado.
            if (Aberto()) return SituacaoRoblox.EsperandoFechar;
            var achou = Configuracoes(config, ligado);
            if (ligado) return achou ? SituacaoRoblox.Aplicado : SituacaoRoblox.SemArquivo;

            config.RobloxMexido = false;
            config.RobloxLimiteAntes = null;
            config.Salvar();
            return SituacaoRoblox.Desligado;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Registro.Anotar("FPS do Roblox: " + e.Message);
            return SituacaoRoblox.Falhou;
        }
    }

    // false = nenhum arquivo de configurações do jogo que dê para usar (ainda não existe ou foi corrompido).
    private static bool Configuracoes(Config config, bool ligado)
    {
        var usou = false;
        var arquivos = Directory.GetFiles(PastaDoRoblox, "GlobalBasicSettings_*.xml")
            .Where(a => !a.EndsWith("_Studio.xml", StringComparison.OrdinalIgnoreCase));
        foreach (var arquivo in arquivos)
        {
            var texto = File.ReadAllText(arquivo);
            var achado = Limite.Match(texto);
            if (!achado.Success && !SecaoDoJogador.IsMatch(texto)) continue;
            var atual = achado.Success && int.TryParse(achado.Groups[2].Value, out var lido) ? lido : -1;
            var novo = ligado ? config.RobloxLimite : config.RobloxLimiteAntes ?? -1;

            // Guarda o que a pessoa tinha, uma vez só. O menu do Roblox vai até 240: 360, 500 e
            // "sem limite" só podem ter sido postos por nós (ou por outro desbloqueador).
            if (ligado && config.RobloxLimiteAntes is null && atual is not (360 or 500 or SemLimite))
            {
                config.RobloxLimiteAntes = atual;
                config.Salvar();
            }
            usou = true;
            if (achado.Success && atual == novo) continue;

            if (achado.Success) texto = Limite.Replace(texto, "${1}" + novo + "${3}", 1);
            else if (ligado && SecaoDoJogador.Match(texto) is { Success: true } onde)
                texto = texto.Insert(onde.Index + onde.Length, $"\n\t\t\t<int name=\"FramerateCap\">{novo}</int>");
            else continue;
            Gravar(arquivo, texto);
        }
        return usou;
    }

    // Uma pasta ClientSettings por versão instalada; os lançadores alternativos têm a deles.
    private static IEnumerable<string> PastasDeFlags()
    {
        var pastas = new List<string>();
        var versoes = new List<string> { Path.Combine(PastaDoRoblox, "Versions") };
#if AUTOTESTE
        if (Environment.GetEnvironmentVariable("FN_ROBLOX") is null)
#endif
        {
            versoes.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Roblox", "Versions"));
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var lancador in new[] { "Bloxstrap", "Fishstrap" })
                if (Directory.Exists(Path.Combine(local, lancador)))
                    pastas.Add(Path.Combine(local, lancador, "Modifications", "ClientSettings"));
        }
        foreach (var raiz in versoes.Where(Directory.Exists))
            pastas.AddRange(Directory.GetDirectories(raiz)
                .Where(v => File.Exists(Path.Combine(v, "RobloxPlayerBeta.exe")))
                .Select(v => Path.Combine(v, "ClientSettings")));
        return pastas;
    }

    // Só as nossas chaves entram e saem; o que a pessoa já tinha no arquivo fica. Em RobloxAntes fica o valor
    // que cada chave tinha em cada arquivo antes de mexermos ("arquivo|chave" → JSON; nulo = não existia).
    private static void Bandeirar(Config config)
    {
        var querer = Ajustes.Where(a => config.RobloxAjustes.Contains(a.Id)).SelectMany(a => a.Bandeiras)
            .ToDictionary(b => b.Bandeira, b => b.Valor);
        var antes = new Dictionary<string, string?>(config.RobloxAntes);      // cópia: outra linha pode estar salvando
        var mudou = false;

        foreach (var pasta in PastasDeFlags())
        {
            var arquivo = Path.Combine(pasta, "ClientAppSettings.json");
            var existe = File.Exists(arquivo);
            var guardadas = antes.Keys.Where(k => k.StartsWith(arquivo + "|", StringComparison.OrdinalIgnoreCase)).ToList();
            if (!existe && querer.Count == 0 && guardadas.Count == 0) continue;

            var bandeiras = existe ? LerBandeiras(arquivo) : null;
            if (existe && bandeiras is null) continue;        // não é o que esperamos: não mexe
            bandeiras ??= new JsonObject();
            var original = bandeiras.ToJsonString();

            // devolve o que não é mais pedido
            foreach (var chave in guardadas)
            {
                var nome = chave[(chave.LastIndexOf('|') + 1)..];
                if (querer.ContainsKey(nome)) continue;
                if (antes[chave] is { } valor) bandeiras[nome] = JsonNode.Parse(valor);
                else bandeiras.Remove(nome);
                antes.Remove(chave);
                mudou = true;
            }

            foreach (var (nome, valor) in querer)
            {
                var chave = arquivo + "|" + nome;
                if (!antes.ContainsKey(chave))
                {
                    antes[chave] = bandeiras[nome]?.ToJsonString();
                    mudou = true;
                }
                if (bandeiras[nome]?.ToString() != valor) bandeiras[nome] = valor;
            }

            // a de FPS que gravávamos e o jogo ignora
            if (config.RobloxMexido && int.TryParse(bandeiras[BandeiraAntiga]?.ToString(), out var fps) && Limites.Contains(fps))
                bandeiras.Remove(BandeiraAntiga);

            if (bandeiras.ToJsonString() == original) continue;
            // primeiro o que precisamos para desfazer, depois o arquivo
            if (mudou) config.RobloxAntes = new Dictionary<string, string?>(antes);
            config.Salvar();
            if (bandeiras.Count == 0)
            {
                File.Delete(arquivo);
                if (!Directory.EnumerateFileSystemEntries(pasta).Any()) Directory.Delete(pasta);
                continue;
            }
            Directory.CreateDirectory(pasta);
            Gravar(arquivo, bandeiras.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        // versões antigas do Roblox que já foram apagadas não precisam mais ser desfeitas
        foreach (var chave in antes.Keys.ToList())
        {
            var versao = Path.GetDirectoryName(Path.GetDirectoryName(chave[..chave.LastIndexOf('|')]));
            if (versao is not null && !Directory.Exists(versao))
            {
                antes.Remove(chave);
                mudou = true;
            }
        }

        if (!mudou) return;
        config.RobloxAntes = antes;
        config.Salvar();
    }

    private static JsonObject? LerBandeiras(string arquivo)
    {
        try { return JsonNode.Parse(File.ReadAllText(arquivo)) as JsonObject; }
        catch (JsonException e)
        {
            Registro.Anotar($"FastFlags do Roblox: {arquivo}: {e.Message}");
            return null;
        }
    }

    private static void Gravar(string arquivo, string texto)
    {
        var temporario = arquivo + ".fn-novo";
        File.WriteAllText(temporario, texto);
        File.Move(temporario, arquivo, true);
    }
}
