using System;
using System.Runtime.InteropServices;

namespace FreeNorth.Nucleo;

// Serviços do Windows que podem ficar parados durante uma partida e voltar depois.
// Parar e iniciar exige administrador (o Free North roda assim).
public static class Servicos
{
    // Busca, pré-carregamento, telemetria, atualizações, downloads, impressão e afins.
    // Fora da lista: rede, som, vídeo, entrada, segurança e anti-cheat.
    public static readonly string[] DispensaveisNoFocus =
    {
        "WSearch", "SysMain", "DiagTrack", "wuauserv", "BITS", "DoSvc", "Spooler", "WerSvc",
        "MapsBroker", "PcaSvc", "lfsvc", "PhoneSvc", "stisvc", "WMPNetworkSvc", "Fax", "RetailDemo",
    };

    private const uint Conectar = 0x1, Consultar = 0x4, Iniciar_ = 0x10, Parar_ = 0x20;

    public static bool Rodando(string nome) => Com(nome, Consultar, servico =>
        QueryServiceStatus(servico, out var estado) && estado.Atual == 4 && (estado.Aceita & 1) != 0);

    public static bool Ligado(string nome) => Com(nome, Consultar, servico =>
        QueryServiceStatus(servico, out var estado) && estado.Atual is 2 or 4);

    // false quando o Windows não deixa (outro serviço depende dele, ou é protegido).
    public static bool Parar(string nome) => Com(nome, Parar_, servico => ControlService(servico, 1, out _));

    public static bool Iniciar(string nome) => Com(nome, Iniciar_, servico => StartService(servico, 0, IntPtr.Zero));

    private static bool Com(string nome, uint acesso, Func<IntPtr, bool> fazer)
    {
        var gerente = OpenSCManager(null, null, Conectar);
        if (gerente == IntPtr.Zero) return false;
        var servico = OpenService(gerente, nome, acesso);
        var feito = servico != IntPtr.Zero && fazer(servico);
        if (servico != IntPtr.Zero) CloseServiceHandle(servico);
        CloseServiceHandle(gerente);
        return feito;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Estado { public uint Tipo, Atual, Aceita, Saida, SaidaDoServico, Marco, Espera; }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")]
    private static extern IntPtr OpenSCManager(string? maquina, string? base_, uint acesso);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW")]
    private static extern IntPtr OpenService(IntPtr gerente, string nome, uint acesso);
    [DllImport("advapi32.dll")] private static extern bool QueryServiceStatus(IntPtr servico, out Estado estado);
    [DllImport("advapi32.dll")] private static extern bool ControlService(IntPtr servico, uint ordem, out Estado estado);
    [DllImport("advapi32.dll", EntryPoint = "StartServiceW")] private static extern bool StartService(IntPtr servico, int argumentos, IntPtr lista);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr alca);
}
