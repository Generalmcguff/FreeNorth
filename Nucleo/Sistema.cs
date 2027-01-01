using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

public static class Energia
{
    public static readonly Guid AltoDesempenho = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    public static bool Ativo(out Guid plano)
    {
        plano = Guid.Empty;
        if (Nativo.PowerGetActiveScheme(IntPtr.Zero, out var ponteiro) != 0) return false;
        plano = Marshal.PtrToStructure<Guid>(ponteiro);
        Marshal.FreeHGlobal(ponteiro);
        return true;
    }

    public static bool Ativar(Guid plano) => Nativo.PowerSetActiveScheme(IntPtr.Zero, ref plano) == 0;

    public static bool NaBateria() => Nativo.GetSystemPowerStatus(out var estado) && estado.ACLineStatus == 0;
}

public static class Prioridade
{
    // "Acima do normal": ajuda o jogo sem deixar o áudio e o mouse sem vez.
    public static bool Subir(int pid)
    {
        var alca = Nativo.OpenProcess(Nativo.PROCESS_SET_INFORMATION, false, pid);
        if (alca == IntPtr.Zero) return false;
        var ok = Nativo.SetPriorityClass(alca, 0x8000);
        Nativo.CloseHandle(alca);
        return ok;
    }
}

public static class AjustesWindows
{
    private const string Loja = @"System\GameConfigStore";
    private const string Captura = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string BarraDeJogo = @"Software\Microsoft\GameBar";
    private const string Personalizar = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static int Ler(string chave, string nome, int padrao)
    {
        using var k = Registry.CurrentUser.OpenSubKey(chave);
        return k?.GetValue(nome) is int valor ? valor : padrao;
    }

    private static void Gravar(string chave, string nome, int valor)
    {
        using var k = Registry.CurrentUser.CreateSubKey(chave);
        k.SetValue(nome, valor, RegistryValueKind.DWord);
    }

    public static bool GravandoEmSegundoPlano =>
        Ler(Captura, "HistoricalCaptureEnabled", 0) == 1 && Ler(Captura, "AppCaptureEnabled", 1) == 1;

    public static bool CapturaDesligada =>
        Ler(Captura, "AppCaptureEnabled", 1) == 0 && Ler(Loja, "GameDVR_Enabled", 1) == 0;

    public static void DesligarCaptura(bool desligar, Config config)
    {
        if (desligar)
        {
            config.CapturaAnterior = new Dictionary<string, int?>
            {
                ["HistoricalCaptureEnabled"] = Ler(Captura, "HistoricalCaptureEnabled", 0),
            };
            Gravar(Captura, "AppCaptureEnabled", 0);
            Gravar(Captura, "HistoricalCaptureEnabled", 0);
            Gravar(Loja, "GameDVR_Enabled", 0);
        }
        else
        {
            Gravar(Captura, "AppCaptureEnabled", 1);
            Gravar(Loja, "GameDVR_Enabled", 1);
            if (config.CapturaAnterior.GetValueOrDefault("HistoricalCaptureEnabled") is int antes)
                Gravar(Captura, "HistoricalCaptureEnabled", antes);
        }
        config.Salvar();
    }

    public static bool ModoJogo => Ler(BarraDeJogo, "AutoGameModeEnabled", 1) == 1;
    public static void DefinirModoJogo(bool ligado) => Gravar(BarraDeJogo, "AutoGameModeEnabled", ligado ? 1 : 0);

    public static bool EfeitosReduzidos
    {
        get
        {
            var animacao = 1;
            Nativo.SystemParametersInfoLer(0x1042 /* GETCLIENTAREAANIMATION */, 0, ref animacao, 0);
            return Ler(Personalizar, "EnableTransparency", 1) == 0 && animacao == 0;
        }
    }

    // Os apps precisam estar descongelados: o Windows avisa todas as janelas da mudança.
    public static void ReduzirEfeitos(bool reduzir)
    {
        const uint salvarEAvisar = 3;
        Gravar(Personalizar, "EnableTransparency", reduzir ? 0 : 1);
        Nativo.SystemParametersInfo(0x1043 /* SETCLIENTAREAANIMATION */, 0, new IntPtr(reduzir ? 0 : 1), salvarEAvisar);
        var info = new Nativo.AnimationInfo { cbSize = (uint)Marshal.SizeOf<Nativo.AnimationInfo>(), iMinAnimate = reduzir ? 0 : 1 };
        Nativo.SystemParametersInfoAnimacao(0x0049 /* SETANIMATION */, info.cbSize, ref info, salvarEAvisar);
        Nativo.SendMessageTimeout(new IntPtr(0xFFFF), 0x001A /* SETTINGCHANGE */, IntPtr.Zero, "ImmersiveColorSet", 2, 200, out _);
    }
}

