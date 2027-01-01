using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace FreeNorth.Interface;

// Toca o vídeo pela placa de vídeo, numa área própria dentro da janela: reduz a imagem sem serrilhar
// e entrega os quadros no compasso do monitor.
public sealed class TelaDeVideo : HwndHost
{
    private readonly string caminho;
    private IntPtr alca;
    private ID3D11Device? aparelho;
    private IMFDXGIDeviceManager? gerente;
    private IMFMediaEngine? motor;
    private MediaEngineNotifyDelegate? ouvinte;    // guardado: o Windows chama de volta por ele

    public event Action? Clicou, ClicouDuas, Terminou, Falhou, Buscou;

    // De onde começar, em segundos (usado ao passar para a tela cheia e voltar).
    public double ComecarEm { get; set; }

    public TelaDeVideo(string caminho) => this.caminho = caminho;

    public double Duracao => motor is { } m && double.IsFinite(m.Duration) ? m.Duration : 0;

    public double Posicao
    {
        get => motor?.CurrentTime ?? ComecarEm;
        set
        {
            if (motor is null) ComecarEm = value;
            else motor.CurrentTime = value;
        }
    }

    public bool Tocando => motor is not null && !motor.IsPaused && !motor.IsEnded;

    private bool mudo;
    public bool Mudo
    {
        get => mudo;
        set
        {
            if (mudo == value) return;
            mudo = value;
            Calar();
        }
    }

    private void Calar()
    {
        if (motor is null) return;
#if AUTOTESTE
        motor.Muted = true;     // os testes não fazem barulho
#else
        motor.Muted = mudo;
#endif
    }

    public void Tocar() => motor?.Play();

    public void Pausar() => motor?.Pause();

