using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreeNorth.Interface;

// O formato de cada corpo: caixa deitada, modem em pé, torre, disco, cunha e o "aranha" gamer.
public enum Corpo { Deitado, EmPe, Torre, Disco, Cunha, Aranha }

// Medidas aproximadas em centímetros; Haste é o comprimento de cada antena.
public sealed record Forma(Corpo Corpo, double Largura, double Altura, double Fundo,
    int Antenas = 0, double Haste = 16, double Grossura = 1.5, int Luzes = 5, double Canto = 1.4);

// Padrao reconhece o modelo no que o roteador contou (texto em maiúsculas).
public sealed record ModeloDeRoteador(string Id, string Marca, string Nome, string Padrao, Forma Forma);

// Desenhos prontos dos roteadores e modems mais comuns no Brasil. São ilustrações do formato, não cópias fiéis.
public static class Roteadores
{
    private static ModeloDeRoteador M(string id, string marca, string nome, string padrao, Forma forma) =>
        new(id, marca, nome, padrao, forma);

    public static readonly IReadOnlyList<ModeloDeRoteador> Todos = new[]
    {
        M("huawei-ax2s", "Huawei", "WiFi AX2S", "AX2S|WS7000", new(Corpo.Deitado, 20.5, 3.6, 12, 4, 15)),
        M("huawei-ax3", "Huawei", "WiFi AX3", "WIFI AX3|WS7100|WS7200", new(Corpo.Deitado, 22.5, 3.4, 13, 4, 16, Canto: 2.6)),
        M("huawei-ont", "Huawei", "EchoLife (fibra)", "EG81\\d\\d|HG8[12]\\d\\d|ECHOLIFE", new(Corpo.Deitado, 15.5, 3, 11, 2, 13, Luzes: 7, Canto: 1)),

        M("tplink-c6", "TP-Link", "Archer C6", "ARCHER ?(C6|A6)(?!\\d)", new(Corpo.Deitado, 23, 3.4, 14.4, 4, 17, 1.6, Canto: 0.8)),
        M("tplink-c80", "TP-Link", "Archer C80", "ARCHER ?C80", new(Corpo.Deitado, 22, 3.6, 13, 4, 17, 1.4, Canto: 0.6)),
        M("tplink-c50", "TP-Link", "Archer C50", "ARCHER ?C50", new(Corpo.Deitado, 22.9, 3.4, 14.4, 4, 16, 1.2, Canto: 1.8)),
        M("tplink-c20", "TP-Link", "Archer C20", "ARCHER ?C2\\d?(?!\\d)", new(Corpo.Deitado, 19, 3.2, 12, 3, 16, 1.1, Canto: 2.2)),
        M("tplink-ax", "TP-Link", "Archer AX (Wi-Fi 6)", "ARCHER ?AX(10|12|17|20|21|23|50|53|55)(?!\\d)", new(Corpo.Deitado, 26, 3.8, 13.5, 4, 17, 1.8, Canto: 0.5)),
        M("tplink-ax73", "TP-Link", "Archer AX73", "ARCHER ?AX(72|73|90)(?!\\d)", new(Corpo.Deitado, 27, 4, 14.7, 6, 17, 1.8, Canto: 0.5)),
        M("tplink-wr841", "TP-Link", "TL-WR841N", "WR ?-?(820|840|841|849)", new(Corpo.Deitado, 19.2, 3.3, 13, 2, 16, 1, Canto: 1)),
        M("tplink-wr940", "TP-Link", "TL-WR940N", "WR ?-?(940|941)", new(Corpo.Deitado, 23, 3.6, 14.4, 3, 17, 1, Canto: 0.7)),
        M("tplink-deco", "TP-Link", "Deco (mesh)", "\\bDECO(?![A-Z])", new(Corpo.Torre, 9, 19, 9, Luzes: 1)),

        M("mercusys-4", "Mercusys", "MR30G / MR80X", "MR30G|MR60X|MR70X|MR80X|AC12G|MW325|MR20", new(Corpo.Deitado, 21.5, 3.2, 13, 4, 17.5, 1.3, Canto: 2.4)),
        M("mercusys-6", "Mercusys", "MR50G", "MR50G", new(Corpo.Deitado, 24, 3.6, 13.6, 6, 17.5, 1.3, Canto: 2.4)),

        M("intelbras-rg", "Intelbras", "ACtion RG / RF 1200", "RG ?1200|RF ?1200|ACTION ?R[FG]|W5-?1200|W6-?1500", new(Corpo.Deitado, 22, 3.5, 14, 4, 17, 1.3, Canto: 0.6)),
        M("intelbras-iwr", "Intelbras", "IWR 3000N", "IWR ?-?\\d{4}|WRN ?-?\\d{3}|RF ?301", new(Corpo.Deitado, 16, 3, 11, 2, 16, 1, Canto: 1)),
        M("intelbras-twibi", "Intelbras", "Twibi (mesh)", "TWIBI", new(Corpo.Disco, 11, 4, 11, Luzes: 1, Canto: 3)),

        M("fiberhome-ont", "FiberHome", "HG6145 (fibra)", "HG614\\d|AN5506|HG6243", new(Corpo.EmPe, 18.6, 12.4, 4, 4, 11, 1.1, 7, 0.8)),
        M("zte-ont", "ZTE", "F670L (fibra)", "F6[678]0|H199|H196|ZXHN", new(Corpo.EmPe, 21, 13, 3.6, 4, 12, 1.2, 7, 1.6)),
        M("nokia-ont", "Nokia", "G-1425 (fibra)", "G-?[12]4\\d{2}|G-?140W", new(Corpo.EmPe, 19, 15, 4, 2, 12, 1.2, 6, 2.4)),
        M("operadora", "Operadora", "Modem a cabo", "SAGEMCOM|F@ST|ARRIS|TECHNICOLOR|\\bTG\\d{4}|DOCSIS", new(Corpo.EmPe, 14, 20, 5, Luzes: 6, Canto: 1.2)),

        M("dlink-4", "D-Link", "DIR-842 / DIR-825", "DIR-? ?(815|822|825|841|842|853|878)", new(Corpo.Deitado, 22, 3.6, 14, 4, 17, 1.2, Canto: 1.2)),
        M("dlink-2", "D-Link", "DIR-615", "DIR-? ?(600|610|615)", new(Corpo.Deitado, 18, 3, 11.5, 2, 16, 1, Canto: 1.4)),

        M("asus-ax", "ASUS", "RT-AX / RT-AC", "RT-?(AX|AC|N)\\d{2}", new(Corpo.Deitado, 23, 4.4, 15.4, 4, 17, 1.8, Canto: 0.4)),
        M("asus-rog", "ASUS", "ROG (gamer)", "GT-?(AX|AC|BE)\\d|\\bROG\\b", new(Corpo.Aranha, 24, 6, 24, 8, 14, 2, 6, 3)),
        M("netgear-nighthawk", "Netgear", "Nighthawk", "NIGHTHAWK|\\bR[6-9]\\d{3}\\b|RAX\\d{2}", new(Corpo.Cunha, 28.5, 5.5, 18, 3, 16, 2, 7, 0.5)),

        M("xiaomi", "Xiaomi", "Mi / Redmi Router", "XIAOMI|MIWIFI|MI ?ROUTER|REDMI", new(Corpo.Deitado, 24.8, 3, 14, 4, 20, 0.9, 3, 3.2)),
        M("tenda", "Tenda", "AC6 / AC10", "TENDA|\\bAC(6|8|10|23)\\b", new(Corpo.Deitado, 22, 3.4, 14, 4, 17, 1.1, Canto: 2)),
        M("multilaser", "Multilaser", "Roteador", "MULTILASER|\\bRE\\d{3}\\b", new(Corpo.Deitado, 17, 3, 11, 2, 15, 1, Canto: 1.6)),
        M("mikrotik", "MikroTik", "hAP", "MIKROTIK|ROUTEROS|\\bHAP\\b", new(Corpo.Deitado, 11.5, 2.8, 9, Luzes: 5, Canto: 1)),
        M("google-nest", "Google", "Nest Wifi", "NEST ?WIFI|GOOGLE ?WIFI", new(Corpo.Disco, 11, 6, 11, Luzes: 1, Canto: 5.4)),

        M("generico-4", "Outro", "Roteador de 4 antenas", "(?!)", new(Corpo.Deitado, 22, 3.5, 13.5, 4, 16, 1.3)),
        M("generico-2", "Outro", "Roteador de 2 antenas", "(?!)", new(Corpo.Deitado, 18, 3.2, 12, 2, 16, 1.1)),
    };

