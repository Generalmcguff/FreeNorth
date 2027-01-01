using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace FreeNorth.Gravacao;

// Um programa que está com o som aberto. Chave = nome do .exe; Pid = o processo de cima da família dele.
public sealed record ProgramaComSom(string Chave, string Nome, int Pid);

public static class Programas
{
    private static readonly Dictionary<string, string> Nomes = new(StringComparer.OrdinalIgnoreCase);

    public static List<ProgramaComSom> Listar()
    {
        var pids = new HashSet<int>();
        try
        {
            AudioWindows.Enumerador().EnumAudioEndpoints(0 /* saídas */, 1 /* ativas */, out var aparelhos);
            aparelhos.GetCount(out var quantos);
            for (var i = 0; i < quantos; i++)
            {
                aparelhos.Item(i, out var aparelho);
                foreach (var pid in AudioWindows.PidsComSom(aparelho)) pids.Add(pid);
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Nucleo.Registro.Anotar("Programas com som: " + e.Message);
        }

        var lista = new Dictionary<string, ProgramaComSom>(StringComparer.OrdinalIgnoreCase);
        if (pids.Count == 0) return new List<ProgramaComSom>();
        var familia = Arvore();
        foreach (var pid in pids)
        {
            if (!familia.TryGetValue(pid, out var processo)) continue;
            var chave = Path.GetFileNameWithoutExtension(processo.Exe);
#if AUTOTESTE
            // o teste de trilhas só pode captar os programas de mentira que ele mesmo abriu
            if (Environment.GetEnvironmentVariable("FN_SO_ESTES") is { } permitidos && !permitidos.Split(';').Contains(chave)) continue;
#endif
            if (chave.Equals("FreeNorth", StringComparison.OrdinalIgnoreCase) || chave.Equals("audiodg", StringComparison.OrdinalIgnoreCase)) continue;

            // Discord, navegadores etc. tocam num processo filho: sobe até o primeiro com o mesmo nome.
            var topo = pid;
            for (var passo = 0; passo < 8 && familia.TryGetValue(familia[topo].Pai, out var pai)
                 && pai.Exe.Equals(processo.Exe, StringComparison.OrdinalIgnoreCase); passo++)
                topo = familia[topo].Pai;

            if (!lista.ContainsKey(chave)) lista[chave] = new ProgramaComSom(chave, NomeBonito(chave, topo), topo);
        }
        return lista.Values.OrderBy(p => p.Nome, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string NomeBonito(string chave, int pid)
    {
        lock (Nomes)
        {
            if (Nomes.TryGetValue(chave, out var pronto)) return pronto;
            var nome = chave;
            var alca = OpenProcess(0x1000 /* consultar */, false, pid);
            if (alca != IntPtr.Zero)
            {
                var caminho = new StringBuilder(1024);
                var tamanho = caminho.Capacity;
                if (QueryFullProcessImageName(alca, 0, caminho, ref tamanho))
                {
                    try
                    {
                        var descricao = FileVersionInfo.GetVersionInfo(caminho.ToString()).FileDescription?.Trim();
                        if (descricao is { Length: > 0 and <= 40 }) nome = descricao;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // sem a descrição, fica o nome do arquivo
                    }
                }
                CloseHandle(alca);
            }
            return Nomes[chave] = nome;
        }
    }

    // Todos os processos, com o pai de cada um.
    private static Dictionary<int, (int Pai, string Exe)> Arvore()
    {
        var todos = new Dictionary<int, (int, string)>();
        var foto = CreateToolhelp32Snapshot(2 /* processos */, 0);
        if (foto == new IntPtr(-1)) return todos;
        var item = new Entrada { Tamanho = Marshal.SizeOf<Entrada>() };
        for (var tem = Process32First(foto, ref item); tem; tem = Process32Next(foto, ref item))
            todos[item.Pid] = (item.Pai == item.Pid ? 0 : item.Pai, item.Exe);
        CloseHandle(foto);
        return todos;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entrada
    {
        public int Tamanho, Usos, Pid;
        public IntPtr Monte;
        public int Modulo, Linhas, Pai, Prioridade, Opcoes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint tipo, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr foto, ref Entrada item);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr foto, ref Entrada item);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint acesso, bool herdar, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")] private static extern bool QueryFullProcessImageName(IntPtr processo, uint opcoes, StringBuilder caminho, ref int tamanho);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr alca);
}
