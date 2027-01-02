using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FreeNorth.Nucleo;

public enum ModoFundo { NaoMexer, Economia, Congelar, Fechar }

public sealed class PerfilJogo
{
    public bool Ativo { get; set; } = true;
    public ModoFundo? Modo { get; set; }          // null = usa o padrão geral
    public bool PrioridadeAlta { get; set; } = true;
    public bool PlanoDesempenho { get; set; } = true;
    public bool GpuDesempenho { get; set; } = true;
    public bool SemTelaCheiaOtimizada { get; set; }
}

// O que a aba Rede já descobriu de um roteador, para abrir na hora da próxima vez.
public sealed class RoteadorSalvo
{
    public string Desenho { get; set; } = "";
    public string Titulo { get; set; } = "";
    public string Explicacao { get; set; } = "";
    public bool Reconhecido { get; set; }
    // título e explicação sem traduzir, para acompanhar o idioma (os dois textos acima são os antigos)
    public Frase? Nome { get; set; }
    public Frase? Origem { get; set; }
}

public sealed class JogoAdicionado
{
    public string Nome { get; set; } = "";
    public string Executavel { get; set; } = "";
}

public sealed class Config
{
    private readonly object trava = new();

    public ModoFundo Fundo { get; set; } = ModoFundo.NaoMexer;
    public bool DescongelarAoSair { get; set; } = true;
    public bool LiberarMemoria { get; set; } = true;   // tirar da RAM os apps congelados
    public bool ManterVoz { get; set; } = true;
    public bool ManterMusica { get; set; } = true;
    public bool ManterNavegador { get; set; }
    public List<string> NuncaMexer { get; set; } = new();
    public List<string> EscutamTeclado { get; set; } = new();     // congelados, atrasavam as teclas: ficam abertos
    public bool Notificar { get; set; } = true;
    public bool FecharParaBandeja { get; set; } = true;
    public bool JaAvisouBandeja { get; set; }
    public Lingua Lingua { get; set; }                  // idioma da tela; o padrão é português
    public string Tema { get; set; } = "liquid";
    public string Destaque { get; set; } = "#5B8CFF";
    public bool Animacoes { get; set; } = true;
    public bool BarraNoJogo { get; set; } = true;
    public bool BarraNasGravacoes { get; set; }                   // desligado: a barrinha fica só na tela
    public string VersaoVista { get; set; } = "";      // última versão cujas novidades a pessoa já viu
    public Dictionary<string, PerfilJogo> Perfis { get; set; } = new();
    public List<JogoAdicionado> Adicionados { get; set; } = new();
    public Dictionary<string, int?> CapturaAnterior { get; set; } = new();
    public List<string> GpuAplicada { get; set; } = new();
    public List<string> TelaCheiaAplicada { get; set; } = new();
    public Gravacao.OpcoesGravador Gravador { get; set; } = new();
    public bool RobloxFps { get; set; }                  // desbloqueio de FPS do Roblox
    public int RobloxLimite { get; set; } = 9999;        // 9999 = sem limite
    public bool RobloxMexido { get; set; }               // há algo nosso nos arquivos do Roblox para desfazer
    public int? RobloxLimiteAntes { get; set; }
    public List<string> RobloxAjustes { get; set; } = new();     // ids em Roblox.Ajustes
    public Dictionary<string, string?> RobloxAntes { get; set; } = new();     // as FastFlags como estavam antes
    public bool LimparSozinho { get; set; }                   // a aba Limpeza: desligado até a pessoa ligar
    public bool SoltarCache { get; set; }                     // solta o cache da memória quando ela acaba num jogo
    public DateTime? FaxinaUltima { get; set; }
    public long FaxinaUltimaBytes { get; set; }
    public long FaxinaTotal { get; set; }
    public int LimparACadaHoras { get; set; } = 6;
    public List<string> NaoLimpar { get; set; } = new();       // tipos de sobra que a pessoa desligou
    public int SoltarAbaixoMb { get; set; }                    // 0 = de acordo com a memória do PC
    public int PesadoMinimoMb { get; set; } = 200;
    public string RoteadorEscolhido { get; set; } = "";       // desenho escolhido à mão na aba Rede
    public string RoteadorEscolhidoEm { get; set; } = "";     // MAC do roteador para o qual a escolha vale
    public string RoteadorUltimo { get; set; } = "";          // MAC do último roteador visto
    public Dictionary<string, RoteadorSalvo> RoteadoresSalvos { get; set; } = new();
    public DnsAnterior? DnsAntes { get; set; }                // para desfazer o DNS trocado pela aba Rede

    public PerfilJogo Perfil(string jogoId)
    {
        lock (trava) return Perfis.TryGetValue(jogoId, out var perfil) ? perfil : new PerfilJogo();
    }

    public void MudarPerfil(string jogoId, Action<PerfilJogo> mudar)
    {
        lock (trava)
        {
            if (!Perfis.TryGetValue(jogoId, out var perfil)) Perfis[jogoId] = perfil = new PerfilJogo();
            mudar(perfil);
        }
        Salvar();
    }

    public void Salvar()
    {
        lock (trava) Gravar("config.json", this);
    }

    public static Config Carregar() => Ler<Config>("config.json");

    // ---- arquivos ----

    private static readonly object TravaArquivo = new();
    private static readonly JsonSerializerOptions Opcoes = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Pasta { get; private set; } = "";

    public static void DefinirPasta(string pasta)
    {
        Pasta = pasta;
        Directory.CreateDirectory(pasta);
    }

    public static T Ler<T>(string nome) where T : new()
    {
        try
        {
            var caminho = Path.Combine(Pasta, nome);
            if (File.Exists(caminho))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(caminho), Opcoes) ?? new T();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Registro.Anotar($"Ler {nome}: {e.Message}");
        }
        return new T();
    }

    public static void Gravar<T>(string nome, T valor)
    {
        try
        {
            lock (TravaArquivo)
            {
                var caminho = Path.Combine(Pasta, nome);
                var temporario = caminho + ".tmp";
                File.WriteAllText(temporario, JsonSerializer.Serialize(valor, Opcoes));
                File.Move(temporario, caminho, true);
            }
        }
        // InvalidOperation: uma lista foi mudada por outra linha no meio da gravação; a próxima salva tudo
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Registro.Anotar($"Gravar {nome}: {e.Message}");
        }
    }
}

public static class Registro
{
    public static void Anotar(string texto)
    {
        try
        {
            var caminho = Path.Combine(Config.Pasta, "registro.txt");
            if (File.Exists(caminho) && new FileInfo(caminho).Length > 200_000) File.Delete(caminho);
            File.AppendAllText(caminho, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {texto}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // sem registro não há o que fazer
        }
    }
}
