using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using static FreeNorth.Nucleo.Idioma;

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

    // Quem está com o som aberto num aparelho (fora os avisos do próprio Windows).
    public static List<int> PidsComSom(IMMDevice aparelho)
    {
        var pids = new List<int>();
        var tipo = typeof(IAudioSessionManager2).GUID;
        aparelho.Activate(ref tipo, 23, IntPtr.Zero, out var objeto);
        ((IAudioSessionManager2)objeto).GetSessionEnumerator(out var sessoes);
        sessoes.GetCount(out var quantas);
        for (var i = 0; i < quantas; i++)
        {
            sessoes.GetSession(i, out var sessao);
            if (sessao is IAudioSessionControl2 detalhe && detalhe.GetProcessId(out var pid) >= 0 && pid > 4) pids.Add((int)pid);
        }
        return pids;
    }

    // Os microfones que a tecla de mutar alcança: o escolhido, ou os padrão do Windows (jogo e chamada).
    public static List<string> MicrofonesDaTecla(string escolhido)
    {
        var ids = new List<string>();
        if (escolhido.Length > 0) ids.Add(escolhido);
        else
        {
            foreach (var papel in new[] { 0 /* geral */, 2 /* chamada */ })
            {
                try
                {
                    Enumerador().GetDefaultAudioEndpoint(1 /* entrada */, papel, out var dispositivo);
                    dispositivo.GetId(out var id);
                    if (!ids.Contains(id)) ids.Add(id);
                }
                catch (Exception e) when (e is COMException or InvalidCastException)
                {
                    // sem microfone neste papel
                }
            }
        }
        return ids;
    }

    public static bool? EstaMudo(string id) => NoVolume(id, volume =>
    {
        volume.GetMute(out var mudo);
        return mudo;
    });

    public static bool Mutar(string id, bool mudo) => NoVolume(id, volume =>
    {
        var nenhum = Guid.Empty;
        volume.SetMute(mudo, ref nenhum);
        return true;
    }) == true;

    private static bool? NoVolume(string id, Func<IAudioEndpointVolume, bool> acao)
    {
        try
        {
            Enumerador().GetDevice(id, out var dispositivo);
            var tipo = typeof(IAudioEndpointVolume).GUID;
            dispositivo.Activate(ref tipo, 23, IntPtr.Zero, out var objeto);
            return acao((IAudioEndpointVolume)objeto);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or System.IO.FileNotFoundException)
        {
            Nucleo.Registro.Anotar("Microfone: " + e.Message);
            return null;
        }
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
                lista.Add((id, Nome(dispositivo) ?? T("Microfone ") + (i + 1)));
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
            if (!pronto.Wait(3000)) throw new TimeoutException(T("O Windows não respondeu ao abrir o som do jogo."));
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

// As sessões de som: cada programa que abriu o som tem uma. Os métodos não usados mantêm a ordem.
[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    void GetAudioSessionControl(IntPtr id, uint opcoes, out IntPtr controle);
    void GetSimpleAudioVolume(IntPtr id, uint opcoes, out IntPtr volume);
    void GetSessionEnumerator(out IAudioSessionEnumerator sessoes);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    void GetCount(out int quantas);
    void GetSession(int indice, [MarshalAs(UnmanagedType.IUnknown)] out object sessao);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    void GetState(out int estado);
    void GetDisplayName(out IntPtr nome);
    void SetDisplayName(IntPtr nome, IntPtr quem);
    void GetIconPath(out IntPtr icone);
    void SetIconPath(IntPtr icone, IntPtr quem);
    void GetGroupingParam(out Guid grupo);
    void SetGroupingParam(IntPtr grupo, IntPtr quem);
    void RegisterAudioSessionNotification(IntPtr aviso);
    void UnregisterAudioSessionNotification(IntPtr aviso);
    void GetSessionIdentifier(out IntPtr id);
    void GetSessionInstanceIdentifier(out IntPtr id);
    [PreserveSig] int GetProcessId(out uint pid);
}

// Só SetMute e GetMute são usados; os outros estão aqui para manter a ordem que o Windows espera.
[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    void RegisterControlChangeNotify(IntPtr aviso);
    void UnregisterControlChangeNotify(IntPtr aviso);
    void GetChannelCount(out uint quantos);
    void SetMasterVolumeLevel(float nivel, ref Guid quem);
    void SetMasterVolumeLevelScalar(float nivel, ref Guid quem);
    void GetMasterVolumeLevel(out float nivel);
    void GetMasterVolumeLevelScalar(out float nivel);
    void SetChannelVolumeLevel(uint canal, float nivel, ref Guid quem);
    void SetChannelVolumeLevelScalar(uint canal, float nivel, ref Guid quem);
    void GetChannelVolumeLevel(uint canal, out float nivel);
    void GetChannelVolumeLevelScalar(uint canal, out float nivel);
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mudo, ref Guid quem);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mudo);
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
