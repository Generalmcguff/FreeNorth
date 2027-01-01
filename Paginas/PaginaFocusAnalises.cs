using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FreeNorth.Interface;
using FreeNorth.Nucleo;

namespace FreeNorth.Paginas;

// Quanto o modo Focus deu de FPS, ao vivo e nas vezes anteriores.
public sealed class PaginaFocusAnalises : Pagina
{
    private readonly TextBlock antes = Numero(), depois = Numero(), ganho = Numero(), ram = Numero(), processos = Numero(), servicos = Numero();
    private readonly TextBlock agora = Ui.Suave("", 13);
    private readonly Grafico grafico = new() { Height = 150 };
    private readonly StackPanel anteriores = new();
    private EstadoFoco estado;

    public PaginaFocusAnalises(MainWindow janela) : base(janela, "Análises", "Quanto o Focus liberou de FPS enquanto você joga.")
    {
        var numeros = new UniformGrid { Columns = 3, Margin = new Thickness(-7, 16, -7, 0) };
        foreach (var (titulo, valor) in new[]
        {
            ("FPS antes", antes), ("FPS com Focus", depois), ("Ganho", ganho),
            ("RAM liberada", ram), ("Processos parados", processos), ("Serviços pausados", servicos),
        })
        {
            var cartao = Ui.Cartao(Ui.Pilha(Ui.Suave(titulo), valor), 0);
            cartao.Margin = new Thickness(7, 0, 7, 14);
            numeros.Children.Add(cartao);
        }
        Conteudo.Children.Add(Ui.Cartao(agora));
        Conteudo.Children.Add(numeros);
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(Ui.Titulo("FPS na última vez"),
            Ui.Suave("O começo do gráfico é antes de congelar. Se o jogo tem limite de FPS (60, 144...), o número não passa dele.", 12),
            grafico), 2));
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(Ui.Titulo("Vezes anteriores"), anteriores)));
    }

    private static TextBlock Numero()
    {
        var texto = Ui.Texto("—", 24, negrito: true);
        texto.TextWrapping = TextWrapping.NoWrap;
        return texto;
    }

    public override void AoMostrar()
    {
        estado = Motor.Foco;
        anteriores.Children.Clear();
        var lista = HistoricoFoco.Ler().Take(10).ToList();
        if (lista.Count == 0) anteriores.Children.Add(Ui.Suave("Nenhuma ainda.", 13));
        foreach (var s in lista)
        {
            var fps = s.FpsAntes > 0 && s.FpsDepois > 0 ? $"{s.FpsAntes:0} → {s.FpsDepois:0} FPS" : "sem medida de FPS";
            anteriores.Children.Add(Ui.Linha($"{s.Jogo}  ·  {fps}",
                $"{s.Quando:dd/MM HH:mm}  ·  {Ui.Tempo(TimeSpan.FromSeconds(s.Segundos))}  ·  {Ui.Memoria(s.GbLiberados * 1024)} de RAM  ·  {s.Processos} processos parados"));
        }
        Mostrar();
    }

    public override void AoAtualizar(Instantaneo foto)
    {
        if (Motor.Foco != estado) AoMostrar();       // terminou: entra na lista
        else Mostrar();
    }

    private void Mostrar()
    {
        var s = Motor.FocoAtual ?? HistoricoFoco.Ler().FirstOrDefault();
        agora.Text = Motor.Foco switch
        {
            EstadoFoco.Ativo => $"Focus ligado agora no {s?.Jogo}.",
            EstadoFoco.Medindo => "Medindo o FPS antes de congelar...",
            EstadoFoco.Esperando => "Focus armado: volte para o jogo em tela cheia.",
            _ => s is null ? "Ligue o Focus na aba ao lado com um jogo aberto. Os números aparecem aqui." : $"Focus desligado. Números da última vez ({s.Jogo}).",
        };
        if (s is null) return;
        antes.Text = s.FpsAntes > 0 ? $"{s.FpsAntes:0}" : "—";
        depois.Text = s.FpsDepois > 0 ? $"{s.FpsDepois:0}" : "—";
        var medido = s.FpsAntes > 0 && s.FpsDepois > 0;
        ganho.Text = medido ? $"{s.FpsDepois - s.FpsAntes:+0;-0;0} FPS ({(s.FpsDepois / s.FpsAntes - 1) * 100:+0;-0;0}%)" : "—";
        ganho.SetResourceReference(TextBlock.ForegroundProperty, medido && s.FpsDepois - s.FpsAntes >= 1 ? "Bom" : "Texto");
        ram.Text = Ui.Memoria(s.GbLiberados * 1024);
        processos.Text = s.Processos.ToString();
        servicos.Text = s.Servicos.ToString();
        var serie = s.Serie.ToList();
        if (serie.Count > 1) grafico.Definir(Math.Ceiling(Math.Max(60, serie.Max() * 1.1) / 40) * 40, new Serie("FPS", "Destaque", serie, ""));
    }
}
