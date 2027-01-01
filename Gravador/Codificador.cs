using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

// Um pedaço de vídeo ou de som já comprimido. Tempo e duração em 100 ns desde o começo da gravação.
internal sealed class Pacote
{
    public bool Video;
    public int Faixa;          // trilha de som: 0 = tudo junto; as outras são um programa ou o microfone
    public bool Chave;
    public long Tempo;
    public byte[] Dados = Array.Empty<byte>();
}

// H.264 feito pelo codificador da própria placa de vídeo (AMD, NVIDIA ou Intel).
internal sealed class CodificadorDeVideo : IDisposable
{
    public byte[]? Sps { get; private set; }
    public byte[]? Pps { get; private set; }
    public string Nome { get; private set; } = "";
    public long Enviados { get; private set; }
    public long Produzidos => Interlocked.Read(ref produzidos);
    public Exception? Falha { get; private set; }

    private readonly IMFTransform transformacao;
    private readonly IMFDXGIDeviceManager gerente;
    private readonly IMFMediaEventGenerator eventos;
    private readonly Thread linha;
    private readonly Action<Pacote> entregar;
    private ICodecAPI? ajustes;
    private readonly uint esforco;
    private readonly int entreChaves;
    private readonly AutoResetEvent chegouPedido = new(false);
    private long produzidos;
    private int pedidos;
    private volatile bool fechando;

