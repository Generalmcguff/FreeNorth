using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FreeNorth.Gravacao;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using Forms = System.Windows.Forms;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed partial class PaginaGravador : Pagina
{
    private readonly ControleGravador gravador;
    private readonly TextBlock situacao = Ui.Texto("", 17, negrito: true), detalhe = Ui.Suave("", 12.5), uso = Ui.Suave("", 12.5);
    private readonly Ellipse ponto = Ui.Ponto("TextoSuave", 11);
    private readonly Button gravar, clipe;
    private readonly WrapPanel lista = new();
    private readonly TextBlock pastaVazia = Ui.Suave(T("Nenhum vídeo ainda. Aperte o atalho de gravar ou o botão acima."), 12.5);
    private bool escolhendoTecla;

    public PaginaGravador(MainWindow janela) : base(janela, T("Gravador"), T("Grave e salve os melhores momentos, sem o Xbox Game Bar"))
    {
        gravador = Aplicativo.Gravador;
        gravar = Ui.Botao(T("Gravar"), gravador.AlternarGravacao);
        clipe = Ui.Botao(T("Salvar clipe"), gravador.SalvarClipe, principal: false);
        AutomationProperties.SetAutomationId(gravar, "Gravador_gravar");
        AutomationProperties.SetAutomationId(clipe, "Gravador_clipe");
        AutomationProperties.SetAutomationId(situacao, "Gravador_situacao");
        gravador.Mudou += AoMudar;
        gravador.Salvou += AoSalvar;
    }

    private void AoMudar()
    {
        if (IsVisible) Situacao();
    }

    private void AoSalvar(string caminho, bool foiClipe)
    {
        if (IsVisible) Listar();
    }

    public override void Descartar()
    {
        gravador.Mudou -= AoMudar;
        gravador.Salvou -= AoSalvar;
    }

    private OpcoesGravador Opcoes => Config.Gravador;

    public override void AoMostrar()
    {
        Conteudo.Children.Clear();
        Conteudo.Children.Add(Agora());
        Conteudo.Children.Add(Gravados());
        Conteudo.Children.Add(Clipes());
        Conteudo.Children.Add(Imagem());
        Conteudo.Children.Add(Som());
        Conteudo.Children.Add(Teclas());
        Conteudo.Children.Add(Atalhos());
        Situacao();
        Listar();
    }

    public override void AoAtualizar(Instantaneo foto) => Situacao();

    // Depois de mudar uma opção: aplica e redesenha o que depende dela.
    private void Mudar(Action mudanca, bool redesenhar = true)
    {
        mudanca();
        gravador.Aplicar();
        if (redesenhar) Dispatcher.BeginInvoke(AoMostrar);
        else Situacao();
    }

    private UIElement Agora()
    {
        var topo = new StackPanel { Orientation = Orientation.Horizontal };
        topo.Children.Add(Solto(ponto));
        topo.Children.Add(Solto(situacao));

        var botoes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 12) };
        botoes.Children.Add(Solto(gravar));
        clipe.Margin = new Thickness(8, 0, 0, 0);
        botoes.Children.Add(Solto(clipe));
        return Ui.Cartao(Ui.Pilha(topo, (UIElement)Solto(detalhe), botoes, (UIElement)Solto(uso)));
    }

    // As peças que mudam sozinhas são reaproveitadas: tira do pai antigo antes de pôr no novo.
    private static UIElement Solto(FrameworkElement peca)
    {
        if (peca.Parent is Panel pai) pai.Children.Remove(peca);
        return peca;
    }

    private void Situacao()
    {
        var estado = gravador.Estado;
        var reserva = gravador.ReservaLigada;
        gravar.Content = gravador.Gravando ? T("Parar gravação") : T("Gravar");
        clipe.Content = F($"Salvar últimos {Minutos(Opcoes.MinutosDoClipe)}");
        clipe.IsEnabled = reserva && !estado.Salvando;
        ponto.SetResourceReference(Shape.FillProperty, gravador.Gravando ? "Perigo" : reserva ? "Bom" : "TextoSuave");

        situacao.Text = gravador.Gravando ? F($"Gravando {DateTime.Now - gravador.InicioGravacao:h\\:mm\\:ss}")
            : estado.Salvando ? T("Salvando o clipe...")
            : reserva ? T("Pronto para clipar")
            : T("Parado");
        detalhe.Text = reserva
            ? F($"Guardados {Relogio(estado.SegundosGuardados)} de {Minutos(Opcoes.MinutosDoClipe)}.")
            : Opcoes.Clipes == ModoClipes.NoJogo ? T("Os clipes começam a ser guardados quando um jogo abrir.")
            : Opcoes.Clipes == ModoClipes.Desligados ? T("Os clipes estão desligados: o gravador só trabalha quando você aperta Gravar.")
            : T("O gravador está desligado.");

        var memoria = gravador.MemoriaMb;
        uso.Text = memoria <= 0 ? T("Memória usada pelo gravador: 0 MB (desligado).")
            : F($"Memória usada pelo gravador: {Ui.Memoria(memoria)}   ·   Disco dos clipes: {Ui.Memoria(estado.BytesReserva / 1048576.0)}")
              + (estado.Fps > 0 ? F($"   ·   {estado.Fps:0} fps em {estado.Altura}p   ·   {estado.Perdidos} quadros perdidos") : "");
    }

    private UIElement Gravados()
    {
        var pasta = Opcoes.PastaEfetiva;
        var escolher = Ui.Botao(T("Escolher pasta"), () =>
        {
            var janela = new Microsoft.Win32.OpenFolderDialog { Title = T("Onde salvar os vídeos"), InitialDirectory = Directory.Exists(pasta) ? pasta : "" };
            if (janela.ShowDialog(Janela) == true) Mudar(() => Opcoes.Pasta = janela.FolderName);
        }, principal: false);
        var abrir = Ui.Botao(T("Abrir pasta"), () =>
        {
            Directory.CreateDirectory(pasta);
            AbrirNoWindows(pasta);
        }, principal: false);
        var botoes = new StackPanel { Orientation = Orientation.Horizontal };
        botoes.Children.Add(escolher);
        abrir.Margin = new Thickness(8, 0, 0, 0);
        botoes.Children.Add(abrir);

        var livre = "";
        try { livre = F($"  ·  {new DriveInfo(System.IO.Path.GetPathRoot(pasta)!).AvailableFreeSpace / 1073741824.0:0} GB livres"); }
        catch (Exception e) when (e is ArgumentException or IOException) { }

        return Ui.Cartao(Ui.Pilha(Ui.Titulo(T("Vídeos gravados")), Ui.Linha(T("Pasta"), pasta + livre, botoes), Solto(lista), Solto(pastaVazia)));
    }

    private void Listar()
    {
        lista.Children.Clear();
        lista.Margin = new Thickness(0, 12, 0, 0);
        var videos = Videos.Listar(Opcoes.PastaEfetiva, 24);
        pastaVazia.Visibility = videos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        pastaVazia.Margin = new Thickness(0, 4, 0, 0);
        foreach (var video in videos) lista.Children.Add(Cartaz(video));
    }

    private UIElement Cartaz(Video video)
    {
        var imagem = new Image { Stretch = Stretch.UniformToFill };
        var quadro = new Grid { Width = 192, Height = 108 };
        var fundo = new Border { CornerRadius = new CornerRadius(8), Background = Brushes.Black };
        quadro.Children.Add(fundo);
        quadro.Children.Add(imagem);
        quadro.Clip = new RectangleGeometry(new Rect(0, 0, 192, 108), 8, 8);
        var tocar = Ui.Icone("\uE768", 26);
        tocar.HorizontalAlignment = HorizontalAlignment.Center;
        quadro.Children.Add(tocar);
        if (video.Duracao > TimeSpan.Zero)
            quadro.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(5),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2), Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)),
                Child = Ui.Texto(video.Duracao.TotalHours >= 1 ? video.Duracao.ToString(T(@"h\:mm\:ss")) : video.Duracao.ToString(T(@"m\:ss")), 11),
            });
        _ = Carregar(imagem, video.Caminho);

        var botaoQuadro = new Button { Content = quadro, Cursor = Cursors.Hand, ToolTip = T("Tocar ") + video.Nome };
        botaoQuadro.Template = SoConteudo();
        botaoQuadro.Click += (_, _) => Janela.Tocar(video);
        AutomationProperties.SetAutomationId(botaoQuadro, "Gravador_video");

        var nome = Ui.Texto(video.Nome, 12);
        nome.TextWrapping = TextWrapping.NoWrap;
        nome.TextTrimming = TextTrimming.CharacterEllipsis;
        nome.Margin = new Thickness(0, 6, 0, 0);
        var linha = new DockPanel();
        var apagar = Pequeno("\uE74D", T("Mandar para a Lixeira"), () => Janela.Confirmar(T("Excluir este vídeo?"),
            F($"{video.Nome} vai para a Lixeira."), T("Excluir"), () =>
            {
                if (!Videos.Excluir(video.Caminho)) Janela.Avisar(T("Não consegui excluir. O vídeo está aberto?"));
                Listar();
            }));
        var mostrar = Pequeno("\uE838", T("Mostrar na pasta"), () => Tocador.Mostrar(video.Caminho));
        DockPanel.SetDock(apagar, Dock.Right);
        DockPanel.SetDock(mostrar, Dock.Right);
        linha.Children.Add(apagar);
        linha.Children.Add(mostrar);
        var info = Ui.Suave(F($"{video.Quando:dd/MM HH:mm} · {Ui.Memoria(video.Bytes / 1048576.0)}"), 11);
        info.VerticalAlignment = VerticalAlignment.Center;
        linha.Children.Add(info);

        var cartaz = Ui.Pilha(botaoQuadro, nome, linha);
        cartaz.Width = 192;
        cartaz.Margin = new Thickness(0, 0, 14, 16);
        return cartaz;
    }

    private static async System.Threading.Tasks.Task Carregar(Image imagem, string caminho) => imagem.Source = await Videos.Miniatura(caminho);

    private static ControlTemplate SoConteudo()
    {
        var modelo = new ControlTemplate(typeof(Button));
        modelo.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
        return modelo;
    }

    private static Button Pequeno(string glifo, string dica, Action acao)
    {
        var botao = new Button { Content = Ui.Icone(glifo, 13, "TextoSuave"), ToolTip = dica, Cursor = Cursors.Hand, Background = Brushes.Transparent, Padding = new Thickness(5, 2, 5, 2) };
        var modelo = new ControlTemplate(typeof(Button));
        var borda = new FrameworkElementFactory(typeof(Border));
        borda.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        borda.SetValue(Border.PaddingProperty, new Thickness(5, 3, 5, 3));
        borda.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        modelo.VisualTree = borda;
        botao.Template = modelo;
        botao.Click += (_, _) => acao();
        return botao;
    }

    private UIElement Clipes()
    {
        var quando = Ui.Segmentos(new[] { T("Desligados"), T("Quando um jogo abrir"), T("Sempre") }, (int)Opcoes.Clipes,
            i => Mudar(() => Opcoes.Clipes = (ModoClipes)i));
        var tempo = Ui.Segmentos(OpcoesGravador.Minutos.Select(Minutos).ToArray(), Math.Max(0, Array.IndexOf(OpcoesGravador.Minutos, Opcoes.MinutosDoClipe)),
            i => Mudar(() => Opcoes.MinutosDoClipe = OpcoesGravador.Minutos[i]));
        var disco = Opcoes.MegabytesPorMinuto() * Opcoes.MinutosDoClipe;
        return Ui.Cartao(Ui.Pilha(
            Ui.Titulo(T("Clipes rápidos")),
            Ui.Linha(T("Guardar os últimos minutos"), T("Fica gravando em segundo plano e só salva quando você aperta o atalho do clipe. Usa um pouco da placa de vídeo o tempo todo.")),
            quando,
            Ui.Linha(T("Quanto tempo para trás"), F($"Com as opções atuais ocupa até {Ui.Memoria(disco)} no disco, apagados sozinhos."), separar: false),
            tempo));
    }

    private UIElement Imagem()
    {
        var telas = Forms.Screen.AllScreens;
        var pilha = Ui.Pilha(
            Ui.Titulo(T("O que gravar")),
            Ui.Segmentos(new[] { T("O jogo aberto"), T("Uma tela") }, (int)Opcoes.Fonte, i => Mudar(() => Opcoes.Fonte = (FonteVideo)i)),
            Ui.Suave(Opcoes.Fonte == FonteVideo.Jogo
                ? T("Grava só a janela do jogo. Se você der Alt+Tab, o vídeo para na última imagem em vez de mostrar suas outras janelas. Sem jogo aberto, grava a tela.")
                : T("Grava tudo o que aparece na tela escolhida."), 12));
        if (Opcoes.Fonte == FonteVideo.Tela && telas.Length > 1)
        {
            var nomes = telas.Select((t, i) => F($"Tela {i + 1} ({t.Bounds.Width}x{t.Bounds.Height}){(t.Primary ? T(" principal") : "")}")).ToArray();
            var atual = Array.FindIndex(telas, t => t.DeviceName == Opcoes.Tela);
            if (atual < 0) atual = Array.FindIndex(telas, t => t.Primary);
            var escolha = Ui.Segmentos(nomes, Math.Max(0, atual), i => Mudar(() => Opcoes.Tela = telas[i].DeviceName, false));
            escolha.Margin = new Thickness(0, 8, 0, 0);
            pilha.Children.Add(escolha);
        }

        pilha.Children.Add(Ui.Linha(T("Resolução"), T("1080p é o Full HD. Num monitor 1080p, o 1440p só amplia a imagem e pesa mais."),
            Ui.Segmentos(OpcoesGravador.Alturas.Select(a => a + "p").ToArray(), Array.IndexOf(OpcoesGravador.Alturas, Opcoes.AlturaEfetiva),
                i => Mudar(() => Opcoes.Altura = OpcoesGravador.Alturas[i]))));
        pilha.Children.Add(Ui.Linha(T("Quadros por segundo"), T("Quanto mais, mais pesa no jogo. Em monitor de 144 Hz, ficam suaves 72 e 144."),
            Ui.Segmentos(OpcoesGravador.Taxas.Select(t => t + " fps").ToArray(), Math.Max(0, Array.IndexOf(OpcoesGravador.Taxas, Opcoes.Fps)),
                i => Mudar(() => Opcoes.Fps = OpcoesGravador.Taxas[i]))));
        pilha.Children.Add(Ui.Linha(T("Qualidade"), F($"Cerca de {Ui.Memoria(Opcoes.MegabytesPorMinuto())} por minuto ({OpcoesGravador.Bitrate(Opcoes.AlturaEfetiva * 16 / 9, Opcoes.AlturaEfetiva, Opcoes.FpsEfetivo, Opcoes.Qualidade) / 1_000_000} Mbps)."),
            Ui.Segmentos(new[] { T("Leve"), T("Boa"), T("Alta"), T("Máxima"), "144 Mbps" }, (int)Opcoes.Qualidade, i => Mudar(() => Opcoes.Qualidade = (Qualidade)i))));
        pilha.Children.Add(Ui.Linha(T("Mostrar o cursor do mouse"), null, Ui.Chave(Opcoes.Cursor, v => Mudar(() => Opcoes.Cursor = v, false)), separar: false));
        return Ui.Cartao(pilha);
    }

    private UIElement Som()
    {
        var pilha = Ui.Pilha(
            Ui.Titulo(T("Som")),
            Ui.Segmentos(new[] { T("Só o jogo"), T("Tudo do PC"), T("Sem som do PC") }, (int)Opcoes.Som, i => Mudar(() => Opcoes.Som = (OrigemSom)i)),
            Ui.Suave(Opcoes.Som == OrigemSom.Jogo ? T("Discord, música e avisos ficam de fora. Sem jogo aberto, grava o som do PC.")
                : Opcoes.Som == OrigemSom.Tudo ? T("Grava tudo o que sai nos seus fones ou caixas.") : T("O vídeo não leva o som do computador."), 12),
            Ui.Linha(T("Gravar o microfone"), T("Sua voz entra junto com o som."),
                Ui.Chave(Opcoes.Microfone, v => Mudar(() => Opcoes.Microfone = v))),
            Ui.Linha(T("Separar o som por programa"), T("Cada programa e o microfone ficam em uma trilha, para você mutar depois no editor do vídeo."),
                Ui.Chave(Opcoes.SepararSom, v => Mudar(() => Opcoes.SepararSom = v, false)), separar: false));

        if (Opcoes.Microfone)
        {
            var microfones = AudioWindows.Microfones();
            if (microfones.Count == 0) pilha.Children.Add(Ui.Suave(T("Nenhum microfone encontrado."), 12));
            else
            {
                var nomes = new[] { T("Padrão do Windows") }.Concat(microfones.Select(m => m.Nome)).ToArray();
                var atual = microfones.FindIndex(m => m.Id == Opcoes.MicrofoneId) + 1;
                pilha.Children.Add(Ui.Segmentos(nomes, atual, i => Mudar(() => Opcoes.MicrofoneId = i == 0 ? "" : microfones[i - 1].Id, false)));
            }
        }
        if (Opcoes.Som == OrigemSom.Tudo) pilha.Children.Add(Programas_());
        return Ui.Cartao(pilha);
    }

    // Os programas que a pessoa não quer nos vídeos: os que estão com som agora e os já mutados.
    private UIElement Programas_()
    {
        var selos = new WrapPanel();
        var caixa = Ui.Pilha(
            Ui.Linha(T("Programas nos vídeos"), T("Clique num programa para deixá-lo de fora (Discord, Spotify, navegador). Vale na hora."),
                Ui.Botao(T("Atualizar lista"), AoMostrar, principal: false), separar: false),
            selos);
        void Preencher(System.Collections.Generic.List<ProgramaComSom> comSom)
        {
            var todos = comSom.Select(p => (p.Chave, p.Nome))
                .Concat(Opcoes.ProgramasMudos.Where(m => !comSom.Any(p => p.Chave.Equals(m, StringComparison.OrdinalIgnoreCase))).Select(m => (Chave: m, Nome: m)))
                .OrderBy(p => p.Nome, StringComparer.OrdinalIgnoreCase)
                .ToList();
            selos.Children.Clear();
            if (todos.Count == 0) selos.Children.Add(Ui.Suave(T("Nenhum programa com som aberto agora."), 12));
            foreach (var (chave, nome) in todos)
            {
                var fora = Opcoes.ProgramasMudos.Contains(chave, StringComparer.OrdinalIgnoreCase);
                var botao = Ui.Botao((fora ? "\U0001F507 " : "\U0001F50A ") + nome, () =>
                {
                    gravador.MudarProgramaMudo(chave, !fora);
                    Preencher(comSom);
                }, principal: !fora);
                botao.Margin = new Thickness(0, 0, 8, 8);
                botao.ToolTip = fora ? T("Fora dos vídeos. Clique para voltar a gravar.") : T("Gravado. Clique para deixar de fora.");
                AutomationProperties.SetAutomationId(botao, "Gravador_programa_" + chave);
                selos.Children.Add(botao);
            }
        }
        Preencher(Programas.Listar());
        return caixa;
    }

    private UIElement Atalhos()
    {
        return Ui.Cartao(Ui.Pilha(
            Ui.Titulo(T("Atalhos")),
            Ui.Linha(T("Começar e parar de gravar"), Aviso(0), Tecla("Gravador_teclaGravar", Opcoes.AtalhoGravar, t => Opcoes.AtalhoGravar = t)),
            Ui.Linha(T("Salvar clipe"), Aviso(1), Tecla("Gravador_teclaClipe", Opcoes.AtalhoClipe, t => Opcoes.AtalhoClipe = t)),
            Ui.Linha(T("Opções rápidas por cima do jogo"), Aviso(2), Tecla("Gravador_teclaPainel", Opcoes.AtalhoPainel, t => Opcoes.AtalhoPainel = t)),
            Ui.Linha(T("Mutar e desmutar o microfone"), Aviso(3), Tecla("Gravador_teclaMudo", Opcoes.AtalhoMudo, t => Opcoes.AtalhoMudo = t)),
            Ui.Linha(T("A tecla do microfone muta"), Opcoes.MudoNoPc
                ? T("O microfone no PC inteiro: Discord e jogo também param de ouvir você.")
                : T("Só a sua voz nos vídeos e clipes. No Discord e no jogo continuam ouvindo."),
                Ui.Segmentos(new[] { T("No PC todo"), T("Só na gravação") }, Opcoes.MudoNoPc ? 0 : 1, i => Mudar(() =>
                {
                    gravador.SoltarMudo();
                    Opcoes.MudoNoPc = i == 0;
                })), separar: false)));
    }

    private string Aviso(int qual)
    {
        var atalho = new[] { Opcoes.AtalhoGravar, Opcoes.AtalhoClipe, Opcoes.AtalhoPainel, Opcoes.AtalhoMudo }[qual];
        return atalho.Tecla != 0 && !Janela.AtalhosDoGravador[qual]
            ? T("Outro programa já usa esta combinação. Escolha outra.")
            : T("Clique no botão e aperte a combinação. Apagar remove, Esc cancela.");
    }

    private Button Tecla(string id, Atalho atual, Action<Atalho> guardar)
    {
        var botao = Ui.Botao(atual.ToString(), () => { }, principal: false);
        botao.MinWidth = 150;
        AutomationProperties.SetAutomationId(botao, id);

        void Terminar(Atalho? novo)
        {
            if (!escolhendoTecla) return;
            escolhendoTecla = false;
            if (novo is not null)
            {
                guardar(novo);
                Config.Salvar();
            }
            Janela.RegistrarAtalhos();
            Dispatcher.BeginInvoke(AoMostrar);
        }

        botao.Click += (_, _) =>
        {
            if (escolhendoTecla) return;
            escolhendoTecla = true;
            Janela.SoltarAtalhos();
            botao.Content = T("Aperte as teclas...");
            botao.Focus();
        };
        botao.PreviewKeyDown += (_, e) =>
        {
            if (!escolhendoTecla) return;
            e.Handled = true;
            var tecla = e.Key == Key.System ? e.SystemKey : e.Key;
            if (tecla is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            if (tecla == Key.Escape) { Terminar(null); return; }
            if (tecla is Key.Back or Key.Delete) { Terminar(new Atalho()); return; }

            var teclas = Keyboard.Modifiers;
            var modificadores = (uint)((teclas.HasFlag(ModifierKeys.Alt) ? 1 : 0) | (teclas.HasFlag(ModifierKeys.Control) ? 2 : 0)
                | (teclas.HasFlag(ModifierKeys.Shift) ? 4 : 0) | (teclas.HasFlag(ModifierKeys.Windows) ? 8 : 0));
            // uma letra sozinha como atalho geral impediria de digitar
            var podeSozinha = tecla is >= Key.F1 and <= Key.F24 or Key.Pause or Key.Scroll or Key.Insert or Key.PageUp or Key.PageDown or Key.Home or Key.End;
            if (modificadores == 0 && !podeSozinha)
            {
                botao.Content = T("Use com Ctrl ou Alt");
                return;
            }
            Terminar(new Atalho(modificadores, (uint)KeyInterop.VirtualKeyFromKey(tecla)));
        };
        botao.LostKeyboardFocus += (_, _) => Terminar(null);
        return botao;
    }

    public static string Minutos(int minutos) => minutos >= 60 ? T("1 hora") : minutos + " min";

    private static string Relogio(double segundos) => TimeSpan.FromSeconds(segundos).ToString(@"m\:ss");
}
