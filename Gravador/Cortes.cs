using System;
using System.Collections.Generic;
using System.Linq;

namespace FreeNorth.Gravacao;

public readonly record struct Trecho(double Inicio, double Fim)
{
    public double Duracao => Fim - Inicio;
}

// Um pedaço da linha do tempo. Os pedaços se encostam e cobrem o vídeo inteiro.
public readonly record struct Pedaco(double Inicio, double Fim, bool Fica);

// O que foi cortado e mutado na linha do tempo, com desfazer. Só faz a conta; quem salva é o Editor.
// Os cortes caem em qualquer quadro do vídeo.
public sealed class Cortes
{
    private const double Folga = 0.001, Menor = 0.1;     // o menor trecho que dá para deixar, em segundos

    private readonly double[] quadros;
    private List<Pedaco> pedacos;
    private List<int> mudas = new();
    private readonly Stack<(List<Pedaco> Pedacos, List<int> Mudas)> desfazer = new(), refazer = new();
    private (List<Pedaco> Pedacos, List<int> Mudas)? antesDoArrasto;

    public double Total { get; }
    public IReadOnlyList<Pedaco> Pedacos => pedacos;
    public IReadOnlyCollection<int> Mudas => mudas;
    public bool PodeDesfazer => desfazer.Count > 0;
    public bool PodeRefazer => refazer.Count > 0;
    public event Action? Mudou;

    public Cortes(double total, IEnumerable<double> quadros)
    {
        Total = total;
        this.quadros = quadros.Where(c => c > Folga && c < total - Folga).Prepend(0).OrderBy(c => c).ToArray();
        pedacos = new() { new Pedaco(0, total, true) };
    }

    // O ponto de corte mais perto (o fim do vídeo também vale).
    public double Encaixar(double t)
    {
        t = Math.Clamp(t, 0, Total);
        var i = Array.BinarySearch(quadros, t);
        if (i >= 0) return quadros[i];
        i = ~i;
        var antes = quadros[i - 1];
        var depois = i < quadros.Length ? quadros[i] : Total;
        return t - antes <= depois - t ? antes : depois;
    }

    // O que sobra no vídeo novo, juntando os pedaços vizinhos.
    public List<Trecho> Trechos() => Juntos(pedacos);

    private static List<Trecho> Juntos(List<Pedaco> lista)
    {
        var trechos = new List<Trecho>();
        foreach (var p in lista.Where(p => p.Fica))
        {
            if (trechos.Count > 0 && p.Inicio - trechos[^1].Fim < Folga) trechos[^1] = trechos[^1] with { Fim = p.Fim };
            else trechos.Add(new Trecho(p.Inicio, p.Fim));
        }
        return trechos;
    }

    public double Duracao => Trechos().Sum(t => t.Duracao);
    public bool Cortado => Duracao < Total - Folga;

    public int Indice(double t)
    {
        var i = pedacos.FindIndex(p => t < p.Fim - Folga);
        return i < 0 ? pedacos.Count - 1 : i;
    }

    public Pedaco Em(double t) => pedacos[Indice(t)];

    public bool Dividir(double t)
    {
        var lista = pedacos.ToList();
        return Partir(lista, Encaixar(t)) && Trocar(lista, mudas);
    }

    public bool Apagar(double t)
    {
        var p = Em(t);
        return p.Fica && Marcar(p.Inicio, p.Fim, false);
    }

    public bool Trazer(double t)
    {
        var p = Em(t);
        if (p.Fica) return false;
        var lista = pedacos.ToList();
        Marcar(lista, p.Inicio, p.Fim, true);
        Colar(lista, p.Inicio);
        Colar(lista, p.Fim);
        return Trocar(lista, mudas);
    }

    // O vídeo novo começa aqui. Se o ponto está na parte já tirada do começo, ela volta até ele.
    public bool ComecarEm(double t)
    {
        var em = Encaixar(t);
        var lista = pedacos.ToList();
        var noComeco = !lista.Any(p => p.Fica && p.Inicio < em - Folga);
        Marcar(lista, 0, em, false);
        var primeiro = Juntos(pedacos).First().Inicio;
        if (noComeco && primeiro > em + Folga)
        {
            Marcar(lista, em, primeiro, true);
            Colar(lista, primeiro);
        }
        return Trocar(lista, mudas);
    }

    public bool TerminarEm(double t)
    {
        var em = Encaixar(t);
        var lista = pedacos.ToList();
        var noFim = !lista.Any(p => p.Fica && p.Fim > em + Folga);
        Marcar(lista, em, Total, false);
        var ultimo = Juntos(pedacos).Last().Fim;
        if (noFim && ultimo < em - Folga)
        {
            Marcar(lista, ultimo, em, true);
            Colar(lista, ultimo);
        }
        return Trocar(lista, mudas);
    }
    public bool Restaurar() => Trocar(new() { new Pedaco(0, Total, true) }, mudas);

    public void Mutar(int trilha)
    {
        var novas = mudas.ToList();
        if (!novas.Remove(trilha)) novas.Add(trilha);
        Trocar(pedacos.ToList(), novas);
    }

