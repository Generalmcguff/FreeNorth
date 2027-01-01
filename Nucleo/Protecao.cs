using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

// Decide o que NUNCA pode ser congelado. Na dúvida, o processo fica de fora.
public static class Protecao
{
    private static readonly StringComparison Igual = StringComparison.OrdinalIgnoreCase;
    private static readonly string PastaWindows =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    private static HashSet<string> Nomes(params string[] itens) => new(itens, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Sistema = Nomes(
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost",
        "fontdrvhost", "dwm", "explorer", "sihost", "ctfmon", "taskhostw", "runtimebroker", "audiodg",
        "conhost", "dllhost", "taskmgr", "msmpeng", "nissrv", "securityhealthsystray", "securityhealthservice",
        "applicationframehost", "textinputhost", "shellexperiencehost", "startmenuexperiencehost",
        "searchhost", "searchapp", "lockapp", "shellhost", "widgets", "widgetservice", "memory compression");

    private static readonly HashSet<string> Essenciais = Nomes(
        // lojas e lançadores dos jogos
        "steam", "steamservice", "steamwebhelper", "gameoverlayui", "riotclientservices", "riotclientux",
        "riotclientuxrender", "riot client", "epicgameslauncher", "epicwebhelper", "eadesktop",
        "eabackgroundservice", "upc", "ubisoftconnect", "uplaywebcore", "battle.net", "socialclubhelper",
        "robloxplayerlauncher", "robloxcrashhandler", "minecraftlauncher", "minecraft", "leagueclient",
        "leagueclientux", "gamebar", "gamebarftserver", "gamingservices", "xboxappservices",
        // anti-cheat
        "vgc", "vgtray", "easyanticheat", "easyanticheat_eos", "beservice", "faceit", "faceitclient",
        // gravação e overlays
        "obs64", "obs32", "streamlabs obs", "streamlabs desktop", "xsplit.core", "medal", "outplayed",
        "overwolf", "rtss", "rtsshooksloader64", "msiafterburner",
        // áudio, teclado, mouse e programas que capturam teclas
        "voicemeeter", "voicemeeter8", "voicemeeterpro", "ravcpl64", "sharex", "lightshot", "greenshot",
        "ditto", "flux", "displayfusion", "magnify", "narrator", "osk", "nvda", "lcore",
        // arquivos na nuvem (congelar pode travar o jogo ao salvar)
        "onedrive", "dropbox", "googledrivefs", "icloudservices",
        // papel de parede dentro da área de trabalho
        "wallpaper32", "wallpaper64", "lively",
        // programas que se encaixam na barra de tarefas
        "translucenttb", "rainmeter", "roundedtb", "taskbarx", "startisback", "startallback",
        // controles
        "ds4windows", "dsx", "joytokey", "xpadder", "rewasd");

    private static readonly string[] Prefixos =
    {
        "nvcontainer", "nvidia", "nvsphelper", "nvbroadcast", "amd", "radeon", "atieclxx", "atiesrxx", "cncmd",
        "igfx", "intel", "realtek", "rtk", "nahimic", "dolby", "razer", "rz", "lghub", "logi", "steelseries",
        "icue", "corsair", "asus", "armoury", "msi", "hyperx", "ngenuity", "wacom", "synaptics", "elan",
        "avast", "avg", "kaspersky", "avp", "mbam", "eset", "ekrn", "egui", "bdagent", "powertoys",
        "autohotkey",
    };

    private static readonly string[] Trechos =
        { "vpn", "anticheat", "anti-cheat", "antivirus", "exitlag", "noping", "gearup", "wtfast", "mudfish", "wireguard", "hamachi", "warp" };

    private static readonly string[] Pastas =
    {
        @"\riot games\", @"\riot vanguard\", @"\easyanticheat", @"\battleye", @"\battle.net\",
        @"\rockstar games\", @"\steamapps\", @"\epic games\launcher\", @"\electronic arts\",
        @"\ubisoft game launcher\", @"\nvidia corporation\", @"\amd\", @"\windows defender",
        @"\windowsapps\microsoft.xbox", @"\windowsapps\microsoft.gamingapp", @"\windowsapps\microsoft.gamingservices",
    };

    private static readonly HashSet<string> Voz = Nomes("discord", "discordcanary", "discordptb", "ts3client_win64", "teamspeak", "mumble");
    private static readonly HashSet<string> Musica = Nomes("spotify", "itunes", "applemusic", "deezer", "tidal", "foobar2000", "musicbee");
    public static readonly HashSet<string> Navegadores = Nomes("chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "browser");

    // Devolve o motivo da proteção; null quando o processo pode ser mexido.
    public static string? Motivo(Proc p, Config config, IReadOnlyDictionary<int, Proc> todos, ISet<int> doJogo, int sessao, int profundidade = 0)
    {
        if (p.Id == Environment.ProcessId) return "Free North";
        if (p.Id <= 4 || p.SessaoWindows != sessao || p.Caminho is null || p.Criado == 0) return T("Sistema");
        if (p.Caminho.StartsWith(PastaWindows, Igual) || Sistema.Contains(p.Nome)) return "Windows";
        if (p.Caminho.Equals(Environment.ProcessPath, Igual)) return "Free North";
        // Qualquer jogo da lista fica de fora, mesmo que ainda esteja carregando.
        if (doJogo.Contains(p.Id) || Catalogo.Todos(config).Any(j => j.CombinaNome(p.Nome))) return T("Jogo");

        // O WebView2 segue a sorte do programa que o abriu (busca do Windows, apps protegidos...).
        if (p.Nome.Equals("msedgewebview2", Igual))
        {
            var dono = todos.GetValueOrDefault(p.Pai);
            if (dono is null || dono.Criado > p.Criado || profundidade > 8) return T("Componente");
            return Motivo(dono, config, todos, doJogo, sessao, profundidade + 1);
        }

        if (config.NuncaMexer.Contains(p.Nome, StringComparer.OrdinalIgnoreCase)) return T("Sua lista");
        if (config.EscutamTeclado.Contains(p.Nome, StringComparer.OrdinalIgnoreCase)) return T("Teclado");
        if (Essenciais.Contains(p.Nome)
            || Prefixos.Any(x => p.Nome.StartsWith(x, Igual))
            || Trechos.Any(x => p.Nome.Contains(x, Igual))
            || Pastas.Any(x => p.Caminho.Contains(x, Igual))) return T("Essencial");
        if (config.ManterVoz && Voz.Contains(p.Nome)) return T("Voz");
        if (config.ManterMusica && Musica.Contains(p.Nome)) return T("Música");
        if (config.ManterNavegador && Navegadores.Contains(p.Nome)) return T("Navegador");
        // O Free North roda como administrador, mas só mexe em apps comuns.
        if (!Elevacao.AppComum(p.Id)) return T("Administrador");
        return null;
    }

    // ---- modo Focus: só o jogo e o que o PC precisa para ele rodar ----

    // Partes do Windows que dá para pausar sem travar a área de trabalho nem o teclado.
    private static readonly HashSet<string> DoWindowsNoFocus = Nomes(
        "searchapp", "searchhost", "searchui", "startmenuexperiencehost", "shellexperiencehost", "widgets", "widgetservice",
        "systemsettings", "backgroundtaskhost", "lockapp", "securityhealthsystray", "yourphone", "phoneexperiencehost",
        "useroobebroker", "compattelrunner", "smartscreen");

    // Lançadores só ficam se o jogo aberto for deles: (começo do nome, pastas que indicam o jogo).
    private static readonly (string Nome, string[] Pastas)[] Lancadores =
    {
        ("steam", new[] { @"\steamapps\" }),
        ("riot", new[] { @"\riot games\" }),
        ("leagueclient", new[] { @"\riot games\" }),
        ("epic", new[] { @"\epic games\" }),
        ("eadesktop", new[] { @"\ea games\", @"\electronic arts\", @"\origin games\" }),
        ("eabackground", new[] { @"\ea games\", @"\electronic arts\", @"\origin games\" }),
        ("upc", new[] { @"\ubisoft" }),
        ("uplay", new[] { @"\ubisoft" }),
        ("ubisoft", new[] { @"\ubisoft" }),
        ("battle.net", new[] { @"\overwatch", @"\call of duty", @"\world of warcraft", @"\diablo", @"\battle.net\" }),
        ("socialclub", new[] { @"\rockstar games\", @"\grand theft auto" }),
        ("minecraftlauncher", new[] { @"\minecraft" }),
    };

    private static string? MotivoFocus(Proc p, Config config, IReadOnlyDictionary<int, Proc> todos, ISet<int> doJogo,
        List<string> pastasDoJogo, int sessao, int profundidade = 0)
    {
        if (p.Id == Environment.ProcessId || p.Nome.Equals("FreeNorth", Igual)) return "Free North";
        if (p.Id <= 4 || p.SessaoWindows != sessao || p.Caminho is null || p.Criado == 0) return T("Sistema");
        if (doJogo.Contains(p.Id) || Catalogo.Todos(config).Any(j => j.CombinaNome(p.Nome))) return T("Jogo");
        if (config.NuncaMexer.Contains(p.Nome, StringComparer.OrdinalIgnoreCase)) return T("Sua lista");
        if (config.EscutamTeclado.Contains(p.Nome, StringComparer.OrdinalIgnoreCase)) return T("Teclado");

        if (p.Nome.Equals("msedgewebview2", Igual))
        {
            var dono = todos.GetValueOrDefault(p.Pai);
            if (dono is null || dono.Criado > p.Criado || profundidade > 8) return T("Componente");
            return MotivoFocus(dono, config, todos, doJogo, pastasDoJogo, sessao, profundidade + 1);
        }

        var doWindows = p.Caminho.StartsWith(PastaWindows, Igual);
        if (doWindows && !DoWindowsNoFocus.Contains(p.Nome)) return "Windows";
        if (!doWindows)
        {
            if (Sistema.Contains(p.Nome) && !DoWindowsNoFocus.Contains(p.Nome)) return "Windows";
            var lancador = Lancadores.FirstOrDefault(l => p.Nome.StartsWith(l.Nome, Igual));
            if (lancador.Nome is not null)
            {
                if (pastasDoJogo.Any(c => lancador.Pastas.Any(x => c.Contains(x, Igual)))) return T("Lançador do jogo");
            }
            else if (Essenciais.Contains(p.Nome)
                || Prefixos.Any(x => p.Nome.StartsWith(x, Igual))
                || Trechos.Any(x => p.Nome.Contains(x, Igual))
                || Pastas.Any(x => p.Caminho.Contains(x, Igual))) return T("Essencial");
        }
        return Elevacao.AppComum(p.Id) ? null : T("Administrador");
    }

    public static List<Proc> CandidatosFocus(List<Proc> todos, Config config, ISet<int> doJogo)
    {
        var mapa = todos.ToDictionary(p => p.Id);
        using var eu = Process.GetCurrentProcess();
        var sessao = eu.SessionId;
        var pastas = todos.Where(p => doJogo.Contains(p.Id) && p.Caminho is not null).Select(p => p.Caminho!).ToList();
        return todos.Where(p => MotivoFocus(p, config, mapa, doJogo, pastas, sessao) is null).ToList();
    }

    public static List<Proc> Candidatos(List<Proc> todos, Config config, ISet<int> doJogo)
    {
        var mapa = todos.ToDictionary(p => p.Id);
        using var eu = Process.GetCurrentProcess();
        var sessao = eu.SessionId;
        return todos.Where(p => Motivo(p, config, mapa, doJogo, sessao) is null).ToList();
    }
}
