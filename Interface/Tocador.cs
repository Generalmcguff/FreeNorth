using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using FreeNorth.Gravacao;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Interface;

// Toca e edita um vídeo gravado, dentro do próprio programa, no formato dos editores de vídeo:
// nome e "Exportar" no topo, o vídeo, os controles de tocar e a linha do tempo com as ferramentas.
public sealed class Tocador : DockPanel
{
    private readonly Video video;
    private readonly Action fechar;
    private readonly TelaDeVideo tela;
    private readonly DispatcherTimer relogio = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly LinhaDoTempo linha = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly PainelDeEdicao exportar;
    private readonly Popup menu = new() { StaysOpen = true, AllowsTransparency = true, Placement = PlacementMode.MousePoint };
    private bool voltarDoMenu;                     // estava tocando quando o menu abriu
    private Window? janelaDona;
    private readonly Run agora = new("00:00,0"), duracao = new("");
    private readonly TextBlock iconeTocar = Icone("\uE769", 15);
    private readonly TextBlock sobre = Ui.Suave(T("Lendo o vídeo..."), 11.5);
    private readonly Button botaoExportar;
    private readonly Button[] edicao;
    private readonly Button desfazer, refazer;
    private DadosDoVideo? dados;
    private Cortes? cortes;

    // procurar: só um pulo por vez; enquanto ele não chega, guarda apenas o destino mais novo
    private bool buscando, temAlvo;
    private double alvo;
    private long buscandoDesde;
    private bool arrastando, voltarATocar;
    // enquanto se arrasta, o vídeo dá lugar a esta imagem (o player leva 160 ms por pulo; ela, uns 10)
    private readonly Image previa = new() { Visibility = Visibility.Collapsed };
    private Miniaturas? quadros;
    private double chavePrevia;
    // mouse parado um instante no meio do arrasto: o player vai até o quadro exato, que é onde o corte cai
    private readonly DispatcherTimer parado = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(140) };
    private bool exato;
    // com programas mutados, o som da prévia é este: só as trilhas que ficam
    private SomDaPrevia? som;
    private TelaDeVideo? cheia;

    public bool Salvou => exportar.Salvou;
    internal Cortes? Cortes => cortes;
    internal LinhaDoTempo Linha => linha;
    internal bool Menu => menu.IsOpen;
    internal UIElement? MenuAberto => menu.IsOpen ? menu.Child : null;
    internal bool Tocando => tela.Tocando;
    internal SomDaPrevia? Som => som;
    internal bool PlayerMudo => tela.Mudo;
    internal double PosicaoDoVideo => tela.Posicao;
    internal ImageSource? Previa => previa.Visibility == Visibility.Visible ? previa.Source : null;
    internal bool PreviaCerta => Previa is not null && quadros!.Tem(chavePrevia) && ReferenceEquals(previa.Source, quadros.Perto(chavePrevia));

    public Tocador(Video video, Action fechar, Action<Video> abrir)
    {
        (this.video, this.fechar) = (video, fechar);
        Margin = new Thickness(18, 4, 18, 14);
        Focusable = true;
        tela = new TelaDeVideo(video.Caminho);
        menu.PlacementTarget = this;
        SetDock(menu, Dock.Top);
        Children.Add(menu);

        // ---- topo ----
        var voltar = Barra(Icone("\uE72B"), T("Voltar"), T("Voltar para o gravador (Esc)"), "Tocador_fechar", fechar);
        botaoExportar = Ui.Botao("", AlternarExportar);
        botaoExportar.Content = Conteudo(Icone("\uE74E"), T("Exportar"));
        botaoExportar.Padding = new Thickness(18, 8, 18, 8);
        botaoExportar.IsEnabled = false;
        botaoExportar.Focusable = false;
        botaoExportar.ToolTip = T("Salvar um vídeo novo com os cortes, ou um menor");
        AutomationProperties.SetAutomationId(botaoExportar, "Tocador_exportar");
        var titulo = new TextBlock { Text = video.Nome, FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        titulo.SetResourceReference(TextBlock.ForegroundProperty, "Texto");
        sobre.TextWrapping = TextWrapping.NoWrap;
        var nomes = Ui.Pilha(titulo, sobre);
        nomes.VerticalAlignment = VerticalAlignment.Center;
        nomes.Margin = new Thickness(14, 0, 14, 0);
        var cima = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        SetDock(voltar, Dock.Left);
        SetDock(botaoExportar, Dock.Right);
        cima.Children.Add(voltar);
        cima.Children.Add(botaoExportar);
        cima.Children.Add(nomes);
        SetDock(cima, Dock.Top);
        Children.Add(cima);

        exportar = new PainelDeEdicao(video, caminho => abrir(Videos.Um(caminho)));
        exportar.PedirFechar += AlternarExportar;
        exportar.Mudou += () =>
        {
            // enquanto salva, a prévia para: ela e o vídeo novo disputariam a placa de vídeo e tudo engasgaria
            if (exportar.Salvando) tela.Pausar();
            voltar.Content = Conteudo(Icone("\uE72B"), exportar.Salvando ? T("Cancelar e voltar") : T("Voltar"));
            linha.IsEnabled = !exportar.Salvando;
            botaoExportar.IsEnabled = !exportar.Salvando;
            AtualizarBotoes();
        };
        SetDock(exportar, Dock.Right);
        Children.Add(exportar);

        // ---- linha do tempo e ferramentas ----
        var cortar = Barra(Icone("\uE8C6"), T("Cortar"), T("Dividir o vídeo na agulha (C)"), "Edicao_cortar", () => Editar(c => c.Dividir(linha.Em)));
        var apagar = Barra(Icone("\uE74D"), T("Apagar"), T("Tirar o pedaço onde a agulha está (Delete)"), "Edicao_apagar", ApagarOuTrazer);
        var comecar = Barra(Chaveta("{"), T("Começar aqui"), T("O vídeo novo começa na agulha (I)"), "Edicao_inicio", () => Editar(c => c.ComecarEm(linha.Em)));
        var terminar = Barra(Chaveta("}"), T("Terminar aqui"), T("O vídeo novo termina na agulha (O)"), "Edicao_fim", () => Editar(c => c.TerminarEm(linha.Em)));
        desfazer = Barra(Icone("\uE7A7"), null, T("Desfazer (Ctrl+Z)"), "Edicao_desfazer", () => cortes?.Desfazer());
        refazer = Barra(Icone("\uE7A6"), null, T("Refazer (Ctrl+Y)"), "Edicao_refazer", () => cortes?.Refazer());
        edicao = new[] { cortar, apagar, comecar, terminar };

        var ferramentas = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var peca in new UIElement[] { cortar, apagar, Divisor(), comecar, terminar, Divisor(), desfazer, refazer }) ferramentas.Children.Add(peca);
        var zoom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        zoom.Children.Add(Barra(Icone("\uE71F"), null, T("Afastar (roda do mouse)"), "Zoom_menos", () => linha.Aproximar(1.6, linha.Em)));
        zoom.Children.Add(Barra(Icone("\uE8A3"), null, T("Aproximar (roda do mouse)"), "Zoom_mais", () => linha.Aproximar(0.625, linha.Em)));
        zoom.Children.Add(Barra(Icone("\uE9A6"), null, T("Ver o vídeo inteiro"), "Zoom_tudo", linha.Ajustar));
        var barra = new DockPanel();
        SetDock(zoom, Dock.Right);
        barra.Children.Add(zoom);
        barra.Children.Add(ferramentas);
        var painel = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 6, 10, 6), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 8, 0, 0), Child = Ui.Pilha(barra, linha),
        };
        painel.SetResourceReference(Border.BackgroundProperty, "Caixa");
        painel.SetResourceReference(Border.BorderBrushProperty, "Borda");
        SetDock(painel, Dock.Bottom);
        Children.Add(painel);

        // ---- controles de tocar ----
        agora.SetResourceReference(TextElement.ForegroundProperty, "Texto");
        duracao.SetResourceReference(TextElement.ForegroundProperty, "TextoSuave");
        var tempo = new TextBlock { FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        tempo.Inlines.Add(agora);
        tempo.Inlines.Add(duracao);

        var tocar = new Button { Content = iconeTocar, ToolTip = T("Tocar ou pausar (Espaço)"), Margin = new Thickness(10, 0, 10, 0) };
        tocar.SetResourceReference(StyleProperty, "BotaoTocar");
        tocar.Click += (_, _) => Alternar();
        AutomationProperties.SetAutomationId(tocar, "Tocador_tocar");
        var meio = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        meio.Children.Add(Barra(Icone("\uE892"), null, T("Voltar 1 segundo (seta para a esquerda)"), "Tocador_voltar", () => Buscar(linha.Em - 1, false)));
        meio.Children.Add(tocar);
        meio.Children.Add(Barra(Icone("\uE893"), null, T("Avançar 1 segundo (seta para a direita)"), "Tocador_avancar", () => Buscar(linha.Em + 1, false)));

        var vista = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        vista.Children.Add(Barra(Icone("\uE740"), null, T("Tela cheia (Esc volta)"), "Tocador_telaCheia", TelaCheia));
        vista.Children.Add(Barra(Icone("\uED25"), null, T("Mostrar na pasta"), "Tocador_pasta", () => Mostrar(video.Caminho)));
        vista.Children.Add(Barra(Icone("\uE8A7"), null, T("Abrir no player do Windows"), "Tocador_fora", () =>
        {
            tela.Pausar();
            Process.Start("explorer.exe", $"\"{video.Caminho}\"");   // abre como usuário comum, não como administrador
        }));

        var controles = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        controles.ColumnDefinitions.Add(new ColumnDefinition());
        controles.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controles.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(meio, 1);
        Grid.SetColumn(vista, 2);
        controles.Children.Add(tempo);
        controles.Children.Add(meio);
        controles.Children.Add(vista);
        SetDock(controles, Dock.Bottom);
        Children.Add(controles);

        var imagem = new Grid();
        imagem.Children.Add(tela);
        imagem.Children.Add(previa);
        Children.Add(new Border { Background = Brushes.Black, Child = imagem });

        linha.Buscar += Buscar;
        linha.PedirMenu += AbrirMenu;
        linha.ComecouArrasto += () =>
        {
            arrastando = true;
            voltarATocar = tela.Tocando || voltarDoMenu;
            voltarDoMenu = false;
            menu.IsOpen = false;
            tela.Pausar();
        };
        parado.Tick += (_, _) =>
        {
            parado.Stop();
            if (!arrastando) return;
            exato = temAlvo = true;
            if (!buscando) Disparar();
        };
        linha.SoltouArrasto += () =>
        {
            parado.Stop();
            arrastando = false;
            if (voltarATocar) tela.Tocar();
        };
        tela.Buscou += Chegou;
        tela.Clicou += () =>
        {
            if (menu.IsOpen) menu.IsOpen = false;
            else Alternar();
        };
        tela.ClicouDuas += TelaCheia;
        tela.Terminou += () => { tela.Pausar(); Buscar(cortes?.Trechos()[0].Inicio ?? 0, false); };
        tela.Falhou += () => titulo.Text = T("Não consegui tocar aqui. Use o botão \"Abrir no player do Windows\".");
        relogio.Tick += (_, _) => Atualizar();
        PreviewKeyDown += AoApertar;
        PreviewMouseDown += (_, _) => { if (menu.Child?.IsMouseOver != true) menu.IsOpen = false; };
        menu.Closed += (_, _) =>
        {
            if (voltarDoMenu && !arrastando) tela.Tocar();      // fechou sem escolher nada
            voltarDoMenu = false;
        };
        void Sair(object? remetente, EventArgs e) => menu.IsOpen = false;
        Loaded += (_, _) =>
        {
            Focus();
            relogio.Start();
            Preparar();
            // o menu é uma janelinha própria: some quando se troca de programa ou se move a janela
            janelaDona = Window.GetWindow(this);
            if (janelaDona is null) return;
            janelaDona.Deactivated += Sair;
            janelaDona.LocationChanged += Sair;
        };
        Unloaded += (_, _) =>
        {
            relogio.Stop();
            parado.Stop();
            voltarDoMenu = false;
            menu.IsOpen = false;
            if (janelaDona is not null)
            {
                janelaDona.Deactivated -= Sair;
                janelaDona.LocationChanged -= Sair;
            }
            exportar.Cancelar();
            som?.Dispose();
            som = null;
            linha.Dispose();
            quadros?.Dispose();
            tela.Dispose();
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) tela.Pausar(); };
        AtualizarBotoes();
    }

    private async void Preparar()
    {
        if (dados is not null) return;
        try
        {
            // o índice de um vídeo longo é grande e o disco pode ser lento
            dados = await Task.Run(() => Editor.Examinar(video.Caminho));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Registro.Anotar("Abrir para editar: " + e.Message);
            sobre.Text = T("Este vídeo só dá para assistir: não consigo editar este arquivo.");
            return;
        }
        cortes = new Cortes(dados.Segundos, dados.Quadros);
        linha.Preparar(dados, cortes, video.Caminho);
        var altura = Math.Min(540, dados.Altura);
        quadros = new Miniaturas(video.Caminho, LinhaDoTempo.Par((double)altura * dados.Largura / dados.Altura), altura, naPlaca: true, guardar: 40);
        quadros.Chegou += () => { if (arrastando || previa.Visibility == Visibility.Visible) MostrarPrevia(); };
        quadros.Pedir(new[] { 0.0 });      // já deixa o decodificador aberto para o primeiro arrasto
        exportar.Preparar(dados, cortes);
        cortes.Mudou += () =>
        {
            linha.MontarNomes();
            linha.Redesenhar();
            exportar.Atualizar();
            AtualizarBotoes();
        };
        sobre.Text = $"{dados.Altura}p  ·  {Hora(dados.Segundos)}  ·  {PainelDeEdicao.Peso(dados.Bytes)}";
        botaoExportar.IsEnabled = true;
        AtualizarBotoes();
    }

    private void AlternarExportar()
    {
        if (exportar.Salvando) return;     // o andamento fica à vista até acabar
        exportar.Visibility = exportar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AtualizarBotoes()
    {
        var pode = cortes is not null && !exportar.Salvando;
        foreach (var b in edicao) b.IsEnabled = pode;
        desfazer.IsEnabled = pode && cortes!.PodeDesfazer;
        refazer.IsEnabled = pode && cortes!.PodeRefazer;
    }

    // Um corte na agulha: depois dele a agulha pula para onde o corte caiu de verdade.
    private void Editar(Func<Cortes, bool> corte)
    {
        if (cortes is null || exportar.Salvando) return;
        var onde = cortes.Encaixar(linha.Em);
        if (corte(cortes)) Buscar(onde, false);
    }

    private void ApagarOuTrazer()
    {
        if (cortes is null || exportar.Salvando) return;
        if (!cortes.Apagar(linha.Em)) cortes.Trazer(linha.Em);
    }

    // ---- procurar e tocar ----

    private void Buscar(double segundos, bool aproximado)
    {
        var total = linha.Total;
        if (total <= 0) return;
        alvo = Math.Clamp(segundos, 0, total);
        linha.Em = alvo;          // a agulha acompanha o mouse na hora; a imagem vem em seguida
        MostrarTempo();
        parado.Stop();
        exato = false;
        if (aproximado && quadros is not null)      // arrastando: o player fica quieto, quem mostra é a prévia
        {
            parado.Start();
            temAlvo = false;
            chavePrevia = linha.ChaveAte(alvo);
            quadros.Pedir(new[] { chavePrevia });
            MostrarPrevia();
            return;
        }
        temAlvo = true;
        if (!buscando) Disparar();
    }

    private void MostrarPrevia()
    {
        // o player já está mostrando o quadro exato: um quadro rápido que chegue atrasado não cobre
        if (exato && !temAlvo && !buscando || quadros?.Perto(chavePrevia) is not { } quadro) return;
        previa.Source = quadro;
        previa.Visibility = Visibility.Visible;
        tela.Visibility = Visibility.Hidden;
    }

    // O player chegou no ponto: se a prévia estava na frente, sai.
    private void Chegou()
    {
        buscando = false;
        if (temAlvo) Disparar();
        else if ((!arrastando || exato) && previa.Visibility == Visibility.Visible)
        {
            previa.Visibility = Visibility.Collapsed;
            tela.Visibility = Visibility.Visible;
        }
    }

    private void Disparar()
    {
        temAlvo = false;
        buscando = true;
        buscandoDesde = Environment.TickCount64;
        tela.Posicao = alvo;
    }

    internal void IrPara(double segundos) => Buscar(segundos, false);
    internal void FecharMenu() => menu.IsOpen = false;
    internal void EsquecerPrevia() => quadros?.Esquecer();

    private void Alternar()
    {
        voltarDoMenu = false;
        menu.IsOpen = false;
        if (tela.Tocando) tela.Pausar();
        else
        {
            // parado no fim ou num pedaço apagado: começa do próximo que fica
            if (cortes is not null)
            {
                var trechos = cortes.Trechos();
                var em = linha.Em;
                if (!trechos.Any(t => em >= t.Inicio - 0.05 && em < t.Fim - 0.1))
                    Buscar(trechos.FirstOrDefault(t => t.Inicio >= em - 0.05) is { Fim: > 0 } proximo ? proximo.Inicio : trechos[0].Inicio, false);
            }
            tela.Tocar();
        }
        Atualizar();
    }

    private void Atualizar()
    {
        var tocando = tela.Tocando;
        iconeTocar.Text = tocando || arrastando && voltarATocar ? "\uE769" : "\uE768";
        if (linha.Total <= 0) linha.Total = tela.Duracao;
        if (buscando && Environment.TickCount64 - buscandoDesde > 700) Chegou();     // o aviso não veio
        if (!arrastando && !buscando && linha.Total > 0) linha.Em = tela.Posicao;
        if (tocando && !arrastando && !buscando)
        {
            linha.Acompanhar();
            PularApagados();
        }
        SincronizarSom();
        MostrarTempo();
    }

    // Mutar vale na hora: com algo mutado o player se cala e tocam só as trilhas que ficam.
    private void SincronizarSom()
    {
        if (cortes is null || dados is null) return;
        var ativa = cheia ?? tela;
        var ficam = dados.Trilhas.Select(t => t.Indice).Where(i => !cortes.Mudas.Contains(i)).ToArray();
        var mutou = ficam.Length < dados.Trilhas.Count;
        ativa.Mudo = mutou && !(som?.Falhou == true && ficam.Length > 0);
        var procurando = cheia is null && (arrastando || buscando);
        if (!mutou || ficam.Length == 0 || procurando || !ativa.Tocando)
        {
            som?.Parar();
            return;
        }
        som ??= new SomDaPrevia(video.Caminho);
        var aqui = ativa.Posicao;
        // recomeça se mudou quem toca, ou se o som se afastou da imagem
        if (!som.Tocando || !som.Trilhas.SequenceEqual(ficam) || Math.Abs(som.Posicao - aqui) > 0.15) som.Tocar(ficam, aqui);
    }

    // Enquanto toca, mostra como o vídeo novo vai ficar.
    private void PularApagados()
    {
        if (cortes is not { Cortado: true }) return;
        var em = tela.Posicao;
        var trechos = cortes.Trechos();
        if (trechos.Any(t => em >= t.Inicio - 0.05 && em < t.Fim)) return;
        var proximo = trechos.FirstOrDefault(t => t.Inicio > em);
        if (proximo.Fim > 0) Buscar(proximo.Inicio, false);
        else
        {
            tela.Pausar();
            Buscar(trechos[^1].Fim, false);
        }
    }

    private void MostrarTempo()
    {
        var total = linha.Total;
        if (total <= 0) return;
        agora.Text = Cronometro(linha.Em);
        duracao.Text = "   /   " + Cronometro(total);
    }

    // ---- menu e teclado ----

    private void AbrirMenu(double t)
    {
        if (cortes is null || dados is null || exportar.Salvando) return;
        var estavaTocando = tela.Tocando || voltarDoMenu;
        voltarDoMenu = false;
        menu.IsOpen = false;
        tela.Pausar();                       // a imagem para no ponto das opções
        voltarDoMenu = estavaTocando;
        var itens = new StackPanel { Width = 250 };
        var faixas = dados.Trilhas.Where(f => linha.Escolhidas.Contains(f.Indice)).ToList();     // trilhas de som escolhidas
        var quais = faixas.Count == 0 ? "" : "  ·  " + (faixas.Count == 1 ? Tentar(faixas[0].Nome) : F($"{faixas.Count} faixas"));
        var topo = Ui.Suave(Cronometro(cortes.Encaixar(t)) + quais, 11);
        topo.TextTrimming = TextTrimming.CharacterEllipsis;
        topo.TextWrapping = TextWrapping.NoWrap;
        topo.Margin = new Thickness(10, 3, 10, 5);
        itens.Children.Add(topo);

        void Item(TextBlock icone, string texto, string atalho, string id, Action acao, bool ligado = true)
        {
            var nome = new TextBlock { Text = texto, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var tecla = Ui.Suave(atalho, 11);
            tecla.VerticalAlignment = VerticalAlignment.Center;
            var grade = new Grid();
            grade.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grade.ColumnDefinitions.Add(new ColumnDefinition());
            grade.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(nome, 1);
            Grid.SetColumn(tecla, 2);
            grade.Children.Add(icone);
            grade.Children.Add(nome);
            grade.Children.Add(tecla);
            var botao = Barra(grade, null, null, id, () =>
            {
                voltarDoMenu = false;     // escolheu: fica parado para ver o resultado
                menu.IsOpen = false;
                acao();
            });
            botao.Content = grade;
            botao.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            botao.IsEnabled = ligado;
            itens.Children.Add(botao);
        }
        void Separar()
        {
            var risco = new Rectangle { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
            risco.SetResourceReference(Shape.FillProperty, "Borda");
            itens.Children.Add(risco);
        }

        if (faixas.Count > 0)
        {
            var escolhidas = faixas.Select(f => f.Indice).ToList();
            var nome = faixas.Count == 1 ? Tentar(faixas[0].Nome) : F($"{faixas.Count} faixas");
            if (escolhidas.Any(i => !cortes.Mudas.Contains(i)))
                Item(Icone("\uE74F"), T("Mutar ") + nome, "", "Menu_mutar", () => cortes.Mutar(escolhidas, true));
            if (escolhidas.Any(i => cortes.Mudas.Contains(i)))
                Item(Icone("\uE767"), T("Voltar o som de ") + nome, "", "Menu_som", () => cortes.Mutar(escolhidas, false));
            Separar();
        }
        var fica = cortes.Em(t).Fica;
        Item(Icone("\uE8C6"), T("Cortar aqui"), "C", "Menu_cortar", () => cortes.Dividir(t), fica);
        if (fica) Item(Icone("\uE74D"), T("Apagar este pedaço"), "Del", "Menu_apagar", () => cortes.Apagar(t), cortes.Pedacos.Count(p => p.Fica) > 1);
        else Item(Icone("\uE72C"), T("Trazer este pedaço de volta"), "Del", "Menu_trazer", () => cortes.Trazer(t));
        Separar();
        Item(Chaveta("{"), T("Começar o vídeo aqui"), "I", "Menu_inicio", () => cortes.ComecarEm(t));
        Item(Chaveta("}"), T("Terminar o vídeo aqui"), "O", "Menu_fim", () => cortes.TerminarEm(t));
        if (cortes.Cortado || cortes.PodeDesfazer) Separar();
        if (cortes.Cortado) Item(Icone("\uE72C"), T("Voltar ao vídeo inteiro"), "", "Menu_inteiro", () => cortes.Restaurar());
        if (cortes.PodeDesfazer) Item(Icone("\uE7A7"), T("Desfazer"), "Ctrl+Z", "Menu_desfazer", cortes.Desfazer);

        var caixa = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(5), BorderThickness = new Thickness(1), Child = itens,
            Margin = new Thickness(10), Background = new SolidColorBrush(Color.FromRgb(0x14, 0x1A, 0x2C)),
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.55, Color = Colors.Black },
        };
        caixa.SetResourceReference(Border.BorderBrushProperty, "Borda");
        menu.Child = caixa;
        menu.IsOpen = true;
    }

    private void AoApertar(object remetente, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var editar = cortes is not null && !exportar.Salvando;
        switch (e.Key)
        {
            case Key.Escape:
                if (menu.IsOpen) menu.IsOpen = false;
                else if (exportar.Salvando) break;     // não joga fora o que está salvando
                else if (exportar.Visibility == Visibility.Visible) AlternarExportar();
                else fechar();
                break;
            case Key.Space: Alternar(); break;
            case Key.Left: Buscar(linha.Em - (shift ? 5 : 1), false); break;
            case Key.Right: Buscar(linha.Em + (shift ? 5 : 1), false); break;
            case Key.Home: Buscar(0, false); break;
            case Key.End: Buscar(linha.Total, false); break;
            case Key.C or Key.S when editar && !ctrl: Editar(c => c.Dividir(linha.Em)); break;
            case Key.Delete when editar: ApagarOuTrazer(); break;
            case Key.I when editar: Editar(c => c.ComecarEm(linha.Em)); break;
            case Key.O when editar: Editar(c => c.TerminarEm(linha.Em)); break;
            case Key.Z when editar && ctrl && !shift: cortes!.Desfazer(); break;
            case Key.Y when editar && ctrl: cortes!.Refazer(); break;
            case Key.Z when editar && ctrl && shift: cortes!.Refazer(); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---- peças ----

    private static TextBlock Icone(string letra, double tamanho = 13.5)
    {
        var icone = new TextBlock { Text = letra, FontSize = tamanho, VerticalAlignment = VerticalAlignment.Center };
        icone.SetResourceReference(TextBlock.FontFamilyProperty, "Icones");
        return icone;
    }

    // As chaves { } marcam começo e fim, como nos editores de vídeo.
    private static TextBlock Chaveta(string letra) => new()
    {
        Text = letra, FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, -2, 2, 0),
    };

    private static StackPanel Conteudo(FrameworkElement icone, string? texto)
    {
        var conteudo = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        conteudo.Children.Add(icone);
        if (texto is not null)
            conteudo.Children.Add(new TextBlock { Text = texto, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return conteudo;
    }

    private static Button Barra(FrameworkElement icone, string? texto, string? dica, string id, Action acao)
    {
        var botao = new Button();
        botao.SetResourceReference(StyleProperty, "BotaoBarra");
        if (icone is not Grid) botao.Content = Conteudo(icone, texto);
        botao.Click += (_, _) => acao();
        if (dica is not null) botao.ToolTip = dica;
        AutomationProperties.SetAutomationId(botao, id);
        return botao;
    }

    private static Rectangle Divisor()
    {
        var risco = new Rectangle { Width = 1, Height = 18, Margin = new Thickness(6, 0, 6, 0) };
        risco.SetResourceReference(Shape.FillProperty, "Borda");
        return risco;
    }

    internal static string Hora(double segundos)
    {
        var t = TimeSpan.FromSeconds(segundos + 0.05);     // 29,99 s é 0:30, não 0:29
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    // Com décimos, para os controles e a linha do tempo.
    internal static string Cronometro(double segundos)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, segundos) + 0.005);
        return t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss") + "," + (t.Milliseconds / 10).ToString("00");
    }

    public static void Mostrar(string caminho) => Process.Start("explorer.exe", $"/select,\"{caminho}\"");

    // O vídeo no monitor inteiro, sem reduzir. Volta para cá no mesmo ponto.
    private void TelaCheia()
    {
        var aqui = linha.Em;
        tela.Pausar();
        var grande = new TelaDeVideo(video.Caminho) { ComecarEm = aqui, Mudo = tela.Mudo };
        som?.Parar();
        cheia = grande;
        var janela = new Window
        {
            Title = "Free North - vídeo", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowState = WindowState.Maximized, Background = Brushes.Black, ShowInTaskbar = false,
            Owner = Window.GetWindow(this), Content = grande,
        };
        void Trocar()
        {
            if (grande.Tocando) grande.Pausar();
            else grande.Tocar();
        }
        grande.Clicou += Trocar;
        grande.ClicouDuas += janela.Close;
        janela.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) janela.Close();
            else if (e.Key == Key.Space) Trocar();
            else if (e.Key == Key.Left) grande.Posicao = Math.Max(0, grande.Posicao - 5);
            else if (e.Key == Key.Right) grande.Posicao = Math.Min(grande.Duracao, grande.Posicao + 5);
            else return;
            e.Handled = true;
        };
        janela.Closing += (_, _) =>
        {
            var onde = grande.Posicao;
            cheia = null;
            som?.Parar();
            grande.Dispose();
            Buscar(onde, false);
        };
        janela.Show();
    }
}
