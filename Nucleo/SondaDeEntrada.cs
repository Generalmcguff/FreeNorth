using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace FreeNorth.Nucleo;

// Um programa que "escuta" o teclado ou o mouse (um hook do Windows) e fica congelado atrasa cada tecla do PC,
// porque o Windows espera a resposta dele. A sonda manda um toque que não faz nada e mede quanto demora.
internal static class SondaDeEntrada
{
    private const int LimiteMs = 120;              // o normal é menos de 5 ms; um programa parado passa de 200
    private const ushort TeclaSemUso = 0xE8;       // código que o Windows não usa: nenhum programa reage
    private static readonly UIntPtr Marca = 0x464E5348;

    // true = o teclado ou o mouse estão presos. Sem como medir, responde false.
    public static bool Presa()
    {
        using var pronta = new ManualResetEventSlim();
        using var passouTecla = new ManualResetEventSlim();
        using var passouMouse = new ManualResetEventSlim();
        uint idDaLinha = 0;
        var ganchos = false;

        // Cada medida instala os seus ganchos: o Windows descarta em silêncio um gancho que demorou.
        var linha = new Thread(() =>
        {
            // o último gancho instalado é o primeiro a ser chamado: o tempo de CallNextHookEx é o dos outros
            Gancho teclado = (codigo, w, l) =>
            {
                var resposta = CallNextHookEx(IntPtr.Zero, codigo, w, l);
                if (codigo >= 0 && Marshal.PtrToStructure<TeclaDoGancho>(l).Extra == Marca) passouTecla.Set();
                return resposta;
            };
            Gancho mouse = (codigo, w, l) =>
            {
                var resposta = CallNextHookEx(IntPtr.Zero, codigo, w, l);
                if (codigo >= 0 && Marshal.PtrToStructure<MouseDoGancho>(l).Extra == Marca) passouMouse.Set();
                return resposta;
            };
            var modulo = GetModuleHandle(null);
            var deTeclado = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, teclado, modulo, 0);
            var deMouse = SetWindowsHookEx(14 /* WH_MOUSE_LL */, mouse, modulo, 0);
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);     // cria a fila de mensagens antes de alguém mandar sair
            idDaLinha = GetCurrentThreadId();
            ganchos = deTeclado != IntPtr.Zero && deMouse != IntPtr.Zero;
            pronta.Set();
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            if (deTeclado != IntPtr.Zero) UnhookWindowsHookEx(deTeclado);
            if (deMouse != IntPtr.Zero) UnhookWindowsHookEx(deMouse);
            GC.KeepAlive(teclado);
            GC.KeepAlive(mouse);
        })
        { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Sonda de entrada" };
        linha.Start();

        try
        {
            if (!pronta.Wait(2000) || !ganchos) return false;
            var toques = new[]
            {
                // só o "soltar" de uma tecla sem uso, e o mouse um ponto para lá e de volta
                // (um movimento de zero o Windows joga fora antes de chegar a qualquer hook)
                new Entrada { Tipo = 1, Dados = new Dados { Tecla = new EntradaTecla { Codigo = TeclaSemUso, Sinais = 2, Extra = Marca } } },
                new Entrada { Tipo = 0, Dados = new Dados { Mouse = new EntradaMouse { X = 1, Sinais = 1, Extra = Marca } } },
                new Entrada { Tipo = 0, Dados = new Dados { Mouse = new EntradaMouse { X = -1, Sinais = 1, Extra = Marca } } },
            };
            var relogio = Stopwatch.StartNew();
            if (SendInput((uint)toques.Length, toques, Marshal.SizeOf<Entrada>()) != toques.Length) return false;
            var chegou = passouTecla.Wait(3000) && passouMouse.Wait(3000);
            return !chegou || relogio.ElapsedMilliseconds > LimiteMs;
        }
        finally
        {
            if (idDaLinha != 0) PostThreadMessage(idDaLinha, 0x12 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            linha.Join(3000);
        }
    }

    private delegate IntPtr Gancho(int codigo, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential)]
    private struct TeclaDoGancho { public uint Codigo, Varredura, Sinais, Hora; public UIntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseDoGancho { public int X, Y; public uint Dados, Sinais, Hora; public UIntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Entrada { public uint Tipo; public Dados Dados; }

    [StructLayout(LayoutKind.Explicit)]
    private struct Dados
    {
        [FieldOffset(0)] public EntradaMouse Mouse;
        [FieldOffset(0)] public EntradaTecla Tecla;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EntradaMouse { public int X, Y; public uint Dados, Sinais, Hora; public UIntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct EntradaTecla { public ushort Codigo, Varredura; public uint Sinais, Hora; public UIntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mensagem { public IntPtr Janela; public uint Numero; public IntPtr W, L; public uint Hora; public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int tipo, Gancho gancho, IntPtr modulo, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr gancho);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr gancho, int codigo, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint SendInput(uint quantos, Entrada[] entradas, int tamanho);
    [DllImport("user32.dll")] private static extern int GetMessage(out Mensagem mensagem, IntPtr janela, uint de, uint ate);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Mensagem mensagem, IntPtr janela, uint de, uint ate, uint tirar);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint mensagem, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? nome);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
