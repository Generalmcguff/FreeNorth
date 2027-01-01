using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaAnalises : Pagina
{
    private readonly StackPanel detalhe = new();
    private readonly string grupo = Guid.NewGuid().ToString("N");

    public PaginaAnalises(MainWindow janela) : base(janela, T("Análises"), T("Quanto cada jogo gasta e quem disputa o PC com ele.")) { }

    public override void AoMostrar()
    {
        Conteudo.Children.Clear();
        detalhe.Children.Clear();
        var partidas = Historico.Ler();

        if (partidas.Count == 0)
        {
            var vazio = Ui.Pilha(Ui.Titulo(T("Nenhuma partida ainda")),
                Ui.Suave(T("Jogue com o Free North aberto. Quando o jogo fechar, o consumo dele aparece aqui."), 13));
            Conteudo.Children.Add(Ui.Cartao(vazio));
            return;
        }

        var tempoTotal = TimeSpan.FromSeconds(partidas.Sum(p => p.Segundos));
        var maisJogado = partidas.GroupBy(p => p.Jogo).OrderByDescending(g => g.Sum(p => p.Segundos)).First().Key;
        var numeros = new UniformGrid { Columns = 3, Margin = new Thickness(-7, 16, -7, 0) };
        numeros.Children.Add(Numero(T("Partidas"), partidas.Count.ToString()));
        numeros.Children.Add(Numero(T("Tempo jogado"), Ui.Tempo(tempoTotal)));
        numeros.Children.Add(Numero(T("Mais jogado"), maisJogado));
        Conteudo.Children.Add(numeros);

        Conteudo.Children.Add(PorJogo(partidas));

        var lista = new WrapPanel();
        foreach (var partida in partidas.Take(12))
        {
            var opcao = new RadioButton { Content = F($"{partida.Jogo}  ·  {partida.Inicio:dd/MM HH:mm}"), GroupName = grupo };
            opcao.SetResourceReference(StyleProperty, "Segmento");
            var esta = partida;
            opcao.Checked += (_, _) => Detalhar(esta);
            lista.Children.Add(opcao);
        }
        ((RadioButton)lista.Children[0]).IsChecked = true;
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(Ui.Titulo(T("Partidas recentes")), lista)));
        Conteudo.Children.Add(detalhe);

        var apagar = Ui.Botao(T("Apagar histórico"), () => Janela.Confirmar(T("Apagar o histórico?"),
            T("Todas as partidas registradas somem. Não dá para desfazer."), T("Apagar"),
            () => { Historico.Apagar(); AoMostrar(); }), principal: false);
        apagar.HorizontalAlignment = HorizontalAlignment.Left;
        apagar.Margin = new Thickness(0, 16, 0, 0);
        Conteudo.Children.Add(apagar);
    }

    private static ContentControl Numero(string titulo, string valor)
    {
        var numero = Ui.Texto(valor, 22, negrito: true);
        numero.TextWrapping = TextWrapping.NoWrap;
        numero.TextTrimming = TextTrimming.CharacterEllipsis;
        var cartao = Ui.Cartao(Ui.Pilha(Ui.Suave(titulo), numero), 0);
        cartao.Margin = new Thickness(7, 0, 7, 0);
        return cartao;
    }

    private static UIElement PorJogo(List<Partida> partidas)
    {
        var larguras = new double[] { 0, 64, 90, 76, 76, 78, 70 };
        Grid Linha(string cor, params string[] textos) =>
            Ui.Colunas(larguras, textos.Select(t => (FrameworkElement)Ui.Texto(t, 12.5, cor)).ToArray());

        var tabela = Ui.Pilha(Ui.Titulo(T("Comparação entre jogos")),
            Linha("TextoSuave", T("Jogo"), T("Partidas"), T("Tempo"), T("CPU média"), T("GPU média"), T("Memória"), T("FPS médio")));
        foreach (var g in partidas.GroupBy(p => p.Jogo).OrderByDescending(g => g.Sum(p => p.Segundos)))
        {
            var total = Math.Max(1, g.Sum(p => p.Segundos));
            var linha = Linha("Texto", g.Key, g.Count().ToString(), Ui.Tempo(TimeSpan.FromSeconds(g.Sum(p => p.Segundos))),
                $"{g.Sum(p => p.CpuMedia * p.Segundos) / total:0}%",
                $"{g.Sum(p => p.GpuMedia * p.Segundos) / total:0}%",
                Ui.Memoria(g.Sum(p => p.RamMedia * p.Segundos) / total * 1024),
                g.Where(p => p.FpsMedia > 0).ToList() is { Count: > 0 } medidas
                    ? $"{medidas.Sum(p => p.FpsMedia * p.Segundos) / medidas.Sum(p => p.Segundos):0}" : "—");
            linha.Margin = new Thickness(0, 7, 0, 0);
            tabela.Children.Add(linha);
        }
        return Ui.Cartao(tabela);
    }

    private void Detalhar(Partida partida)
    {
        detalhe.Children.Clear();

        if (partida.FpsMedia > 0)
        {
            var taxa = new Grafico { Height = 150, SegundosTotais = partida.Segundos };
            var maiorFps = partida.Serie.Count == 0 ? 60 : partida.Serie.Max(a => a.Fps);
            taxa.Definir(Math.Ceiling(Math.Max(60, maiorFps) / 40) * 40,
                new Serie("FPS", "SerieRam", partida.Serie.Select(a => a.Fps).ToList(), ""));
            var resumoFps = Ui.Suave(F($"Média {partida.FpsMedia:0} FPS  ·  pior momento {partida.FpsMinimo:0} FPS"), 12);
            resumoFps.Margin = new Thickness(0, 8, 0, 0);
            detalhe.Children.Add(Ui.Cartao(Ui.Pilha(Ui.Titulo(F($"FPS durante a partida de {partida.Jogo}")), taxa, resumoFps)));
        }

        var legenda = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (nome, cor) in new[] { (T("Processador"), "SerieCpu"), (T("Placa de vídeo"), "SerieGpu") })
        {
            legenda.Children.Add(Ui.Ponto(cor));
            var texto = Ui.Suave(nome);
            texto.Margin = new Thickness(0, 0, 18, 0);
            legenda.Children.Add(texto);
        }

        var uso = new Grafico { Height = 190, SegundosTotais = partida.Segundos };
        uso.Definir(100,
            new Serie("CPU", "SerieCpu", partida.Serie.Select(a => a.Cpu).ToList(), "%"),
            new Serie("GPU", "SerieGpu", partida.Serie.Select(a => a.Gpu).ToList(), "%"));

        var resumoUso = Ui.Suave(
            F($"Processador: média {partida.CpuMedia:0}%, pico {partida.CpuPico:0}%   ·   Placa de vídeo: média {partida.GpuMedia:0}%, pico {partida.GpuPico:0}%"), 12);
        resumoUso.Margin = new Thickness(0, 8, 0, 0);
        detalhe.Children.Add(Ui.Cartao(Ui.Pilha(Ui.Titulo(F($"Uso durante a partida de {partida.Jogo} (%)")), legenda, uso, resumoUso)));

        var memoria = new Grafico { Height = 140, SegundosTotais = partida.Segundos };
        memoria.Definir(Math.Max(1, Math.Ceiling(partida.RamPico * 1.2)),
            new Serie(T("Memória"), "SerieRam", partida.Serie.Select(a => a.RamGb).ToList(), " GB"));
        var resumoRam = Ui.Suave(F($"Média {Ui.Memoria(partida.RamMedia * 1024)}, pico {Ui.Memoria(partida.RamPico * 1024)}"), 12);
        resumoRam.Margin = new Thickness(0, 8, 0, 0);
        detalhe.Children.Add(Ui.Cartao(Ui.Pilha(Ui.Titulo(T("Memória do jogo (GB)")), memoria, resumoRam)));

        var apps = Ui.Pilha(Ui.Titulo(T("Quem disputou o PC com o jogo")),
            Ui.Suave(T("Barra: média de uso do processador. À direita: maior memória ocupada."), 11.5));
        var maior = Math.Max(1, partida.Apps.Count == 0 ? 1 : partida.Apps.Max(a => a.Cpu));
        foreach (var app in partida.Apps.OrderByDescending(a => a.Cpu))
        {
            var barra = Ui.Barra(app.Cpu / maior, "SerieCpu");
            barra.Margin = new Thickness(0, 0, 12, 0);
            var linha = Ui.Colunas(new double[] { 170, 0, 54, 74 }, Ui.Texto(app.Nome, 12.5), barra,
                Ui.Suave($"{app.Cpu:0.0}%"), Ui.Suave(Ui.Memoria(app.RamMb)));
            linha.Margin = new Thickness(0, 8, 0, 0);
            apps.Children.Add(linha);
        }
        detalhe.Children.Add(Ui.Cartao(apps));
    }
}
