using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FreeNorth.Gravacao;

// Cada foto da tela é tirada no meio entre duas atualizações do monitor. Pedida no começo ou no fim
// de uma atualização, o Windows muitas vezes não entrega imagem nova e o vídeo repete a anterior.
internal static class Compasso
{
    // Último instante em que o monitor se atualizou, no relógio do gravador (0 = não deu para saber).
    public static long Ultimo() => Ler(28);

    // Duração de uma atualização do monitor.
    public static long Periodo() => Ler(12);

    public static long Alinhar(long alvo, long periodo, long vblank, long refresco)
    {
        // monitor mais lento que a gravação: não há imagem nova para todo quadro, fica como está
        if (vblank <= 0 || refresco <= 0 || periodo < refresco * 97 / 100) return alvo;
        var meio = vblank + refresco / 2;
        return meio + (long)Math.Round((double)(alvo - meio) / refresco) * refresco;
    }

    private static long Ler(int posicao)
    {
        var info = new byte[292];                // DWM_TIMING_INFO
        BitConverter.GetBytes(info.Length).CopyTo(info, 0);
        if (DwmGetCompositionTimingInfo(IntPtr.Zero, info) != 0) return 0;
        var pulsos = BitConverter.ToInt64(info, posicao);
        var frequencia = Stopwatch.Frequency;
        return pulsos / frequencia * Relogio.Segundo + pulsos % frequencia * Relogio.Segundo / frequencia;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmGetCompositionTimingInfo(IntPtr janela, [In, Out] byte[] info);
}