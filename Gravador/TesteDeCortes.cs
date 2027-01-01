#if AUTOTESTE
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FreeNorth.Gravacao;

// --teste-cortes <saida.txt>: as contas da linha do tempo (cortar, apagar, puxar as pontas, desfazer)
internal static class TesteDeCortes
{
    public static int Rodar(string saida)
    {
        var relato = new StringBuilder();
        var falhas = 0;
        var c = new Cortes(10.2, Enumerable.Range(0, 11).Select(i => (double)i));

        string Ficam() => string.Join(" ", c.Trechos().Select(t =>
            $"{t.Inicio.ToString(CultureInfo.InvariantCulture)}-{t.Fim.ToString(CultureInfo.InvariantCulture)}"));
        void Conferir(string nome, object veio, object esperado)
        {
            var ok = Equals(veio, esperado);
            if (!ok) falhas++;
            relato.AppendLine($"{(ok ? "ok   " : "FALHA")} {nome}: {veio}{(ok ? "" : $" (esperado {esperado})")}");
        }

        Conferir("encaixa para baixo", c.Encaixar(3.4), 3.0);
        Conferir("encaixa para cima", c.Encaixar(3.6), 4.0);
        Conferir("encaixa no fim", c.Encaixar(10.15), 10.2);
        Conferir("encaixa antes do zero", c.Encaixar(-2), 0.0);

        Conferir("divide em 3", c.Dividir(3.2), true);
        Conferir("dividir no mesmo lugar nao faz nada", c.Dividir(2.9), false);
        c.Dividir(6);
        Conferir("so dividido continua inteiro", c.Cortado, false);
        Conferir("apaga o meio", c.Apagar(4), true);
        Conferir("ficam", Ficam(), "0-3 6-10.2");
        c.Desfazer();
        Conferir("desfazer", Ficam(), "0-10.2");
        c.Refazer();
        Conferir("refazer", Ficam(), "0-3 6-10.2");
        c.Trazer(4);
        Conferir("trazer de volta", Ficam(), "0-10.2");
        Conferir("trazer junta os pedacos", c.Pedacos.Count, 1);

        c.ComecarEm(5);
        Conferir("comecar em 5", Ficam(), "5-10.2");
        c.ComecarEm(2);
        Conferir("comecar mais cedo devolve o pedaco", Ficam(), "2-10.2");
        c.TerminarEm(8);
        Conferir("terminar em 8", Ficam(), "2-8");
        c.TerminarEm(9);
        Conferir("terminar mais tarde devolve o pedaco", Ficam(), "2-9");
        Conferir("nao deixa apagar o unico pedaco", c.Apagar(5), false);
        Conferir("voltar ao video inteiro", c.Restaurar() && Ficam() == "0-10.2", true);

        var limpo = new Cortes(10.2, Enumerable.Range(0, 11).Select(i => (double)i));
        c = limpo;
        c.ComecarArrasto();
        Conferir("puxar o comeco para 2.4", c.Arrastar(0, true, 2.4), 2.0);
        Conferir("ficam", Ficam(), "2-10.2");
        c.Arrastar(0, true, 0);
        c.TerminarArrasto();
        Conferir("ir e voltar no mesmo arrasto", Ficam(), "0-10.2");
        Conferir("arrasto sem mudar nao vai para o desfazer", c.PodeDesfazer, false);

        c.ComecarArrasto();
        Conferir("puxar o fim para 7.6", c.Arrastar(10.2, false, 7.6), 8.0);
        c.TerminarArrasto();
        Conferir("ficam", Ficam(), "0-8");
        Conferir("o arrasto vai para o desfazer", c.PodeDesfazer, true);
        c.ComecarArrasto();
        c.Arrastar(8, false, 10.2);
        c.TerminarArrasto();
        Conferir("puxar o fim de volta", Ficam(), "0-10.2");
        Conferir("sem corte sobrando", c.Pedacos.Count, 1);

        c.TerminarEm(8);
        c.ComecarArrasto();
        Conferir("o comeco nao passa do fim", c.Arrastar(0, true, 9.9), 7.0);
        c.TerminarArrasto();
        Conferir("ficam", Ficam(), "7-8");

        c.Restaurar();
        c.Dividir(3);
        c.Dividir(6);
        c.Apagar(4);
        c.ComecarArrasto();
        Conferir("o comeco nao passa do trecho anterior", c.Arrastar(6, true, 1), 3.0);
        c.TerminarArrasto();
        Conferir("encostou, juntou", Ficam(), "0-10.2");

        c.Mutar(1);
        Conferir("mutar", c.Mudas.Contains(1), true);
        c.Desfazer();
        Conferir("desfazer o mudo", c.Mudas.Count, 0);
        c.Mutar(new[] { 1, 2 }, true);
        Conferir("mutar duas de uma vez", c.Mudas.Count, 2);
        c.Mutar(new[] { 2, 3 }, true);
        Conferir("mutar de novo nao repete", c.Mudas.Count, 3);
        c.Mutar(new[] { 1, 2, 3 }, false);
        Conferir("voltar o som de varias", c.Mudas.Count, 0);
        c.Desfazer();
        Conferir("um desfazer volta as tres", c.Mudas.Count, 3);
        c.Desfazer(); c.Desfazer();
        Conferir("e mais dois zeram", c.Mudas.Count, 0);

        // um quadro de verdade a cada 1/30 s: o corte cai em qualquer um deles
        double Q(int quadro) => quadro / 30.0;
        c = new Cortes(Q(300), Enumerable.Range(0, 300).Select(Q));
        Conferir("encaixa no quadro mais perto", c.Encaixar(3.41), Q(102));
        c.ComecarEm(2.5);
        Conferir("comecar no meio de um segundo", c.Trechos()[0].Inicio, Q(75));
        c.ComecarArrasto();
        Conferir("puxar o fim para 6,13", c.Arrastar(Q(300), false, 6.13), Q(184));
        c.TerminarArrasto();
        c.ComecarArrasto();
        Conferir("o menor trecho e de 0,1 s", c.Arrastar(Q(184), false, 0), Q(78));
        c.TerminarArrasto();
        Conferir("ficam", Ficam(), $"{Q(75).ToString(CultureInfo.InvariantCulture)}-{Q(78).ToString(CultureInfo.InvariantCulture)}");

        relato.AppendLine($"falhas: {falhas}");
        File.WriteAllText(saida, relato.ToString());
        return falhas;
    }
}
#endif
