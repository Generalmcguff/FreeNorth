using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FreeNorth.Nucleo;

// Tira da memória RAM o que pertence a um app parado. Nada é apagado: o Windows guarda o
// conteúdo (comprimido ou no arquivo de paginação) e devolve quando o app volta a rodar.
public static class Paginacao
{
    public const uint PROCESS_SET_QUOTA = 0x0100;

    public static bool Aparar(IntPtr processo) => K32EmptyWorkingSet(processo);

    // Sem isto as páginas alteradas ficam um tempo na RAM esperando para ir ao disco.
    public static void GravarAlteradas()
    {
        if (!LigarPrivilegio("SeProfileSingleProcessPrivilege")) return;
        var comando = 3;       // MemoryFlushModifiedList
        var erro = NtSetSystemInformation(80 /* SystemMemoryListInformation */, ref comando, sizeof(int));
        if (erro != 0) Registro.Anotar($"Gravar memória alterada: 0x{erro:X8}");
    }

    // Devolve à lista de livres o cache que o Windows segurava. Nada se perde: o que for preciso é lido
    // de novo do disco. Precisa de administrador.
    public static bool SoltarEmEspera()
    {
        if (!LigarPrivilegio("SeProfileSingleProcessPrivilege")) return false;
        var comando = 4;       // MemoryPurgeStandbyList
        var erro = NtSetSystemInformation(80 /* SystemMemoryListInformation */, ref comando, sizeof(int));
        if (erro != 0) Registro.Anotar($"Soltar o cache da memória: 0x{erro:X8}");
        return erro == 0;
    }

    private static bool LigarPrivilegio(string nome)
    {
        using var eu = Process.GetCurrentProcess();
        if (!OpenProcessToken(eu.Handle, 0x0020 | 0x0008 /* ajustar e consultar */, out var chave)) return false;
        try
        {
            var dados = new Privilegio { Quantos = 1, Atributos = 2 /* ligado */ };
            return LookupPrivilegeValue(null, nome, out dados.Id)
                && AdjustTokenPrivileges(chave, false, ref dados, 0, IntPtr.Zero, IntPtr.Zero)
                && Marshal.GetLastWin32Error() == 0;
        }
        finally
        {
            Nativo.CloseHandle(chave);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Privilegio
    {
        public uint Quantos;
        public long Id;
        public uint Atributos;
    }

    [DllImport("kernel32.dll")] private static extern bool K32EmptyWorkingSet(IntPtr processo);
    [DllImport("ntdll.dll")] private static extern int NtSetSystemInformation(int classe, ref int valor, int tamanho);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr processo, uint acesso, out IntPtr chave);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LookupPrivilegeValue(string? sistema, string nome, out long id);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr chave, bool desligarTodos, ref Privilegio novo, int tamanho, IntPtr antigo, IntPtr usado);
}
