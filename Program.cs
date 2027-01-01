using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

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

        Idioma.Atual = Config.Carregar().Lingua;

        // Processo auxiliar, sem janela: solta tudo se o programa principal morrer.
        if (args.Length >= 2 && args[0] == "--guardiao" && int.TryParse(args[1], out var pai))
        {
            Guardiao.Vigiar(pai);
            return 0;
        }

        // O gravador, num processo à parte, já herda a permissão do programa principal.
        if (args.Length >= 1 && args[0] == "--gravador") return Gravacao.ProcessoGravador.Rodar();

        var pedirPermissao = !Elevacao.Sou;
#if AUTOTESTE
        // Os testes de tela rodam sem administrador; o --teste-admin passa pelo pedido de verdade.
        if (args.Contains("--sem-admin") || (args.Length >= 1 && args[0].StartsWith("--teste") && args[0] != "--teste-admin"))
            pedirPermissao = false;
#endif
        if (pedirPermissao)
        {
            if (!args.Contains(Elevacao.JaPediu) && Elevacao.Relancar(args)) return 0;
            if (!args.Contains("--bandeja"))
                MessageBox.Show(T("O Free North precisa da permissão de administrador para abrir."), "Free North");
            return 1;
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

        var nomeUnico = "FreeNorth.Instancia";
#if AUTOTESTE
        if (args.Contains("--sem-admin")) nomeUnico += ".Teste";      // abre ao lado do instalado
#endif
        using var unica = new Mutex(true, nomeUnico, out var primeira);
        if (!primeira)
        {
            if (EventWaitHandle.TryOpenExisting(NomeSinal, out var sinal))
            {
                sinal.Set();
                sinal.Dispose();
            }
            return 0;
        }

        // Instalado pela versão antiga na pasta do usuário: muda para Arquivos de Programas.
        if (Instalacao.NaPastaAntiga && Instalacao.MudarEReabrir(args)) return 0;

        var app = new App { IniciarNaBandeja = args.Contains("--bandeja") };
        app.InitializeComponent();
        return app.Run();
    }
}
