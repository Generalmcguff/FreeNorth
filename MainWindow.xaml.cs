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
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth;

public partial class MainWindow : Window
{
    private readonly App app;
    private readonly Fundo cenario = new();
    private readonly Dictionary<string, Func<Pagina>> fabricas = new();
    private readonly Dictionary<string, Pagina> paginas = new();
    private readonly Dictionary<string, RadioButton> itens = new();
    private readonly Dictionary<string, string> nomes = new();      // o nome de cada item do menu, em português
    private readonly DispatcherTimer sumirBalao = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private Pagina? atual;
    private string atualId = "painel", antesDoFocus = "painel";
    private bool telaFocus;
    private Nebulosa? nebulosa;
    private Action? aoAceitar, aoCancelar;

    public List<(double Cpu, double Ram, double Gpu)> Historia { get; } = new();
    public Instantaneo Foto { get; private set; } = new();
    public bool AtalhoAtivo { get; private set; }

    public MainWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        CaberNaTela(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);

        Raiz.Children.Insert(0, cenario);
        Marca.Children.Insert(0, Ui.Logo(34));

        Item("painel", "\uE80F", "Painel", () => new PaginaPainel(this));
        Item("jogos", "\uE7FC", "Jogos", () => new PaginaJogos(this));
        Item("otimizar", "\uE945", "Otimizar", () => new PaginaOtimizar(this));
        Item("limpeza", "\uE74D", "Limpeza", () => new PaginaLimpeza(this));
        Item("gravador", "\uE714", "Gravador", () => new PaginaGravador(this));
        Item("analises", "\uE9D2", "Análises", () => new PaginaAnalises(this));
        Item("rede", "\uE701", "Rede", () => new PaginaRede(this));
        Item("apps", "\uE71D", "Aplicativos", () => new PaginaApps(this));
        Item("temas", "\uE790", "Temas", () => new PaginaTemas(this));
        Item("novidades", "\uE789", "Novidades", () => new PaginaNovidades(this));
        Item("ajustes", "\uE713", "Ajustes", () => new PaginaAjustes(this));
        // no modo Focus o menu vira só estas duas
        Item("focus-analises", "\uE9D2", "Análises", () => new PaginaFocusAnalises(this), MenuFocus);
        Item("focus", "\uE890", "Focus", () => new PaginaFocus(this), MenuFocus);
        Activated += (_, _) => AtualizarVisibilidade();
        Deactivated += (_, _) => AtualizarVisibilidade();

        sumirBalao.Tick += (_, _) => { sumirBalao.Stop(); Balao.Visibility = Visibility.Collapsed; };
        IsVisibleChanged += (_, _) =>
        {
            AtualizarVisibilidade();
            if (IsVisible) MostrarNovidades();
        };

