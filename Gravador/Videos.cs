using System;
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
        Duracao(f.FullName), Nucleo.Idioma.Variantes("Clipe ").Any(inicio => f.Name.StartsWith(inicio, StringComparison.OrdinalIgnoreCase)));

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

    // A miniatura que o próprio Windows faz. Roda fora da tela para não travar a aba.
    public static Task<BitmapSource?> Miniatura(string caminho)
    {
        var resultado = new TaskCompletionSource<BitmapSource?>();
        var linha = new Thread(() =>
        {
            try
            {
                var id = typeof(IShellItemImageFactory).GUID;
                SHCreateItemFromParsingName(caminho, IntPtr.Zero, ref id, out var item);
                if (item.GetImage(new Tamanho { Largura = 384, Altura = 216 }, 0, out var figura) != 0)
                {
                    resultado.SetResult(null);
                    return;
                }
                try
                {
                    var imagem = Imaging.CreateBitmapSourceFromHBitmap(figura, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    imagem.Freeze();
                    resultado.SetResult(imagem);
                }
                finally { DeleteObject(figura); }
            }
            catch (Exception e) when (e is COMException or IOException or ArgumentException)
            {
                resultado.SetResult(null);
            }
        }) { IsBackground = true };
        linha.SetApartmentState(ApartmentState.STA);
        linha.Start();
        return resultado.Task;
    }

    // Vai para a Lixeira, de onde dá para recuperar.
    public static bool Excluir(string caminho)
    {
        var operacao = new Operacao
        {
            Funcao = 3 /* apagar */, De = caminho + "\0\0", Opcoes = 0x40 /* lixeira */ | 0x10 /* sem perguntar */ | 0x400 | 0x4,
        };
        return SHFileOperation(ref operacao) == 0 && !File.Exists(caminho);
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
