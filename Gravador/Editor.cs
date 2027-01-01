using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace FreeNorth.Gravacao;

public enum Compactacao { Nao, Leve, Media, Forte }

// Início e fim em segundos. Mudas: índices das trilhas de som que não entram na cópia.
public sealed record PedidoDeEdicao(double Inicio, double Fim, IReadOnlyCollection<int> Mudas, Compactacao Compactar);

public sealed record DadosDoVideo(double Segundos, long Bytes, int Altura, IReadOnlyList<(int Indice, string Nome)> Trilhas, bool Separado);

// Faz uma cópia editada de um vídeo: corta, tira o som de programas e/ou compacta.
// O original nunca é mexido. O que não muda é copiado byte a byte, sem perder qualidade.
public static class Editor
{
    private const int AtrasoDoAac = 2112;       // amostras que o codificador AAC acrescenta no começo

    public static DadosDoVideo Examinar(string caminho)
    {
        var video = LeitorMp4.Abrir(caminho);
        var sons = video.Sons;
        var separado = sons.Count > 1;
        var trilhas = separado
            ? sons.Select((s, i) => (i, s.Nome)).Skip(1).ToList()
            : sons.Select((s, i) => (i, "Som do vídeo")).ToList();
        return new DadosDoVideo(video.Duracao / (double)Relogio.Segundo, new FileInfo(caminho).Length, video.Video.Altura, trilhas, separado);
    }

    // Quanto a cópia deve ocupar, para a pessoa escolher antes de salvar.
    public static long Estimar(DadosDoVideo dados, PedidoDeEdicao edicao)
    {
        var parte = Math.Clamp((edicao.Fim - edicao.Inicio) / Math.Max(0.1, dados.Segundos), 0, 1);
        var fator = edicao.Compactar switch { Compactacao.Leve => 0.55, Compactacao.Media => 0.33, Compactacao.Forte => 0.18, _ => 1.0 };
        return (long)(dados.Bytes * parte * fator);
    }

    public static Task<string> Salvar(string origem, PedidoDeEdicao edicao, Action<double> progresso, CancellationToken cancelar)
    {
        var resultado = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        // linha própria em apartamento livre, que é o que o áudio e o vídeo do Windows pedem
        var linha = new Thread(() =>
        {
            try { resultado.SetResult(Processar(origem, edicao, progresso, cancelar)); }
            catch (OperationCanceledException) { resultado.SetCanceled(); }
            catch (Exception e) { resultado.SetException(e); }
        }) { IsBackground = true, Name = "Editar vídeo", Priority = ThreadPriority.BelowNormal };
        linha.Start();
        return resultado.Task;
    }

    private static string NomeLivre(string origem, Compactacao compactar)
    {
        var pasta = Path.GetDirectoryName(origem)!;
        var base_ = Path.GetFileNameWithoutExtension(origem) + (compactar == Compactacao.Nao ? " (editado)" : " (compactado)");
        var caminho = Path.Combine(pasta, base_ + ".mp4");
        for (var i = 2; File.Exists(caminho) || File.Exists(caminho + ".parcial"); i++) caminho = Path.Combine(pasta, $"{base_} {i}.mp4");
        return caminho;
    }