        MontarIdiomas();
        Rotular();
        AtualizarTema();
        Ir("painel");
    }

    // ---- idioma ----

    private void MontarIdiomas()
    {
        foreach (var (lingua, sigla, nome) in Idioma.Todas)
        {
            var opcao = new RadioButton { Content = nome, GroupName = "idioma", IsChecked = lingua == Idioma.Atual };
            opcao.SetResourceReference(StyleProperty, "Segmento");
            AutomationProperties.SetAutomationId(opcao, "Idioma_" + sigla.ToLowerInvariant());
            var esta = lingua;
            opcao.Checked += (_, _) => TrocarIdioma(esta);
            Idiomas.Children.Add(opcao);
        }
    }

    private void AbrirIdiomas(object sender, RoutedEventArgs e) => ListaIdiomas.IsOpen = !ListaIdiomas.IsOpen;

    // os textos fixos da janela; os das abas saem junto com cada uma
    private void Rotular()
    {
        SiglaIdioma.Text = Idioma.Todas[(int)Idioma.Atual].Sigla;
        foreach (var (id, item) in itens) item.Content = T(nomes[id]);
        BotaoIdioma.ToolTip = T("Idioma");
        BotaoFocus.ToolTip = T("Modo Focus");
        BotaoMinimizar.ToolTip = T("Minimizar");
        BotaoMaximizar.ToolTip = T("Maximizar");
        BotaoFechar.ToolTip = T("Fechar");
        BotaoEntendi.Content = T("Entendi");
        VeuNao.Content = T("Cancelar");
        StatusTexto.Text = Foto.Jogo?.Nome ?? (Foto.Congelados > 0 ? F($"{Foto.Congelados} congelados") : T("Monitorando"));
    }

    private void TrocarIdioma(Lingua lingua)
    {
        ListaIdiomas.IsOpen = false;
        if (lingua == Idioma.Atual) return;
        Idioma.Atual = app.Config.Lingua = lingua;
        app.Config.Salvar();
        Balao.Visibility = Visibility.Collapsed;
        Rotular();
        // as abas são montadas de novo; a que está aberta reaparece na hora
        foreach (var pagina in paginas.Values) pagina.Descartar();
        paginas.Clear();
        Abrir(atualId);
        if (VeuNovidades.Visibility == Visibility.Visible) MostrarNovidades();
        app.AoTrocarIdioma();
    }

    private void Item(string id, string icone, string nome, Func<Pagina> criar, Panel? onde = null)
    {
        var item = new RadioButton { Tag = icone, Content = nome };
        nomes[id] = nome;
        item.SetResourceReference(StyleProperty, "ItemMenu");
        AutomationProperties.SetAutomationId(item, "Menu_" + id);
        item.Checked += (_, _) => Abrir(id);
        (onde ?? Menu).Children.Add(item);
        itens[id] = item;
        fabricas[id] = criar;
    }

    public void Ir(string id) => itens[id].IsChecked = true;

    private void Abrir(string id)
    {
        if (!paginas.TryGetValue(id, out var pagina)) paginas[id] = pagina = fabricas[id]();
        atual = pagina;
        atualId = id;
        Area.Content = pagina;
        pagina.AoMostrar();
        pagina.AoAtualizar(Foto);
        if (app.Config.Animacoes) Entrar(pagina);
    }

    // Telas pequenas ou com escala alta (notebook 1366×768 a 125%): a janela encolhe para caber.
    internal void CaberNaTela(double largura, double altura)
    {
        MinWidth = Math.Min(MinWidth, largura);
        MinHeight = Math.Min(MinHeight, altura);
        Width = Math.Min(Width, largura);
        Height = Math.Min(Height, altura);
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

    // Depois de mudar ajustes de várias abas de uma vez: as já montadas são refeitas na próxima visita.
    public void Refazer(params string[] ids)
    {
        foreach (var id in ids)
            if (paginas.Remove(id, out var pagina)) pagina.Descartar();
    }

    public void AtualizarTema()
    {
        Temas.Aplicar(app.Config);
        Background = new SolidColorBrush(Temas.Cor(Temas.Atual(app.Config.Tema).Topo));
        cenario.Configurar(app.Config.Tema, Temas.Cor(app.Config.Destaque), app.Config.Animacoes);
        if (telaFocus) PintarDeFocus();
    }

    // ---- modo Focus ----

    private void AlternarFocus(object sender, RoutedEventArgs e)
    {
        if (telaFocus) SairDoFocus();
        else EntrarNoFocus();
    }

    // Só a interface muda aqui: quem liga o Focus de verdade é o botão da aba.
    private void EntrarNoFocus()
    {
        telaFocus = true;
        antesDoFocus = atualId;
        BotaoFocus.Tag = "ligado";
        PintarDeFocus();

        if (nebulosa is not null) Raiz.Children.Remove(nebulosa);
        nebulosa = new Nebulosa { Animar = app.Config.Animacoes, Opacity = 0 };
        Raiz.Children.Insert(1, nebulosa);
        nebulosa.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.9)));

        Menu.Visibility = Visibility.Collapsed;
        MenuFocus.Visibility = Visibility.Visible;
        MenuFocus.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.6)));
        Ir("focus");
        AtualizarVisibilidade();
    }

    private void SairDoFocus()
    {
        telaFocus = false;
        app.Motor.DesligarFoco();      // o mesmo botão desliga o Focus
        BotaoFocus.Tag = null;
        // Application.Resources é o próprio Tema.xaml: tirar a chave apagaria a cor original, então ela é devolvida
        var recursos = System.Windows.Application.Current.Resources;
        foreach (var (chave, original) in antesDoRoxo) recursos[chave] = original;
        AtualizarTema();

        if (nebulosa is { } saindo)
        {
            var sumir = new DoubleAnimation(0, TimeSpan.FromSeconds(0.5));
            sumir.Completed += (_, _) =>
            {
                Raiz.Children.Remove(saindo);
                if (nebulosa == saindo) nebulosa = null;
            };
            saindo.BeginAnimation(OpacityProperty, sumir);
        }

        MenuFocus.Visibility = Visibility.Collapsed;
        Menu.Visibility = Visibility.Visible;
        Menu.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.5)));
        Ir(antesDoFocus);
        AtualizarVisibilidade();
    }

    // as cores que o Focus troca e o tema não redefine
    private static readonly Dictionary<string, object> antesDoRoxo = new();

    private static void PintarDeFocus()
    {
        var recursos = System.Windows.Application.Current.Resources;
        foreach (var chave in new[] { "Caixa", "Borda" }) antesDoRoxo.TryAdd(chave, recursos[chave]);
        foreach (var (chave, cor) in new[]
        {
            ("Destaque", "#A855F7"), ("DestaqueSuave", "#55A855F7"), ("Lateral", "#B30E0222"),
            ("Vidro", "#A6180636"), ("Caixa", "#F21B0838"), ("Borda", "#4DC084FC"),
        }) recursos[chave] = new SolidColorBrush(Temas.Cor(cor));
    }

    private bool focoLigado;

    // O Focus ligou ou desligou, talvez sozinho.
    public void AoMudarFocus()
    {
        var caiu = focoLigado && app.Motor.Foco == EstadoFoco.Desligado && app.Motor.AvisoFoco.Length > 0;
        focoLigado = app.Motor.Foco != EstadoFoco.Desligado;
        atual?.AoAtualizar(Foto);
        if (!caiu) return;
        // saiu do jogo ou da tela cheia: o modo fecha inteiro, com o tema junto
        if (telaFocus) SairDoFocus();
        Avisar(T("Focus desligado. ") + app.Motor.AvisoFoco);
    }

    private void AtualizarVisibilidade()
    {
        var visivel = IsVisible && WindowState != WindowState.Minimized;
        app.Motor.JanelaVisivel = visivel;
        // com o editor aberto o fundo animado fica quase todo coberto: parado, sobra máquina para o vídeo
        // atrás de outra janela ninguém está olhando: o desenho fica parado até voltar para a frente
        cenario.Pausado = !visivel || !IsActive || Foto.Jogo is not null || telaFocus || tocador is not null;
        if (nebulosa is not null) nebulosa.Parada = !visivel || !IsActive || tocador is not null;
    }

    public void Receber(Instantaneo foto)
    {
        Foto = foto;
        Historia.Add((foto.Cpu, foto.RamUsada / foto.RamTotal * 100, Math.Max(0, foto.Gpu)));
        if (Historia.Count > 90) Historia.RemoveAt(0);

        StatusTexto.Text = foto.Jogo?.Nome ?? (foto.Congelados > 0 ? F($"{foto.Congelados} congelados") : T("Monitorando"));
        StatusPonto.SetResourceReference(Shape.FillProperty, foto.Jogo is not null ? "Bom" : "Destaque");

        AtualizarVisibilidade();
        if (app.Motor.JanelaVisivel) atual?.AoAtualizar(foto);
    }

    public void AoFecharJogo(Partida partida)
    {
        Avisar(F($"{partida.Jogo} fechado depois de {Ui.Tempo(TimeSpan.FromSeconds(partida.Segundos))}"));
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
        NovidadesTopo.Children.Add(Ui.Texto(F($"Free North {versao}"), 22, negrito: true));
        NovidadesTopo.Children.Add(Ui.Suave(
            app.Config.VersaoVista.Length > 0
                ? F($"Atualizado da {app.Config.VersaoVista} para a {versao}. Veja o que entrou:")
                : T("Veja o que entrou de novo nesta versão:"), 13));

        foreach (var edicao in novas)
        {
            // Quem pulou versões vê cada uma com seu título.
            if (novas.Count > 1)
            {
                var titulo = Ui.Texto(F($"Versão {edicao.Numero}"), 14, negrito: true);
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

    private Tocador? tocador;
    private bool videosNovos;     // o editor salvou algo: a lista precisa ser relida ao fechar

    public void Tocar(Gravacao.Video video)
    {
        videosNovos |= tocador?.Salvou == true;
        AreaTocador.Children.Clear();
        AreaTocador.Children.Add(tocador = new Tocador(video, FecharTocador, Tocar));
        VeuTocador.Visibility = Visibility.Visible;
        BotaoIdioma.Visibility = Visibility.Collapsed;
        AtualizarVisibilidade();
    }

    private void FecharTocador()
    {
        videosNovos |= tocador?.Salvou == true;
        tocador = null;
        AreaTocador.Children.Clear();
        VeuTocador.Visibility = Visibility.Collapsed;
        BotaoIdioma.Visibility = Visibility.Visible;
        AtualizarVisibilidade();
        if (!videosNovos) return;
        videosNovos = false;
        atual?.AoMostrar();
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
    public bool[] AtalhosDoGravador { get; } = new bool[4];

    public void RegistrarAtalhos()
    {
        var alca = new WindowInteropHelper(this).Handle;
        var opcoes = app.Config.Gravador;
        var teclas = new[] { opcoes.AtalhoGravar, opcoes.AtalhoClipe, opcoes.AtalhoPainel, opcoes.AtalhoMudo };
        SoltarAtalhos();
        for (var i = 0; i < teclas.Length; i++)
            AtalhosDoGravador[i] = teclas[i].Tecla != 0
                && Nativo.RegisterHotKey(alca, 4 + i, teclas[i].Modificadores | 0x4000, teclas[i].Tecla);
    }

    // Enquanto a pessoa escolhe uma tecla nova os atalhos ficam desligados.
    public void SoltarAtalhos()
    {
        var alca = new WindowInteropHelper(this).Handle;
        for (var i = 0; i < AtalhosDoGravador.Length; i++) UnregisterHotKey(alca, 4 + i);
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
                    app.Bandeja.Avisar(T("Apps descongelados."));
                    break;
                case 2:
                    CongelarPeloAtalho();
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
                case 7:
                    app.Gravador.AlternarMicrofone();
                    break;
            }
            tratada = true;
        }
        return IntPtr.Zero;
    }

    private async void CongelarPeloAtalho()
    {
        var quantos = await app.Motor.CongelarAgoraAsync();
        app.Bandeja.Avisar(F($"{quantos} processos congelados. Ctrl+Alt+F11 solta."));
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
        app.Bandeja.Avisar(T("Continuo funcionando aqui perto do relógio."));
    }
}
