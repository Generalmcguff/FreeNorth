using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace FreeNorth.Nucleo;

public enum EstadoFps { Parado, Medindo, SemPermissao, Falhou }

// Conta os quadros que os programas mandam para a tela, pelos eventos que o próprio Windows
// publica (ETW). Nada é injetado no jogo e a memória dele não é lida.
public sealed class MedidorFps : IDisposable
{
    private const string Sessao = "FreeNorth-FPS";
    private const int TamanhoPropriedades = 120;

    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");       // DirectX 10, 11 e 12
    private static readonly Guid Direct3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid Nucleo = new("802EC45A-1E99-4B83-9920-87C98277BA9D");     // reserva: Vulkan e OpenGL

    private sealed class Contagem
    {
        public int Quadros;
        public long Primeiro, Ultimo;
    }

    private readonly object trava = new();
    private Dictionary<(int Pid, long Cadeia, bool Reserva), Contagem> contagens = new();
    private ulong sessao, leitura;
    private IntPtr arquivo, nome;
    private Thread? linha;
    private RegistroEvento? retorno;
    private double? ultimoValor;
    private int vazias;

    public EstadoFps Estado { get; private set; }

    public EstadoFps Iniciar()
    {
        if (Estado == EstadoFps.Medindo) return Estado;

        var erro = Abrir();
        if (erro == 183 /* já existe: sobrou de uma queda */)
        {
            PararSessaoAntiga();
            erro = Abrir();
        }
        if (erro == 5 /* acesso negado */) return Estado = EstadoFps.SemPermissao;
        if (erro != 0)
        {
            Registro.Anotar("FPS: StartTrace " + erro);
            return Estado = EstadoFps.Falhou;
        }

        Ativar(Dxgi, 0x8000000000000002, 42, 55);
        Ativar(Direct3D9, 0x8000000000000002, 1);
        Ativar(Nucleo, 0x8000000, 184);

        retorno = AoReceber;
        nome = Marshal.StringToHGlobalUni(Sessao);
        arquivo = Zerado(448);                                                        // EVENT_TRACE_LOGFILEW
        Marshal.WriteIntPtr(arquivo, 8, nome);
        Marshal.WriteInt32(arquivo, 28, unchecked((int)0x10000100));                  // tempo real, EVENT_RECORD
        Marshal.WriteIntPtr(arquivo, 424, Marshal.GetFunctionPointerForDelegate(retorno));
        leitura = OpenTraceW(arquivo);
        if (leitura == ulong.MaxValue)
        {
            Registro.Anotar("FPS: OpenTrace " + Marshal.GetLastWin32Error());
            Parar();
            return Estado = EstadoFps.Falhou;
        }

        var alca = leitura;
        linha = new Thread(() => ProcessTrace(new[] { alca }, 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = "fps" };
        linha.Start();
        return Estado = EstadoFps.Medindo;
    }

    // Quadros por segundo dos programas passados, ou null quando não há leitura.
    public double? Ler(ICollection<int> pids)
    {
        if (Estado != EstadoFps.Medindo) return null;
        Dictionary<(int Pid, long Cadeia, bool Reserva), Contagem> atual;
        lock (trava)
        {
            atual = contagens;
            contagens = new();
        }

        double normal = 0, reserva = 0;
        foreach (var (chave, c) in atual)
        {
            if (!pids.Contains(chave.Pid) || c.Quadros < 2 || c.Ultimo <= c.Primeiro) continue;
            var valor = (c.Quadros - 1) * 1e7 / (c.Ultimo - c.Primeiro);
            if (chave.Reserva) reserva = Math.Max(reserva, valor);
            else normal = Math.Max(normal, valor);
        }

        var melhor = normal > 0 ? normal : reserva;
        if (melhor > 0)
        {
            vazias = 0;
            return ultimoValor = melhor;
        }
        // Os eventos chegam em lotes: uma leitura vazia isolada não significa jogo parado.
        return ++vazias < 3 ? ultimoValor : ultimoValor = null;
    }

    public void Parar()
    {
        PararSessaoAntiga();
        if (leitura != 0 && leitura != ulong.MaxValue) CloseTrace(leitura);
        var terminou = linha?.Join(2000) ?? true;
        linha = null;
        leitura = sessao = 0;
        if (terminou)
        {
            if (arquivo != IntPtr.Zero) Marshal.FreeHGlobal(arquivo);
            if (nome != IntPtr.Zero) Marshal.FreeHGlobal(nome);
        }
        arquivo = nome = IntPtr.Zero;
        ultimoValor = null;
        lock (trava) contagens = new();
        if (Estado == EstadoFps.Medindo) Estado = EstadoFps.Parado;
    }

    public void Dispose() => Parar();

#if AUTOTESTE
    // Só para o teste: quem está desenhando agora, e a quantos quadros por segundo.
    internal List<(int Pid, bool Reserva, double Fps)> Todos()
    {
        lock (trava)
            return contagens.Where(c => c.Value.Quadros > 1 && c.Value.Ultimo > c.Value.Primeiro)
                .Select(c => (c.Key.Pid, c.Key.Reserva, (c.Value.Quadros - 1) * 1e7 / (c.Value.Ultimo - c.Value.Primeiro)))
                .ToList();
    }
#endif

    // A sessão de eventos sobrevive ao programa; numa queda ela precisa ser fechada depois.
    public static void PararSessaoAntiga()
    {
        var propriedades = NovasPropriedades();
        ControlTraceW(0, Sessao, propriedades, 1 /* STOP */);
        Marshal.FreeHGlobal(propriedades);
    }

    private void AoReceber(IntPtr evento)
    {
        var provedor = Marshal.ReadInt32(evento, 24);
        var reserva = provedor == unchecked((int)0x802EC45A);
        var pid = Marshal.ReadInt32(evento, 12);
        long cadeia = 0;

        var id = (ushort)Marshal.ReadInt16(evento, 40);
        if (!reserva && id is 42 or 1)
        {
            var curto = (Marshal.ReadInt16(evento, 4) & 0x20) != 0;          // programa de 32 bits
            var ponteiro = curto ? 4 : 8;
            var tamanho = (ushort)Marshal.ReadInt16(evento, 86);
            var dados = Marshal.ReadIntPtr(evento, 96);
            if (tamanho >= ponteiro + 4)
            {
                cadeia = curto ? Marshal.ReadInt32(dados) : Marshal.ReadInt64(dados);
                if (id == 42 && (Marshal.ReadInt32(dados, ponteiro) & 1) != 0) return;   // só um teste, nada foi desenhado
            }
        }

        var instante = Marshal.ReadInt64(evento, 16);
        lock (trava)
        {
            if (!contagens.TryGetValue((pid, cadeia, reserva), out var c))
                contagens[(pid, cadeia, reserva)] = c = new Contagem { Primeiro = instante, Ultimo = instante };
            c.Quadros++;
            c.Primeiro = Math.Min(c.Primeiro, instante);
            c.Ultimo = Math.Max(c.Ultimo, instante);
        }
    }

    private int Abrir()
    {
        var propriedades = NovasPropriedades();
        var erro = StartTraceW(out sessao, Sessao, propriedades);
        Marshal.FreeHGlobal(propriedades);
        return erro;
    }

    private static IntPtr Zerado(int tamanho)
    {
        var p = Marshal.AllocHGlobal(tamanho);
        Marshal.Copy(new byte[tamanho], 0, p, tamanho);
        return p;
    }

    private static IntPtr NovasPropriedades()
    {
        var total = TamanhoPropriedades + (Sessao.Length + 1) * 2;
        var p = Zerado(total);                                   // EVENT_TRACE_PROPERTIES
        Marshal.WriteInt32(p, 0, total);
        Marshal.WriteInt32(p, 40, 1);                            // relógio de alta precisão
        Marshal.WriteInt32(p, 44, 0x00020000);                   // WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(p, 64, 0x00000100);                   // tempo real
        Marshal.WriteInt32(p, 68, 1);                            // entrega a cada 1 s
        Marshal.WriteInt32(p, 116, TamanhoPropriedades);
        return p;
    }

    // Liga um provedor pedindo só os eventos de "quadro entregue", para quase não pesar.
    private void Ativar(Guid provedor, ulong palavras, params ushort[] eventos)
    {
        var filtro = Zerado(4 + eventos.Length * 2);
        Marshal.WriteByte(filtro, 0, 1);
        Marshal.WriteInt16(filtro, 2, (short)eventos.Length);
        for (var i = 0; i < eventos.Length; i++) Marshal.WriteInt16(filtro, 4 + i * 2, (short)eventos[i]);

        var descricao = Zerado(16);
        Marshal.WriteInt64(descricao, 0, filtro.ToInt64());
        Marshal.WriteInt32(descricao, 8, 4 + eventos.Length * 2);
        Marshal.WriteInt32(descricao, 12, unchecked((int)0x80000200));    // filtro por id

        var parametros = Zerado(48);
        Marshal.WriteInt32(parametros, 0, 2);
        Marshal.WriteIntPtr(parametros, 32, descricao);
        Marshal.WriteInt32(parametros, 40, 1);

        var erro = EnableTraceEx2(sessao, ref provedor, 1, 5, palavras, 0, 0, parametros);
        if (erro != 0) Registro.Anotar($"FPS: provedor {provedor} erro {erro}");

        Marshal.FreeHGlobal(parametros);
        Marshal.FreeHGlobal(descricao);
        Marshal.FreeHGlobal(filtro);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void RegistroEvento(IntPtr evento);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int StartTraceW(out ulong alca, string nome, IntPtr propriedades);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int ControlTraceW(ulong alca, string nome, IntPtr propriedades, uint controle);
    [DllImport("advapi32.dll")]
    private static extern int EnableTraceEx2(ulong alca, ref Guid provedor, uint controle, byte nivel, ulong qualquer, ulong todas, uint prazo, IntPtr parametros);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern ulong OpenTraceW(IntPtr arquivo);
    [DllImport("advapi32.dll")]
    private static extern int ProcessTrace(ulong[] alcas, uint quantas, IntPtr inicio, IntPtr fim);
    [DllImport("advapi32.dll")]
    private static extern int CloseTrace(ulong alca);
}

// Para medir FPS sem abrir o programa como administrador, o usuário do Windows precisa estar no
// grupo "Usuários de log de desempenho". Só muda se a própria pessoa aceitar o pedido do Windows.
public static class PermissaoFps
{
    private const string Grupo = "S-1-5-32-559";

    public static bool NoGrupo
    {
        get
        {
            using var eu = WindowsIdentity.GetCurrent();
            return eu.Groups?.Any(g => g.Value == Grupo) == true || new WindowsPrincipal(eu).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static bool Pedir()
    {
        using var eu = WindowsIdentity.GetCurrent();
        var comando = $"try {{ Add-LocalGroupMember -SID {Grupo} -Member '{eu.User!.Value}' -ErrorAction Stop }} " +
                      "catch { if ($_.FullyQualifiedErrorId -notlike 'MemberExists*') { exit 1 } }";
        try
        {
            using var processo = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"{comando}\"")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            processo!.WaitForExit();
            return processo.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;       // o pedido foi recusado
        }
    }
}