    // esforco: 0 = o mais leve para a placa, 100 = a melhor compressão. Em 33 a placa AMD faz o dobro de
    // quadros que em 66 com a mesma nitidez (medido: diferença de 0,2 dB), então sobra mais para o jogo.
    public CodificadorDeVideo(ID3D11Device aparelho, int largura, int altura, int fps, int bitrate, Action<Pacote> entregar, int esforco = 33,
        int segundosEntreChaves = 1)
    {
        this.entregar = entregar;
        entreChaves = fps * segundosEntreChaves;
        this.esforco = (uint)esforco;
        gerente = MediaFactory.MFCreateDXGIDeviceManager();
        gerente.ResetDevice(aparelho).CheckError();

        var saida = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.H264 };
        using var lista = MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder,
            (uint)(EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter), null, saida);

        var erros = new List<string>();
        foreach (var ativador in lista)
        {
            IMFTransform? candidato = null;
            try
            {
                candidato = ativador.ActivateObject<IMFTransform>();
                Preparar(candidato, largura, altura, fps, bitrate);
                transformacao = candidato;
                Nome = ativador.GetString(TransformAttributeKeys.MftFriendlyNameAttribute);
                break;
            }
            catch (Exception e) when (e is SharpGenException or COMException or InvalidCastException)
            {
                erros.Add(e.Message);
                candidato?.Dispose();
            }
        }
        if (transformacao is null)
            throw new InvalidOperationException(T("Sua placa de vídeo não tem um codificador H.264 disponível. ") + string.Join(" | ", erros));

        eventos = transformacao.QueryInterface<IMFMediaEventGenerator>();
        linha = new Thread(Escutar) { IsBackground = true, Name = "Codificador", Priority = ThreadPriority.AboveNormal };
        linha.Start();
        transformacao.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
        transformacao.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
    }

    private void Preparar(IMFTransform mft, int largura, int altura, int fps, int bitrate)
    {
        using (var atributos = mft.Attributes) atributos.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u);
        mft.ProcessMessage(TMessageType.MessageSetD3DManager, unchecked((nuint)(nint)gerente.NativePointer));

        ajustes = Marshal.GetObjectForIUnknown(mft.NativePointer) as ICodecAPI;
        Ajustar(Codec.ControleDeTaxa, 1u);                       // variável com teto
        Ajustar(Codec.TaxaMedia, (uint)bitrate);
        Ajustar(Codec.TaxaMaxima, (uint)Math.Max(bitrate, Math.Min(OpcoesGravador.TetoBits, bitrate * 3L / 2)));   // picos até 144 Mbps
        Ajustar(Codec.IntervaloChave, (uint)entreChaves);        // gravando: um quadro-chave por segundo
        Ajustar(Codec.QuadrosB, 0u);
        Ajustar(Codec.QualidadeVelocidade, esforco);
        // Sem o modo "baixo atraso": nele a placa só pede o quadro seguinte depois de devolver o anterior,
        // e a 80 fps em 1080p isso perde quadros.

        var tamanho = ((ulong)largura << 32) | (uint)altura;
        var taxa = ((ulong)fps << 32) | 1u;

        using var saida = MediaFactory.MFCreateMediaType();
        saida.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        saida.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        saida.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
        saida.Set(MediaTypeAttributeKeys.FrameSize, tamanho);
        saida.Set(MediaTypeAttributeKeys.FrameRate, taxa);
        saida.Set(MediaTypeAttributeKeys.PixelAspectRatio, (1UL << 32) | 1u);
        saida.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);         // progressivo
        saida.Set(MediaTypeAttributeKeys.Mpeg2Profile, 100u);        // High
        mft.SetOutputType(0, saida, 0);

        using var entrada = MediaFactory.MFCreateMediaType();
        entrada.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        entrada.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
        entrada.Set(MediaTypeAttributeKeys.FrameSize, tamanho);
        entrada.Set(MediaTypeAttributeKeys.FrameRate, taxa);
        entrada.Set(MediaTypeAttributeKeys.PixelAspectRatio, (1UL << 32) | 1u);
        entrada.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
        mft.SetInputType(0, entrada, 0);
    }

    // Nem todo codificador aceita todos os ajustes; o que recusar fica no padrão dele.
    private void Ajustar(Guid qual, object valor) => ajustes?.SetValue(ref qual, ref valor);

    public void PedirQuadroChave() => Ajustar(Codec.ForcarQuadroChave, 1u);

    private bool esvaziado;

    // Entrega tudo o que ainda está dentro do codificador. Depois disso ele não aceita mais quadros.
    public void Esvaziar()
    {
        if (esvaziado) return;
        esvaziado = true;
        transformacao.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero);
        transformacao.ProcessMessage(TMessageType.MessageCommandDrain, UIntPtr.Zero);
        linha.Join(5000);
    }

    // Espera o codificador pedir o próximo quadro; ele costuma demorar só alguns milissegundos.
    public bool Esperar(int milissegundos)
    {
        if (Volatile.Read(ref pedidos) > 0) return true;
        chegouPedido.WaitOne(milissegundos);
        return Volatile.Read(ref pedidos) > 0;
    }

    public void Enviar(ID3D11Texture2D textura, long tempo, long duracao)
    {
        using var memoria = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, textura, 0, false);
        using var amostra = MediaFactory.MFCreateSample();
        amostra.AddBuffer(memoria);
        amostra.SampleTime = tempo;
        amostra.SampleDuration = duracao;
        Interlocked.Decrement(ref pedidos);
        transformacao.ProcessInput(0, amostra, 0);
        Enviados++;
    }

    private void Escutar()
    {
        try
        {
            while (true)
            {
                using var evento = eventos.GetEvent(0);
                switch (evento.EventType)
                {
                    case MediaEventTypes.TransformNeedInput:
                        Interlocked.Increment(ref pedidos);
                        chegouPedido.Set();
                        break;
                    case MediaEventTypes.TransformHaveOutput:
                        Receber();
                        break;
                    case MediaEventTypes.TransformDrainComplete:
                        return;
                }
            }
        }
        catch (Exception e) when (e is SharpGenException or COMException)
        {
            if (!fechando) Falha = e;
        }
    }

    private void Receber()
    {
        var saida = new OutputDataBuffer { StreamID = 0 };
        var resultado = transformacao.ProcessOutput(ProcessOutputFlags.None, 1, ref saida, out _);
        if (resultado == Vortice.MediaFoundation.ResultCode.TransformStreamChange)
        {
            using var novo = transformacao.GetOutputAvailableType(0, 0);
            transformacao.SetOutputType(0, novo, 0);
            return;
        }
        resultado.CheckError();

        using var amostra = saida.Sample;
        saida.Events?.Dispose();
        if (amostra is null) return;
        Interlocked.Increment(ref produzidos);

        byte[] bruto;
        using (var memoria = amostra.ConvertToContiguousBuffer())
        {
            memoria.Lock(out var ponteiro, out _, out var tamanho);
            bruto = new byte[tamanho];
            Marshal.Copy(ponteiro, bruto, 0, tamanho);
            memoria.Unlock();
        }

        var dados = ParaMp4(bruto, out var chave);
        if (Sps is null || Pps is null) LerCabecalho();
        if (dados.Length > 0) entregar(new Pacote { Video = true, Chave = chave, Tempo = amostra.SampleTime, Dados = dados });
    }

    // Alguns codificadores não repetem o cabeçalho dentro do vídeo; ele fica na descrição da saída.
    private void LerCabecalho()
    {
        try
        {
            using var tipo = transformacao.GetOutputCurrentType(0);
            ParaMp4(tipo.GetBlob(MediaTypeAttributeKeys.MpegSequenceHeader), out _);
        }
        catch (SharpGenException)
        {
            // sem cabeçalho aqui: vem junto do primeiro quadro-chave
        }
    }

    // O codificador entrega no formato de transmissão (00 00 01 antes de cada bloco); o MP4 usa o tamanho.
    private byte[] ParaMp4(byte[] bruto, out bool chave)
    {
        chave = false;
        var saida = new MemoryStream(bruto.Length + 16);
        var inicio = Marca(bruto, 0);
        while (inicio >= 0)
        {
            var comeco = inicio + 3;
            var proximo = Marca(bruto, comeco);
            var fim = proximo < 0 ? bruto.Length : proximo;
            while (fim > comeco && bruto[fim - 1] == 0) fim--;
            var tamanho = fim - comeco;
            if (tamanho > 0)
            {
                switch (bruto[comeco] & 0x1F)
                {
                    case 7: Sps = bruto.AsSpan(comeco, tamanho).ToArray(); break;
                    case 8: Pps = bruto.AsSpan(comeco, tamanho).ToArray(); break;
                    case 9: break;                       // separador: o MP4 não precisa
                    default:
                        if ((bruto[comeco] & 0x1F) == 5) chave = true;
                        saida.WriteByte((byte)(tamanho >> 24));
                        saida.WriteByte((byte)(tamanho >> 16));
                        saida.WriteByte((byte)(tamanho >> 8));
                        saida.WriteByte((byte)tamanho);
                        saida.Write(bruto, comeco, tamanho);
                        break;
                }
            }
            inicio = proximo;
        }
        return saida.ToArray();
    }

    private static int Marca(byte[] dados, int desde)
    {
        var achou = dados.AsSpan(desde).IndexOf(new byte[] { 0, 0, 1 }.AsSpan());
        return achou < 0 ? -1 : desde + achou;
    }

    public void Dispose()
    {
        fechando = true;
        try
        {
            Esvaziar();
            using var desligar = transformacao.QueryInterfaceOrNull<IMFShutdown>();
            desligar?.Shutdown();
            linha.Join(500);
        }
        catch (SharpGenException e)
        {
            Registro.Anotar("Fechar o codificador: " + e.Message);
        }
        eventos.Dispose();
        transformacao.Dispose();
        gerente.Dispose();
    }

    private static class Codec
    {
        public static readonly Guid ControleDeTaxa = new("1c0608e9-370c-4710-8a58-cb6181c42423");
        public static readonly Guid TaxaMedia = new("f7222374-2144-4815-b550-a37f8e12ee52");
        public static readonly Guid TaxaMaxima = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465");
        public static readonly Guid IntervaloChave = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
        public static readonly Guid QuadrosB = new("8d390aac-dc5c-4200-b57f-814d04babab2");
        public static readonly Guid QualidadeVelocidade = new("98332df8-03cd-476b-89fa-3f9e442dec9f");
        public static readonly Guid ForcarQuadroChave = new("398c1b98-8353-475a-9ef2-8f265d260345");
    }

    [ComImport, Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICodecAPI
    {
        [PreserveSig] int IsSupported(ref Guid qual);
        [PreserveSig] int IsModifiable(ref Guid qual);
        [PreserveSig] int GetParameterRange(ref Guid qual, IntPtr minimo, IntPtr maximo, IntPtr passo);
        [PreserveSig] int GetParameterValues(ref Guid qual, IntPtr valores, IntPtr quantos);
        [PreserveSig] int GetDefaultValue(ref Guid qual, IntPtr valor);
        [PreserveSig] int GetValue(ref Guid qual, IntPtr valor);
        [PreserveSig] int SetValue(ref Guid qual, [MarshalAs(UnmanagedType.Struct)] ref object valor);
    }
}

