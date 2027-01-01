using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using FreeNorth.Paginas;

namespace FreeNorth;

public partial class MainWindow : Window
{
    private readonly App app;
    private readonly Fundo cenario = new();
    private readonly Dictionary<string, Func<Pagina>> fabricas = new();
    private readonly Dictionary<string, Pagina> paginas = new();
    private readonly Dictionary<string, RadioButton> itens = new();
    private readonly DispatcherTimer sumirBalao = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private Pagina? atual;
    private Action? aoAceitar, aoCancelar;

    public List<(double Cpu, double Ram, double Gpu)> Historia { get; } = new();
    public Instantaneo Foto { get; private set; } = new();
    public bool AtalhoAtivo { get; private set; }

    public MainWindow(App app)
    {
        this.app = app;
        InitializeComponent();

        Raiz.Children.Insert(0, cenario);
        Marca.Children.Insert(0, Ui.Logo(34));

        Item("painel", "\uE80F", "Painel", () => new PaginaPainel(this));
        Item("jogos", "\uE7FC", "Jogos", () => new PaginaJogos(this));
        Item("otimizar", "\uE945", "Otimizar", () => new PaginaOtimizar(this));
        Item("gravador", "\uE714", "Gravador", () => new PaginaGravador(this));
        Item("analises", "\uE9D2", "Análises", () => new PaginaAnalises(this));
        Item("apps", "\uE71D", "Aplicativos", () => new PaginaApps(this));
        Item("temas", "\uE790", "Temas", () => new PaginaTemas(this));
        Item("novidades", "\uE789", "Novidades", () => new PaginaNovidades(this));
        Item("ajustes", "\uE713", "Ajustes", () => new PaginaAjustes(this));

        sumirBalao.Tick += (_, _) => { sumirBalao.Stop(); Balao.Visibility = Visibility.Collapsed; };
        IsVisibleChanged += (_, _) =>
        {
            AtualizarVisibilidade();
            if (IsVisible) MostrarNovidades();
        };

        AtualizarTema();
        Ir("painel");
    }

    private void Item(string id, string icone, string nome, Func<Pagina> criar)
    {
        var item = new RadioButton { Tag = icone, Content = nome };
        item.SetResourceReference(StyleProperty, "ItemMenu");
        AutomationProperties.SetAutomationId(item, "Menu_" + id);
        item.Checked += (_, _) => Abrir(id);
        Menu.Children.Add(item);
        itens[id] = item;
        fabricas[id] = criar;
    }

    public void Ir(string id) => itens[id].IsChecked = true;

    private void Abrir(string id)
    {
        if (!paginas.TryGetValue(id, out var pagina)) paginas[id] = pagina = fabricas[id]();
        atual = pagina;
        Area.Content = pagina;
        pagina.AoMostrar();
        pagina.AoAtualizar(Foto);
        if (app.Config.Animacoes) Entrar(pagina);
    }

