using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace FreeNorth.Gravacao;

public sealed record Video(string Caminho, string Nome, DateTime Quando, long Bytes, TimeSpan Duracao, bool Clipe);

// Os vídeos da pasta escolhida, para a aba Gravador listar.
public static class Videos
{
    public static List<Video> Listar(string pasta, int maximo)
    {
        try
        {
            if (!Directory.Exists(pasta)) return new List<Video>();
            return new DirectoryInfo(pasta).GetFiles("*.mp4")
                .OrderByDescending(f => f.LastWriteTime)
                .Take(maximo)
                .Select(De)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Nucleo.Registro.Anotar("Listar vídeos: " + e.Message);
            return new List<Video>();
        }
    }

    public static Video Um(string caminho) => De(new FileInfo(caminho));

    private static Video De(FileInfo f) => new(f.FullName, Path.GetFileNameWithoutExtension(f.Name), f.LastWriteTime, f.Length,
        DuracaoGuardada(f), Nucleo.Idioma.Variantes("Clipe ").Any(inicio => f.Name.StartsWith(inicio, StringComparison.OrdinalIgnoreCase)));

    // A aba redesenha a lista a cada opção mudada: o que já foi lido de um arquivo que não mudou fica guardado.
    private static (string, long, long) Chave(FileInfo f) => (f.FullName, f.LastWriteTimeUtc.Ticks, f.Length);
    private static readonly ConcurrentDictionary<(string, long, long), TimeSpan> duracoes = new();

    private static TimeSpan DuracaoGuardada(FileInfo f)
    {
        var chave = Chave(f);
        if (duracoes.TryGetValue(chave, out var guardada)) return guardada;
        var lida = Duracao(f.FullName);
        if (lida > TimeSpan.Zero) duracoes[chave] = lida;
        return lida;
    }

    // Lê só os cabeçalhos do MP4 até achar a duração.
    private static TimeSpan Duracao(string caminho)
    {
        try
        {
            using var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 256);
            var cabeca = new byte[16];
            long onde = 0;
            while (onde + 8 <= arquivo.Length)
            {
                arquivo.Position = onde;
                arquivo.ReadExactly(cabeca, 0, 8);
                long tamanho = Numero(cabeca, 0, 4), pulo = 8;
                var tipo = System.Text.Encoding.ASCII.GetString(cabeca, 4, 4);
                if (tamanho == 1)
                {
                    arquivo.ReadExactly(cabeca, 0, 8);
                    (tamanho, pulo) = (Numero(cabeca, 0, 8), 16);
                }
                if (tipo == "moov") { onde += pulo; continue; }     // entra na caixa
                if (tipo == "mvhd")
                {
                    var dados = new byte[20];
                    arquivo.ReadExactly(dados, 0, 20);
                    var escala = Numero(dados, 12, 4);
                    return dados[0] == 0 && escala > 0 ? TimeSpan.FromSeconds((double)Numero(dados, 16, 4) / escala) : TimeSpan.Zero;
                }
                if (tamanho < 8) break;
                onde += tamanho;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // arquivo em uso ou incompleto: fica sem duração
        }
        return TimeSpan.Zero;
    }

    private static long Numero(byte[] dados, int desde, int quantos)
    {
        long valor = 0;
        for (var i = 0; i < quantos; i++) valor = (valor << 8) | dados[desde + i];
        return valor;
    }

    // A miniatura que o próprio Windows faz. Uma linha só, em prioridade baixa, atende um pedido de cada vez
    // (antes eram 24 de uma vez a cada redesenho da aba, e a tela engasgava).
    private static readonly ConcurrentDictionary<(string, long, long), Task<BitmapSource?>> miniaturas = new();
    private static readonly BlockingCollection<Action> pedidos = new();
    private static Thread? atendente;

    public static Task<BitmapSource?> Miniatura(string caminho)
    {
        var info = new FileInfo(caminho);
        if (!info.Exists) return Task.FromResult<BitmapSource?>(null);
        var chave = Chave(info);
        if (miniaturas.TryGetValue(chave, out var pronta)) return pronta;
        if (miniaturas.Count > 60) miniaturas.Clear();

        var resultado = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        miniaturas[chave] = resultado.Task;
        lock (pedidos)
        {
            if (atendente is null)
            {
                atendente = new Thread(() => { foreach (var pedido in pedidos.GetConsumingEnumerable()) pedido(); })
                {
                    IsBackground = true, Name = "Miniaturas dos vídeos", Priority = ThreadPriority.BelowNormal,
                };
                atendente.SetApartmentState(ApartmentState.STA);
                atendente.Start();
            }
        }
        pedidos.Add(() =>
        {
            var imagem = Extrair(caminho);
            // falhou (arquivo ainda sendo escrito, por exemplo): tenta de novo na próxima vez
            if (imagem is null) miniaturas.TryRemove(chave, out _);
            resultado.SetResult(imagem);
        });
        return resultado.Task;
    }

    private static BitmapSource? Extrair(string caminho)
    {
        try
        {
            var id = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(caminho, IntPtr.Zero, ref id, out var item);
            try
            {
                if (item.GetImage(new Tamanho { Largura = 384, Altura = 216 }, 0, out var figura) != 0) return null;
                try
                {
                    var imagem = Imaging.CreateBitmapSourceFromHBitmap(figura, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    imagem.Freeze();
                    return imagem;
                }
                finally { DeleteObject(figura); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch (Exception e)
        {
            Nucleo.Registro.Anotar($"Miniatura de {Path.GetFileName(caminho)}: {e.Message}");
            return null;
        }
    }

    // Vai para a Lixeira, de onde dá para recuperar. Quando não cabe nela (vídeo enorme, pendrive, pasta de
    // rede), o Windows pergunta antes de apagar de vez. false = não deu para excluir.
    public static bool Excluir(string caminho)
    {
        var operacao = new Operacao
        {
            // sem o "não perguntar" (0x10): com ele o Windows apaga de vez calado
            Funcao = 3 /* apagar */, De = caminho + "\0\0",
            Opcoes = 0x40 /* lixeira */ | 0x4000 /* avisar se for apagar de vez */ | 0x400 | 0x4,
        };
        var certo = SHFileOperation(ref operacao) == 0 && !File.Exists(caminho);
        return certo || operacao.Abortada != 0;      // a pessoa disse "não": o vídeo fica e não há o que avisar
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Tamanho { public int Largura, Altura; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Tamanho tamanho, int opcoes, out IntPtr figura);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Operacao
    {
        public IntPtr Janela;
        public uint Funcao;
        public string De;
        public string? Para;
        public ushort Opcoes;
        public int Abortada;
        public IntPtr Nomes;
        public string? Titulo;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string caminho, IntPtr contexto, ref Guid iid, out IShellItemImageFactory item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")] private static extern int SHFileOperation(ref Operacao operacao);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr objeto);
}
