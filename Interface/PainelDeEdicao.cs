using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using FreeNorth.Gravacao;
using FreeNorth.Nucleo;
using SharpGen.Runtime;

namespace FreeNorth.Interface;

// Cortar, tirar o som de programas e compactar, embaixo do vídeo que está tocando. Sempre salva uma cópia.
internal sealed class PainelDeEdicao : Border
{
    private readonly Video video;
    private readonly Func<double> posicao;
    private readonly Action<string> abrir;
    private readonly HashSet<int> mudas = new();
    private readonly TextBlock trecho = Ui.Suave("", 12.5);
    private readonly TextBlock tamanho = Ui.Suave("", 12.5);
    private readonly TextBlock situacao = Ui.Suave("Lendo o vídeo...", 12.5);
    private readonly WrapPanel sons = new();
    private readonly StackPanel opcoes = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel depois = new() { Orientation = Orientation.Horizontal };
    private readonly Button salvar;
    private readonly Grid andamento = new() { Height = 6, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ScaleTransform feito = new(0, 1);
    private DadosDoVideo? dados;
    private Compactacao compactar;
    private CancellationTokenSource? cancelar;
    private bool preparado;

    public double Inicio { get; private set; }
    public double Fim { get; private set; }
    public double Total => dados?.Segundos ?? 0;
    public bool Salvando => cancelar is not null;
    public bool Salvou { get; private set; }
    public event Action? Mudou;

    public PainelDeEdicao(Video video, Func<double> posicao, Action<string> abrir)
    {
        (this.video, this.posicao, this.abrir) = (video, posicao, abrir);
        CornerRadius = new CornerRadius(12);
        Padding = new Thickness(18, 12, 18, 12);
        Margin = new Thickness(0, 12, 0, 0);
        SetResourceReference(BackgroundProperty, "Caixa");
        Visibility = Visibility.Collapsed;

        var comecar = Botao("Começar aqui", "Edicao_inicio", () =>
        {
            Inicio = Math.Clamp(Math.Floor(posicao()), 0, Math.Max(0, Total - 1));
            if (Fim < Inicio + 1) Fim = Total;
            Atualizar();
        });
        var terminar = Botao("Terminar aqui", "Edicao_fim", () =>
        {
            Fim = Math.Clamp(posicao(), Math.Min(1, Total), Total);
            if (Inicio > Fim - 1) Inicio = 0;
            Atualizar();
        });
        var inteiro = Botao("Vídeo inteiro", "Edicao_inteiro", () =>
        {
            (Inicio, Fim) = (0, Total);
            Atualizar();
        });
        trecho.VerticalAlignment = VerticalAlignment.Center;
        trecho.Margin = new Thickness(4, 0, 0, 6);
        var corte = new WrapPanel();
        foreach (var peca in new UIElement[] { comecar, terminar, inteiro, trecho }) corte.Children.Add(peca);

        var niveis = Ui.Segmentos(new[] { "Não compactar", "Leve", "Média (até 1080p)", "Forte (até 720p)" }, 0, i =>
        {
            compactar = (Compactacao)i;
            Atualizar();
        });
        tamanho.VerticalAlignment = VerticalAlignment.Center;
        tamanho.Margin = new Thickness(12, 0, 0, 2);
        var peso = new WrapPanel();
        peso.Children.Add(niveis);
        peso.Children.Add(tamanho);

        opcoes.Children.Add(Fileira("Cortar", corte));
        opcoes.Children.Add(Fileira("Som", sons));
        opcoes.Children.Add(Fileira("Tamanho", peso));

        salvar = Ui.Botao("Salvar cópia", Salvar);
        AutomationProperties.SetAutomationId(salvar, "Edicao_salvar");
        salvar.IsEnabled = false;
        situacao.VerticalAlignment = VerticalAlignment.Center;
        situacao.Margin = new Thickness(12, 0, 12, 0);
        var rodape = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(salvar, Dock.Left);
        DockPanel.SetDock(depois, Dock.Right);
        rodape.Children.Add(salvar);
        rodape.Children.Add(depois);
        rodape.Children.Add(situacao);

        var fundo = new Border { CornerRadius = new CornerRadius(3) };
        fundo.SetResourceReference(BackgroundProperty, "Trilho");
        var cheio = new Border { CornerRadius = new CornerRadius(3), RenderTransform = feito };
        cheio.SetResourceReference(BackgroundProperty, "Destaque");
        andamento.Children.Add(fundo);
        andamento.Children.Add(cheio);

        Child = Ui.Pilha(opcoes, rodape, andamento);
    }

    public async void Preparar()
    {
        if (preparado) return;
        preparado = true;
        try
        {
            // o índice de um vídeo longo é grande e o disco pode ser lento
            dados = await Task.Run(() => Editor.Examinar(video.Caminho));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Registro.Anotar("Abrir para editar: " + e.Message);
            situacao.Text = "Este vídeo não dá para editar aqui.";
            return;
        }
        (Inicio, Fim) = (0, dados.Segundos);
        MontarSons();
        opcoes.Visibility = Visibility.Visible;
        situacao.Text = "O original não muda: sai um vídeo novo na mesma pasta.";
        Atualizar();
    }

    public void Cancelar() => cancelar?.Cancel();

    // Um botão por programa gravado em separado; senão, um só para o som inteiro.
    private void MontarSons()
    {
        sons.Children.Clear();
        if (dados!.Trilhas.Count == 0)
            sons.Children.Add(Ui.Suave(dados.Separado ? "Nenhum programa em separado." : "Este vídeo não tem som.", 12));
        foreach (var (indice, nome) in dados.Trilhas)
        {
            var fora = mudas.Contains(indice);
            var botao = Botao((fora ? "\U0001F507 " : "\U0001F50A ") + nome, "Edicao_som_" + indice, () =>
            {
                if (!mudas.Remove(indice)) mudas.Add(indice);
                MontarSons();
                Atualizar();
            }, principal: !fora);
            botao.ToolTip = fora ? "Fora do vídeo novo. Clique para voltar." : "No vídeo novo. Clique para mutar.";
            sons.Children.Add(botao);
        }
        var dica = dados.Separado
            ? mudas.Count > 0 ? "O som é remontado só com os que ficaram." : ""
            : dados.Trilhas.Count > 0 ? "Para mutar um programa só, ligue \"Separar o som por programa\" (vale para as próximas gravações)." : "";
        if (dica.Length == 0) return;
        var texto = Ui.Suave(dica, 12);
        texto.VerticalAlignment = VerticalAlignment.Center;
        texto.Margin = new Thickness(4, 0, 0, 6);
        sons.Children.Add(texto);
    }

    private PedidoDeEdicao Pedido() => new(Inicio, Fim, mudas.ToList(), compactar);

    private void Atualizar()
    {
        if (dados is not null)
        {
            var inteiro = Inicio <= 0.05 && Fim >= Total - 0.05;
            var mudou = !inteiro || mudas.Count > 0 || compactar != Compactacao.Nao;
            trecho.Text = inteiro ? "Vídeo inteiro" : $"De {Tocador.Hora(Inicio)} até {Tocador.Hora(Fim)} ({Tocador.Hora(Fim - Inicio)})";
            tamanho.Text = mudou
                ? $"cerca de {Peso(Editor.Estimar(dados, Pedido()))} (o original tem {Peso(dados.Bytes)})"
                : Peso(dados.Bytes);
            salvar.IsEnabled = Salvando || mudou;
        }
        Mudou?.Invoke();
    }

    private async void Salvar()
    {
        if (cancelar is not null)
        {
            cancelar.Cancel();
            return;
        }
        var edicao = Pedido();
        var preciso = Editor.Estimar(dados!, edicao) * 13 / 10 + (200L << 20);
        try
        {
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(video.Caminho))!).AvailableFreeSpace < preciso)
            {
                situacao.Text = $"Falta espaço no disco: preciso de uns {Ui.Memoria(preciso / 1048576.0)} livres.";
                return;
            }
        }
        catch (Exception e) when (e is ArgumentException or IOException) { }     // pasta de rede

        var pedido = cancelar = new CancellationTokenSource();
        salvar.Content = "Cancelar";
        opcoes.IsEnabled = false;
        depois.Children.Clear();
        situacao.Text = "Salvando...";
        feito.ScaleX = 0;
        andamento.Visibility = Visibility.Visible;
        Atualizar();
        try
        {
            var destino = await Editor.Salvar(video.Caminho, edicao, p => Dispatcher.BeginInvoke(() =>
            {
                feito.ScaleX = p;
                if (cancelar == pedido) situacao.Text = $"Salvando... {p:P0}";
            }), pedido.Token);
            Salvou = true;
            cancelar = null;
            situacao.Text = $"Salvo: {Path.GetFileNameWithoutExtension(destino)} ({Peso(new FileInfo(destino).Length)})";
            depois.Children.Add(Botao("Ver o novo", "Edicao_verNovo", () => abrir(destino), principal: false));
            depois.Children.Add(Botao("Mostrar na pasta", "Edicao_pasta", () => Tocador.Mostrar(destino), principal: false));
        }
        catch (OperationCanceledException)
        {
            situacao.Text = "Cancelado. Nada foi salvo.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or SharpGenException or COMException)
        {
            Registro.Anotar("Editar vídeo: " + e);
            situacao.Text = "Não deu para salvar: " + e.Message;
        }
        finally
        {
            cancelar = null;
            pedido.Dispose();
            salvar.Content = "Salvar cópia";
            opcoes.IsEnabled = true;
            andamento.Visibility = Visibility.Collapsed;
            Atualizar();
        }
    }

    private static string Peso(long bytes) => bytes < 10 << 20 ? $"{bytes / 1048576.0:0.0} MB" : Ui.Memoria(bytes / 1048576.0);

    private static Button Botao(string texto, string id, Action acao, bool principal = false)
    {
        var botao = Ui.Botao(texto, acao, principal);
        botao.Margin = new Thickness(0, 0, 8, 6);
        AutomationProperties.SetAutomationId(botao, id);
        return botao;
    }

    private static FrameworkElement Fileira(string titulo, FrameworkElement conteudo)
    {
        var linha = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var nome = Ui.Texto(titulo, 13, negrito: true);
        nome.Width = 82;
        nome.VerticalAlignment = VerticalAlignment.Top;
        nome.Margin = new Thickness(0, 7, 0, 0);
        DockPanel.SetDock(nome, Dock.Left);
        linha.Children.Add(nome);
        linha.Children.Add(conteudo);
        return linha;
    }
}
