using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace FreeNorth.Gravacao;

// A ponte com o áudio do Windows (WASAPI). Só o que o gravador usa.
internal static class AudioWindows
{
    public const uint Loopback = 0x00020000, ComEvento = 0x00040000, Converter = 0x80000000, BoaConversao = 0x08000000;

    public static IMMDeviceEnumerator Enumerador() => (IMMDeviceEnumerator)new EnumeradorDeAudio();

    public static IAudioClient Cliente(IMMDevice dispositivo)
    {
        var id = typeof(IAudioClient).GUID;
        dispositivo.Activate(ref id, 23 /* todos os contextos */, IntPtr.Zero, out var objeto);
        return (IAudioClient)objeto;
    }

    // Microfones ligados agora, para a pessoa escolher.
    public static List<(string Id, string Nome)> Microfones()
    {
        var lista = new List<(string, string)>();
        try
        {
            Enumerador().EnumAudioEndpoints(1 /* captura */, 1 /* ativos */, out var colecao);
            colecao.GetCount(out var quantos);
            for (var i = 0; i < quantos; i++)
            {
                colecao.Item(i, out var dispositivo);
                dispositivo.GetId(out var id);
                lista.Add((id, Nome(dispositivo) ?? "Microfone " + (i + 1)));
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Nucleo.Registro.Anotar("Microfones: " + e.Message);
        }
        return lista;
    }

    private static string? Nome(IMMDevice dispositivo)
    {
        dispositivo.OpenPropertyStore(0, out var propriedades);
        var chave = new PropertyKey { Formato = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Numero = 14 };
        propriedades.GetValue(ref chave, out var valor);
        try
        {
            return valor.Tipo == 31 /* texto */ ? Marshal.PtrToStringUni(valor.Ponteiro) : null;
        }
        finally
        {
            PropVariantClear(ref valor);
        }
    }

    // Só o som de um programa (e dos que ele abriu). Existe a partir do Windows 10 2004.
    public static IAudioClient ClienteDoProcesso(int pid)
    {
        var parametros = Marshal.AllocHGlobal(12);
        var variante = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.WriteInt32(parametros, 0, 1);        // ativação por processo
            Marshal.WriteInt32(parametros, 4, pid);
            Marshal.WriteInt32(parametros, 8, 0);        // incluir a família do processo
            for (var i = 0; i < 24; i += 8) Marshal.WriteInt64(variante, i, 0);
            Marshal.WriteInt16(variante, 0, 65);         // VT_BLOB
            Marshal.WriteInt32(variante, 8, 12);
            Marshal.WriteIntPtr(variante, 16, parametros);

            using var pronto = new ManualResetEventSlim();
            var aviso = new Aviso(pronto);
            var id = typeof(IAudioClient).GUID;
            ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref id, variante, aviso, out var operacao);
            if (!pronto.Wait(3000)) throw new TimeoutException("O Windows não respondeu ao abrir o som do jogo.");
            operacao.GetActivateResult(out var erro, out var objeto);
            Marshal.ThrowExceptionForHR(erro);
            return (IAudioClient)objeto;
        }
        finally
        {
            Marshal.FreeHGlobal(parametros);
            Marshal.FreeHGlobal(variante);
        }
    }

    private sealed class Aviso : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        private readonly ManualResetEventSlim pronto;
        public Aviso(ManualResetEventSlim pronto) => this.pronto = pronto;
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operacao) => pronto.Set();
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string caminho, ref Guid iid,
        IntPtr parametros, IActivateAudioInterfaceCompletionHandler aviso, out IActivateAudioInterfaceAsyncOperation operacao);

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant valor);
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal struct FormatoDeOnda
{
    public ushort Tipo, Canais;
    public uint Taxa, BytesPorSegundo;
    public ushort Bloco, Bits, Extra;

    public static FormatoDeOnda Flutuante48k => new() { Tipo = 3, Canais = 2, Taxa = 48000, BytesPorSegundo = 384000, Bloco = 8, Bits = 32 };
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey { public Guid Formato; public int Numero; }

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant { public ushort Tipo, R1, R2, R3; public IntPtr Ponteiro, Outro; }

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class EnumeradorDeAudio { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int fluxo, int estados, out IMMDeviceCollection colecao);
    void GetDefaultAudioEndpoint(int fluxo, int papel, out IMMDevice dispositivo);
    void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice dispositivo);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    void GetCount(out int quantos);
    void Item(int indice, out IMMDevice dispositivo);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    void Activate(ref Guid iid, int contexto, IntPtr parametros, [MarshalAs(UnmanagedType.IUnknown)] out object objeto);
    void OpenPropertyStore(int acesso, out IPropertyStore propriedades);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(out int quantos);
    void GetAt(int indice, out PropertyKey chave);
    void GetValue(ref PropertyKey chave, out PropVariant valor);
}

[ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    void Initialize(int modo, uint opcoes, long duracao, long periodo, ref FormatoDeOnda formato, IntPtr sessao);
    void GetBufferSize(out uint quadros);
    void GetStreamLatency(out long atraso);
    void GetCurrentPadding(out uint quadros);
    void IsFormatSupported(int modo, ref FormatoDeOnda formato, out IntPtr proximo);
    void GetMixFormat(out IntPtr formato);
    void GetDevicePeriod(out long padrao, out long minimo);
    void Start();
    void Stop();
    void Reset();
    void SetEventHandle(IntPtr evento);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object servico);
}

[ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    void GetBuffer(out IntPtr dados, out uint quadros, out uint avisos, out ulong posicaoDoAparelho, out ulong relogio);
    void ReleaseBuffer(uint quadros);
    void GetNextPacketSize(out uint quadros);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceCompletionHandler
{
    void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operacao);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceAsyncOperation
{
    void GetActivateResult(out int erro, [MarshalAs(UnmanagedType.IUnknown)] out object objeto);
}

[ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAgileObject { }
