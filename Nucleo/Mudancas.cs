using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreeNorth.Nucleo;

public sealed record Edicao(Version Numero, string Data, List<string> Itens);

// O que mudou em cada versão, lido do NOVIDADES.md que vai dentro do exe.
public static class Mudancas
{
    public static IReadOnlyList<Edicao> Todas { get; } = Ler();

    // Para quem viu até a versão "vista": tudo que veio depois. Sem esse registro, só a versão atual.
    public static List<Edicao> Desde(string vista)
    {
        var instaladas = Todas.Where(e => e.Numero <= Atualizador.Atual);
        return Version.TryParse(vista, out var anterior)
            ? instaladas.Where(e => e.Numero > anterior).ToList()
            : instaladas.Take(1).ToList();
    }

    private static List<Edicao> Ler()
    {
        var lista = new List<Edicao>();
        using var fluxo = typeof(Mudancas).Assembly.GetManifestResourceStream("NOVIDADES.md");
        if (fluxo is null) return lista;
        using var leitor = new StreamReader(fluxo);

        Edicao? edicao = null;
        while (leitor.ReadLine() is { } linha)
        {
            if (linha.StartsWith("## "))
            {
                var partes = linha[3..].Split(" - ", 2);
                edicao = Version.TryParse(partes[0].Trim(), out var numero)
                    ? new Edicao(numero, partes.Length > 1 ? partes[1].Trim() : "", new List<string>())
                    : null;
                if (edicao is not null) lista.Add(edicao);
            }
            else if (linha.StartsWith("- ")) edicao?.Itens.Add(linha[2..].Trim());
        }
        return lista.OrderByDescending(e => e.Numero).ToList();
    }
}
