using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using FreeNorth.Gravacao;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaLimpeza : Pagina
{
    private readonly TextBlock situacao = Ui.Suave("", 12);
    private readonly TextBlock memoria = Ui.Suave("", 12);
    private static readonly int[] Horas = { 1, 6, 24, 168 }, Limites = { 0, 512, 1024, 2048, 4096 }, Pesos = { 100, 200, 500, 1024 };

    private readonly Dictionary<string, TextBlock> tamanhos = new();
    private readonly Dictionary<string, long> medidos = new();
    private readonly StackPanel pesados = new();
    private readonly Button limpar, apagarShaders, procurar;
    private bool medindo;

    public PaginaLimpeza(MainWindow janela)
        : base(janela, T("Limpeza"), T("Solta o que ocupa o disco e a memória à toa. Nada seu é apagado sem perguntar."))
    {
        // ---- automática ----
        var sozinho = Ui.Chave(Config.LimparSozinho, v => { Config.LimparSozinho = v; Config.Salvar(); });
        AutomationProperties.SetAutomationId(sozinho, "Limpeza_sozinho");
        limpar = Ui.Botao(T("Limpar agora"), PedirLimpeza);
        AutomationProperties.SetAutomationId(limpar, "Limpeza_agora");
        limpar.IsEnabled = false;
        situacao.VerticalAlignment = VerticalAlignment.Center;
        var rodape = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(limpar, Dock.Right);
        limpar.Margin = new Thickness(16, 0, 0, 0);
        rodape.Children.Add(limpar);
        rodape.Children.Add(situacao);

        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo(T("Limpeza automática")),
            Ui.Linha(T("Limpar sozinho em segundo plano"),
                T("Com o Free North aberto ou perto do relógio, nunca durante um jogo ou uma gravação. Para valer desde que o PC liga, ative Abrir junto com o Windows em Ajustes."), sozinho, separar: false),
            Escolha(T("De quanto em quanto tempo"), "Limpeza_intervalo",
                new[] { T("1 hora"), T("6 horas"), T("1 dia"), T("1 semana") }, Horas, Config.LimparACadaHoras,
                v => Config.LimparACadaHoras = v),
            rodape)));

        // ---- o que é apagado ----
        var lista = Ui.Pilha(Ui.Titulo(T("O que é apagado")));
        foreach (var (id, nome, descricao) in new[]
        {
            ("temp", T("Arquivos temporários"), T("Sobras de instaladores e programas, paradas há mais de um dia.")),
            ("windows", T("Temporários do Windows"), T("O mesmo, na pasta do próprio Windows.")),
            ("erros", T("Relatórios de erro"), T("Despejos de programas que fecharam sozinhos, com mais de três dias.")),
            ("roblox", T("Registros antigos do Roblox"), T("Anotações que o jogo faz a cada partida, com mais de três dias.")),
        })
        {
            // desligado aqui fica fora da limpeza sozinha e do botão
            var entra = Ui.Chave(!Config.NaoLimpar.Contains(id), v =>
            {
                Config.NaoLimpar = v ? Config.NaoLimpar.Where(x => x != id).ToList() : Config.NaoLimpar.Append(id).Distinct().ToList();
                Config.Salvar();
                Liberar();
            });
            AutomationProperties.SetAutomationId(entra, "Limpeza_tipo_" + id);
            var lado = new StackPanel { Orientation = Orientation.Horizontal };
            var medida = Tamanho(id);
            medida.Margin = new Thickness(0, 0, 14, 0);
            lado.Children.Add(medida);
            lado.Children.Add(entra);
            lista.Children.Add(Ui.Linha(nome, descricao, lado));
        }

        apagarShaders = Ui.Botao(T("Apagar"), PedirShaders, principal: false);
        AutomationProperties.SetAutomationId(apagarShaders, "Limpeza_shaders");
        apagarShaders.IsEnabled = false;
        var shaders = new StackPanel { Orientation = Orientation.Horizontal };
        var tamanho = Tamanho("shaders");
        tamanho.Margin = new Thickness(0, 0, 14, 0);
        shaders.Children.Add(tamanho);
        shaders.Children.Add(apagarShaders);
        lista.Children.Add(Ui.Linha(T("Caches de shader"),
            T("Só quando você pedir: os jogos refazem na próxima vez e podem engasgar um pouco. Vale se um jogo passou a travar depois de atualizar."),
            shaders, separar: false));
        Conteudo.Children.Add(Ui.Cartao(lista));

        // ---- memória ----
        var cache = Ui.Chave(Config.SoltarCache, v => { Config.SoltarCache = v; Config.Salvar(); });
        AutomationProperties.SetAutomationId(cache, "Limpeza_cache");
        var soltar = Ui.Botao(T("Soltar agora"), SoltarAgora, principal: false);
        AutomationProperties.SetAutomationId(soltar, "Limpeza_soltar");
        var linhaMemoria = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(soltar, Dock.Right);
        soltar.Margin = new Thickness(16, 0, 0, 0);
        memoria.VerticalAlignment = VerticalAlignment.Center;
        linhaMemoria.Children.Add(soltar);
        linhaMemoria.Children.Add(memoria);
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo(T("Cache da memória")),
            Ui.Linha(T("Soltar o cache quando a memória acabar"),
                T("Só com um jogo aberto. Pode diminuir engasgos em PC com pouca memória; não aumenta o FPS médio."), cache, separar: false),
            Escolha(T("Soltar quando sobrar menos de"), "Limpeza_limite",
                new[] { F($"Automático ({Ui.Memoria(Zelador.LimiteDoCache(0) / 1048576.0)})"), "512 MB", "1 GB", "2 GB", "4 GB" }, Limites, Config.SoltarAbaixoMb,
                v => Config.SoltarAbaixoMb = v),
            linhaMemoria)));

        // ---- arquivos pesados ----
        procurar = Ui.Botao(T("Procurar"), Procurar, principal: false);
        AutomationProperties.SetAutomationId(procurar, "Limpeza_procurar");
        var cabeca = Ui.Linha(T("Arquivos pesados"),
            T("Os maiores de Downloads, Vídeos, Área de Trabalho, Documentos e Imagens. Você escolhe o que vai para a Lixeira."), procurar, separar: false);
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(cabeca,
            Escolha(T("Maiores que"), "Limpeza_minimo", new[] { "100 MB", "200 MB", "500 MB", "1 GB" }, Pesos, Config.PesadoMinimoMb,
                v => { Config.PesadoMinimoMb = v; pesados.Children.Clear(); }),
            pesados)));
    }

    // Uma linha de opções: o valor escolhido é salvo na hora.
    private StackPanel Escolha(string titulo, string id, string[] rotulos, int[] valores, int atual, Action<int> mudar)
    {
        var segmentos = Ui.Segmentos(rotulos, Array.IndexOf(valores, atual), i => { mudar(valores[i]); Config.Salvar(); });
        for (var i = 0; i < segmentos.Children.Count; i++) AutomationProperties.SetAutomationId(segmentos.Children[i], id + "_" + valores[i]);
        var texto = Ui.Suave(titulo, 12);
        texto.Margin = new Thickness(0, 0, 0, 5);
        var pilha = Ui.Pilha(texto, segmentos);
        pilha.Margin = new Thickness(0, 4, 0, 4);
        return pilha;
    }

    private void Liberar() => limpar.IsEnabled = Faxina.Escolhidas(Config).Any(t => medidos.GetValueOrDefault(t.Id) > 0);

    private TextBlock Tamanho(string id)
    {
        var bloco = Ui.Suave("…", 13);
        bloco.VerticalAlignment = VerticalAlignment.Center;
        return tamanhos[id] = bloco;
    }

    public override void AoMostrar()
    {
        Situacao();
        Memoria();
        Medir();
    }

    public override void AoAtualizar(Instantaneo foto) => Memoria();

    private void Situacao() => situacao.Text = Config.FaxinaUltima is { } ultima
        ? F($"Última limpeza em {ultima:dd/MM HH:mm}: {Ui.Memoria(Config.FaxinaUltimaBytes / 1048576.0)}. No total já foram {Ui.Memoria(Config.FaxinaTotal / 1048576.0)}.")
        : T("Ainda não limpei nada neste PC.");

    private void Memoria()
    {
        memoria.Text = Aplicativo.Zelador.Memoria.Ler() is { } agora
            ? F($"Livre agora: {Ui.Memoria(agora.Livre / 1048576.0)}. Cache em espera: {Ui.Memoria(agora.EmEspera / 1048576.0)}.")
            : T("Não consegui ler a memória deste PC.");
    }

    private void SoltarAgora()
    {
        Janela.Avisar(Paginacao.SoltarEmEspera() ? T("Cache da memória solto.") : T("O Windows não deixou. O Free North precisa estar como administrador."));
        Memoria();
    }

    private async void Medir()
    {
        if (medindo) return;
        medindo = true;
        var tipos = Faxina.Tipos;
        foreach (var tipo in tipos)
        {
            var (_, bytes) = await Task.Run(() => Faxina.Medir(tipo));
            medidos[tipo.Id] = bytes;
            tamanhos[tipo.Id].Text = Ui.Memoria(bytes / 1048576.0);
        }
        medindo = false;
        Liberar();
        apagarShaders.IsEnabled = medidos["shaders"] > 0;
    }

    private void PedirLimpeza()
    {
        var escolhidas = Faxina.Escolhidas(Config);
        var total = escolhidas.Sum(t => medidos.GetValueOrDefault(t.Id));
        Janela.Confirmar(T("Apagar as sobras?"),
            F($"Cerca de {Ui.Memoria(total / 1048576.0)} das linhas ligadas. São apagados de vez, sem passar pela Lixeira."),
            T("Apagar"), () => Apagar(escolhidas));
    }

    private void PedirShaders()
    {
        if (Motor.Ultimo.Jogo is not null)
        {
            Janela.Avisar(T("Feche o jogo antes de apagar os caches de shader."));
            return;
        }
        Janela.Confirmar(T("Apagar os caches de shader?"),
            T("Na próxima vez que abrir, cada jogo refaz o dele e pode engasgar por alguns minutos."),
            T("Apagar"), () => Apagar(Faxina.Tipos.Where(t => t.Id == "shaders").ToList()));
    }

    private async void Apagar(List<Sobra> sobras)
    {
        limpar.IsEnabled = apagarShaders.IsEnabled = false;
        var (arquivos, bytes) = await Task.Run(() => Faxina.Limpar(sobras));
        Faxina.Anotar(Config, bytes);
        Situacao();
        Janela.Avisar(F($"{arquivos} arquivos apagados, {Ui.Memoria(bytes / 1048576.0)} livres. O que estava em uso ficou."));
        Medir();
    }

    private async void Procurar()
    {
        procurar.IsEnabled = false;
        pesados.Children.Clear();
        pesados.Children.Add(Ui.Suave(T("Analisando..."), 12));
        var minimo = (long)Math.Max(1, Config.PesadoMinimoMb) << 20;
        var achados = await Task.Run(() => Faxina.Pesados(minimo, 25));
        procurar.IsEnabled = true;
        pesados.Children.Clear();
        if (achados.Count == 0) pesados.Children.Add(Ui.Suave(T("Nenhum arquivo maior que isso nessas pastas."), 12));
        foreach (var achado in achados) pesados.Children.Add(Linha(achado));
    }

    private FrameworkElement Linha(ArquivoPesado achado)
    {
        var nome = Ui.Texto(Path.GetFileName(achado.Caminho), 13);
        nome.TextWrapping = TextWrapping.NoWrap;
        nome.TextTrimming = TextTrimming.CharacterEllipsis;
        var onde = Ui.Suave(Path.GetDirectoryName(achado.Caminho) ?? "", 11);
        onde.TextWrapping = TextWrapping.NoWrap;
        onde.TextTrimming = TextTrimming.CharacterEllipsis;
        var textos = Ui.Pilha(nome, onde);
        textos.ToolTip = achado.Caminho;

        var tamanho = Ui.Suave(Ui.Memoria(achado.Bytes / 1048576.0), 12.5);
        tamanho.VerticalAlignment = VerticalAlignment.Center;
        FrameworkElement linha = null!;
        var abrir = Ui.Botao(T("Abrir pasta"), () => Process.Start("explorer.exe", $"/select,\"{achado.Caminho}\""), principal: false);
        var lixeira = Ui.Botao(T("Lixeira"), () => Janela.Confirmar(T("Mandar para a Lixeira?"),
            F($"{Path.GetFileName(achado.Caminho)} ({Ui.Memoria(achado.Bytes / 1048576.0)}). Se não couber na Lixeira, o Windows pergunta antes de apagar de vez."),
            T("Mandar para a Lixeira"), () =>
            {
                if (!Videos.Excluir(achado.Caminho)) Janela.Avisar(T("Não consegui excluir. O arquivo pode estar em uso."));
                else if (!File.Exists(achado.Caminho)) pesados.Children.Remove(linha);
            }), principal: false);
        abrir.Padding = lixeira.Padding = new Thickness(10, 4, 10, 4);
        abrir.Margin = new Thickness(0, 0, 8, 0);
        tamanho.Margin = new Thickness(8, 0, 8, 0);

        linha = Ui.Colunas(new double[] { 0, 80, 110, 100 }, textos, tamanho, abrir, lixeira);
        linha.Margin = new Thickness(0, 5, 0, 5);
        return linha;
    }
}
