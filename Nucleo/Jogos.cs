using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreeNorth.Nucleo;

public sealed record Jogo(
    string Id,
    string Nome,
    string Sigla,
    string Cor,
    string[] Executaveis,
    string[] Dicas,
    string? TituloContem = null,
    bool Adicionado = false)
{
    // Aceita um curinga '*' no nome do executável (ex.: FiveM muda o número da versão).
    public bool CombinaNome(string processo) => Executaveis.Any(exe =>
    {
        var alvo = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        var estrela = alvo.IndexOf('*');
        if (estrela < 0) return processo.Equals(alvo, StringComparison.OrdinalIgnoreCase);
        return processo.StartsWith(alvo[..estrela], StringComparison.OrdinalIgnoreCase)
            && processo.EndsWith(alvo[(estrela + 1)..], StringComparison.OrdinalIgnoreCase);
    });
}

public static class Catalogo
{
    public static readonly Jogo[] Padrao =
    {
        new("roblox", "Roblox", "RB", "#E2443B", new[] { "RobloxPlayerBeta.exe" }, new[]
        {
            "Configurações: Modo gráfico em Manual e baixe a Qualidade gráfica.",
            "Configurações: em Taxa máxima de quadros, use a taxa do seu monitor (o padrão é 60).",
            "Shift + F5 mostra o desempenho dentro do jogo para comparar.",
            "Listas de FastFlags para FPS quase não funcionam mais: o Roblox só aceita as liberadas.",
        }),
        new("valorant", "Valorant", "VA", "#FF4655", new[] { "VALORANT-Win64-Shipping.exe" }, new[]
        {
            "Vídeo: qualidade de material, textura, detalhe e interface em Baixo.",
            "Sincronização vertical e vinheta desligadas.",
            "Placa NVIDIA: NVIDIA Reflex em Ligado + Reforço.",
            "Renderização multithread: teste ligada e desligada e fique com a que travar menos.",
        }),
        new("cs2", "CS2 / CS:GO", "CS", "#E8A33D", new[] { "cs2.exe", "csgo.exe" }, new[]
        {
            "Vídeo: tela cheia e a maior taxa de atualização do monitor.",
            "NVIDIA Reflex (ou AMD Anti-Lag 2) ativado.",
            "Sincronização vertical desativada.",
            "Sombras e detalhes no baixo. Opções de inicialização antigas do CS:GO não ajudam mais.",
        }),
        new("fortnite", "Fortnite", "FN", "#8B5CF6", new[] { "FortniteClient-Win64-Shipping.exe" }, new[]
        {
            "Vídeo: Modo de renderização em Desempenho. É o ajuste que mais dá FPS.",
            "Tela cheia e sincronização vertical desligada.",
            "Texturas e malhas no Baixo; diminua a resolução 3D se ainda faltar FPS.",
            "Ligue Mostrar FPS para comparar antes e depois.",
        }),
        new("lol", "League of Legends", "LoL", "#C89B3C", new[] { "League of Legends.exe" }, new[]
        {
            "Vídeo: sombras em Desligado ou Baixo.",
            "Limite de quadros perto da taxa do monitor.",
            "Sincronização vertical desligada.",
        }),
        new("minecraft", "Minecraft (Java)", "MC", "#4CAF50", new[] { "javaw.exe" }, new[]
        {
            "Distância de renderização é o que mais pesa: use de 8 a 12 chunks.",
            "Gráficos em Rápido, nuvens desligadas e poucas partículas.",
            "O mod Sodium costuma aumentar bastante o FPS.",
        }, TituloContem: "Minecraft"),
        new("bedrock", "Minecraft (Windows)", "MB", "#2E8B57", new[] { "Minecraft.Windows.exe" }, new[]
        {
            "Vídeo: reduza a distância de renderização.",
            "Desligue céus bonitos e folhas transparentes.",
        }),
        new("gta", "GTA V", "GTA", "#3BA55D", new[] { "GTA5.exe", "GTA5_Enhanced.exe" }, new[]
        {
            "Qualidade de grama é o ajuste que mais pesa: deixe em Normal.",
            "MSAA desligado; use FXAA.",
            "Menos densidade de população alivia o processador.",
        }),
        new("fivem", "FiveM", "5M", "#F97316", new[] { "FiveM*GTAProcess.exe" }, new[]
        {
            "Use os mesmos ajustes do GTA V: grama em Normal e MSAA desligado.",
            "Servidores com muitos mods pesam mais no processador e na memória.",
        }),
        new("apex", "Apex Legends", "AP", "#B91C1C", new[] { "r5apex.exe", "r5apex_dx12.exe" }, new[]
        {
            "Sincronização vertical desativada.",
            "Orçamento de textura de acordo com a memória da sua placa.",
            "Sombras e efeitos no mínimo.",
        }),
        new("rocket", "Rocket League", "RL", "#2F7BFF", new[] { "RocketLeague.exe" }, new[]
        {
            "Tela cheia e sincronização vertical desligada.",
            "Efeitos e sombras no baixo.",
        }),
        new("overwatch", "Overwatch 2", "OW", "#F59E0B", new[] { "Overwatch.exe" }, new[]
        {
            "Escala de renderização em 100%, sombras e reflexos baixos.",
            "NVIDIA Reflex ligado, se a placa for NVIDIA.",
        }),
        new("bluestacks", "Free Fire (BlueStacks)", "FF", "#22C3E6", new[] { "HD-Player.exe" }, new[]
        {
            "No BlueStacks, em Desempenho, reserve mais núcleos e memória.",
            "Virtualização ligada na BIOS faz muita diferença no emulador.",
        }),
    };

    public static List<Jogo> Todos(Config config) => Padrao
        .Concat(config.Adicionados.Select(a => new Jogo(
            "meu:" + a.Executavel.ToLowerInvariant(),
            a.Nome,
            a.Nome.Length >= 2 ? a.Nome[..2].ToUpperInvariant() : a.Nome.ToUpperInvariant(),
            "#64748B",
            new[] { Path.GetFileName(a.Executavel) },
            new[] { "Jogo adicionado por você: ajuste os gráficos dentro dele se o FPS ainda estiver baixo." },
            Adicionado: true)))
        .ToList();
}
