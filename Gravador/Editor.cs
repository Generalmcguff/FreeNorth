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

// Trechos: o que fica, em segundos e em ordem. Mudas: índices das trilhas de som que não entram na cópia.
public sealed record PedidoDeEdicao(IReadOnlyList<Trecho> Trechos, IReadOnlyCollection<int> Mudas, Compactacao Compactar);

// Chaves: os segundos em que dá para cortar (quadros-chave).
public sealed record DadosDoVideo(double Segundos, long Bytes, int Largura, int Altura, IReadOnlyList<(int Indice, string Nome)> Trilhas, bool Separado,
    IReadOnlyList<double> Chaves);

// Faz uma cópia editada de um vídeo: corta e apaga trechos, tira o som de programas e/ou compacta.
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
        var chaves = video.Video.Amostras.Where(a => a.Chave).Select(a => a.Tempo / (double)Relogio.Segundo).ToList();
        return new DadosDoVideo(video.Duracao / (double)Relogio.Segundo, new FileInfo(caminho).Length, video.Video.Largura, video.Video.Altura, trilhas, separado, chaves);
    }

    // Quanto a cópia deve ocupar, para a pessoa escolher antes de salvar.
    public static long Estimar(DadosDoVideo dados, PedidoDeEdicao edicao)
    {
        var parte = Math.Clamp(edicao.Trechos.Sum(t => t.Duracao) / Math.Max(0.1, dados.Segundos), 0, 1);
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

    // Um trecho que fica, em 100 ns: de onde vem e onde vai parar na cópia.
    private readonly record struct Parte(long De, long Ate, long Saida)
    {
        public long Duracao => Ate - De;
    }

    private sealed class Item
    {
        public AmostraMp4 Amostra;
        public long Saida;                      // quando toca na cópia
        public Parte Parte;
        public bool Video;
        public int Faixa = -1;                  // trilha copiada para a saída
        public DecodificadorDeSom? Misturar;    // ou decodificada para a mistura
    }

    private const long Fino = Relogio.Segundo / 1000;

    // Sem recomprimir, o vídeo só pode começar num quadro-chave: cada trecho recua até um.
    private static List<Parte> Partes(IReadOnlyList<AmostraMp4> quadros, IReadOnlyList<Trecho> trechos)
    {
        var intervalos = new List<(long De, long Ate)>();
        foreach (var trecho in trechos.OrderBy(t => t.Inicio))
        {
            var pedido = (long)(trecho.Inicio * Relogio.Segundo) + 10 * Fino;
            var de = quadros.Where(q => q.Chave && q.Tempo <= pedido).Select(q => q.Tempo).DefaultIfEmpty(0).Max();
            var ate = (long)Math.Round(trecho.Fim * Relogio.Segundo);
            if (intervalos.Count > 0 && de <= intervalos[^1].Ate) intervalos[^1] = (intervalos[^1].De, Math.Max(intervalos[^1].Ate, ate));
            else intervalos.Add((de, ate));
        }

        var partes = new List<Parte>();
        var saida = 0L;
        foreach (var (de, ate) in intervalos)
        {
            var ultimo = quadros.LastOrDefault(q => q.Tempo >= de && q.Tempo < ate - Fino);
            if (ultimo.Tamanho == 0) continue;
            var parte = new Parte(de, Math.Min(ate, ultimo.Tempo + ultimo.Duracao), saida);
            partes.Add(parte);
            saida += parte.Duracao;
        }
        return partes;
    }

    // Os quadros de som que entram em cada trecho. No arquivo eles tocam um atrás do outro (1024 amostras
    // cada), então a escolha é pela posição na cópia: o som nunca se afasta mais de meio quadro da imagem.
    private static IEnumerable<(AmostraMp4 Amostra, long Saida)> SomCopiado(TrilhaMp4 trilha, List<Parte> partes)
    {
        static long Duram(long quadros) => quadros * 1024 * Relogio.Segundo / Misturador.Taxa;
        var meio = Duram(1) / 2;
        var amostras = trilha.Amostras;
        long? primeiro = null;
        long feitos = 0;
        foreach (var parte in partes)
        {
            var alvo = primeiro is null ? parte.De : parte.De + (primeiro.Value + Duram(feitos) - parte.Saida);
            var i = 0;
            while (i < amostras.Count && amostras[i].Tempo < alvo - meio) i++;
            for (; i < amostras.Count && amostras[i].Tempo < parte.Ate + meio; i++)
            {
                var quando = primeiro is { } p ? p + Duram(feitos) : parte.Saida + Math.Max(0, amostras[i].Tempo - parte.De);
                if (quando >= parte.Saida + parte.Duracao - meio) break;
                primeiro ??= quando;
                feitos++;
                yield return (amostras[i], quando);
            }
        }
    }

    private static string Processar(string origem, PedidoDeEdicao edicao, Action<double> progresso, CancellationToken cancelar)
    {
        MediaFactory.MFStartup(false).CheckError();
        var lido = LeitorMp4.Abrir(origem);
        var quadros = lido.Video.Amostras;
        var partes = Partes(quadros, edicao.Trechos);
        if (partes.Count == 0) throw new InvalidDataException("O trecho escolhido está vazio.");
        var duracao = partes.Sum(p => p.Duracao);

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
                itens.AddRange(SomCopiado(copiar[i], partes).Select(a => new Item { Amostra = a.Amostra, Saida = a.Saida, Faixa = primeiraCopia + i }));
            foreach (var trilha in misturar)
            {
                var decodificador = new DecodificadorDeSom();
                decodificadores.Add(decodificador);
                var antes = 2 * 1024 * Relogio.Segundo / Misturador.Taxa;      // o decodificador precisa de um pouco antes do corte
                foreach (var parte in partes)
                    itens.AddRange(trilha.Amostras.Where(a => a.Tempo >= parte.De - antes && a.Tempo < parte.Ate)
                        .Select(a => new Item { Amostra = a, Saida = parte.Saida + a.Tempo - parte.De, Parte = parte, Misturar = decodificador }));
            }

            if (edicao.Compactar == Compactacao.Nao)
                foreach (var parte in partes)
                    itens.AddRange(quadros.Where(a => a.Tempo >= parte.De && a.Tempo < parte.Ate)
                        .Select(a => new Item { Amostra = a, Saida = parte.Saida + a.Tempo - parte.De, Video = true }));
            else compactador = new Compactador(origem, lido, edicao.Compactar, partes, formato, p => Escrever(true, p.Tempo, p.Chave, p.Dados, 0));

            using var arquivo = new FileStream(origem, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            byte[] Ler(AmostraMp4 a)
            {
                var dados = new byte[a.Tamanho];
                arquivo.Position = a.Posicao;
                arquivo.ReadExactly(dados);
                return dados;
            }

            var total = (double)Math.Max(1, duracao);
            var ultimoAviso = 0.0;
            void Avancar(long ate)
            {
                cancelar.ThrowIfCancellationRequested();
                var feito = Math.Clamp(ate / total, 0, 1);
                if (feito - ultimoAviso < 0.005) return;
                progresso(ultimoAviso = feito);
            }

            static long Posicao(long tempo) => tempo * Misturador.Taxa / Relogio.Segundo;
            foreach (var item in itens.OrderBy(i => i.Saida))
            {
                compactador?.Avancar(item.Saida, cancelar);
                if (item.Video) Escrever(true, item.Saida, item.Amostra.Chave, Ler(item.Amostra), 0);
                else if (item.Misturar is null) Escrever(false, item.Saida, true, Ler(item.Amostra), item.Faixa);
                else
                {
                    var parte = item.Parte;
                    item.Misturar.Decodificar(Ler(item.Amostra), item.Amostra.Tempo, (quando, amostras) =>
                    {
                        // só o que está dentro do trecho
                        var pulo = (int)Math.Max(0, Posicao(parte.De - quando));
                        var ate = (int)Math.Min(amostras.Length / 2, Posicao(parte.Ate - quando));
                        if (ate <= pulo) return;
                        var pedaco = amostras.AsSpan(pulo * 2, (ate - pulo) * 2).ToArray();
                        mistura.Somar(Posicao(parte.Saida + quando - parte.De) + pulo - AtrasoDoAac, pedaco, ate - pulo);
                    });
                    codificador!.Codificar(mistura.Retirar(Posicao(item.Saida) - Misturador.Taxa / 2));
                }
                Avancar(item.Saida);
            }
            if (compactador is not null)
            {
                for (var t = 0L; t < duracao; t += Relogio.Segundo / 2)     // o que faltar do vídeo
                {
                    compactador.Avancar(t, cancelar);
                    Avancar(t);
                }
                compactador.Avancar(duracao, cancelar);
                compactador.Terminar(cancelar);
            }
            if (codificador is not null)
                for (var ate = mistura.Entregue + Misturador.Taxa; mistura.Entregue < Posicao(duracao); ate += Misturador.Taxa)
                    codificador.Codificar(mistura.Retirar(Math.Min(ate, Posicao(duracao))));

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
        private readonly List<Parte> partes;
        private readonly long periodo;
        private long ultimo = -1;
        private int atual;
        private bool acabou;

        public Compactador(string origem, LeitorMp4 lido, Compactacao nivel, List<Parte> partes, FormatoDoVideo formato, Action<Pacote> entregar)
        {
            (this.partes, this.formato) = (partes, formato);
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
            if (partes[0].De > 0) leitor.SetCurrentPosition(partes[0].De);

            codificador = new CodificadorDeVideo(aparelho, largura, altura, formato.Fps, bitrate, entregar);
            var descricao = new Texture2DDescription
            {
                Width = (uint)largura, Height = (uint)altura, MipLevels = 1, ArraySize = 1, Format = Vortice.DXGI.Format.NV12,
                SampleDescription = new Vortice.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget,
            };
            for (var i = 0; i < texturas.Length; i++) texturas[i] = aparelho.CreateTexture2D(descricao);
        }

        // Comprime os quadros até este ponto (tempo da cópia).
        public void Avancar(long ate, CancellationToken cancelar)
        {
            while (!acabou && ultimo < ate)
            {
                cancelar.ThrowIfCancellationRequested();
                using var amostra = leitor.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var avisos, out var tempo);
                var parte = partes[atual];
                if ((avisos & SourceReaderFlag.EndOfStream) != 0 || tempo >= parte.Ate - Fino)
                {
                    if (++atual >= partes.Count) acabou = true;
                    else leitor.SetCurrentPosition(partes[atual].De);
                    continue;
                }
                if (amostra is null || tempo < parte.De - Fino) continue;
                var saida = parte.Saida + Math.Max(0, tempo - parte.De);
                Comprimir(amostra, saida, cancelar);
                ultimo = saida;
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
