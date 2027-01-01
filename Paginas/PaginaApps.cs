using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaApps : Pagina
{
    private static readonly double[] Larguras = { 0, 58, 72, 52, 66, 118 };
    private readonly StackPanel lista = new();
    private bool inicializacao;
    private int voltas;

    public PaginaApps(MainWindow janela) : base(janela, T("Aplicativos"), T("Veja o que tira desempenho e decida o que fica."))
    {
        var abas = Ui.Segmentos(new[] { T("Rodando agora"), T("Iniciam com o Windows") }, 0, i => { inicializacao = i == 1; Montar(Janela.Foto); });
        abas.Margin = new Thickness(0, 14, 0, 0);
        Conteudo.Children.Add(abas);
        Conteudo.Children.Add(Ui.Cartao(lista, 8));
    }

    public override void AoMostrar()
    {
        voltas = 0;
        Montar(Janela.Foto);
    }

    // Redesenha a cada 5 medições, para a lista não ficar pulando debaixo do mouse.
    public override void AoAtualizar(Instantaneo foto)
    {
        if (!inicializacao && ++voltas % 5 == 0) Montar(foto);
    }

    private void Montar(Instantaneo foto)
    {
        lista.Children.Clear();
        if (inicializacao) Inicio();
        else Rodando(foto);
    }

    private void Rodando(Instantaneo foto)
    {
        if (foto.Processos.Count == 0)
        {
            lista.Children.Add(Ui.Suave(T("Medindo...")));
            return;
        }

        var cabeca = Ui.Colunas(Larguras, Ui.Suave(T("Programa")), Ui.Suave("CPU"), Ui.Suave(T("Memória")), Ui.Suave("GPU"), Ui.Suave(T("Peso")), Ui.Suave(""));
        cabeca.Margin = new Thickness(0, 0, 0, 6);
        lista.Children.Add(cabeca);

        var mapa = foto.Processos.ToDictionary(p => p.Id);
        using var eu = Process.GetCurrentProcess();
        var sessao = eu.SessionId;
        var janelas = Janelas.Visiveis();
        var nenhum = new HashSet<int>();

        var grupos = foto.Processos
            .Where(p => p.Id > 4 && p.Nome != "Memory Compression" && p.Nome != "Registry")
            .GroupBy(p => p.Nome)
            .Select(g => (Nome: g.Key, Itens: g.ToList(), Cpu: g.Sum(p => p.Cpu), Mb: g.Sum(p => p.Memoria) / 1048576.0, Gpu: Math.Min(100, g.Sum(p => p.Gpu))))
            .OrderByDescending(g => g.Cpu * 200 + g.Mb + g.Gpu * 100)
            .Take(40);

        foreach (var g in grupos)
        {
            var motivos = g.Itens.Select(p => Protecao.Motivo(p, Config, mapa, nenhum, sessao)).ToList();
            var protegido = motivos.FirstOrDefault(m => m is not null);

            var (peso, cor) = g.Cpu > 10 || g.Mb > 1000 || g.Gpu > 15 ? (T("Alto"), "Perigo")
                : g.Cpu > 3 || g.Mb > 300 || g.Gpu > 5 ? (T("Médio"), "Aviso")
                : (T("Baixo"), "Bom");
            var marca = new StackPanel { Orientation = Orientation.Horizontal };
            marca.Children.Add(Ui.Ponto(cor));
            marca.Children.Add(Ui.Suave(peso));

            var botoes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var comJanela = g.Itens.SelectMany(p => janelas.TryGetValue(p.Id, out var j) ? j : new List<(IntPtr Janela, string Titulo)>()).ToList();
            if (protegido is null)
            {
                var nome = g.Nome;
                if (comJanela.Count > 0)
                    botoes.Children.Add(Pequeno(T("Fechar"), () =>
                    {
                        foreach (var (janela, _) in comJanela) Janelas.PedirParaFechar(janela);
                        Janela.Avisar(F($"Pedi para {nome} fechar"));
                    }));
                botoes.Children.Add(Pequeno(T("Poupar"), () =>
                {
                    Config.NuncaMexer = Config.NuncaMexer.Append(nome).Distinct().ToList();
                    Config.Salvar();
                    Janela.Avisar(F($"{nome} nunca será mexido"));
                    Montar(Janela.Foto);
                }));
            }

            var titulo = Ui.Texto(g.Itens.Count > 1 ? $"{g.Nome}  ({g.Itens.Count})" : g.Nome, 13);
            titulo.TextWrapping = TextWrapping.NoWrap;
            titulo.TextTrimming = TextTrimming.CharacterEllipsis;
            var quem = Ui.Pilha(titulo);
            if (protegido is not null) quem.Children.Add(Ui.Suave(T("Protegido: ") + protegido, 11));

            var linha = Ui.Colunas(Larguras, quem, Ui.Suave($"{g.Cpu:0.0}%"), Ui.Suave(Ui.Memoria(g.Mb)),
                Ui.Suave($"{g.Gpu:0}%"), marca, botoes);
            linha.Margin = new Thickness(0, 5, 0, 5);
            linha.MinHeight = 30;
            lista.Children.Add(linha);
        }
    }

    private static Button Pequeno(string texto, Action acao)
    {
        var botao = Ui.Botao(texto, acao, principal: false);
        botao.Padding = new Thickness(8, 3, 8, 3);
        botao.FontSize = 11.5;
        botao.Margin = new Thickness(5, 0, 0, 0);
        return botao;
    }

    private void Inicio()
    {
        var itens = Inicializacao.Listar().OrderByDescending(i => i.Ligado).ThenBy(i => i.Nome).ToList();
        var nota = Ui.Suave(T("Desligar aqui é o mesmo que desligar no Gerenciador de Tarefas. O programa continua instalado."), 12);
        nota.Margin = new Thickness(0, 0, 0, 6);
        lista.Children.Add(nota);

        foreach (var item in itens)
        {
            FrameworkElement controle = item.PodeMudar
                ? Ui.Chave(item.Ligado, v => Inicializacao.Definir(item, v))
                : Ui.Selo(item.Ligado ? T("Ligado · precisa de administrador") : T("Desligado · precisa de administrador"));
            var comando = item.Comando.Length > 80 ? item.Comando[..80] + "…" : item.Comando;
            lista.Children.Add(Ui.Linha(item.Nome, comando, controle));
        }
    }
}
