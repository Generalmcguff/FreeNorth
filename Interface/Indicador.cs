using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FreeNorth.Gravacao;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Interface;

// O cantinho da tela que mostra "gravando" e os avisos do gravador. Não sai no vídeo.
public sealed class Indicador : Window
{
    private readonly ControleGravador gravador;
    private readonly DispatcherTimer relogio = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Ellipse ponto = new() { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock tempo = Ui.Texto("", 13, negrito: true), aviso = Ui.Texto("", 13);
    private readonly TextBlock mudo = Ui.Icone("\uE720", 14, "Perigo");     // fica na tela enquanto o microfone está mutado
    private DateTime avisoAte;
    private bool escondida;

    public Indicador(ControleGravador gravador)
    {
        this.gravador = gravador;
        Title = "Free North - gravador";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI");

        tempo.Margin = new Thickness(8, 0, 0, 0);
        var linha = new StackPanel { Orientation = Orientation.Horizontal };
        mudo.FontFamily = new FontFamily("Segoe MDL2 Assets, Segoe UI");
        linha.Children.Add(ponto);
        linha.Children.Add(tempo);
        linha.Children.Add(mudo);
        linha.Children.Add(aviso);
        Content = new Border { Padding = new Thickness(13, 8, 13, 8), Child = linha };
        SobreOJogo.CantosRedondos(this, 10);

        relogio.Tick += (_, _) => Atualizar();
        gravador.Mudou += Atualizar;
    }

    public void Avisar(string texto)
    {
        aviso.Text = texto;
        avisoAte = DateTime.Now.AddSeconds(3.5);
        // Em tela cheia exclusiva nada é desenhado por cima: um som avisa.
        if (SHQueryUserNotificationState(out var estado) == 0 && estado == 3) System.Media.SystemSounds.Asterisk.Play();
        Atualizar();
    }

    private void Atualizar()
    {
        var gravando = gravador.Gravando;
        var avisando = DateTime.Now < avisoAte;
        var mutado = gravador.MicrofoneMudo;
        mudo.Text = "\uE720 " + T("mutado");
        if (!gravando && !avisando && !mutado)
        {
            relogio.Stop();
            if (IsVisible) Hide();
            return;
        }

        ponto.Visibility = tempo.Visibility = gravando ? Visibility.Visible : Visibility.Collapsed;
        if (gravando) tempo.Text = (DateTime.Now - gravador.InicioGravacao).ToString(@"h\:mm\:ss");
        mudo.Visibility = mutado ? Visibility.Visible : Visibility.Collapsed;
        mudo.Margin = new Thickness(gravando ? 14 : 0, 0, 0, 0);
        aviso.Visibility = avisando ? Visibility.Visible : Visibility.Collapsed;
        aviso.Margin = new Thickness(gravando || mutado ? 14 : 0, 0, 0, 0);

        if (!IsVisible)
        {
            Show();
            if (!escondida)
            {
                SobreOJogo.Discreta(this, true);
                escondida = SobreOJogo.EsconderDasGravacoes(this);
                if (!escondida) Nucleo.Registro.Anotar("Não consegui esconder o aviso do gravador das gravações.");
            }
        }
        UpdateLayout();
        SobreOJogo.Posicionar(this, 0, 0, 12);
        relogio.Start();
    }

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int estado);
}
