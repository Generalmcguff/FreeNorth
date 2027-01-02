using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

// Chamado por "Aplicativos e recursos" do Windows. Remove só o que o instalador colocou.
public static class Desinstalar
{
    public static int Rodar()
    {
        var exe = Environment.ProcessPath!;
        if (!Instalacao.Instalado && !Instalacao.NaPastaAntiga)
        {
            MessageBox.Show(T("Esta cópia não foi instalada pelo instalador; é só apagar o arquivo."), "Free North");
            return 1;
        }
        if (MessageBox.Show(T("Remover o Free North deste computador?\n\nSuas configurações e o histórico ficam guardados."),
                T("Desinstalar Free North"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return 1;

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
        Otimizador.VoltarDns(config);
        config.RobloxFps = false;
        config.RobloxAjustes = new();
        Roblox.Aplicar(config);
        foreach (var jogo in config.GpuAplicada.ToList()) PorJogo.PlacaDeVideo(jogo, false, config);
        foreach (var jogo in config.TelaCheiaAplicada.ToList()) PorJogo.TelaCheia(jogo, false, config);
        AutoInicio.Definir(false);

        foreach (var onde in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
            File.Delete(Path.Combine(Environment.GetFolderPath(onde), Instalacao.Atalho + ".lnk"));
        Registry.LocalMachine.DeleteSubKeyTree(Instalacao.Chave, false);
        Registry.CurrentUser.DeleteSubKeyTree(Instalacao.Chave, false);

        MessageBox.Show(T("Free North removido."), "Free North");

        // Um programa não apaga a si mesmo aberto: o cmd espera alguns segundos e apaga estes arquivos.
        var pasta = Path.GetDirectoryName(exe);
        var comando = $"/c ping -n 4 127.0.0.1 >nul & del /q \"{exe}\" \"{exe}.antigo\" \"{exe}.novo\" & rmdir \"{pasta}\"";
        Process.Start(new ProcessStartInfo("cmd.exe", comando) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        return 0;
    }
}