public static class PorJogo
{
    private const string Gpu = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string Camadas = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string SemTelaCheia = "DISABLEDXMAXIMIZEDWINDOWEDMODE";

    // Vale a partir da próxima vez que o jogo abrir. Uma escolha que já era sua não é trocada.
    public static void PlacaDeVideo(string executavel, bool alto, Config config)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Gpu);
        if (alto)
        {
            if (k.GetValue(executavel) is not null) return;
            k.SetValue(executavel, "GpuPreference=2;", RegistryValueKind.String);
            config.GpuAplicada = config.GpuAplicada.Append(executavel).Distinct().ToList();
        }
        else
        {
            if (!config.GpuAplicada.Contains(executavel)) return;
            k.DeleteValue(executavel, false);
            config.GpuAplicada = config.GpuAplicada.Where(x => x != executavel).ToList();
        }
        config.Salvar();
    }

    public static void TelaCheia(string executavel, bool desligarOtimizacao, Config config)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Camadas);
        var partes = (k.GetValue(executavel) as string ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (desligarOtimizacao)
        {
            if (partes.Contains(SemTelaCheia)) return;
            if (partes.Count == 0) partes.Add("~");
            partes.Add(SemTelaCheia);
            k.SetValue(executavel, string.Join(' ', partes), RegistryValueKind.String);
            config.TelaCheiaAplicada = config.TelaCheiaAplicada.Append(executavel).Distinct().ToList();
        }
        else
        {
            if (!config.TelaCheiaAplicada.Contains(executavel)) return;
            partes.Remove(SemTelaCheia);
            if (partes.Count == 0 || (partes.Count == 1 && partes[0] == "~")) k.DeleteValue(executavel, false);
            else k.SetValue(executavel, string.Join(' ', partes), RegistryValueKind.String);
            config.TelaCheiaAplicada = config.TelaCheiaAplicada.Where(x => x != executavel).ToList();
        }
        config.Salvar();
    }
}

public sealed record Achado(bool Bom, string Titulo, string Texto, string? Botao = null, string? Acao = null);

public static class Diagnostico
{
    public static (int Atual, int Maxima) Tela()
    {
        var atual = new Nativo.DevMode { dmSize = (ushort)Marshal.SizeOf<Nativo.DevMode>() };
        if (!Nativo.EnumDisplaySettings(null, -1, ref atual)) return (0, 0);
        var maxima = (int)atual.dmDisplayFrequency;
        var modo = atual;
        for (var i = 0; Nativo.EnumDisplaySettings(null, i, ref modo); i++)
            if (modo.dmPelsWidth == atual.dmPelsWidth && modo.dmPelsHeight == atual.dmPelsHeight)
                maxima = Math.Max(maxima, (int)modo.dmDisplayFrequency);
        return ((int)atual.dmDisplayFrequency, maxima);
    }

    public static List<Achado> Examinar()
    {
        var lista = new List<Achado>();

        var (atual, maxima) = Tela();
        if (atual > 0)
            lista.Add(maxima - atual > 2
                ? new(false, F($"Monitor em {atual} Hz"), F($"Ele aceita {maxima} Hz. Assim você vê no máximo {atual} quadros por segundo."), T("Ajustar"), "tela")
                : new(true, F($"Monitor em {atual} Hz"), T("Já está na taxa máxima desta resolução.")));

        if (Energia.NaBateria())
            lista.Add(new(false, T("Notebook na bateria"), T("Na bateria o processador e a placa de vídeo rendem menos. Ligue na tomada.")));

        lista.Add(AjustesWindows.GravandoEmSegundoPlano
            ? new(false, T("Gravação em segundo plano ligada"), T("A Xbox Game Bar está gravando o tempo todo e isso custa FPS."), T("Desligar"), "captura")
            : new(true, T("Sem gravação em segundo plano"), T("A Game Bar não está gravando enquanto você joga.")));

        if (!AjustesWindows.ModoJogo)
            lista.Add(new(false, T("Modo de Jogo desligado"), T("O Modo de Jogo do Windows reduz tarefas de fundo durante a partida."), T("Ligar"), "modojogo"));

        var (usada, total) = MedidorSistema.Memoria();
        if (usada / total > 0.85)
            lista.Add(new(false, T("Memória quase cheia"), F($"{usada:0.0} de {total:0.0} GB em uso. Feche apps antes de jogar."), T("Ver apps"), "apps"));

        var disco = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        if (disco.AvailableFreeSpace < disco.TotalSize * 0.10)
            lista.Add(new(false, T("Disco do Windows quase cheio"), F($"Só {disco.AvailableFreeSpace / 1073741824.0:0.0} GB livres. Isso causa travadas."), T("Abrir"), "disco"));

        var inicio = Inicializacao.Listar().Count(i => i.Ligado);
        if (inicio > 8)
            lista.Add(new(false, F($"{inicio} programas iniciam com o Windows"), T("Cada um ocupa memória e processador desde o boot."), T("Revisar"), "inicio"));

        return lista;
    }
}