    // Cópias que ficaram pela metade se o PC desligou no meio. Uma ainda em uso não deixa apagar.
    private static void LimparSobras(string pasta)
    {
        foreach (var sobra in Directory.GetFiles(pasta, "*.parcial"))
        {
            var nome = Path.GetFileName(sobra);
            if (!nome.Contains(" (editado)") && !nome.Contains(" (compactado)") || File.Exists(sobra[..^".parcial".Length] + ".indice")) continue;
            try { File.Delete(sobra); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class Item
    {
        public AmostraMp4 Amostra;
        public bool Video;
        public int Faixa = -1;                  // trilha copiada para a saída
        public DecodificadorDeSom? Misturar;    // ou decodificada para a mistura
    }

    private static string Processar(string origem, PedidoDeEdicao edicao, Action<double> progresso, CancellationToken cancelar)
    {
        MediaFactory.MFStartup(false).CheckError();
        var lido = LeitorMp4.Abrir(origem);
        var inicioPedido = (long)(edicao.Inicio * Relogio.Segundo);
        var fim = Math.Min(lido.Duracao, (long)(edicao.Fim * Relogio.Segundo));

        // sem recomprimir, o vídeo só pode começar num quadro-chave (há um por segundo)
        var quadros = lido.Video.Amostras;
        var comeco = quadros.Where(q => q.Chave && q.Tempo <= inicioPedido + Relogio.Segundo / 100).Select(q => q.Tempo).DefaultIfEmpty(0).Max();
        bool Dentro(AmostraMp4 a) => a.Tempo >= comeco && a.Tempo < fim;
        if (!quadros.Any(Dentro)) throw new InvalidDataException("O trecho escolhido está vazio.");

        // qual som vai para a saída
        var sons = lido.Sons;
        var mudas = edicao.Mudas.Where(m => m >= 0 && m < sons.Count).ToHashSet();
        var copiar = new List<TrilhaMp4>();           // copiadas, na ordem: a primeira é a que toca
        var misturar = new List<TrilhaMp4>();
        if (mudas.Count == 0) copiar.AddRange(sons);
        else if (sons.Count > 1)
        {
            misturar.AddRange(sons.Where((_, i) => i > 0 && !mudas.Contains(i)));
            copiar.AddRange(misturar);                // continuam separadas para editar de novo
        }

        LimparSobras(Path.GetDirectoryName(origem)!);
        var destino = NomeLivre(origem, edicao.Compactar);
        var nomes = new List<string>();
        if (misturar.Count > 0) nomes.Add(Sons.Principal);
        nomes.AddRange(copiar.Select(t => t.Nome));

        var formato = new FormatoDoVideo
        {
            Largura = lido.Video.Largura, Altura = lido.Video.Altura,
            Fps = (int)Math.Clamp(Math.Round(quadros.Count / Math.Max(0.1, lido.Duracao / (double)Relogio.Segundo)), 24, 144),
            Sps = lido.Video.Sps, Pps = lido.Video.Pps, Som = nomes.Count > 0,
            NomeDaFaixa = n => nomes[n],
        };

        var trava = new object();
        var escritor = new EscritorMp4(destino, formato, false);
        void Escrever(bool video, long tempo, bool chave, byte[] dados, int faixa)
        {
            lock (trava) escritor.Escrever(video, tempo, chave, dados, faixa);
        }

        var decodificadores = new List<DecodificadorDeSom>();
        CodificadorDeSom? codificador = null;
        Compactador? compactador = null;
        var pronto = false;
        try
        {
            var mistura = new Misturador();
            if (misturar.Count > 0) codificador = new CodificadorDeSom(p => Escrever(false, p.Tempo, true, p.Dados, 0));

            var itens = new List<Item>();
            var primeiraCopia = misturar.Count > 0 ? 1 : 0;
            for (var i = 0; i < copiar.Count; i++)
                itens.AddRange(copiar[i].Amostras.Where(Dentro).Select(a => new Item { Amostra = a, Faixa = primeiraCopia + i }));
            foreach (var trilha in misturar)
            {
                var decodificador = new DecodificadorDeSom();
                decodificadores.Add(decodificador);
                itens.AddRange(trilha.Amostras.Where(Dentro).Select(a => new Item { Amostra = a, Misturar = decodificador }));
            }

            if (edicao.Compactar == Compactacao.Nao) itens.AddRange(quadros.Where(Dentro).Select(a => new Item { Amostra = a, Video = true }));
            else compactador = new Compactador(origem, lido, edicao.Compactar, comeco, fim, formato, p => Escrever(true, p.Tempo, p.Chave, p.Dados, 0));

            using var arquivo = new FileStream(origem, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            byte[] Ler(AmostraMp4 a)
            {
                var dados = new byte[a.Tamanho];
                arquivo.Position = a.Posicao;
                arquivo.ReadExactly(dados);
                return dados;
            }

            var total = (double)Math.Max(1, fim - comeco);
            var ultimoAviso = 0.0;
            void Avancar(long ate)
            {
                cancelar.ThrowIfCancellationRequested();
                var feito = Math.Clamp(ate / total, 0, 1);
                if (feito - ultimoAviso < 0.005) return;
                progresso(ultimoAviso = feito);
            }

            long Posicao(long tempo) => tempo * Misturador.Taxa / Relogio.Segundo;
            foreach (var item in itens.OrderBy(i => i.Amostra.Tempo))
            {
                var tempo = item.Amostra.Tempo - comeco;
                compactador?.Avancar(tempo, cancelar);
                if (item.Video) Escrever(true, tempo, item.Amostra.Chave, Ler(item.Amostra), 0);
                else if (item.Misturar is null) Escrever(false, tempo, true, Ler(item.Amostra), item.Faixa);
                else
                {
                    item.Misturar.Decodificar(Ler(item.Amostra), tempo, (quando, amostras) =>
                        mistura.Somar(Posicao(quando) - AtrasoDoAac, amostras, amostras.Length / 2));
                    codificador!.Codificar(mistura.Retirar(Posicao(tempo) - Misturador.Taxa / 2));
                }
                Avancar(tempo);
            }
            if (compactador is not null)
            {
                for (var t = 0L; t < fim - comeco; t += Relogio.Segundo / 2)     // o que faltar do vídeo
                {
                    compactador.Avancar(t, cancelar);
                    Avancar(t);
                }
                compactador.Terminar(cancelar);
            }
            if (codificador is not null)
                for (var ate = mistura.Entregue + Misturador.Taxa; mistura.Entregue < Posicao(fim - comeco); ate += Misturador.Taxa)
                    codificador.Codificar(mistura.Retirar(Math.Min(ate, Posicao(fim - comeco))));

            lock (trava)
            {
                if (!escritor.Fechar()) throw new InvalidDataException("Não sobrou nada para salvar.");
            }
            pronto = true;
            progresso(1);
            return destino;
        }
        finally
        {
            compactador?.Dispose();
            codificador?.Dispose();
            foreach (var d in decodificadores) d.Dispose();
            if (!pronto) lock (trava) escritor.Abandonar();
        }
    }

    // Decodifica o vídeo original e o comprime de novo, menor, na própria placa de vídeo.
    private sealed class Compactador : IDisposable
    {
        private readonly ID3D11Device aparelho;
        private readonly IMFDXGIDeviceManager gerente;
        private readonly IMFSourceReader leitor;
        private readonly CodificadorDeVideo codificador;
        private readonly ID3D11Texture2D[] texturas = new ID3D11Texture2D[12];
        private readonly FormatoDoVideo formato;
        private readonly long comeco, fim, periodo;
        private long ultimo = -1;
        private bool acabou;

        public Compactador(string origem, LeitorMp4 lido, Compactacao nivel, long comeco, long fim, FormatoDoVideo formato, Action<Pacote> entregar)
        {
            (this.comeco, this.fim, this.formato) = (comeco, fim, formato);
            var video = lido.Video;
            var altura = nivel switch
            {
                Compactacao.Forte => Math.Min(720, video.Altura),
                Compactacao.Media => Math.Min(1080, video.Altura),
                _ => video.Altura,
            };
            var largura = (video.Largura * altura / video.Altura + 1) & ~1;
            var segundos = Math.Max(0.1, lido.Duracao / (double)Relogio.Segundo);
            var original = video.Amostras.Sum(a => (long)a.Tamanho) * 8 / segundos;
            var fator = nivel switch { Compactacao.Leve => 0.55, Compactacao.Media => 0.33, _ => 0.18 };
            var bitrate = (int)Math.Clamp(original * fator, 1_200_000, OpcoesGravador.TetoBits);
            periodo = Relogio.Segundo / formato.Fps;
            (formato.Largura, formato.Altura) = (largura, altura);

            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out ID3D11Device? criado).CheckError();
            aparelho = criado!;
            using (var protecao = aparelho.QueryInterface<ID3D11Multithread>()) protecao.SetMultithreadProtected(true);
            gerente = MediaFactory.MFCreateDXGIDeviceManager();
            gerente.ResetDevice(aparelho).CheckError();

            using (var atributos = MediaFactory.MFCreateAttributes(2))
            {
                atributos.Set(SourceReaderAttributeKeys.D3DManager, gerente);
                atributos.Set(SourceReaderAttributeKeys.EnableAdvancedVideoProcessing, 1u);
                leitor = MediaFactory.MFCreateSourceReaderFromURL(origem, atributos);
            }
            leitor.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            leitor.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            using (var tipo = MediaFactory.MFCreateMediaType())
            {
                tipo.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                tipo.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                tipo.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)largura << 32) | (uint)altura);
                leitor.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, tipo);
            }
            if (comeco > 0) leitor.SetCurrentPosition(comeco);

            codificador = new CodificadorDeVideo(aparelho, largura, altura, formato.Fps, bitrate, entregar);
            var descricao = new Texture2DDescription
            {
                Width = (uint)largura, Height = (uint)altura, MipLevels = 1, ArraySize = 1, Format = Vortice.DXGI.Format.NV12,
                SampleDescription = new Vortice.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
            };
            for (var i = 0; i < texturas.Length; i++) texturas[i] = aparelho.CreateTexture2D(descricao);
        }

