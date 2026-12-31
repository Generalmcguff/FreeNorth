using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace FreeNorth.Nucleo;

// Onde o programa mora. Como roda como administrador, fica em Arquivos de Programas, onde outro
// programa não consegue trocar o exe sem permissão.
public static class Instalacao
{
    // Os testes trocam estes nomes para não tocar na instalação de verdade.
    public static string Pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FreeNorth");
    public static string PastaAntiga = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FreeNorth");
    public static string Atalho = "Free North";
    public static string Nome = "FreeNorth";

    public static string Chave => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Nome;
    public static string Exe => Path.Combine(Pasta, "FreeNorth.exe");

    public static bool Instalado => Mesma(Path.GetDirectoryName(Environment.ProcessPath), Pasta);
    public static bool NaPastaAntiga => Mesma(Path.GetDirectoryName(Environment.ProcessPath), PastaAntiga);
    private static bool Mesma(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // As versões até a 1.2.0 se instalavam na pasta do usuário. Copia para o lugar novo e
    // aponta os atalhos e a lista de apps do Windows para lá.
    public static void Mudar(string origem)
    {
        Directory.CreateDirectory(Pasta);
        if (!File.Exists(Exe) || VersaoDe(Exe) <= VersaoDe(origem)) File.Copy(origem, Exe, true);

        Registrar();
        foreach (var onde in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
            CriarAtalho(Path.Combine(Environment.GetFolderPath(onde), Atalho + ".lnk"));
    }

    // true = a cópia do lugar novo vai abrir no lugar desta.
    public static bool MudarEReabrir(string[] args)
    {
        try
        {
            Mudar(Environment.ProcessPath!);
            var inicio = new ProcessStartInfo(Exe) { UseShellExecute = false };
            var esperar = Array.IndexOf(args, "--esperar");
            foreach (var argumento in args.Where((_, i) => esperar < 0 || (i != esperar && i != esperar + 1)))
                inicio.ArgumentList.Add(argumento);
            inicio.ArgumentList.Add("--esperar");
            inicio.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(inicio);
            return true;
        }
        catch (Exception e)
        {
            // Se não der para mudar, o programa continua funcionando de onde está.
            Registro.Anotar("Mudar de pasta: " + e);
            return false;
        }
    }

    private static Version VersaoDe(string exe) =>
        Version.TryParse(FileVersionInfo.GetVersionInfo(exe).FileVersion, out var v) ? v : new Version(0, 0);

    public static void Registrar()
    {
        using var chave = Registry.LocalMachine.CreateSubKey(Chave);
        chave.SetValue("DisplayName", Atalho);
        chave.SetValue("DisplayVersion", Atualizador.Atual.ToString());
        chave.SetValue("Publisher", Atualizador.Repositorio.Split('/')[0]);
        chave.SetValue("DisplayIcon", Exe);
        chave.SetValue("InstallLocation", Pasta);
        chave.SetValue("UninstallString", $"\"{Exe}\" --desinstalar");
        chave.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord);
        chave.SetValue("NoModify", 1, RegistryValueKind.DWord);
        chave.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        Registry.CurrentUser.DeleteSubKeyTree(Chave, false);       // a entrada antiga
    }

    private static void CriarAtalho(string caminho)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic atalho = shell.CreateShortcut(caminho);
        atalho.TargetPath = Exe;
        atalho.WorkingDirectory = Pasta;
        atalho.Description = "Otimizador de jogos";
        atalho.Save();
    }

    // Já rodando do lugar novo: mantém a versão da lista em dia e apaga a cópia antiga.
    public static void Arrumar()
    {
        if (!Instalado) return;
        using (var chave = Registry.LocalMachine.OpenSubKey(Chave, true))
            chave?.SetValue("DisplayVersion", Atualizador.Atual.ToString());
        if (AutoInicio.Ligado) AutoInicio.Apontar(Exe);

        if (!Directory.Exists(PastaAntiga)) return;
        try
        {
            foreach (var sobra in new[] { "FreeNorth.exe", "FreeNorth.exe.antigo", "FreeNorth.exe.novo" })
                File.Delete(Path.Combine(PastaAntiga, sobra));
            Directory.Delete(PastaAntiga);          // só se ficou vazia
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // ainda em uso: sai na próxima vez
        }
    }
}
