using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FreeNorth.Nucleo;

public sealed class Proc
{
    public int Id { get; init; }
    public int Pai { get; init; }
    public string Nome { get; init; } = "";
    public string? Caminho { get; init; }
    public int SessaoWindows { get; init; }
    public long Criado { get; init; }
    public long Memoria { get; init; }
    public double Cpu { get; init; }
    public double Gpu { get; set; }
}

public sealed class Amostrador
{
    private Dictionary<(int, long), long> cpuAnterior = new();
    private readonly Dictionary<(int, long), string?> caminhos = new();
    private long instanteAnterior;

    public List<Proc> Listar()
    {
        var agora = Stopwatch.GetTimestamp();
        var intervalo = instanteAnterior == 0 ? 0 : Stopwatch.GetElapsedTime(instanteAnterior, agora).Ticks;
        instanteAnterior = agora;

        var pais = Pais();
        var cpuAtual = new Dictionary<(int, long), long>();
        var lista = new List<Proc>(320);

        foreach (var processo in Process.GetProcesses())
        {
            using (processo)
            {
                var id = processo.Id;
                long criado = 0;
                string? caminho = null;
                double cpu = 0;

                var alca = Nativo.OpenProcess(Nativo.PROCESS_QUERY_LIMITED_INFORMATION, false, id);
                if (alca != IntPtr.Zero)
                {
                    if (Nativo.GetProcessTimes(alca, out criado, out _, out var kernel, out var usuario))
                    {
                        var chave = (id, criado);
                        var total = kernel + usuario;
                        cpuAtual[chave] = total;
                        if (intervalo > 0 && cpuAnterior.TryGetValue(chave, out var antes))
                            cpu = Math.Clamp((total - antes) * 100.0 / (intervalo * Environment.ProcessorCount), 0, 100);
                        if (!caminhos.TryGetValue(chave, out caminho))
                            caminhos[chave] = caminho = Caminho(alca);
                    }
                    Nativo.CloseHandle(alca);
                }

                lista.Add(new Proc
                {
                    Id = id,
                    Pai = pais.GetValueOrDefault(id),
                    Nome = processo.ProcessName,
                    Caminho = caminho,
                    SessaoWindows = processo.SessionId,
                    Criado = criado,
                    Memoria = processo.WorkingSet64,
                    Cpu = cpu,
                });
            }
        }

        cpuAnterior = cpuAtual;
        if (caminhos.Count > 3000) caminhos.Clear();
        return lista;
    }

    private static string? Caminho(IntPtr alca)
    {
        var texto = new StringBuilder(1024);
        var tamanho = texto.Capacity;
        return Nativo.QueryFullProcessImageName(alca, 0, texto, ref tamanho) ? texto.ToString() : null;
    }

    private static Dictionary<int, int> Pais()
    {
        var mapa = new Dictionary<int, int>();
        var foto = Nativo.CreateToolhelp32Snapshot(2, 0);
        if (foto == new IntPtr(-1)) return mapa;
        var entrada = new Nativo.ProcessEntry { dwSize = (uint)Marshal.SizeOf<Nativo.ProcessEntry>() };
        for (var ok = Nativo.Process32FirstW(foto, ref entrada); ok; ok = Nativo.Process32NextW(foto, ref entrada))
            mapa[(int)entrada.th32ProcessID] = (int)entrada.th32ParentProcessID;
        Nativo.CloseHandle(foto);
        return mapa;
    }
}

public sealed class MedidorSistema
{
    private long ocioso, total;

    public MedidorSistema() => Cpu();

    public double Cpu()
    {
        if (!Nativo.GetSystemTimes(out var parado, out var kernel, out var usuario)) return 0;
        var agora = kernel + usuario;            // o tempo de kernel já inclui o ocioso
        var variacao = agora - total;
        var variacaoParado = parado - ocioso;
        total = agora;
        ocioso = parado;
        return variacao <= 0 ? 0 : Math.Clamp((variacao - variacaoParado) * 100.0 / variacao, 0, 100);
    }

    public static (double Usada, double Total) Memoria()
    {
        var estado = new Nativo.MemoryStatus { dwLength = (uint)Marshal.SizeOf<Nativo.MemoryStatus>() };
        if (!Nativo.GlobalMemoryStatusEx(ref estado)) return (0, 1);
        const double gb = 1024d * 1024 * 1024;
        return ((estado.ullTotalPhys - estado.ullAvailPhys) / gb, estado.ullTotalPhys / gb);
    }
}

public sealed class MedidorGpu : IDisposable
{
    private readonly IntPtr consulta;
    private readonly IntPtr contador;
    private readonly bool disponivel;

    public MedidorGpu()
    {
        if (Nativo.PdhOpenQuery(null, IntPtr.Zero, out consulta) != 0) return;
        if (Nativo.PdhAddEnglishCounter(consulta, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out contador) != 0) return;
        disponivel = true;
        Nativo.PdhCollectQueryData(consulta);
    }

