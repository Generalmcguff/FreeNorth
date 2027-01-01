using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using FreeNorth.Gravacao;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Interface;

// A coluna "Exportar" do editor: a qualidade do vídeo novo e o botão de salvar. Sempre salva uma cópia.
internal sealed class PainelDeEdicao : Border
{
    private static readonly (string Nome, string Detalhe)[] Niveis =
    {
        ("Qualidade original", "Sem perder nada"), ("Leve", "Um pouco menor"), ("Média", "Até 1080p"), ("Forte", "Até 720p, o menor"),
        ("Discord", "Menos de 20 MB"),
    };

    private readonly Video video;
    private readonly Action<string> abrir;
    private readonly RadioButton[] opcoes = new RadioButton[Niveis.Length];
    private readonly TextBlock[] pesos = new TextBlock[Niveis.Length];
    private readonly TextBlock resumo = Ui.Suave("", 12);
    private readonly TextBlock detalheDiscord = Ui.Suave(T("Menos de 20 MB"), 11);
    private readonly TextBlock situacao = Ui.Suave("", 12);
    private readonly StackPanel depois = new();
    private readonly Button salvar;
    private readonly Grid andamento = new() { Height = 4, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ScaleTransform feito = new(0, 1);
    private DadosDoVideo? dados;
    private Cortes? cortes;
    private Compactacao compactar;
    private readonly System.Windows.Controls.Primitives.ToggleButton ligaBorrao;
    private readonly Slider forca = new() { Minimum = 5, Maximum = 100, Value = 60, TickFrequency = 5, IsSnapToTickEnabled = true, IsEnabled = false };
    private readonly TextBlock porcento = Ui.Texto("60%", 12.5, negrito: true);
    private readonly TextBlock sobreDesfoque = Ui.Suave("", 11);
    private int Desfoque => ligaBorrao.IsChecked == true ? (int)forca.Value : 0;
    private CancellationTokenSource? cancelar;

    public bool Salvando => cancelar is not null;
    public bool Salvou { get; private set; }
    public event Action? Mudou;          // começou ou terminou de salvar
    public event Action? PedirFechar;

    public PainelDeEdicao(Video video, Action<string> abrir)
    {
        (this.video, this.abrir) = (video, abrir);
        Width = 280;
        CornerRadius = new CornerRadius(12);
        Padding = new Thickness(16, 12, 16, 16);
        Margin = new Thickness(12, 0, 0, 0);
        BorderThickness = new Thickness(1);
        Visibility = Visibility.Collapsed;
        SetResourceReference(BackgroundProperty, "Caixa");
        SetResourceReference(BorderBrushProperty, "Borda");

        var fechar = new Button { Content = "\uE8BB", FontSize = 10 };
        fechar.SetResourceReference(StyleProperty, "BotaoBarra");
        fechar.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty, "Icones");
        fechar.Click += (_, _) => PedirFechar?.Invoke();
        AutomationProperties.SetAutomationId(fechar, "Edicao_fechar");
        var cabeca = new DockPanel();
        DockPanel.SetDock(fechar, Dock.Right);
        cabeca.Children.Add(fechar);
        var titulo = Ui.Texto(T("Exportar"), 15, negrito: true);
        titulo.VerticalAlignment = VerticalAlignment.Center;
        cabeca.Children.Add(titulo);
        var explica = Ui.Suave(T("Sai um vídeo novo na mesma pasta. O original não muda."), 12);
        explica.Margin = new Thickness(0, 2, 0, 10);

        var lista = new StackPanel();
        for (var i = 0; i < Niveis.Length; i++)
        {
            var nivel = (Compactacao)i;
            pesos[i] = Ui.Suave("", 12);
            pesos[i].VerticalAlignment = VerticalAlignment.Center;
            var nomes = Ui.Pilha(Ui.Texto(T(Niveis[i].Nome), 13),
                nivel == Compactacao.Discord ? detalheDiscord : Ui.Suave(T(Niveis[i].Detalhe), 11));
            var linha = new DockPanel();
            DockPanel.SetDock(pesos[i], Dock.Right);
            linha.Children.Add(pesos[i]);
            linha.Children.Add(nomes);
            opcoes[i] = new RadioButton { Content = linha, GroupName = "Edicao_nivel", IsChecked = i == 0, IsEnabled = false };
            opcoes[i].SetResourceReference(StyleProperty, "OpcaoExportar");
            opcoes[i].Checked += (_, _) =>
            {
                compactar = nivel;
                Atualizar();
            };
            AutomationProperties.SetAutomationId(opcoes[i], "Edicao_nivel_" + i);
            lista.Children.Add(opcoes[i]);
        }

        // motion blur: um botão de ligar e a barra da intensidade
        ligaBorrao = Ui.Chave(false, _ => { forca.IsEnabled = ligaBorrao!.IsChecked == true; Atualizar(); });
        ligaBorrao.IsEnabled = false;
        ligaBorrao.Focusable = false;
        AutomationProperties.SetAutomationId(ligaBorrao, "Edicao_blur");
        var tituloDesfoque = new DockPanel { Margin = new Thickness(0, 10, 0, 6) };
        DockPanel.SetDock(ligaBorrao, Dock.Right);
        tituloDesfoque.Children.Add(ligaBorrao);
        var nomeDoBorrao = Ui.Texto(T("Motion blur"), 13);
        nomeDoBorrao.VerticalAlignment = VerticalAlignment.Center;
        tituloDesfoque.Children.Add(nomeDoBorrao);

        forca.SetResourceReference(StyleProperty, "Deslizante");
        forca.ValueChanged += (_, _) => { porcento.Text = $"{forca.Value:0}%"; Atualizar(); };
        AutomationProperties.SetAutomationId(forca, "Edicao_blur_forca");
        var linhaDaForca = new DockPanel();
        porcento.Width = 40;
        porcento.TextAlignment = TextAlignment.Right;
        porcento.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(porcento, Dock.Right);
        linhaDaForca.Children.Add(porcento);
        linhaDaForca.Children.Add(forca);

        sobreDesfoque.Margin = new Thickness(0, 4, 0, 2);
        lista.Children.Add(tituloDesfoque);
        lista.Children.Add(linhaDaForca);
        lista.Children.Add(sobreDesfoque);

        resumo.Margin = new Thickness(0, 6, 0, 10);
        salvar = Ui.Botao(T("Salvar cópia"), Salvar);
        salvar.IsEnabled = false;
        salvar.Focusable = false;
        salvar.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(salvar, "Edicao_salvar");

        var fundo = new Border { CornerRadius = new CornerRadius(2) };
        fundo.SetResourceReference(BackgroundProperty, "Trilho");
        var cheio = new Border { CornerRadius = new CornerRadius(2), RenderTransform = feito };
        cheio.SetResourceReference(BackgroundProperty, "Destaque");
        andamento.Children.Add(fundo);
        andamento.Children.Add(cheio);
        situacao.Margin = new Thickness(0, 10, 0, 0);
        situacao.Visibility = Visibility.Collapsed;

        Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            Content = Ui.Pilha(cabeca, explica, lista, resumo, salvar, andamento, situacao, depois),
        };
    }

    public void Preparar(DadosDoVideo dados, Cortes cortes)
    {
        (this.dados, this.cortes) = (dados, cortes);
        Liberar(true);
        Atualizar();
    }

    private void Liberar(bool sim)
    {
        foreach (var opcao in opcoes) opcao.IsEnabled = sim;
        ligaBorrao.IsEnabled = sim;
        forca.IsEnabled = sim && ligaBorrao.IsChecked == true;
    }

    public void Cancelar() => cancelar?.Cancel();

    private void Dizer(string texto)
    {
        situacao.Text = texto;
        situacao.Visibility = Visibility.Visible;
    }

    private PedidoDeEdicao Pedido(Compactacao nivel) => new(cortes!.Trechos(), cortes.Mudas.ToList(), nivel, Desfoque);

    public void Atualizar()
    {
        if (dados is null || cortes is null) return;
        var mudou = cortes.Cortado || cortes.Mudas.Count > 0 || compactar != Compactacao.Nao || Desfoque > 0;
        sobreDesfoque.Text = Desfoque == 0
            ? T("Borra os movimentos como nas edições profissionais. Feito pela placa de vídeo.")
            : F($"O vídeo continua com {dados.Fps} fps: só o que se move ganha rastro.");
        var discord = Editor.Planejar(dados, Pedido(Compactacao.Discord));
        var longo = compactar == Compactacao.Discord && discord is null;
        salvar.IsEnabled = Salvando || mudou && !longo;
        for (var i = 0; i < pesos.Length; i++)
        {
            var peso = Editor.Estimar(dados, Pedido((Compactacao)i));
            pesos[i].Text = peso > 0 ? "~ " + Peso(peso) : "—";
        }
        detalheDiscord.Text = discord is null ? T("Só até 8 minutos")
            : discord.SemRecomprimir ? T("Já cabe: sem perder nada")
            : F($"Até 20 MB: {discord.Altura}p, {discord.Fps} fps");

        var sem = dados.Trilhas.Where(t => cortes.Mudas.Contains(t.Indice)).Select(t => t.Nome).ToList();
        resumo.Text = longo ? F($"Para o Discord o vídeo precisa ter até 8 minutos (agora tem {Tocador.Hora(cortes.Duracao)}): corte um pedaço.")
            : !mudou ? T("Para salvar, faça um corte, mute um programa, ligue o motion blur ou escolha uma qualidade menor.")
            : F($"Duração: {Tocador.Hora(cortes.Duracao)} (o original tem {Tocador.Hora(dados.Segundos)})")
              + (sem.Count > 0 ? T("\nSem o som de: ") + string.Join(", ", sem.Select(Tentar)) : "");
    }

    private async void Salvar()
    {
        if (cancelar is not null)
        {
            cancelar.Cancel();
            return;
        }
        var edicao = Pedido(compactar);
        var preciso = Editor.Estimar(dados!, edicao) * 13 / 10 + (200L << 20);
        try
        {
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(video.Caminho))!).AvailableFreeSpace < preciso)
            {
                Dizer(F($"Falta espaço no disco: preciso de uns {Ui.Memoria(preciso / 1048576.0)} livres."));
                return;
            }
        }
        catch (Exception e) when (e is ArgumentException or IOException) { }     // pasta de rede

        var pedido = cancelar = new CancellationTokenSource();
        salvar.Content = T("Cancelar");
        Liberar(false);
        depois.Children.Clear();
        Dizer(T("Salvando..."));
        feito.ScaleX = 0;
        andamento.Visibility = Visibility.Visible;
        Atualizar();
        Mudou?.Invoke();
        try
        {
            var destino = await Editor.Salvar(video.Caminho, edicao, p => Dispatcher.BeginInvoke(() =>
            {
                feito.ScaleX = p;
                if (cancelar == pedido) Dizer(F($"Salvando... {p:P0}"));
            }), pedido.Token);
            Salvou = true;
            cancelar = null;
            Dizer(F($"Salvo: {Path.GetFileNameWithoutExtension(destino)} ({Peso(new FileInfo(destino).Length)})"));
            depois.Children.Add(Botao(T("Ver o vídeo novo"), "Edicao_verNovo", () => abrir(destino)));
            depois.Children.Add(Botao(T("Mostrar na pasta"), "Edicao_pasta", () => Tocador.Mostrar(destino)));
        }
        catch (OperationCanceledException)
        {
            Dizer(T("Cancelado. Nada foi salvo."));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or SharpGenException or COMException)
        {
            Registro.Anotar("Editar vídeo: " + e);
            Dizer(T("Não deu para salvar: ") + e.Message);
        }
        finally
        {
            cancelar = null;
            pedido.Dispose();
            salvar.Content = T("Salvar cópia");
            Liberar(true);
            andamento.Visibility = Visibility.Collapsed;
            Atualizar();
            Mudou?.Invoke();
        }
    }

    internal static string Peso(long bytes) => bytes < 10 << 20 ? $"{bytes / 1048576.0:0.0} MB" : Ui.Memoria(bytes / 1048576.0);

    private static Button Botao(string texto, string id, Action acao)
    {
        var botao = Ui.Botao(texto, acao, principal: false);
        botao.Margin = new Thickness(0, 8, 0, 0);
        botao.Focusable = false;
        AutomationProperties.SetAutomationId(botao, id);
        return botao;
    }
}
