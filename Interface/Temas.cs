using System.Linq;
using System.Windows.Media;
using FreeNorth.Nucleo;

namespace FreeNorth.Interface;

public sealed record Tema(string Id, string Nome, string Descricao, string Topo, string Base, string Vidro, string Lateral);

public static class Temas
{
    public static readonly Tema[] Todos =
    {
        new("liquid", "Liquid Glass", "Vidro sobre luzes em movimento", "#070B18", "#101B38", "#16FFFFFF", "#10FFFFFF"),
        new("estrelas", "Noite Estrelada", "Céu escuro com estrelas brilhando", "#02040C", "#151E4A", "#8C0E1530", "#73070B1C"),
        new("aurora", "Aurora do Norte", "Faixas de luz no céu", "#030D10", "#0A1C28", "#780B1E22", "#60051316"),
        new("grafite", "Grafite", "Escuro liso, o mais leve", "#0E0F12", "#0E0F12", "#FF17191F", "#FF121318"),
    };

    public static readonly (string Nome, string Cor)[] Destaques =
    {
        ("Azul gelo", "#5B8CFF"), ("Violeta", "#8B6CFF"), ("Verde aurora", "#12A886"),
        ("Laranja", "#EB6A2F"), ("Rosa", "#E0457B"), ("Ciano", "#1596C4"),
    };

    public static Tema Atual(string id) => Todos.FirstOrDefault(t => t.Id == id) ?? Todos[0];

    public static Color Cor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static void Aplicar(Config config)
    {
        var recursos = System.Windows.Application.Current.Resources;
        var tema = Atual(config.Tema);
        var destaque = Cor(config.Destaque);
        recursos["Destaque"] = new SolidColorBrush(destaque);
        recursos["DestaqueSuave"] = new SolidColorBrush(Color.FromArgb(0x33, destaque.R, destaque.G, destaque.B));
        recursos["Vidro"] = new SolidColorBrush(Cor(tema.Vidro));
        recursos["Lateral"] = new SolidColorBrush(Cor(tema.Lateral));
    }
}