public static class Limpeza
{
    private static IEnumerable<FileInfo> Antigos()
    {
        // Só a pasta Temp do próprio usuário, só o que tem mais de um dia, sem seguir atalhos de pasta.
        var pasta = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"));
        if (!pasta.Exists) return Enumerable.Empty<FileInfo>();
        var limite = DateTime.Now.AddDays(-1);
        var opcoes = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return pasta.EnumerateFiles("*", opcoes).Where(a => a.LastWriteTime < limite && a.CreationTime < limite);
    }

    public static (int Arquivos, long Bytes) Analisar()
    {
        var quantos = 0;
        long bytes = 0;
        foreach (var arquivo in Antigos())
        {
            quantos++;
            bytes += arquivo.Length;
        }
        return (quantos, bytes);
    }

    public static (int Arquivos, long Bytes) Apagar()
    {
        var quantos = 0;
        long bytes = 0;
        foreach (var arquivo in Antigos())
        {
            try
            {
                var tamanho = arquivo.Length;
                arquivo.Delete();
                quantos++;
                bytes += tamanho;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // em uso: fica
            }
        }
        return (quantos, bytes);
    }
}

// Abre junto com o Windows. Como o programa roda como administrador, o pedido de permissão
// também aparece nessa hora.
public static class AutoInicio
{
    private const string Chave = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static string Nome = "FreeNorth";      // os testes usam outro nome

    public static bool Ligado
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Chave);
            return k?.GetValue(Nome) is string;
        }
    }

    public static void Definir(bool ligar)
    {
        if (ligar) Apontar(Environment.ProcessPath!);
        else
        {
            using var k = Registry.CurrentUser.CreateSubKey(Chave);
            k.DeleteValue(Nome, false);
        }
    }

    public static void Apontar(string executavel)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Chave);
        k.SetValue(Nome, $"\"{executavel}\" --bandeja");
    }
}

public sealed class ItemInicio
{
    public string Nome { get; init; } = "";
    public string Comando { get; init; } = "";
    public string Valor { get; init; } = "";
    public string Grupo { get; init; } = "";
    public bool PodeMudar { get; init; }
    public bool Ligado { get; set; }
}

public static class Inicializacao
{
    private const string Aprovacao = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<ItemInicio> Listar()
    {
        var lista = new List<ItemInicio>();
        DoRegistro(lista, Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", true);
        DoRegistro(lista, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "Run", false);
        DoRegistro(lista, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", false);

        var pasta = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        if (Directory.Exists(pasta))
            foreach (var arquivo in Directory.GetFiles(pasta))
            {
                var nome = Path.GetFileName(arquivo);
                if (nome.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                lista.Add(new ItemInicio
                {
                    Nome = Path.GetFileNameWithoutExtension(arquivo), Comando = arquivo, Valor = nome, Grupo = "StartupFolder",
                    PodeMudar = true, Ligado = Aprovado(Registry.CurrentUser, "StartupFolder", nome),
                });
            }
        return lista;
    }

    private static void DoRegistro(List<ItemInicio> lista, RegistryKey raiz, string chave, string grupo, bool podeMudar)
    {
        using var k = raiz.OpenSubKey(chave);
        if (k is null) return;
        foreach (var nome in k.GetValueNames())
        {
            if (nome.Length == 0) continue;
            lista.Add(new ItemInicio
            {
                Nome = nome, Comando = k.GetValue(nome)?.ToString() ?? "", Valor = nome, Grupo = grupo,
                PodeMudar = podeMudar, Ligado = Aprovado(raiz, grupo, nome),
            });
        }
    }

    // Mesmo registro que o Gerenciador de Tarefas usa: primeiro byte par = ligado.
    private static bool Aprovado(RegistryKey raiz, string grupo, string valor)
    {
        using var k = raiz.OpenSubKey(Aprovacao + grupo);
        return k?.GetValue(valor) is not byte[] dados || dados.Length == 0 || (dados[0] & 1) == 0;
    }

    public static void Definir(ItemInicio item, bool ligado)
    {
        if (!item.PodeMudar) return;
        using var k = Registry.CurrentUser.CreateSubKey(Aprovacao + item.Grupo);
        var dados = new byte[12];
        dados[0] = (byte)(ligado ? 2 : 3);
        if (!ligado) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(dados, 4);
        k.SetValue(item.Valor, dados, RegistryValueKind.Binary);
        item.Ligado = ligado;
    }
}
