using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using static FreeNorth.Nucleo.Idioma;

using FreeNorth.Nucleo;

namespace FreeNorth.Gravacao;

public enum FonteVideo { Jogo, Tela }
public enum OrigemSom { Jogo, Tudo, Nenhum }
public enum ModoClipes { Desligados, NoJogo, Sempre }
public enum Qualidade { Leve, Boa, Alta, Maxima, Extrema }

// Combinação de teclas no formato do RegisterHotKey do Windows.
public sealed class Atalho
{
    public uint Modificadores { get; set; }      // 1 Alt, 2 Ctrl, 4 Shift, 8 Windows
    public uint Tecla { get; set; }              // código virtual; 0 = nenhum

    public Atalho() { }
    public Atalho(uint modificadores, uint tecla) => (Modificadores, Tecla) = (modificadores, tecla);

    public override string ToString()
    {
        if (Tecla == 0) return T("Nenhum");
        var partes = new List<string>();
        if ((Modificadores & 2) != 0) partes.Add("Ctrl");
        if ((Modificadores & 1) != 0) partes.Add("Alt");
        if ((Modificadores & 4) != 0) partes.Add("Shift");
        if ((Modificadores & 8) != 0) partes.Add("Win");
        var tecla = System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)Tecla).ToString();
        if (tecla.Length == 2 && tecla[0] == 'D' && char.IsDigit(tecla[1])) tecla = tecla[1..];
        partes.Add(tecla);
        return string.Join(" + ", partes);
    }
}

public sealed class OpcoesGravador
{
    public static readonly int[] Minutos = { 1, 2, 5, 10, 15, 30, 60 };
    public static readonly int[] Taxas = { 30, 60, 72, 80, 120, 144 };
    public static readonly int[] Alturas = { 720, 1080, 1440 };
    public const int TetoBits = 144_000_000;            // o máximo que a gravação usa

    public ModoClipes Clipes { get; set; } = ModoClipes.Desligados;
    public int MinutosDoClipe { get; set; } = 1;
    public string Pasta { get; set; } = "";
    public FonteVideo Fonte { get; set; } = FonteVideo.Jogo;
    public string Tela { get; set; } = "";                // \\.\DISPLAY1; vazio = a principal
    public int Altura { get; set; } = 1080;
    public int Fps { get; set; } = 60;
    public Qualidade Qualidade { get; set; } = Qualidade.Boa;
    public OrigemSom Som { get; set; } = OrigemSom.Jogo;
    public bool Microfone { get; set; }
    public bool SepararSom { get; set; } = true;          // uma trilha por programa, para mutar depois
    public List<string> ProgramasMudos { get; set; } = new();   // programas que não entram nos vídeos (nome do .exe)
    public string MicrofoneId { get; set; } = "";         // vazio = o padrão do Windows
    public bool Cursor { get; set; } = true;
    public Atalho AtalhoGravar { get; set; } = new(3, 0x52);    // Ctrl + Alt + R
    public Atalho AtalhoClipe { get; set; } = new(3, 0x53);     // Ctrl + Alt + S
    public Atalho AtalhoPainel { get; set; } = new(3, 0x56);    // Ctrl + Alt + V
    public Atalho AtalhoMudo { get; set; } = new(3, 0x4D);      // Ctrl + Alt + M
    public bool MudoNoPc { get; set; } = true;                  // false = a tecla só tira a voz das gravações
    public OpcoesTeclas Teclado { get; set; } = new();          // o keypad no vídeo e na tela

    public const int SomBitsPorSegundo = 192_000;

    // O valor mais próximo dos que o gravador aceita (o arquivo de opções pode ter sido mexido à mão).
    [JsonIgnore] public int AlturaEfetiva => Altura <= 720 ? 720 : Altura <= 1080 ? 1080 : 1440;
    [JsonIgnore] public int FpsEfetivo => Math.Clamp(Fps, 24, 144);

    public static int Bitrate(int largura, int altura, int fps, Qualidade qualidade)
    {
        if (qualidade == Qualidade.Extrema) return TetoBits;
        double base1080p60 = qualidade switch
        {
            Qualidade.Leve => 8_000_000, Qualidade.Boa => 15_000_000, Qualidade.Alta => 25_000_000, _ => 40_000_000,
        };
        var escala = Math.Pow((double)largura * altura * fps / (1920.0 * 1080 * 60), 0.75);
        return (int)Math.Clamp(base1080p60 * escala, 2_000_000, TetoBits);
    }

    // Quanto o vídeo ocupa, para a tela explicar antes de a pessoa escolher.
    public double MegabytesPorMinuto() =>
        (Bitrate(AlturaEfetiva * 16 / 9, AlturaEfetiva, FpsEfetivo, Qualidade) + SomBitsPorSegundo) / 8.0 * 60 / 1048576;

    [JsonIgnore]
    public string PastaEfetiva => Pasta.Length > 0 ? Pasta : PastaPadrao();

    // Na pasta Vídeos; se o disco dela estiver apertado e houver outro bem mais livre, vai para o outro.
    public static string PastaPadrao()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        var padrao = Path.Combine(videos, "Free North");
        try
        {
            var atual = new DriveInfo(Path.GetPathRoot(videos)!);
            if (atual.AvailableFreeSpace > 50L << 30) return padrao;
            var outro = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .MaxBy(d => d.AvailableFreeSpace);
            if (outro is not null && outro.AvailableFreeSpace > atual.AvailableFreeSpace * 2)
                return Path.Combine(outro.RootDirectory.FullName, "Free North Videos");
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // sem ler os discos, fica a pasta Vídeos
        }
        return padrao;
    }
}

// O que o programa pede ao processo do gravador.
public sealed class Pedido
{
    public string Tipo { get; set; } = "";               // "ligar", "gravar", "parar", "clipe", "alvo", "mudo", "sons", "sair"
    public OpcoesGravador Opcoes { get; set; } = new();
    public bool Mudo { get; set; }                       // microfone mutado pela tecla
    public long Janela { get; set; }                     // janela do jogo; 0 = nenhum
    public int PidJogo { get; set; }
    public string Jogo { get; set; } = "";
    public bool Reserva { get; set; }                    // guardar os últimos minutos para clipes
    public Lingua Lingua { get; set; }                   // idioma dos avisos e do keypad
}

// O que o gravador responde.
public sealed class Resposta
{
    public string Tipo { get; set; } = "";               // "estado", "salvo", "erro"
    public string Texto { get; set; } = "";              // caminho salvo ou mensagem
    public bool Clipe { get; set; }
    public bool Ligado { get; set; }
    public bool Gravando { get; set; }
    public double SegundosGravados { get; set; }
    public double SegundosGuardados { get; set; }
    public long BytesReserva { get; set; }
    public double Fps { get; set; }
    public long Perdidos { get; set; }
    public int Largura { get; set; }
    public int Altura { get; set; }
    public bool Salvando { get; set; }
}

// O mesmo relógio para vídeo e som, em unidades de 100 ns (as do Windows).
public static class Relogio
{
    public const long Segundo = 10_000_000;

    public static long Agora()
    {
        var pulsos = Stopwatch.GetTimestamp();
        var frequencia = Stopwatch.Frequency;
        return pulsos / frequencia * Segundo + pulsos % frequencia * Segundo / frequencia;
    }
}
