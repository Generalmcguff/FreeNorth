#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FreeNorth.Nucleo;

// Congelar um programa que escuta o teclado atrasa todas as teclas. Aqui dois programas de mentira
// (um escuta, o outro não) conferem que o Free North percebe e deixa o que escuta aberto.
// Por uns segundos o teclado do PC pode engasgar: não rodar com o usuário jogando.
internal static class TesteDoGancho
{
    // o "programa que escuta": instala os ganchos e fica atendendo até o tempo acabar
    public static int Escutar(int segundos)
    {
        Gancho gancho = (codigo, w, l) => CallNextHookEx(IntPtr.Zero, codigo, w, l);
        var teclado = SetWindowsHookEx(13, gancho, GetModuleHandle(null), 0);
        var mouse = SetWindowsHookEx(14, gancho, GetModuleHandle(null), 0);
        var fim = Environment.TickCount64 + segundos * 1000L;
        while (Environment.TickCount64 < fim)
        {
            while (PeekMessage(out _, IntPtr.Zero, 0, 0, 1)) { }
            MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 200, 0x4FF);
        }
        UnhookWindowsHookEx(teclado);
        UnhookWindowsHookEx(mouse);
        GC.KeepAlive(gancho);
        return 0;
    }

    public static int Rodar(string pasta)
    {
        Directory.CreateDirectory(pasta);
        var saida = new StringBuilder();
        var falhas = 0;
        void Conferir(string oque, bool ok)
        {
            saida.AppendLine($"{(ok ? "OK   " : "FALHA")} {oque}");
            if (!ok) falhas++;
        }
        (bool Presa, long Ms) Medir()
        {
            var relogio = Stopwatch.StartNew();
            var presa = SondaDeEntrada.Presa();
            return (presa, relogio.ElapsedMilliseconds);
        }

        var criados = new List<Process>();
        Process Criar(string nome, string modo)
        {
            var copia = Path.Combine(AppContext.BaseDirectory, nome + ".exe");
            File.Copy(Environment.ProcessPath!, copia, true);
            var inicio = new ProcessStartInfo(copia) { UseShellExecute = false };
            foreach (var a in new[] { modo, "60", "--dados", Config.Pasta }) inicio.ArgumentList.Add(a);
            var processo = Process.Start(inicio)!;
            criados.Add(processo);
            return processo;
        }
        static Proc Achar(Process p) => new Amostrador().Listar().First(x => x.Id == p.Id);
        static bool Suspenso(Process p)
        {
            using var agora = Process.GetProcessById(p.Id);
            return agora.Threads.Cast<ProcessThread>().All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
        }

        try
        {
            var antes = Medir();
            Conferir($"teclado livre antes de começar ({antes.Ms} ms)", !antes.Presa);

            // o defeito: congelar quem escuta o teclado trava as teclas
            var escuta = Criar("FNEscuta", "--teste-escuta");
            Thread.Sleep(2000);
            var alca = Nativo.OpenProcess(Nativo.PROCESS_SUSPEND_RESUME, false, escuta.Id);
            Nativo.NtSuspendProcess(alca);
            var travado = Medir();
            Nativo.NtResumeProcess(alca);
            Nativo.CloseHandle(alca);
            Conferir($"congelar quem escuta atrasa a tecla ({travado.Ms} ms) e a sonda percebe", travado.Presa);
            escuta.Kill();
            escuta.WaitForExit(5000);

            // a correção: o Free North congela o quieto e deixa o que escuta aberto
            var quieto = Criar("FNQuieto", "--teste-quieto");
            escuta = Criar("FNEscuta", "--teste-escuta");
            Thread.Sleep(2000);
            var culpados = new List<string>();
            void Anotar(string nome) => culpados.Add(nome);
            Reversivel.PrendeuEntrada += Anotar;
            var feitos = Reversivel.Congelar(new[] { Achar(quieto), Achar(escuta) });
            Reversivel.PrendeuEntrada -= Anotar;
            Conferir($"acusou só o que escuta ({string.Join(", ", culpados)})", culpados.SequenceEqual(new[] { "FNEscuta" }));
            Conferir($"congelou 1 programa ({feitos})", feitos == 1);
            Conferir("o quieto está parado", Suspenso(quieto));
            Conferir("o que escuta continua rodando", !Suspenso(escuta));
            var depois = Medir();
            Conferir($"teclado livre depois de congelar ({depois.Ms} ms)", !depois.Presa);
            Reversivel.Descongelar();
            Conferir("descongelou o quieto", !Suspenso(quieto));

            var config = new Config();
            config.EscutamTeclado.Add("FNEscuta");
            var lista = new[] { Achar(quieto), Achar(escuta) }.ToList();
            var sobrou = Protecao.Candidatos(lista, config, new HashSet<int>()).Select(p => p.Nome).ToList();
            Conferir($"da próxima vez nem tenta ({string.Join(", ", sobrou)})", !sobrou.Contains("FNEscuta"));
        }
        finally
        {
            Reversivel.Descongelar();
            foreach (var p in criados)
                try { if (!p.HasExited) p.Kill(); }
                catch (InvalidOperationException) { }
        }

        saida.AppendLine($"falhas: {falhas}");
        File.WriteAllText(Path.Combine(pasta, "gancho.txt"), saida.ToString());
        return falhas == 0 ? 0 : 1;
    }

    private delegate IntPtr Gancho(int codigo, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential)]
    private struct Mensagem { public IntPtr Janela; public uint Numero; public IntPtr W, L; public uint Hora; public int X, Y; }

    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int tipo, Gancho gancho, IntPtr modulo, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr gancho);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr gancho, int codigo, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Mensagem mensagem, IntPtr janela, uint de, uint ate, uint tirar);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjects(uint quantos, IntPtr alcas, bool todos, uint ms, uint mascara);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? nome);
}
#endif
