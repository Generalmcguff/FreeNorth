using System;
using System.Linq;
using System.Runtime.InteropServices;
using FreeNorth.Gravacao;
using SharpGen.Runtime;
using Vortice.DXGI;

namespace FreeNorth.Nucleo;

public enum Porte { Basico, Intermediario, Forte }

// O que este PC tem, para sugerir ajustes que combinem com ele.
public sealed record Pc(int Nucleos, double MemoriaGb, string Placa, double MemoriaDaPlacaGb, int TelaAltura, int TelaHz)
{
    // Limites folgados de propósito: um PC "de 8 GB" mostra 7,8 e um "de 16 GB" mostra 15,4.
    // 8 GB com vídeo integrado também é apertado, porque a placa usa a mesma memória.
    public Porte Porte =>
        MemoriaGb < 7 || Nucleos <= 4 || MemoriaGb < 11 && MemoriaDaPlacaGb < 3 ? Porte.Basico
        : MemoriaGb >= 15 && Nucleos >= 8 && MemoriaDaPlacaGb >= 5.5 ? Porte.Forte
        : Porte.Intermediario;
}

public sealed record Recomendacao(string[] AjustesRoblox, int Altura, int Fps, Qualidade Qualidade, bool Animacoes, bool SoltarCache);

// Só sugere: quem decide é a pessoa, e cada ajuste continua mudando na aba dele.
public static class MeuPc
{
    public static Pc Examinar()
    {
        var (nome, dedicada) = PlacaDeVideo();
        var modo = new Nativo.DevMode { dmSize = (ushort)Marshal.SizeOf<Nativo.DevMode>() };
        var leu = Nativo.EnumDisplaySettings(null, -1, ref modo);
        return new Pc(Environment.ProcessorCount, MedidorSistema.Memoria().Total, nome, dedicada,
            leu ? (int)modo.dmPelsHeight : 0, leu ? (int)modo.dmDisplayFrequency : 0);
    }

    // A placa com mais memória própria (num notebook com duas, é a que roda o jogo).
    private static (string Nome, double Gb) PlacaDeVideo()
    {
        var melhor = (Nome: "", Gb: 0.0);
        try
        {
            using var fabrica = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; fabrica.EnumAdapters1(i, out var placa).Success; i++)
            {
                using (placa)
                {
                    var dados = placa.Description1;
                    if ((dados.Flags & AdapterFlags.Software) != 0) continue;
                    var gb = (double)(ulong)dados.DedicatedVideoMemory / (1L << 30);
                    if (melhor.Nome.Length == 0 || gb > melhor.Gb) melhor = (dados.Description.Trim('\0', ' '), gb);
                }
            }
        }
        catch (Exception e) when (e is SharpGenException or COMException)
        {
            Registro.Anotar("Placa de vídeo: " + e.Message);
        }
        return melhor;
    }

    public static Recomendacao Para(Pc pc)
    {
        var porte = pc.Porte;
        var altura = porte switch { Porte.Basico => 720, Porte.Forte when pc.TelaAltura >= 1440 => 1440, _ => 1080 };
        if (pc.TelaAltura is > 0 and < 1080) altura = 720;
        var alvo = porte switch { Porte.Basico => 30, Porte.Intermediario => 60, _ => 120 };
        // gravar mais quadros do que o monitor mostra não serve para nada
        var fps = OpcoesGravador.Taxas.Where(t => t <= alvo && (pc.TelaHz <= 0 || t <= pc.TelaHz + 1)).DefaultIfEmpty(30).Max();
        var qualidade = porte switch { Porte.Basico => Qualidade.Leve, Porte.Intermediario => Qualidade.Boa, _ => Qualidade.Alta };
        // num PC forte não há por que piorar o visual do jogo
        var roblox = porte switch { Porte.Basico => Roblox.Maximo, Porte.Intermediario => Roblox.Equilibrado, _ => Array.Empty<string>() };
        return new Recomendacao(roblox, altura, fps, qualidade, porte != Porte.Basico, pc.MemoriaGb < 12);
    }

    public static SituacaoRoblox Aplicar(Recomendacao r, Config config)
    {
        config.RobloxAjustes = r.AjustesRoblox.ToList();
        config.Gravador.Altura = r.Altura;
        config.Gravador.Fps = r.Fps;
        config.Gravador.Qualidade = r.Qualidade;
        config.Animacoes = r.Animacoes;
        config.SoltarCache = r.SoltarCache;
        config.Salvar();
        return Roblox.Aplicar(config);
    }
}
