using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth;

public partial class App : System.Windows.Application
{
    public static string AvisoDeJogo => T("Jogo Aberto!, programa conectado e funcionando");

    public bool IniciarNaBandeja { get; init; }
    public bool Saindo { get; private set; }
    public Config Config { get; private set; } = null!;
    public Motor Motor { get; private set; } = null!;
    public Bandeja Bandeja { get; private set; } = null!;
    public Barra Barra { get; private set; } = null!;
    public TecladoNaTela TecladoNaTela { get; private set; } = null!;
    public Gravacao.ControleGravador Gravador { get; private set; } = null!;
    public Zelador Zelador { get; private set; } = null!;
    private MainWindow? janela;
    private PainelDoGravador? painel;

#if AUTOTESTE
    public Action<App>? ParaTeste { get; init; }     // monta o programa sem atualizador, instalação ou janela na tela
#endif

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += AoFalhar;
#if AUTOTESTE
        if (ParaTeste is { } teste)
        {
            Config = Config.Carregar();
            Temas.Aplicar(Config);
            Montar();
            teste(this);
            return;
        }
#endif

        Reversivel.RestaurarTudo();                       // sobra de uma queda anterior
        Reversivel.SoltarMicrofone();
        MedidorFps.PararSessaoAntiga();
        Atualizador.LimparSobras();
        Instalacao.Arrumar();
        // Ao desligar o PC, ser avisado antes dos outros para soltar os apps a tempo de salvarem.
        SetProcessShutdownParameters(0x3FF, 0);
        Config = Config.Carregar();
        Temas.Aplicar(Config);

        Abertura? abertura = null;
        if (!IniciarNaBandeja)
        {
            abertura = new Abertura(Atualizador.Atual.ToString());
            abertura.Show();
            await abertura.MostrarLogo();
            abertura.Procurando();

            var procura = Atualizador.Procurar();
            await Task.WhenAll(procura, Task.Delay(1200));   // tempo de ler o que está acontecendo
            if (procura.Result is { } novidade && await Atualizar(novidade, abertura, false)) return;
        }

        Montar();
        if (abertura is not null) await abertura.Sair();
        if (!IniciarNaBandeja) Mostrar();
        Motor.Iniciar();

