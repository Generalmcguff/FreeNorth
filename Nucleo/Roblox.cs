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

// Desbloqueio de FPS do Roblox, só com arquivos que o próprio jogo lê:
//  - o "FramerateCap" nas configurações do Roblox (é o que vale hoje);
//  - a FastFlag DFIntTaskSchedulerTargetFps, que o Roblox ignora enquanto não estiver na lista liberada dele.
// Nada é injetado no jogo, e desligar devolve o que estava antes.
public static class Roblox
{
    private const string Bandeira = "DFIntTaskSchedulerTargetFps";
    public const int SemLimite = 9999;
    public static readonly int[] Limites = { 144, 240, 360, 500, SemLimite };

    private static readonly Regex Limite = new(@"(<int name=""FramerateCap"">)(-?\d+)(</int>)");
    private static readonly Regex Ajustes = new(@"<Item class=""UserGameSettings""[^>]*>\s*<Properties>");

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

    // Põe o que a pessoa escolheu, ou desfaz. Pode ser chamado a qualquer hora: só escreve o que mudou.
    public static SituacaoRoblox Aplicar(Config config)
    {
        if (!config.RobloxFps && !config.RobloxMexido) return SituacaoRoblox.Desligado;
        if (!Directory.Exists(PastaDoRoblox)) return SituacaoRoblox.NaoInstalado;
        try
        {
            var ligado = config.RobloxFps;
            if (ligado && !config.RobloxMexido)
            {
                config.RobloxMexido = true;
                config.Salvar();
            }

            foreach (var pasta in PastasDeFlags()) Bandeirar(pasta, ligado ? config.RobloxLimite : null);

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
            if (!achado.Success && !Ajustes.IsMatch(texto)) continue;
            var atual = achado.Success && int.TryParse(achado.Groups[2].Value, out var lido) ? lido : -1;
            var novo = ligado ? config.RobloxLimite : config.RobloxLimiteAntes ?? -1;

            // guarda o que a pessoa tinha, uma vez só
            if (ligado && config.RobloxLimiteAntes is null && !Limites.Contains(atual))
            {
                config.RobloxLimiteAntes = atual;
                config.Salvar();
            }
            usou = true;
            if (achado.Success && atual == novo) continue;

            if (achado.Success) texto = Limite.Replace(texto, "${1}" + novo + "${3}", 1);
            else if (ligado && Ajustes.Match(texto) is { Success: true } onde)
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

    // Só a nossa chave entra e sai; o que a pessoa já tinha no arquivo fica.
    private static void Bandeirar(string pasta, int? limite)
    {
        var arquivo = Path.Combine(pasta, "ClientAppSettings.json");
        var existe = File.Exists(arquivo);
        if (!existe && limite is null) return;

        var flags = existe ? JsonNode.Parse(File.ReadAllText(arquivo)) as JsonObject : null;
        if (existe && flags is null) return;        // não é o que esperamos: não mexe
        flags ??= new JsonObject();

        if (limite is { } valor)
        {
            if (flags[Bandeira]?.ToString() == valor.ToString()) return;
            flags[Bandeira] = valor;
        }
        else if (!flags.Remove(Bandeira)) return;

        if (flags.Count == 0)
        {
            File.Delete(arquivo);
            if (!Directory.EnumerateFileSystemEntries(pasta).Any()) Directory.Delete(pasta);
            return;
        }
        Directory.CreateDirectory(pasta);
        Gravar(arquivo, flags.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void Gravar(string arquivo, string texto)
    {
        var temporario = arquivo + ".fn-novo";
        File.WriteAllText(temporario, texto);
        File.Move(temporario, arquivo, true);
    }
}