// AAC (192 kbps na gravação), 48 kHz estéreo, pelo codificador que já vem no Windows.
internal sealed class CodificadorDeSom : IDisposable
{
    private readonly IMFTransform transformacao;
    private readonly int tamanhoSaida;
    private long entrados;
    private readonly Action<Pacote> entregar;

    private readonly int faixa;

    // comecaEm: a posição (em amostras) em que esta trilha entra na gravação
    public CodificadorDeSom(Action<Pacote> entregar, int faixa = 0, long comecaEm = 0, int bitsPorSegundo = OpcoesGravador.SomBitsPorSegundo)
    {
        this.entregar = entregar;
        this.faixa = faixa;
        entrados = comecaEm;
        var pcm = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Audio, GuidSubtype = AudioFormatGuids.Pcm };
        var aac = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Audio, GuidSubtype = AudioFormatGuids.Aac };
        using var lista = MediaFactory.MFTEnumEx(TransformCategoryGuids.AudioEncoder,
            (uint)(EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagSortandfilter), pcm, aac);
        foreach (var ativador in lista)
        {
            transformacao = ativador.ActivateObject<IMFTransform>();
            break;
        }
        if (transformacao is null) throw new InvalidOperationException(T("Este Windows não tem o codificador de som AAC."));

        using var entrada = Tipo(AudioFormatGuids.Pcm);
        entrada.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 4u);
        entrada.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, 192000u);
        using var saida = Tipo(AudioFormatGuids.Aac);
        saida.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(bitsPorSegundo / 8));     // 96, 128, 160 ou 192 kbps
        saida.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
        saida.Set(MediaTypeAttributeKeys.AacAudioProfileLevelIndication, 0x29u);
        transformacao.SetInputType(0, entrada, 0);
        transformacao.SetOutputType(0, saida, 0);
        tamanhoSaida = Math.Max(8192, transformacao.GetOutputStreamInfo(0).Size);
        transformacao.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
    }

    private static IMFMediaType Tipo(Guid formato)
    {
        var tipo = MediaFactory.MFCreateMediaType();
        tipo.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        tipo.Set(MediaTypeAttributeKeys.Subtype, formato);
        tipo.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)Misturador.Taxa);
        tipo.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u);
        tipo.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
        return tipo;
    }

    public void Codificar(short[] amostras)
    {
        if (amostras.Length == 0) return;
        var bytes = amostras.Length * 2;
        using var memoria = MediaFactory.MFCreateMemoryBuffer(bytes);
        memoria.Lock(out var ponteiro, out _, out _);
        Marshal.Copy(amostras, 0, ponteiro, amostras.Length);
        memoria.Unlock();
        memoria.CurrentLength = bytes;

        using var amostra = MediaFactory.MFCreateSample();
        amostra.AddBuffer(memoria);
        var quadros = amostras.Length / 2;
        amostra.SampleTime = entrados * Relogio.Segundo / Misturador.Taxa;
        amostra.SampleDuration = (long)quadros * Relogio.Segundo / Misturador.Taxa;
        entrados += quadros;
        transformacao.ProcessInput(0, amostra, 0);

        while (true)
        {
            using var destino = MediaFactory.MFCreateSample();
            using var espaco = MediaFactory.MFCreateMemoryBuffer(tamanhoSaida);
            destino.AddBuffer(espaco);
            var saida = new OutputDataBuffer { StreamID = 0, Sample = destino };
            var resultado = transformacao.ProcessOutput(ProcessOutputFlags.None, 1, ref saida, out _);
            saida.Events?.Dispose();
            if (resultado == Vortice.MediaFoundation.ResultCode.TransformNeedMoreInput) break;
            resultado.CheckError();

            using var junto = destino.ConvertToContiguousBuffer();
            junto.Lock(out var origem, out _, out var tamanho);
            var dados = new byte[tamanho];
            Marshal.Copy(origem, dados, 0, tamanho);
            junto.Unlock();
            if (tamanho > 0) entregar(new Pacote { Video = false, Faixa = faixa, Chave = true, Tempo = destino.SampleTime, Dados = dados });
        }
    }

    public void Dispose() => transformacao.Dispose();
}
