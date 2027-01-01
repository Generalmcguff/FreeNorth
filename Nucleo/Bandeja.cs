using System;
using System.Runtime.InteropServices;
using Desenho = System.Drawing;
using Forms = System.Windows.Forms;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

// Ícone perto do relógio e as notificações do Windows.
public sealed class Bandeja : IDisposable
{
    private readonly Forms.NotifyIcon icone;

    private readonly Forms.ToolStripItem itemAbrir, itemDescongelar, itemSair;

    public Bandeja(Action abrir, Action descongelar, Action sair)
    {
        var menu = new Forms.ContextMenuStrip();
        itemAbrir = menu.Items.Add(T("Abrir Free North"), null, (_, _) => abrir());
        itemDescongelar = menu.Items.Add(T("Descongelar tudo"), null, (_, _) => descongelar());
        menu.Items.Add(new Forms.ToolStripSeparator());
        itemSair = menu.Items.Add(T("Sair"), null, (_, _) => sair());

        icone = new Forms.NotifyIcon
        {
            Text = "Free North",
            Icon = Desenho.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            ContextMenuStrip = menu,
            Visible = true,
        };
        icone.DoubleClick += (_, _) => abrir();
        icone.BalloonTipClicked += (_, _) => abrir();
    }

    public void Rotular() =>
        (itemAbrir.Text, itemDescongelar.Text, itemSair.Text) = (T("Abrir Free North"), T("Descongelar tudo"), T("Sair"));

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int estado);

    public void Avisar(string texto)
    {
        icone.ShowBalloonTip(6000, "Free North", texto, Forms.ToolTipIcon.None);
        // Em tela cheia o Windows guarda o aviso sem tocar nada; o som garante que você perceba.
        if (SHQueryUserNotificationState(out var estado) == 0 && estado is 2 or 3 or 4 or 7)
            System.Media.SystemSounds.Asterisk.Play();
    }

    public void Dispose()
    {
        icone.Visible = false;
        icone.Dispose();
    }
}
