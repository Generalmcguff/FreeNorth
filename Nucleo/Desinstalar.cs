using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace FreeNorth.Nucleo;

// Chamado por "Aplicativos e recursos" do Windows. Remove só o que o instalador colocou.
public static class Desinstalar
{
    public const string ChaveRegistro = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FreeNorth";

    public static int Rodar()
    {
        var exe = Environment.ProcessPath!;
        var pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FreeNorth");
        if (!string.Equals(Path.GetDirectoryName(exe), pasta, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Esta cópia não foi instalada pelo instalador; é só apagar o arquivo.", "Free North");
            return 1;
        }
        if (MessageBox.Show("Remover o Free North deste computador?\n\nSuas configurações e o histórico ficam guardados.",
                "Desinstalar Free North", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return 1;

        // Pede para o programa aberto fechar (ele solta tudo ao sair).
        if (EventWaitHandle.TryOpenExisting(Program.NomeSair, out var sair))
        {
            sair.Set();
            sair.Dispose();
            foreach (var outro in Process.GetProcessesByName("FreeNorth").Where(p => p.Id != Environment.ProcessId))
                outro.WaitForExit(8000);
        }

        Reversivel.RestaurarTudo();
        var config = Config.Carregar();
        foreach (var jogo in config.GpuAplicada.ToList()) PorJogo.PlacaDeVideo(jogo, false, config);
        foreach (var jogo in config.TelaCheiaAplicada.ToList()) PorJogo.TelaCheia(jogo, false, config);
        AutoInicio.Definir(false);

        foreach (var onde in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
            File.Delete(Path.Combine(Environment.GetFolderPath(onde), "Free North.lnk"));
        Registry.CurrentUser.DeleteSubKeyTree(ChaveRegistro, false);

        MessageBox.Show("Free North removido.", "Free North");

        // Um programa não apaga a si mesmo aberto: o cmd espera alguns segundos e apaga estes arquivos.
        var comando = $"/c ping -n 4 127.0.0.1 >nul & del /q \"{exe}\" \"{exe}.antigo\" \"{exe}.novo\" & rmdir \"{pasta}\"";
        Process.Start(new ProcessStartInfo("cmd.exe", comando) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        return 0;
    }
}
