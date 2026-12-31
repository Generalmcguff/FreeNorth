using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using FreeNorth.Nucleo;

namespace FreeNorth;

public static class Program
{
    public const string NomeSinal = "FreeNorth.Mostrar";
    public const string NomeSair = "FreeNorth.Sair";

    private static string? Valor(string[] args, string nome)
    {
        var indice = Array.IndexOf(args, nome);
        return indice >= 0 && indice + 1 < args.Length ? args[indice + 1] : null;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Config.DefinirPasta(Valor(args, "--dados")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FreeNorth"));

        // Processo auxiliar, sem janela: solta tudo se o programa principal morrer.
        if (args.Length >= 2 && args[0] == "--guardiao" && int.TryParse(args[1], out var pai))
        {
            Guardiao.Vigiar(pai);
            return 0;
        }

        if (args.Contains("--desinstalar")) return Desinstalar.Rodar();

#if AUTOTESTE
        if (args.Length >= 1 && args[0].StartsWith("--teste")) return Autoteste.Rodar(args);
#endif

        // Depois de atualizar: espera a versão antiga terminar de fechar.
        if (int.TryParse(Valor(args, "--esperar"), out var anterior))
        {
            try
            {
                using var processo = Process.GetProcessById(anterior);
                processo.WaitForExit(20000);
            }
            catch (ArgumentException)
            {
                // já fechou
            }
        }

        using var unica = new Mutex(true, "FreeNorth.Instancia", out var primeira);
        if (!primeira)
        {
            if (EventWaitHandle.TryOpenExisting(NomeSinal, out var sinal))
            {
                sinal.Set();
                sinal.Dispose();
            }
            return 0;
        }

        var app = new App { IniciarNaBandeja = args.Contains("--bandeja") };
        app.InitializeComponent();
        return app.Run();
    }
}
