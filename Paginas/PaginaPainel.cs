using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaPainel : Pagina
{
    private readonly TextBlock estado = Ui.Texto(T("Aguardando um jogo"), 21, negrito: true);
    private readonly TextBlock detalhe = Ui.Suave(T("Abra um jogo e o perfil dele entra sozinho."), 13);
    private readonly WrapPanel selos = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button desfazer;
    private readonly Bloco cpu = new(T("Processador"), "SerieCpu");
    private readonly Bloco ram = new(T("Memória"), "SerieRam");
    private readonly Bloco gpu = new(T("Placa de vídeo"), "SerieGpu");
    private readonly StackPanel achados = new();
    private readonly StackPanel gastos = new();
    private bool examinando;

    private sealed class Bloco
    {
        public readonly ContentControl Cartao;
        public readonly TextBlock Valor = Ui.Texto("—", 28, negrito: true);
        public readonly TextBlock Nota = Ui.Suave(" ", 11.5);
        public readonly Grafico Linha = new() { Eixos = false, Capacidade = 90, Height = 46, Margin = new Thickness(0, 6, 0, 0) };

        public Bloco(string titulo, string cor)
        {
            var cabeca = new StackPanel { Orientation = Orientation.Horizontal };
            cabeca.Children.Add(Ui.Ponto(cor));
            cabeca.Children.Add(Ui.Suave(titulo));
            Cartao = Ui.Cartao(Ui.Pilha(cabeca, Valor, Nota, Linha), 0);
            Cartao.Margin = new Thickness(7, 0, 7, 0);
        }
    }

    public PaginaPainel(MainWindow janela) : base(janela, T("Painel"), T("O que está acontecendo no seu PC agora"))
    {
        var congelar = Ui.Botao(T("Congelar apps agora"), PedirCongelamento);
        desfazer = Ui.Botao(T("Desfazer"), () => { Motor.Desfazer(); Janela.Avisar(T("Apps soltos")); }, principal: false);
        desfazer.Margin = new Thickness(0, 0, 10, 0);
        desfazer.Visibility = Visibility.Collapsed;

        var botoes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        botoes.Children.Add(desfazer);
        botoes.Children.Add(congelar);

        var destaque = new DockPanel();
        DockPanel.SetDock(botoes, Dock.Right);
        destaque.Children.Add(botoes);
        destaque.Children.Add(Ui.Pilha(estado, detalhe, selos));
        Conteudo.Children.Add(Ui.Cartao(destaque));

        var blocos = new UniformGrid { Columns = 3, Margin = new Thickness(-7, 16, -7, 0) };
        blocos.Children.Add(cpu.Cartao);
        blocos.Children.Add(ram.Cartao);
        blocos.Children.Add(gpu.Cartao);
        Conteudo.Children.Add(blocos);

        var baixo = new Grid();
        baixo.ColumnDefinitions.Add(new ColumnDefinition());
        baixo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        baixo.ColumnDefinitions.Add(new ColumnDefinition());
        var exame = Ui.Cartao(Ui.Pilha(Ui.Titulo(T("Diagnóstico do PC")), achados));
        var consumo = Ui.Cartao(Ui.Pilha(Ui.Titulo(T("Quem está gastando agora")), gastos));
        Grid.SetColumn(consumo, 2);
        baixo.Children.Add(exame);
        baixo.Children.Add(consumo);
        Conteudo.Children.Add(baixo);
    }

    private void PedirCongelamento()
    {
        var alvos = Motor.Alvos();
        if (alvos.Count == 0)
        {
            Janela.Avisar(T("Não há apps para congelar"));
            return;
        }
        var nomes = alvos.GroupBy(p => p.Nome).OrderByDescending(g => g.Sum(p => p.Memoria)).Select(g => g.Key).ToList();
        var exemplos = string.Join(", ", nomes.Take(8)) + (nomes.Count > 8 ? F($" e mais {nomes.Count - 8}") : "");
        Janela.Confirmar(T("Congelar apps agora?"),
            F($"Vão parar: {exemplos}.\n\nSão {alvos.Count} processos. Eles voltam como estavam quando você clicar em Desfazer.\nAtalho de emergência: Ctrl+Alt+F11."),
            T("Congelar"),
            async () => Janela.Avisar(F($"{await Motor.CongelarAgoraAsync()} processos congelados")));
    }

    public override async void AoMostrar()
    {
        if (examinando) return;
        examinando = true;
        try
        {
            var lista = await Task.Run(Diagnostico.Examinar);
            DesenharAchados(lista);
        }
        finally
        {
            examinando = false;
        }
    }

    private void DesenharAchados(List<Achado> lista)
    {
        achados.Children.Clear();
        foreach (var achado in lista.OrderBy(a => a.Bom))
        {
            var icone = Ui.Icone(achado.Bom ? "\uE73E" : "\uE7BA", 15, achado.Bom ? "Bom" : "Aviso");
            icone.Margin = new Thickness(0, 2, 12, 0);
            icone.VerticalAlignment = VerticalAlignment.Top;

            var linha = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
            DockPanel.SetDock(icone, Dock.Left);
            linha.Children.Add(icone);
            if (achado.Acao is { } acao)
            {
                var botao = Ui.Botao(achado.Botao!, () => Resolver(acao), principal: false);
                botao.Margin = new Thickness(10, 0, 0, 0);
                botao.Padding = new Thickness(11, 5, 11, 5);
                DockPanel.SetDock(botao, Dock.Right);
                linha.Children.Add(botao);
            }
            linha.Children.Add(Ui.Pilha(Ui.Texto(achado.Titulo, 13), Ui.Suave(achado.Texto, 11.5)));
            achados.Children.Add(linha);
        }
    }

    private void Resolver(string acao)
    {
        switch (acao)
        {
            case "tela": AbrirNoWindows("ms-settings:display-advanced"); break;
            case "disco": AbrirNoWindows("ms-settings:storagesense"); break;
            case "apps": case "inicio": Janela.Ir("apps"); break;
            case "captura": AjustesWindows.DesligarCaptura(true, Config); AoMostrar(); break;
            case "modojogo": AjustesWindows.DefinirModoJogo(true); AoMostrar(); break;
        }
    }

    public override void AoAtualizar(Instantaneo foto)
    {
        var parados = foto.Congelados + foto.Rebaixados;
        if (foto.Jogo is not null)
        {
            estado.Text = F($"Jogando {foto.Jogo.Nome}");
            detalhe.Text = F($"Há {Ui.Tempo(foto.Duracao)}  ·  o jogo usa {foto.JogoCpu:0}% do processador e {Ui.Memoria(foto.JogoRam * 1024)} de memória");
            if (foto.Fps is { } quadros) detalhe.Text += $"  ·  {quadros:0} FPS";
        }
        else
        {
            estado.Text = foto.Congelados > 0 ? T("Turbo ligado") : T("Aguardando um jogo");
            detalhe.Text = foto.Congelados > 0 ? T("Os apps ficam parados até você clicar em Desfazer.") : T("Abra um jogo e o perfil dele entra sozinho.");
        }

        selos.Children.Clear();
        foreach (var nota in foto.Notas) selos.Children.Add(Ui.Selo(nota));
        if (foto.Congelados > 0) selos.Children.Add(Ui.Selo(F($"{foto.Congelados} processos congelados"), "Texto"));
        if (foto.MemoriaLiberada > 0.05) selos.Children.Add(Ui.Selo(F($"{Ui.Memoria(foto.MemoriaLiberada * 1024)} liberados"), "Bom"));
        if (foto.Rebaixados > 0) selos.Children.Add(Ui.Selo(F($"{foto.Rebaixados} em modo economia"), "Texto"));
        desfazer.Visibility = parados > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (foto.Processos.Count == 0) return;
        cpu.Valor.Text = $"{foto.Cpu:0}%";
        cpu.Nota.Text = F($"{Environment.ProcessorCount} núcleos lógicos");
        ram.Valor.Text = $"{foto.RamUsada:0.0} GB";
        ram.Nota.Text = F($"de {foto.RamTotal:0.0} GB");
        gpu.Valor.Text = foto.Gpu < 0 ? "—" : $"{foto.Gpu:0}%";
        gpu.Nota.Text = foto.Gpu < 0 ? T("Sem leitura neste PC") : T("motor mais ocupado");

        var historia = Janela.Historia;
        cpu.Linha.Definir(100, new Serie(T("Processador"), "SerieCpu", historia.Select(h => h.Cpu).ToList(), "%"));
        ram.Linha.Definir(100, new Serie(T("Memória"), "SerieRam", historia.Select(h => h.Ram).ToList(), "%"));
        gpu.Linha.Definir(100, new Serie(T("Placa"), "SerieGpu", historia.Select(h => h.Gpu).ToList(), "%"));

        var grupos = foto.Processos
            .Where(p => p.Id > 4 && p.Nome != "Memory Compression" && p.Nome != "Registry")
            .GroupBy(p => p.Nome)
            .Select(g => (Nome: g.Key, Cpu: g.Sum(p => p.Cpu), Mb: g.Sum(p => p.Memoria) / 1048576.0))
            .OrderByDescending(g => g.Cpu * 200 + g.Mb)
            .Take(6);

        gastos.Children.Clear();
        foreach (var g in grupos)
        {
            var cpuTexto = Ui.Suave($"{g.Cpu:0.0}%");
            var ramTexto = Ui.Suave(Ui.Memoria(g.Mb));
            cpuTexto.HorizontalAlignment = ramTexto.HorizontalAlignment = HorizontalAlignment.Right;
            var nome = Ui.Texto(g.Nome, 13);
            nome.TextWrapping = TextWrapping.NoWrap;
            nome.TextTrimming = TextTrimming.CharacterEllipsis;
            var linha = Ui.Colunas(new double[] { 0, 52, 68 }, nome, cpuTexto, ramTexto);
            linha.Margin = new Thickness(0, 7, 0, 7);
            gastos.Children.Add(linha);
        }
    }
}
