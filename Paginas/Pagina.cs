using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;

namespace FreeNorth.Paginas;

public abstract class Pagina : System.Windows.Controls.UserControl
{
    protected readonly MainWindow Janela;
    protected readonly StackPanel Conteudo = new();

    protected Pagina(MainWindow janela, string titulo, string subtitulo)
    {
        Janela = janela;
        var corpo = new StackPanel { Margin = new Thickness(32, 0, 30, 28) };
        corpo.Children.Add(Ui.Texto(titulo, 27, negrito: true));
        var legenda = Ui.Suave(subtitulo, 13.5);
        legenda.Margin = new Thickness(0, 3, 0, 4);
        corpo.Children.Add(legenda);
        corpo.Children.Add(Conteudo);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = corpo, Focusable = false };
    }

    protected App Aplicativo => (App)System.Windows.Application.Current;
    protected Config Config => Aplicativo.Config;
    protected Motor Motor => Aplicativo.Motor;

    public virtual void AoMostrar() { }
    public virtual void AoAtualizar(Instantaneo foto) { }
    public virtual void Descartar() { }      // a aba vai ser montada de novo: solta o que ela deixou ligado

    protected static void AbrirNoWindows(string endereco) =>
        Process.Start(new ProcessStartInfo(endereco) { UseShellExecute = true });
}
