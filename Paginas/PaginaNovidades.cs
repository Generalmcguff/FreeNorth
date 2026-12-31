using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;

namespace FreeNorth.Paginas;

public sealed class PaginaNovidades : Pagina
{
    public PaginaNovidades(MainWindow janela) : base(janela, "Novidades", "O que mudou em cada versão")
    {
        foreach (var edicao in Mudancas.Todas)
        {
            var topo = new StackPanel { Orientation = Orientation.Horizontal };
            topo.Children.Add(Ui.Texto($"Versão {edicao.Numero}", 16, negrito: true));
            var data = Ui.Suave(edicao.Data, 12);
            data.Margin = new System.Windows.Thickness(12, 0, 12, 0);
            data.VerticalAlignment = System.Windows.VerticalAlignment.Center;
            topo.Children.Add(data);
            if (edicao.Numero == Atualizador.Atual)
            {
                var selo = Ui.Selo("Instalada", "Bom");
                selo.Margin = new System.Windows.Thickness(0);
                topo.Children.Add(selo);
            }
            Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(topo, Ui.Lista(edicao.Itens))));
        }
    }
}