    // Total = o motor mais ocupado da placa (mesma conta do Gerenciador de Tarefas). -1 = sem leitura.
    public (double Total, Dictionary<int, double> PorPid) Ler()
    {
        var porPid = new Dictionary<int, double>();
        if (!disponivel || Nativo.PdhCollectQueryData(consulta) != 0) return (-1, porPid);

        uint tamanho = 0, itens = 0;
        const uint formatoDouble = 0x200, precisaDeMais = 0x800007D2;
        if (Nativo.PdhGetFormattedCounterArray(contador, formatoDouble, ref tamanho, ref itens, IntPtr.Zero) != precisaDeMais)
            return (-1, porPid);

        var buffer = Marshal.AllocHGlobal((int)tamanho);
        try
        {
            if (Nativo.PdhGetFormattedCounterArray(contador, formatoDouble, ref tamanho, ref itens, buffer) != 0)
                return (-1, porPid);

            var motores = new Dictionary<string, double>();
            var passo = Marshal.SizeOf<Nativo.PdhItem>();
            for (var i = 0; i < itens; i++)
            {
                var item = Marshal.PtrToStructure<Nativo.PdhItem>(buffer + i * passo);
                if (item.Status > 1 || item.Valor <= 0) continue;
                var nome = Marshal.PtrToStringUni(item.Nome);   // pid_123_luid_..._eng_0_engtype_3D
                if (nome is null || !nome.StartsWith("pid_")) continue;
                var fim = nome.IndexOf('_', 4);
                if (fim < 0 || !int.TryParse(nome.AsSpan(4, fim - 4), out var pid)) continue;
                var motor = nome[(fim + 1)..];
                motores[motor] = motores.GetValueOrDefault(motor) + item.Valor;
                porPid[pid] = Math.Min(100, Math.Max(porPid.GetValueOrDefault(pid), item.Valor));
            }

            var total = 0d;
            foreach (var valor in motores.Values) total = Math.Max(total, valor);
            return (Math.Min(100, total), porPid);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (consulta != IntPtr.Zero) Nativo.PdhCloseQuery(consulta);
    }
}

public static class Janelas
{
    public static Dictionary<int, List<(IntPtr Janela, string Titulo)>> Visiveis()
    {
        var mapa = new Dictionary<int, List<(IntPtr, string)>>();
        Nativo.EnumWindows((janela, _) =>
        {
            const uint dono = 4;
            if (!Nativo.IsWindowVisible(janela) || Nativo.GetWindow(janela, dono) != IntPtr.Zero) return true;
            var texto = new StringBuilder(256);
            if (Nativo.GetWindowText(janela, texto, texto.Capacity) == 0) return true;
            Nativo.GetWindowThreadProcessId(janela, out var pid);
            if (!mapa.TryGetValue(pid, out var lista)) mapa[pid] = lista = new List<(IntPtr, string)>();
            lista.Add((janela, texto.ToString()));
            return true;
        }, IntPtr.Zero);
        return mapa;
    }

    public static int PidEmFoco()
    {
        var janela = Nativo.GetForegroundWindow();
        if (janela == IntPtr.Zero) return 0;
        Nativo.GetWindowThreadProcessId(janela, out var pid);
        return pid;
    }

    // A janela da frente é do jogo e o desenho dele ocupa o monitor inteiro? (F11 ou tela cheia de verdade)
    public static bool TelaCheia(ICollection<int> pids)
    {
#if AUTOTESTE
        // nos testes "estar em tela cheia" é um arquivo existir, sem janela nenhuma na frente
        if (Environment.GetEnvironmentVariable("FN_TELA") is { } marca) return System.IO.File.Exists(marca);
#endif
        var janela = Nativo.GetForegroundWindow();
        if (janela == IntPtr.Zero) return false;
        Nativo.GetWindowThreadProcessId(janela, out var pid);
        return pids.Contains(pid) && CobreOMonitor(janela);
    }

    // Só o miolo conta: uma janela maximizada perde espaço para a barra de título e a de tarefas.
    internal static bool CobreOMonitor(IntPtr janela)
    {
        var monitor = new Monitor_ { Tamanho = System.Runtime.InteropServices.Marshal.SizeOf<Monitor_>() };
        var canto = new Retangulo();     // Esquerda e Topo servem de ponto (x, y)
        return GetClientRect(janela, out var miolo) && ClientToScreen(janela, ref canto) && GetMonitorInfo(MonitorFromWindow(janela, 2), ref monitor)
            && canto.Esquerda <= monitor.Total.Esquerda && canto.Topo <= monitor.Total.Topo
            && canto.Esquerda + miolo.Direita >= monitor.Total.Direita && canto.Topo + miolo.Base >= monitor.Total.Base;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Retangulo { public int Esquerda, Topo, Direita, Base; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Monitor_ { public int Tamanho; public Retangulo Total, Util; public int Opcoes; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr janela, out Retangulo area);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr janela, ref Retangulo ponto);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr janela, uint opcoes);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref Monitor_ info);

    public static void PedirParaFechar(IntPtr janela) => Nativo.PostMessage(janela, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
}