        // Abrindo junto com o Windows a procura é silenciosa e não atrapalha um jogo aberto.
        if (IniciarNaBandeja)
        {
            await Task.Delay(TimeSpan.FromSeconds(15));
            if (await Atualizador.Procurar() is { } nova && Motor.Ultimo.Jogo is null && !janela!.IsVisible)
                await Atualizar(nova, null, true);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessShutdownParameters(uint nivel, uint flags);

    private void Montar()
    {
        Motor = new Motor(Config);
        Bandeja = new Bandeja(Mostrar, () => Motor.Desfazer(), Sair);
        Gravador = new Gravacao.ControleGravador(Config);
        Zelador = new Zelador(Config, () => Motor.Ultimo.Jogo is not null, () => Gravador.Gravando);
        janela = new MainWindow(this);
        new WindowInteropHelper(janela).EnsureHandle();   // os atalhos valem mesmo com a janela escondida
        Barra = new Barra(this);
        TecladoNaTela = new TecladoNaTela(this);

        var indicador = new Indicador(Gravador);
        Gravador.Avisou += texto =>
        {
            indicador.Avisar(texto);
            if (janela.IsVisible) janela.Avisar(texto);
        };
        Gravador.Salvou += (_, clipe) =>
        {
            var texto = clipe ? T("Clipe salvo") : T("Vídeo salvo");
            indicador.Avisar(texto);
            if (janela.IsVisible) janela.Avisar(texto);
        };

        Motor.Atualizado += foto => Dispatcher.BeginInvoke(() =>
        {
            Gravador.AoMedir(foto);
            janela.Receber(foto);
        });
        Motor.JogoAberto += jogo => Dispatcher.BeginInvoke(() =>
        {
            Barra.Escondida = false;
            if (Config.Notificar) Bandeja.Avisar(AvisoDeJogo);
            janela.Avisar(F($"{jogo.Nome} detectado"));
        });
        Motor.JogoFechado += partida => Dispatcher.BeginInvoke(() =>
        {
            janela.AoFecharJogo(partida);
            if (partida.JogoId == "roblox") Roblox.Aplicar(Config);     // ele acabou de regravar as configurações
        });
        Motor.FocoMudou += () => Dispatcher.BeginInvoke(() =>
        {
            janela.AoMudarFocus();
            if (Motor.Foco == EstadoFoco.Desligado && Motor.AvisoFoco.Length > 0 && !janela.IsActive) Bandeja.Avisar(T("Focus desligado. ") + Motor.AvisoFoco);
        });
        // O Roblox se atualiza e regrava arquivos por conta própria: confere de tempos em tempos.
        Roblox.Aplicar(Config);
        var roblox = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        roblox.Tick += (_, _) => Roblox.Aplicar(Config);
        roblox.Start();
        Motor.Liberou += gb => Dispatcher.BeginInvoke(() => janela.Avisar(F($"{Ui.Memoria(gb * 1024)} de memória RAM liberados")));
        Reversivel.PrendeuEntrada += nome => Dispatcher.BeginInvoke(() =>
        {
            if (Config.EscutamTeclado.Contains(nome, StringComparer.OrdinalIgnoreCase)) return;
            Config.EscutamTeclado = new System.Collections.Generic.List<string>(Config.EscutamTeclado) { nome };
            Config.Salvar();
            var texto = F($"Deixei o {nome} aberto: congelado, ele atrasava o teclado.");
            janela.Avisar(texto);
            if (Config.Notificar) Bandeja.Avisar(texto);
        });

        // Abrir o programa de novo traz a janela para a frente; o desinstalador pede para sair.
        Ouvir(Program.NomeSinal, Mostrar);
        Ouvir(Program.NomeSair, Sair);
    }

    private void Ouvir(string nome, Action acao)
    {
        var sinal = new EventWaitHandle(false, EventResetMode.AutoReset, nome);
        ThreadPool.RegisterWaitForSingleObject(sinal, (_, _) => Dispatcher.BeginInvoke(acao), null, Timeout.Infinite, false);
    }

    // true = a versão nova vai abrir no lugar desta.
    public async Task<bool> Atualizar(Novidade novidade, Abertura? abertura, bool naBandeja)
    {
        try
        {
            abertura?.Baixando(novidade.Versao.ToString());
            await Atualizador.Baixar(novidade, new Progress<double>(v => abertura?.Progresso(v)));
            abertura?.Dizer(T("Instalando e reiniciando..."));
            Motor?.Desfazer();
            Gravador?.Dispose();
            Atualizador.Aplicar(naBandeja);
            Sair();
            return true;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException)
        {
            Registro.Anotar("Atualizar: " + e.Message);
            abertura?.Dizer(T("Não deu para atualizar agora."));
            if (abertura is not null) await Task.Delay(1500);
            return false;
        }
    }

    // A janelinha de opções do gravador, aberta pelo atalho por cima do jogo.
    public void PainelRapido()
    {
        if (painel is not null)
        {
            painel.Close();
            return;
        }
        painel = new PainelDoGravador(this);
        painel.Closed += (_, _) => painel = null;
        painel.Show();
        painel.Activate();
    }

    // A janela já se redesenhou; aqui vai o que fica fora dela.
    public void AoTrocarIdioma()
    {
        Bandeja.Rotular();
        Barra.Rotular();
        painel?.Close();
        Gravador.Aplicar();       // o gravador (outro processo) escreve o keypad e os avisos
        TecladoNaTela.Conferir();
    }

    public void AbrirGravador()
    {
        Mostrar();
        janela?.Ir("gravador");
    }

    public void Mostrar()
    {
        if (janela is null) return;
        janela.Show();
        if (janela.WindowState == WindowState.Minimized) janela.WindowState = WindowState.Normal;
        janela.Activate();
    }

    public void Sair()
    {
        if (Saindo) return;
        Saindo = true;
        janela?.Close();
        Shutdown();
    }

    private void AoFalhar(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Registro.Anotar(e.Exception.ToString());
        Reversivel.RestaurarTudo();
        e.Handled = true;
        janela?.Avisar(T("Algo deu errado. Os detalhes estão em registro.txt"));
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Reversivel.RestaurarTudo();
        Reversivel.SoltarMicrofone();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Zelador?.Dispose();
        Gravador?.Dispose();        // salva o que estiver gravando
        Reversivel.SoltarMicrofone();
        Motor?.Dispose();
        Bandeja?.Dispose();
        base.OnExit(e);
    }
}
