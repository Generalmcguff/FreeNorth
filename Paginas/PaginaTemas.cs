using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FreeNorth.Interface;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaTemas : Pagina
{
    private readonly UniformGrid cenarios = new() { Columns = 2, Margin = new Thickness(-6, 12, -6, 0) };
    private readonly WrapPanel cores = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly string grupoTema = Guid.NewGuid().ToString("N");
    private readonly string grupoCor = Guid.NewGuid().ToString("N");

    public PaginaTemas(MainWindow janela) : base(janela, T("Temas"), T("Deixe o Free North com a sua cara."))
    {
        Conteudo.Children.Add(cenarios);
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(Ui.Titulo(T("Cor de destaque")), cores)));
        Conteudo.Children.Add(Ui.Cartao(Ui.Linha(T("Animações"), T("Fundo em movimento e transições. Param sozinhas quando um jogo abre."),
            Ui.Chave(Config.Animacoes, v =>
            {
                Config.Animacoes = v;
                Config.Salvar();
                Janela.AtualizarTema();
                Montar();
            }), separar: false)));
    }

    public override void AoMostrar() => Montar();

    private void Montar()
    {
        cenarios.Children.Clear();
        foreach (var tema in Temas.Todos)
        {
            var amostra = new Fundo { Height = 112, Miniatura = true };
            amostra.SizeChanged += (_, e) => amostra.Clip = new RectangleGeometry(new Rect(e.NewSize), 10, 10);
            amostra.Configurar(tema.Id, Temas.Cor(Config.Destaque), Config.Animacoes);

            var nome = Ui.Texto(tema.Nome, 13.5, negrito: true);
            nome.Margin = new Thickness(0, 10, 0, 0);
            var opcao = new RadioButton
            {
                GroupName = grupoTema, IsChecked = tema.Id == Config.Tema,
                Content = Ui.Pilha(amostra, nome, Ui.Suave(tema.Descricao, 11.5)),
            };
            opcao.SetResourceReference(StyleProperty, "Ladrilho");
            var id = tema.Id;
            opcao.Checked += (_, _) =>
            {
                Config.Tema = id;
                Config.Salvar();
                Janela.AtualizarTema();
            };
            cenarios.Children.Add(opcao);
        }

        cores.Children.Clear();
        foreach (var (nome, cor) in Temas.Destaques)
        {
            var bolinha = new RadioButton
            {
                GroupName = grupoCor, IsChecked = cor == Config.Destaque, ToolTip = T(nome),
                Background = new SolidColorBrush(Temas.Cor(cor)),
            };
            bolinha.SetResourceReference(StyleProperty, "Amostra");
            var escolhida = cor;
            bolinha.Checked += (_, _) =>
            {
                Config.Destaque = escolhida;
                Config.Salvar();
                Janela.AtualizarTema();
                Montar();
            };
            cores.Children.Add(bolinha);
        }
    }
}