    // Quando só dá para saber a marca: o formato mais comum dela.
    private static readonly (string Padrao, string Marca, string Parecido)[] Marcas =
    {
        ("HUAWEI", "Huawei", "huawei-ax2s"), ("TP-?LINK|ARCHER", "TP-Link", "tplink-c50"), ("MERCUSYS", "Mercusys", "mercusys-4"),
        ("INTELBRAS", "Intelbras", "intelbras-rg"), ("D-?LINK", "D-Link", "dlink-4"), ("ASUS", "ASUS", "asus-ax"),
        ("NETGEAR", "Netgear", "netgear-nighthawk"), ("\\bZTE\\b", "ZTE", "zte-ont"), ("FIBERHOME", "FiberHome", "fiberhome-ont"),
        ("NOKIA", "Nokia", "nokia-ont"), ("LINKSYS", "Linksys", "generico-4"), ("UBIQUITI|UNIFI", "Ubiquiti", "google-nest"),
        ("ELSYS", "Elsys", "generico-4"),
    };

    public static ModeloDeRoteador Um(string id) => Todos.FirstOrDefault(m => m.Id == id) ?? Todos.First(m => m.Id == "generico-4");

    private static bool Casa(string texto, string padrao) => Regex.IsMatch(texto, padrao, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Primeiro o modelo exato; se ninguém bater, a marca. Nulo = não deu para saber.
    public static (ModeloDeRoteador Modelo, bool Exato)? Reconhecer(string texto)
    {
        if (Todos.FirstOrDefault(m => Casa(texto, m.Padrao)) is { } exato) return (exato, true);
        foreach (var (padrao, marca, parecido) in Marcas)
            if (Casa(texto, padrao)) return (Um(parecido) with { Marca = marca, Nome = "" }, false);
        return null;
    }
}