    private static void Entrar(FrameworkElement elemento)
    {
        var mover = new TranslateTransform();
        elemento.RenderTransform = mover;
        var tempo = TimeSpan.FromMilliseconds(260);
        var suave = new CubicEase { EasingMode = EasingMode.EaseOut };
        elemento.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, tempo) { EasingFunction = suave });
        mover.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, tempo) { EasingFunction = suave });
    }

    public void AtualizarTema()
    {
        Temas.Aplicar(app.Config);
        Background = new SolidColorBrush(Temas.Cor(Temas.Atual(app.Config.Tema).Topo));
        cenario.Configurar(app.Config.Tema, Temas.Cor(app.Config.Destaque), app.Config.Animacoes);
    }

    private void AtualizarVisibilidade()
    {
        var visivel = IsVisible && WindowState != WindowState.Minimized;
        app.Motor.JanelaVisivel = visivel;
        cenario.Pausado = !visivel || Foto.Jogo is not null;
    }

    public void Receber(Instantaneo foto)
    {
        Foto = foto;
        Historia.Add((foto.Cpu, foto.RamUsada / foto.RamTotal * 100, Math.Max(0, foto.Gpu)));
        if (Historia.Count > 90) Historia.RemoveAt(0);

        StatusTexto.Text = foto.Jogo?.Nome ?? (foto.Congelados > 0 ? $"{foto.Congelados} congelados" : "Monitorando");
        StatusPonto.SetResourceReference(Shape.FillProperty, foto.Jogo is not null ? "Bom" : "Destaque");

        AtualizarVisibilidade();
        if (app.Motor.JanelaVisivel) atual?.AoAtualizar(foto);
    }

    public void AoFecharJogo(Partida partida)
    {
        Avisar($"{partida.Jogo} fechado depois de {Ui.Tempo(TimeSpan.FromSeconds(partida.Segundos))}");
        atual?.AoMostrar();
    }

    public void Avisar(string texto)
    {
        BalaoTexto.Text = texto;
        Balao.Visibility = Visibility.Visible;
        sumirBalao.Stop();
        sumirBalao.Start();
    }

    // Na primeira vez que a janela aparece numa versão nova.
    private void MostrarNovidades()
    {
        var versao = Atualizador.Atual.ToString();
        if (app.Config.VersaoVista == versao) return;
        var novas = Mudancas.Desde(app.Config.VersaoVista);
        if (novas.Count == 0)
        {
            MarcarNovidadesVistas();
            return;
        }

        NovidadesTopo.Children.Clear();
        NovidadesLista.Children.Clear();

        var marca = Ui.Logo(52);
        marca.HorizontalAlignment = HorizontalAlignment.Left;
        marca.Margin = new Thickness(0, 0, 0, 10);
        NovidadesTopo.Children.Add(marca);
        NovidadesTopo.Children.Add(Ui.Texto($"Free North {versao}", 22, negrito: true));
        NovidadesTopo.Children.Add(Ui.Suave(
            app.Config.VersaoVista.Length > 0
                ? $"Atualizado da {app.Config.VersaoVista} para a {versao}. Veja o que entrou:"
                : "Veja o que entrou de novo nesta versão:", 13));

        foreach (var edicao in novas)
        {
            // Quem pulou versões vê cada uma com seu título.
            if (novas.Count > 1)
            {
                var titulo = Ui.Texto($"Versão {edicao.Numero}", 14, negrito: true);
                titulo.Margin = new Thickness(0, 14, 0, 0);
                NovidadesLista.Children.Add(titulo);
            }
            NovidadesLista.Children.Add(Ui.Lista(edicao.Itens));
        }
        VeuNovidades.Visibility = Visibility.Visible;
    }

    private void FecharNovidades(object sender, RoutedEventArgs e)
    {
        VeuNovidades.Visibility = Visibility.Collapsed;
        MarcarNovidadesVistas();
    }

    private void MarcarNovidadesVistas()
    {
        app.Config.VersaoVista = Atualizador.Atual.ToString();
        app.Config.Salvar();
    }

    public void Tocar(Gravacao.Video video)
    {
        VeuTocador.Children.Clear();
        VeuTocador.Children.Add(new Tocador(video, () =>
        {
            VeuTocador.Children.Clear();
            VeuTocador.Visibility = Visibility.Collapsed;
        }));
        VeuTocador.Visibility = Visibility.Visible;
    }

    public void Confirmar(string titulo,string texto, string botao, Action sim, Action? nao = null)
    {
        VeuTitulo.Text = titulo;
        VeuTexto.Text = texto;
        VeuSim.Content = botao;
        aoAceitar = sim;
        aoCancelar = nao;
        Veu.Visibility = Visibility.Visible;
    }

    private void Aceitar(object sender, RoutedEventArgs e)
    {
        Veu.Visibility = Visibility.Collapsed;
        aoAceitar?.Invoke();
    }

    private void Cancelar(object sender, RoutedEventArgs e)
    {
        Veu.Visibility = Visibility.Collapsed;
        aoCancelar?.Invoke();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var alca = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(alca)?.AddHook(Mensagens);
        // Ctrl+Alt+F11 solta tudo, F10 congela e F9 esconde a barra, de qualquer lugar.
        AtalhoAtivo = Nativo.RegisterHotKey(alca, 1, 0x1 | 0x2 | 0x4000, 0x7A);
        Nativo.RegisterHotKey(alca, 2, 0x1 | 0x2 | 0x4000, 0x79);
        Nativo.RegisterHotKey(alca, 3, 0x1 | 0x2 | 0x4000, 0x78);
        RegistrarAtalhos();
    }

    // Os atalhos do gravador, que a pessoa pode trocar. false = outro programa já usa a combinação.
    public bool[] AtalhosDoGravador { get; } = new bool[3];

    public void RegistrarAtalhos()
    {
        var alca = new WindowInteropHelper(this).Handle;
        var opcoes = app.Config.Gravador;
        var teclas = new[] { opcoes.AtalhoGravar, opcoes.AtalhoClipe, opcoes.AtalhoPainel };
        SoltarAtalhos();
        for (var i = 0; i < teclas.Length; i++)
            AtalhosDoGravador[i] = teclas[i].Tecla != 0
                && Nativo.RegisterHotKey(alca, 4 + i, teclas[i].Modificadores | 0x4000, teclas[i].Tecla);
    }

    // Enquanto a pessoa escolhe uma tecla nova os atalhos ficam desligados.
    public void SoltarAtalhos()
    {
        var alca = new WindowInteropHelper(this).Handle;
        for (var i = 0; i < 3; i++) UnregisterHotKey(alca, 4 + i);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr janela, int id);

    private IntPtr Mensagens(IntPtr janela, int mensagem, IntPtr w, IntPtr l, ref bool tratada)
    {
        if (mensagem == 0x0312 /* WM_HOTKEY */)
        {
            switch (w.ToInt32())
            {
                case 1:
                    app.Motor.Desfazer();
                    app.Bandeja.Avisar("Apps descongelados.");
                    break;
                case 2:
                    app.Bandeja.Avisar($"{app.Motor.CongelarAgora()} processos congelados. Ctrl+Alt+F11 solta.");
                    break;
                case 3:
                    app.Barra.Escondida = !app.Barra.Escondida;
                    break;
                case 4:
                    app.Gravador.AlternarGravacao();
                    break;
                case 5:
                    app.Gravador.SalvarClipe();
                    break;
                case 6:
                    app.PainelRapido();
                    break;
            }
            tratada = true;
        }
        return IntPtr.Zero;
    }

    private void Minimizar(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximizar(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void Fechar(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void AoMudarEstado(object? sender, EventArgs e)
    {
        var maximizada = WindowState == WindowState.Maximized;
        Raiz.Margin = new Thickness(maximizada ? 8 : 0);
        BotaoMaximizar.Content = maximizada ? "\uE923" : "\uE922";
        AtualizarVisibilidade();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (app.Saindo) return;
        e.Cancel = true;
        if (!app.Config.FecharParaBandeja)
        {
            // Sair de dentro do próprio fechamento não é permitido; agenda para logo depois.
            Dispatcher.BeginInvoke(app.Sair);
            return;
        }
        Hide();
        if (app.Config.JaAvisouBandeja) return;
        app.Config.JaAvisouBandeja = true;
        app.Config.Salvar();
        app.Bandeja.Avisar("Continuo funcionando aqui perto do relógio.");
    }
}
