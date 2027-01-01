using System;
using System.Globalization;
using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaNovidades : Pagina
{
    public PaginaNovidades(MainWindow janela) : base(janela, T("Novidades"), T("O que mudou em cada versão"))
    {
        foreach (var edicao in Mudancas.Todas)
        {
            var topo = new StackPanel { Orientation = Orientation.Horizontal };
            topo.Children.Add(Ui.Texto(F($"Versão {edicao.Numero}"), 16, negrito: true));
            var quando = DateTime.TryParseExact(edicao.Data, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dia)
                ? dia.ToString("d") : edicao.Data;
            var data = Ui.Suave(quando, 12);
            data.Margin = new System.Windows.Thickness(12, 0, 12, 0);
            data.VerticalAlignment = System.Windows.VerticalAlignment.Center;
            topo.Children.Add(data);
            if (edicao.Numero == Atualizador.Atual)
            {
                var selo = Ui.Selo(T("Instalada"), "Bom");
                selo.Margin = new System.Windows.Thickness(0);
                topo.Children.Add(selo);
            }
            Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(topo, Ui.Lista(edicao.Itens))));
        }
    }
}