    // Várias faixas de uma vez, num só passo do desfazer.
    public void Mutar(IEnumerable<int> trilhas, bool mudo)
    {
        var novas = mudo ? mudas.Union(trilhas).ToList() : mudas.Except(trilhas).ToList();
        Trocar(pedacos.ToList(), novas);
    }

    // ---- arrastar a borda de um trecho que fica ----

    public void ComecarArrasto() => antesDoArrasto = (pedacos, mudas);

    // borda: onde ela estava quando o arrasto começou. Devolve onde ela foi parar.
    public double Arrastar(double borda, bool comecoDoTrecho, double para)
    {
        if (antesDoArrasto is not { } antes) return borda;
        var lista = antes.Pedacos.ToList();
        var trechos = Juntos(lista);
        var i = trechos.FindIndex(t => Math.Abs((comecoDoTrecho ? t.Inicio : t.Fim) - borda) < Folga);
        if (i < 0) return borda;
        var trecho = trechos[i];
        para = Encaixar(para);

        if (comecoDoTrecho)
        {
            // não passa do trecho anterior nem engole o próprio trecho
            var minimo = i > 0 ? trechos[i - 1].Fim : 0;
            var maximo = quadros.LastOrDefault(c => c <= trecho.Fim - Menor, trecho.Inicio);
            para = Math.Clamp(para, minimo, Math.Max(minimo, maximo));
        }
        else
        {
            var maximo = i + 1 < trechos.Count ? trechos[i + 1].Inicio : Total;
            var minimo = quadros.FirstOrDefault(c => c >= trecho.Inicio + Menor, trecho.Fim);
            para = Math.Clamp(para, Math.Min(minimo, maximo), maximo);
        }

        if (Math.Abs(para - borda) >= Folga)
        {
            var encolheu = comecoDoTrecho ? para > borda : para < borda;
            Marcar(lista, Math.Min(borda, para), Math.Max(borda, para), !encolheu);
            if (!encolheu)
            {
                Colar(lista, borda);
                Colar(lista, para);
            }
        }
        pedacos = lista;
        Mudou?.Invoke();
        return para;
    }

    public void TerminarArrasto()
    {
        if (antesDoArrasto is not { } antes) return;
        antesDoArrasto = null;
        if (pedacos.SequenceEqual(antes.Pedacos)) return;
        desfazer.Push(antes);
        refazer.Clear();
        Mudou?.Invoke();
    }

    // ---- desfazer ----

    public void Desfazer() => Voltar(desfazer, refazer);
    public void Refazer() => Voltar(refazer, desfazer);

    private void Voltar(Stack<(List<Pedaco>, List<int>)> de, Stack<(List<Pedaco>, List<int>)> para)
    {
        if (de.Count == 0) return;
        para.Push((pedacos, mudas));
        (pedacos, mudas) = de.Pop();
        Mudou?.Invoke();
    }

    // ---- por dentro ----

    private bool Marcar(double de, double ate, bool fica)
    {
        var lista = pedacos.ToList();
        Marcar(lista, de, ate, fica);
        return Trocar(lista, mudas);
    }

    private static void Marcar(List<Pedaco> lista, double de, double ate, bool fica)
    {
        Partir(lista, de);
        Partir(lista, ate);
        for (var i = 0; i < lista.Count; i++)
            if (lista[i].Inicio >= de - Folga && lista[i].Fim <= ate + Folga) lista[i] = lista[i] with { Fica = fica };
        // corte entre dois pedaços que saem não serve para nada
        for (var i = lista.Count - 1; i > 0; i--)
        {
            if (lista[i].Fica || lista[i - 1].Fica) continue;
            lista[i - 1] = lista[i - 1] with { Fim = lista[i].Fim };
            lista.RemoveAt(i);
        }
    }

    private static bool Partir(List<Pedaco> lista, double t)
    {
        var i = lista.FindIndex(p => t > p.Inicio + Folga && t < p.Fim - Folga);
        if (i < 0) return false;
        var p = lista[i];
        lista[i] = p with { Fim = t };
        lista.Insert(i + 1, p with { Inicio = t });
        return true;
    }

    // Tira o corte que houver em t entre dois pedaços que ficam.
    private static void Colar(List<Pedaco> lista, double t)
    {
        var i = lista.FindIndex(p => Math.Abs(p.Inicio - t) < Folga);
        if (i <= 0 || !lista[i].Fica || !lista[i - 1].Fica) return;
        lista[i - 1] = lista[i - 1] with { Fim = lista[i].Fim };
        lista.RemoveAt(i);
    }

    // Aceita a mudança se ainda sobrar vídeo.
    private bool Trocar(List<Pedaco> lista, List<int> novasMudas)
    {
        if (!lista.Any(p => p.Fica)) return false;
        if (lista.SequenceEqual(pedacos) && novasMudas.SequenceEqual(mudas)) return false;
        desfazer.Push((pedacos, mudas));
        refazer.Clear();
        (pedacos, mudas) = (lista, novasMudas);
        Mudou?.Invoke();
        return true;
    }
}
