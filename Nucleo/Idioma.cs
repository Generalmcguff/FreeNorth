using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FreeNorth.Nucleo;

public enum Lingua { Portugues, Ingles, Espanhol, Alemao }

// Os textos da tela são escritos em português no código; o Idiomas.txt (dentro do exe) traz os outros três.
public static class Idioma
{
    private static readonly CultureInfo doWindows = CultureInfo.CurrentCulture;
    private static Lingua atual;

    public static Lingua Atual
    {
        get => atual;
        set
        {
            atual = value;
            // números e datas no jeito do idioma; em português vale o do Windows
            var cultura = value switch
            {
                Lingua.Ingles => CultureInfo.GetCultureInfo("en-US"),
                Lingua.Espanhol => CultureInfo.GetCultureInfo("es-ES"),
                Lingua.Alemao => CultureInfo.GetCultureInfo("de-DE"),
                _ => doWindows,
            };
            CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = cultura;
        }
    }

    public static readonly (Lingua Lingua, string Sigla, string Nome)[] Todas =
    {
        (Lingua.Portugues, "PT", "Português"), (Lingua.Ingles, "EN", "English"),
        (Lingua.Espanhol, "ES", "Español"), (Lingua.Alemao, "DE", "Deutsch"),
    };

    private static readonly Dictionary<string, string[]> textos = Ler();

#if AUTOTESTE
    // nos testes: o que foi pedido e não tem tradução
    public static readonly HashSet<string> Faltando = new();
    public static IReadOnlyDictionary<string, string[]> Textos => textos;
#endif

    public static string T(string pt)
    {
        if (Atual == Lingua.Portugues) return pt;
        if (textos.TryGetValue(pt, out var outros)) return outros[(int)Atual - 1];
#if AUTOTESTE
        lock (Faltando) Faltando.Add(pt);
#endif
        return pt;
    }

    // Para o que pode ser um nome qualquer (jogo, programa, número): traduz só o que for conhecido.
    public static string Tentar(string texto) =>
        Atual != Lingua.Portugues && textos.TryGetValue(texto, out var outros) ? outros[(int)Atual - 1] : texto;

    // Frase com valores no meio: F($"{n} processos") procura "{0} processos".
    public static string F(FormattableString frase) => string.Format(CultureInfo.CurrentCulture, T(frase.Format), frase.GetArguments());

    // O mesmo texto nos quatro idiomas: para reconhecer um arquivo nomeado em outro.
    public static IEnumerable<string> Variantes(string pt) => textos.TryGetValue(pt, out var outros) ? outros.Prepend(pt) : new[] { pt };

    private static Dictionary<string, string[]> Ler()
    {
        var todos = new Dictionary<string, string[]>(StringComparer.Ordinal);
        using var fluxo = typeof(Idioma).Assembly.GetManifestResourceStream("Idiomas.txt");
        if (fluxo is null) return todos;
        using var leitor = new StreamReader(fluxo);

        string? chave = null;
        var outros = new string?[3];
        while (leitor.ReadLine() is { } linha)
        {
            if (linha.Length < 3 || linha[0] == '#') continue;
            var texto = Soltar(linha[3..]);
            switch (linha[..3])
            {
                case "pt ": (chave, outros) = (texto, new string?[3]); break;
                case "en ": outros[0] = texto; break;
                case "es ": outros[1] = texto; break;
                case "de ":
                    outros[2] = texto;
                    if (chave is not null && outros[0] is not null && outros[1] is not null) todos[chave] = outros!;
                    chave = null;
                    break;
            }
        }
        return todos;
    }

    // \n quebra a linha, \s é um espaço na ponta, \\ é a própria barra
    private static string Soltar(string texto)
    {
        if (!texto.Contains('\\')) return texto;
        var saida = new StringBuilder(texto.Length);
        for (var i = 0; i < texto.Length; i++)
        {
            if (texto[i] != '\\' || i + 1 == texto.Length) { saida.Append(texto[i]); continue; }
            saida.Append(texto[++i] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 's' => ' ', var c => c });
        }
        return saida.ToString();
    }
}

// Uma frase guardada sem traduzir, para acompanhar a troca de idioma depois.
public sealed class Frase
{
    public string Chave { get; set; } = "";
    public string[] Valores { get; set; } = Array.Empty<string>();

    public static Frase De(string texto) => new() { Chave = texto };

    public static Frase Com(FormattableString frase) =>
        new() { Chave = frase.Format, Valores = frase.GetArguments().Select(a => a?.ToString() ?? "").ToArray() };

    public string Texto() => Valores.Length == 0
        ? Idioma.Tentar(Chave)
        : string.Format(Idioma.Tentar(Chave), Valores.Select(v => (object)Idioma.Tentar(v)).ToArray());
}