    protected override HandleRef BuildWindowCore(HandleRef pai)
    {
        alca = CreateWindowEx(0, "STATIC", "", 0x40000000 /* filha */ | 0x10000000 /* visível */ | 0x100 /* avisa cliques */,
            0, 0, 16, 16, pai.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        try { Abrir(); }
        catch (Exception e) when (e is SharpGenException or COMException or InvalidOperationException)
        {
            Registro.Anotar("Tocar vídeo: " + e.Message);
            Dispatcher.BeginInvoke(() => Falhou?.Invoke());
        }
        return new HandleRef(this, alca);
    }

    private void Abrir()
    {
        MediaFactory.MFStartup(false).CheckError();
        D3D11.D3D11CreateDevice((IDXGIAdapter?)null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out ID3D11Device? novo).CheckError();
        aparelho = novo!;
        using (var protecao = aparelho.QueryInterface<ID3D11Multithread>()) protecao.SetMultithreadProtected(true);
        gerente = MediaFactory.MFCreateDXGIDeviceManager();
        gerente.ResetDevice(aparelho).CheckError();

        using var fabrica = new IMFMediaEngineClassFactory();
        using var atributos = MediaFactory.MFCreateAttributes(3);
        atributos.Set(MediaEngineAttributeKeys.DxgiManager.Guid, gerente);
        atributos.Set(MediaEngineAttributeKeys.PlaybackHwnd.Guid, (ulong)alca.ToInt64());
        atributos.Set(MediaEngineAttributeKeys.VideoOutputFormat.Guid, (uint)Format.B8G8R8A8_UNorm);
        ouvinte = Ouvir;
        motor = fabrica.CreateInstance(MediaEngineCreateFlags.None, atributos, ouvinte);
        motor.SetSource(new Uri(caminho).AbsoluteUri);
    }

    // Chega por outra linha de execução.
    private void Ouvir(MediaEngineEvent evento, UIntPtr primeiro, int segundo) => Dispatcher.BeginInvoke(() =>
    {
        if (motor is null) return;
        switch (evento)
        {
            case MediaEngineEvent.LoadedMetadata:
                EscolherSom();
                if (ComecarEm > 0) motor.CurrentTime = ComecarEm;
                Ajustar();
                Calar();
                motor.Play();
                break;
            case MediaEngineEvent.FirstFrameReady:
                Ajustar();
                break;
            case MediaEngineEvent.Seeked:
                Buscou?.Invoke();
                break;
            case MediaEngineEvent.Ended:
                Terminou?.Invoke();
                break;
            case MediaEngineEvent.Error:
                Registro.Anotar($"Tocar vídeo: erro {primeiro} 0x{segundo:X8}");
                Falhou?.Invoke();
                break;
        }
    });

    // Gravações com o som separado têm uma trilha por programa, e o Windows liga sozinho a ÚLTIMA do
    // arquivo (um programa só). A de tudo junto é a primeira: fica ligada só ela.
    private void EscolherSom()
    {
        if (motor is null) return;
        try
        {
            using var extra = motor.QueryInterface<IMFMediaEngineEx>();
            var sons = Enumerable.Range(0, (int)extra.NumberOfStreams).Where(i => EhSom(extra, i)).ToList();
#if AUTOTESTE
            SomDoWindows = sons.FindIndex(i => extra.GetStreamSelection(i));     // o que tocaria num player comum
#endif
            if (sons.Count < 2) return;
            foreach (var i in sons) extra.SetStreamSelection(i, i == sons[0]);
            extra.ApplyStreamSelections();
#if AUTOTESTE
            SomDoEditor = sons.FindIndex(i => extra.GetStreamSelection(i));
            SonsNoPlayer = sons.Count;
#endif
        }
        catch (SharpGenException e)
        {
            Registro.Anotar("Escolher o som do vídeo: " + e.Message);
        }
    }

    private static bool EhSom(IMFMediaEngineEx extra, int faixa)
    {
        try
        {
            extra.GetStreamAttribute(faixa, MediaTypeAttributeKeys.AudioNumChannels);
            return true;
        }
        catch (SharpGenException)
        {
            return false;     // é o vídeo: não tem canais de som
        }
    }

#if AUTOTESTE
    internal int SomDoWindows = -1, SomDoEditor = -1, SonsNoPlayer;
#endif

    // Redesenha ocupando a área toda (o vídeo mantém o formato, com preto nas sobras).
    private void Ajustar()
    {
        if (motor is null || !GetClientRect(alca, out var area) || area.Direita <= 0 || area.Baixo <= 0) return;
        try
        {
            var (largura, altura) = (motor.NativeVideoSize.Width, motor.NativeVideoSize.Height);
            if (largura <= 0 || altura <= 0) return;
            using var extra = motor.QueryInterface<IMFMediaEngineEx>();
            extra.UpdateVideoStream(null, new Vortice.RawRect(0, 0, area.Direita, area.Baixo), null);
        }
        catch (SharpGenException)
        {
            // ainda carregando: o próximo aviso redesenha
        }
    }

    protected override void OnWindowPositionChanged(Rect area)
    {
        base.OnWindowPositionChanged(area);
        Ajustar();
    }

    protected override IntPtr WndProc(IntPtr janela, int mensagem, IntPtr w, IntPtr l, ref bool tratada)
    {
        switch (mensagem)
        {
            case 0x0F:      // pintar: quem desenha é o vídeo
                ValidateRect(janela, IntPtr.Zero);
                Ajustar();
                tratada = true;
                break;
            case 0x14:      // apagar o fundo
                tratada = true;
                return new IntPtr(1);
            case 0x202:
                Clicou?.Invoke();
                tratada = true;
                break;
            case 0x203:
                ClicouDuas?.Invoke();
                tratada = true;
                break;
        }
        return base.WndProc(janela, mensagem, w, l, ref tratada);
    }

    protected override void DestroyWindowCore(HandleRef janela)
    {
        motor?.Shutdown();
        motor?.Dispose();
        motor = null;
        gerente?.Dispose();
        aparelho?.Dispose();
        DestroyWindow(janela.Handle);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Area { public int Esquerda, Topo, Direita, Baixo; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(int extra, string classe, string nome, int estilo, int x, int y, int largura, int altura, IntPtr pai, IntPtr menu, IntPtr modulo, IntPtr dados);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr janela);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr janela, out Area area);
    [DllImport("user32.dll")] private static extern bool ValidateRect(IntPtr janela, IntPtr area);
}