        // Comprime os quadros até este ponto (tempo contado a partir do corte).
        public void Avancar(long ate, CancellationToken cancelar)
        {
            while (!acabou && ultimo < ate)
            {
                cancelar.ThrowIfCancellationRequested();
                using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out var tempo);
                if ((avisos & SourceReaderFlag.EndOfStream) != 0 || tempo >= fim)
                {
                    acabou = true;
                    return;
                }
                if (amostra is null || tempo < comeco) continue;
                Comprimir(amostra, tempo - comeco, cancelar);
                ultimo = tempo - comeco;
            }
        }

        private void Comprimir(IMFSample amostra, long tempo, CancellationToken cancelar)
        {
            while (codificador.Enviados - codificador.Produzidos >= texturas.Length - 2 || !codificador.Esperar(20))
            {
                cancelar.ThrowIfCancellationRequested();
                if (codificador.Falha is { } falha) throw new InvalidOperationException("O codificador de vídeo parou.", falha);
                Thread.Sleep(1);
            }
            var destino = texturas[codificador.Enviados % texturas.Length];
            using (var memoria = amostra.GetBufferByIndex(0))
            using (var superficie = memoria.QueryInterface<IMFDXGIBuffer>())
            using (var origem = new ID3D11Texture2D(superficie.GetResource(typeof(ID3D11Texture2D).GUID)))
                aparelho.ImmediateContext.CopySubresourceRegion(destino, 0, 0, 0, 0, origem, (uint)superficie.SubresourceIndex,
                    new Vortice.Mathematics.Box(0, 0, 0, formato.Largura, formato.Altura, 1));
            codificador.Enviar(destino, tempo, periodo);
        }

        public void Terminar(CancellationToken cancelar)
        {
            var limite = Relogio.Agora() + 5 * Relogio.Segundo;
            while (codificador.Produzidos < codificador.Enviados && Relogio.Agora() < limite)
            {
                cancelar.ThrowIfCancellationRequested();
                Thread.Sleep(5);
            }
            formato.Sps = codificador.Sps ?? throw new InvalidOperationException("O codificador não entregou o vídeo.");
            formato.Pps = codificador.Pps!;
        }

        public void Dispose()
        {
            codificador.Dispose();
            foreach (var textura in texturas) textura?.Dispose();
            leitor.Dispose();
            gerente.Dispose();
            aparelho.Dispose();
        }
    }
}

