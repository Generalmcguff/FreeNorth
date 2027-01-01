using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FreeNorth.Gravacao;
using FreeNorth.Paginas;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Interface;

// Opções rápidas por cima do jogo, abertas pelo atalho. Não saem no vídeo.
public sealed class PainelDoGravador : Window
{
    private readonly App app;
    private readonly ControleGravador gravador;
    private readonly TextBlock situacao = Ui.Suave("", 12);
    private readonly Button gravar, clipe;
    private readonly DispatcherTimer relogio = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool fechando;

    public PainelDoGravador(App app)
    {
        this.app = app;
        gravador = app.Gravador;
        var opcoes = app.Config.Gravador;
        Title = "Free North - opções do gravador";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 430;
        ShowInTaskbar = false;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(ForegroundProperty, "Texto");

        gravar = Ui.Botao(T("Gravar"), gravador.AlternarGravacao);
        clipe = Ui.Botao(T("Salvar clipe"), gravador.SalvarClipe, principal: false);
        AutomationProperties.SetAutomationId(gravar, "Painel_gravar");
        clipe.Margin = new Thickness(8, 0, 0, 0);

        var topo = new DockPanel();
        var sair = Ui.Botao(T("Fechar"), Close, principal: false);
        AutomationProperties.SetAutomationId(sair, "Painel_fechar");
        sair.Padding = new Thickness(11, 5, 11, 5);
        DockPanel.SetDock(sair, Dock.Right);
        topo.Children.Add(sair);
        topo.Children.Add(Ui.Texto(T("Gravador"), 16, negrito: true));

        var botoes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 6) };
        botoes.Children.Add(gravar);
        botoes.Children.Add(clipe);

        var pilha = Ui.Pilha(topo, situacao, botoes,
            Rotulo(T("Guardar para clipes")),
            Ui.Segmentos(new[] { T("Desligado"), T("No jogo"), T("Sempre") }, (int)opcoes.Clipes, i => Mudar(() => opcoes.Clipes = (ModoClipes)i)),
            Rotulo(T("Tamanho do clipe")),
            Ui.Segmentos(OpcoesGravador.Minutos.Select(m => m >= 60 ? "1 h" : m + " min").ToArray(),
                Math.Max(0, Array.IndexOf(OpcoesGravador.Minutos, opcoes.MinutosDoClipe)), i => Mudar(() => opcoes.MinutosDoClipe = OpcoesGravador.Minutos[i])),
            Rotulo(T("Qualidade")),
            Ui.Segmentos(new[] { T("Leve"), T("Boa"), T("Alta"), T("Máxima"), "144 Mbps" }, (int)opcoes.Qualidade, i => Mudar(() => opcoes.Qualidade = (Qualidade)i)),
            Rotulo(T("Resolução e quadros")),
            Ui.Segmentos(OpcoesGravador.Alturas.Select(a => a + "p").ToArray(), Array.IndexOf(OpcoesGravador.Alturas, opcoes.AlturaEfetiva),
                i => Mudar(() => opcoes.Altura = OpcoesGravador.Alturas[i])),
            Ui.Segmentos(OpcoesGravador.Taxas.Select(t => t + " fps").ToArray(), Math.Max(0, Array.IndexOf(OpcoesGravador.Taxas, opcoes.Fps)),
                i => Mudar(() => opcoes.Fps = OpcoesGravador.Taxas[i])),
            Ui.Linha(T("Microfone"), null, Ui.Chave(opcoes.Microfone, v => Mudar(() => opcoes.Microfone = v)), separar: false),
            Ui.Botao(T("Abrir o gravador completo"), () =>
            {
                Close();
                app.AbrirGravador();
            }, principal: false));

        var fundo = new Border
        {
            CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Padding = new Thickness(20, 16, 20, 18),
            Child = pilha,
        };
        SobreOJogo.CantosRedondos(this, 18);
        fundo.SetResourceReference(Border.BorderBrushProperty, "BordaVidro");
        Content = fundo;

        relogio.Tick += (_, _) => Atualizar();
        gravador.Mudou += Atualizar;
        Loaded += (_, _) =>
        {
            SobreOJogo.Posicionar(this, 0.5, 0.5, 0, true);
            relogio.Start();
            Atualizar();
        };
        SourceInitialized += (_, _) => SobreOJogo.EsconderDasGravacoes(this);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closing += (_, _) => fechando = true;
        Closed += (_, _) =>
        {
            relogio.Stop();
            gravador.Mudou -= Atualizar;
        };
        // clicou fora (voltou para o jogo): some
        Deactivated += (_, _) => { if (!fechando) Dispatcher.BeginInvoke(() => { if (!fechando) Close(); }); };
    }

    private static TextBlock Rotulo(string texto)
    {
        var rotulo = Ui.Suave(texto, 11.5);
        rotulo.Margin = new Thickness(0, 10, 0, 5);
        return rotulo;
    }

    private void Mudar(Action mudanca)
    {
        mudanca();
        gravador.Aplicar();
        Atualizar();
    }

    private void Atualizar()
    {
        var minutos = app.Config.Gravador.MinutosDoClipe;
        gravar.Content = gravador.Gravando ? T("Parar gravação") : T("Gravar");
        clipe.Content = T("Salvar últimos ") + PaginaGravador.Minutos(minutos);
        clipe.IsEnabled = gravador.ReservaLigada && !gravador.Estado.Salvando;
        var memoria = gravador.MemoriaMb;
        situacao.Text = (gravador.Gravando ? F($"Gravando {DateTime.Now - gravador.InicioGravacao:h\\:mm\\:ss}")
            : gravador.ReservaLigada ? F($"Guardados {TimeSpan.FromSeconds(gravador.Estado.SegundosGuardados):m\\:ss}") : T("Parado"))
            + (memoria > 0 ? F($"  ·  usando {Ui.Memoria(memoria)}") : "");
    }
}
