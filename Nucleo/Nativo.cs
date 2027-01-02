using System;
using System.Runtime.InteropServices;
using System.Text;

namespace FreeNorth.Nucleo;

// Chamadas diretas ao Windows. Nada aqui lê ou escreve a memória de outro programa.
internal static class Nativo
{
    public const uint PROCESS_SET_INFORMATION = 0x0200;
    public const uint PROCESS_SUSPEND_RESUME = 0x0800;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint acesso, bool herdar, int pid);

    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr alca);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern bool QueryFullProcessImageName(IntPtr alca, int flags, StringBuilder nome, ref int tamanho);

    [DllImport("kernel32.dll")]
    public static extern bool GetProcessTimes(IntPtr alca, out long criado, out long saiu, out long kernel, out long usuario);

    [DllImport("ntdll.dll")]
    public static extern int NtSuspendProcess(IntPtr alca);

    [DllImport("ntdll.dll")]
    public static extern int NtResumeProcess(IntPtr alca);

    [DllImport("kernel32.dll")]
    public static extern bool SetPriorityClass(IntPtr alca, uint classe);

    [DllImport("kernel32.dll")]
    public static extern uint GetPriorityClass(IntPtr alca);

    [StructLayout(LayoutKind.Sequential)]
    public struct PowerThrottling
    {
        public uint Version, ControlMask, StateMask;
    }

    [DllImport("kernel32.dll")]
    public static extern bool SetProcessInformation(IntPtr alca, int classe, ref PowerThrottling info, int tamanho);

    [DllImport("kernel32.dll")]
    public static extern bool GetSystemTimes(out long ocioso, out long kernel, out long usuario);

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatus
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
            ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    public static extern bool GlobalMemoryStatusEx(ref MemoryStatus estado);

    [StructLayout(LayoutKind.Sequential)]
    public struct PowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    public static extern bool GetSystemPowerStatus(out PowerStatus estado);

    [DllImport("powrprof.dll")]
    public static extern uint PowerGetActiveScheme(IntPtr raiz, out IntPtr plano);

    [DllImport("powrprof.dll")]
    public static extern uint PowerSetActiveScheme(IntPtr raiz, ref Guid plano);

    // ---- janelas ----

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr janela, out int pid);

    public delegate bool CadaJanela(IntPtr janela, IntPtr extra);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(CadaJanela chamada, IntPtr extra);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr janela);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr janela, StringBuilder texto, int maximo);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr janela, uint comando);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr janela, uint mensagem, IntPtr w, IntPtr l);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessageTimeout(IntPtr janela, uint mensagem, IntPtr w, string l, uint flags, uint prazo, out IntPtr resultado);

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr janela, int id, uint modificadores, uint tecla);

    [DllImport("user32.dll")]
    public static extern bool SystemParametersInfo(uint acao, uint parametro, IntPtr valor, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfo")]
    public static extern bool SystemParametersInfoLer(uint acao, uint parametro, ref int valor, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    public struct AnimationInfo
    {
        public uint cbSize;
        public int iMinAnimate;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfo")]
    public static extern bool SystemParametersInfoAnimacao(uint acao, uint parametro, ref AnimationInfo valor, uint flags);

    // ---- tela ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency,
            dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2,
            dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplaySettings(string? dispositivo, int modo, ref DevMode dados);

    // ---- árvore de processos ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct ProcessEntry
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll")]
    public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern bool Process32FirstW(IntPtr foto, ref ProcessEntry entrada);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern bool Process32NextW(IntPtr foto, ref ProcessEntry entrada);

    // ---- contadores de desempenho (uso da placa de vídeo) ----

    [StructLayout(LayoutKind.Sequential)]
    public struct PdhItem
    {
        public IntPtr Nome;
        public uint Status;
        public double Valor;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhOpenQuery(string? fonte, IntPtr dados, out IntPtr consulta);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhAddEnglishCounter(IntPtr consulta, string caminho, IntPtr dados, out IntPtr contador);

    [DllImport("pdh.dll")]
    public static extern uint PdhCollectQueryData(IntPtr consulta);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhGetFormattedCounterArray(IntPtr contador, uint formato, ref uint tamanho, ref uint itens, IntPtr destino);

    [DllImport("pdh.dll")]
    public static extern uint PdhCloseQuery(IntPtr consulta);

    [StructLayout(LayoutKind.Sequential)]
    public struct PdhValor
    {
        public uint Status;
        public double Valor;
    }

    [DllImport("pdh.dll")]
    public static extern uint PdhGetFormattedCounterValue(IntPtr contador, uint formato, IntPtr tipo, out PdhValor valor);
}