// AAC de volta para amostras, pelo decodificador que já vem no Windows.
internal sealed class DecodificadorDeSom : IDisposable
{
    private readonly IMFTransform transformacao;
    private readonly int tamanhoSaida;

    public DecodificadorDeSom()
    {
        var aac = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Audio, GuidSubtype = AudioFormatGuids.Aac };
        var pcm = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Audio, GuidSubtype = AudioFormatGuids.Pcm };
        using var lista = MediaFactory.MFTEnumEx(TransformCategoryGuids.AudioDecoder,
            (uint)(EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagSortandfilter), aac, pcm);
        foreach (var ativador in lista)
        {
            transformacao = ativador.ActivateObject<IMFTransform>();
            break;
        }
        if (transformacao is null) throw new InvalidOperationException("Este Windows não tem o decodificador de som AAC.");

        using (var entrada = MediaFactory.MFCreateMediaType())
        {
            entrada.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            entrada.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
            entrada.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)Misturador.Taxa);
            entrada.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u);
            entrada.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
            entrada.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
            // o resto do cabeçalho HEAAC mais o AudioSpecificConfig (AAC-LC, 48 kHz, estéreo)
            entrada.SetBlob(MediaTypeAttributeKeys.UserData, new byte[] { 0, 0, 0x29, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x11, 0x90 });
            transformacao.SetInputType(0, entrada, 0);
        }
        for (var i = 0; ; i++)
        {
            using var tipo = transformacao.GetOutputAvailableType(0, i);
            if (tipo.GetGUID(MediaTypeAttributeKeys.Subtype) != AudioFormatGuids.Pcm) continue;
            transformacao.SetOutputType(0, tipo, 0);
            break;
        }
        tamanhoSaida = Math.Max(16384, transformacao.GetOutputStreamInfo(0).Size);
        transformacao.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
    }

    // entregar: tempo (100 ns) e amostras estéreo em ponto flutuante
    public void Decodificar(byte[] dados, long tempo, Action<long, float[]> entregar)
    {
        using var memoria = MediaFactory.MFCreateMemoryBuffer(dados.Length);
        memoria.Lock(out var ponteiro, out _, out _);
        Marshal.Copy(dados, 0, ponteiro, dados.Length);
        memoria.Unlock();
        memoria.CurrentLength = dados.Length;

        using var amostra = MediaFactory.MFCreateSample();
        amostra.AddBuffer(memoria);
        amostra.SampleTime = tempo;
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
            var inteiros = new short[tamanho / 2];
            Marshal.Copy(origem, inteiros, 0, inteiros.Length);
            junto.Unlock();
            var flutuantes = new float[inteiros.Length];
            for (var i = 0; i < inteiros.Length; i++) flutuantes[i] = inteiros[i] / 32768f;
            if (flutuantes.Length > 0) entregar(destino.SampleTime, flutuantes);
        }
    }

    public void Dispose() => transformacao.Dispose();
}
