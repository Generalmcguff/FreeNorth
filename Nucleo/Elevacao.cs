using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace FreeNorth.Nucleo;

// O Free North roda como administrador. O exe continua "asInvoker" e pede a permissão ele mesmo:
// assim o atualizador das versões antigas ainda consegue abrir a versão nova.
public static class Elevacao
{
    public static bool Sou
    {
        get
        {
            using var eu = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(eu).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    // Marca quem já veio do pedido: com o UAC desligado o Windows abre sem permissão, e sem
    // isto o programa ficaria se reabrindo para sempre.
    public const string JaPediu = "--elevado";

    // Abre de novo pedindo a permissão. false = a pessoa recusou.
    public static bool Relancar(string[] args)
    {
        var inicio = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        foreach (var argumento in args) inicio.ArgumentList.Add(argumento);
        inicio.ArgumentList.Add(JaPediu);
        try
        {
            using var novo = Process.Start(inicio);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    // Só os apps comuns podem ser mexidos: nada que rode como administrador ou como o sistema
    // (controle de ventoinha, anti-cheat, drivers...). Na dúvida, não é comum.
    public static bool AppComum(int pid)
    {
        var processo = Nativo.OpenProcess(Nativo.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (processo == IntPtr.Zero) return false;
        var chave = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(processo, 0x0008 | 0x0002 /* consultar e duplicar */, out chave)) return false;
            if (!GetTokenInformation(chave, 18 /* TokenElevationType */, out var tipo, 4, out _) || tipo == 2) return false;
            using var dono = new WindowsIdentity(chave);
            return dono.User?.Value is not ("S-1-5-18" or "S-1-5-19" or "S-1-5-20");
        }
        catch (Exception e) when (e is ArgumentException or System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (chave != IntPtr.Zero) Nativo.CloseHandle(chave);
            Nativo.CloseHandle(processo);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processo, uint acesso, out IntPtr chave);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr chave, int classe, out int valor, int tamanho, out int usado);
}
