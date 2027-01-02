using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaOtimizar : Pagina
{
    private static readonly string[] Explicacoes =
    {
        "Nada é feito com os outros programas.",
        "Os apps continuam funcionando, mas com prioridade baixa. O modo mais seguro: música, chamadas e downloads seguem.",
        "Os apps param como se estivessem fechados: não usam o processador e liberam boa parte da memória. Depois voltam abertos, do jeito que estavam. Enquanto isso não respondem nem baixam nada.",
        "Apps com janela recebem o pedido para fechar (podem perguntar se você quer salvar) e os de segundo plano são congelados. Libera memória, mas você abre tudo de novo depois.",
    };

    private readonly ContentControl escolha = new() { Focusable = false, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock explicacao = Ui.Suave("", 12.5);
    private readonly StackPanel afetados = new();
    private readonly StackPanel windows = new();
    private readonly TextBlock oPc = Ui.Suave("", 12.5), porte = Ui.Texto("", 13.5, negrito: true);
    private readonly Button usar;
    private Pc? pc;

    public PaginaOtimizar(MainWindow janela) : base(janela, T("Otimizar"), T("Só o que tem efeito de verdade, e tudo pode ser desfeito."))
    {
        usar = Ui.Botao(T("Ver o recomendado"), Recomendar, principal: false);
        System.Windows.Automation.AutomationProperties.SetAutomationId(usar, "Otimizar_recomendado");
        usar.IsEnabled = false;
        oPc.TextWrapping = porte.TextWrapping = TextWrapping.Wrap;
        var ficha = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(usar, Dock.Right);
        usar.Margin = new Thickness(16, 0, 0, 0);
        ficha.Children.Add(usar);
        ficha.Children.Add(Ui.Pilha(porte, oPc));
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(Ui.Titulo(T("Seu PC")), ficha)));

        MontarEscolha();
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo(T("Apps em segundo plano quando um jogo abre")),
            escolha,
            explicacao,
            Ui.Linha(T("Liberar a memória dos apps congelados"), T("O Windows guarda o conteúdo comprimido ou no disco e devolve quando o app volta. Nada se perde enquanto o PC continuar ligado."),
                Ui.Chave(Config.LiberarMemoria, v => { Config.LiberarMemoria = v; Config.Salvar(); })),
            Ui.Linha(T("Soltar os apps quando eu sair do jogo"), T("No Alt+Tab tudo volta a responder; ao voltar para o jogo, para de novo."),
                Ui.Chave(Config.DescongelarAoSair, v => { Config.DescongelarAoSair = v; Config.Salvar(); })),
            Ui.Linha(T("Não mexer na voz"), T("Discord, TeamSpeak e Mumble continuam."),
                Ui.Chave(Config.ManterVoz, v => { Config.ManterVoz = v; Config.Salvar(); MostrarAfetados(); })),
            Ui.Linha(T("Não mexer na música"), T("Spotify, Deezer e outros continuam tocando."),
                Ui.Chave(Config.ManterMusica, v => { Config.ManterMusica = v; Config.Salvar(); MostrarAfetados(); })),
            Ui.Linha(T("Não mexer nos navegadores"), T("Ligue se você assiste algo enquanto joga."),
                Ui.Chave(Config.ManterNavegador, v => { Config.ManterNavegador = v; Config.Salvar(); MostrarAfetados(); }), separar: false))));

        var lista = new DockPanel();
        var atualizar = Ui.Botao(T("Atualizar lista"), MostrarAfetados, principal: false);
        DockPanel.SetDock(atualizar, Dock.Right);
        lista.Children.Add(atualizar);
        lista.Children.Add(Ui.Pilha(Ui.Titulo(T("Quem seria afetado agora")),
            Ui.Suave(T("Sempre ficam de fora: Windows, anti-cheat, Steam, Riot, Epic e outros lançadores, drivers, áudio, mouse e teclado, antivírus, VPN, gravação, OneDrive e tudo que roda como administrador."), 11.5)));
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(lista, afetados)));

        Conteudo.Children.Add(Ui.Cartao(windows));

        var fora = Ui.Pilha(Ui.Titulo(T("O que deixamos de fora, de propósito")));
        foreach (var (titulo, motivo) in new[]
        {
            (T("Esvaziar a RAM de apps funcionando"), T("Eles puxam tudo de volta na hora e isso causa travadas. Só sai da memória o que está congelado.")),
            (T("Ajuste de \"timer resolution\""), T("Desde o Windows 10 2004 um programa não muda mais o relógio dos outros.")),
            (T("Listas de FastFlags \"mágicas\" do Roblox"), T("O jogo ignora o que não está na lista liberada por ele. As que ele libera estão na aba Jogos.")),
            (T("Truques de registro \"mágicos\""), T("Sem ganho comprovado e difíceis de desfazer.")),
        })
            fora.Children.Add(Ui.Linha(titulo, motivo, separar: false));
        Conteudo.Children.Add(Ui.Cartao(fora));
    }

    private async void Examinar()
    {
        pc ??= await Task.Run(MeuPc.Examinar);
        porte.Text = pc.Porte switch
        {
            Porte.Basico => T("PC básico"), Porte.Intermediario => T("PC intermediário"), _ => T("PC forte"),
        };
        oPc.Text = F($"{pc.Nucleos} núcleos  ·  {pc.MemoriaGb:0.0} GB de memória  ·  {pc.Placa}  ·  monitor {pc.TelaAltura}p {pc.TelaHz} Hz");
        usar.IsEnabled = true;
    }

    // Mostra o que vai mudar e só muda se a pessoa confirmar.
    private void Recomendar()
    {
        if (pc is null) return;
        var r = MeuPc.Para(pc);
        var roblox = r.AjustesRoblox.Length == 0 ? T("Nenhum") : r.AjustesRoblox == Roblox.Maximo ? T("Máximo de FPS") : T("Equilibrado");
        var qualidade = r.Qualidade switch { Gravacao.Qualidade.Leve => T("Leve"), Gravacao.Qualidade.Boa => T("Boa"), _ => T("Alta") };
        var linhas = string.Join("\n",
            F($"Roblox, ajustes de FastFlags: {roblox}"),
            F($"Gravador: {r.Altura}p, {r.Fps} fps, qualidade {qualidade}"),
            r.Animacoes ? T("Animações do app: ligadas") : T("Animações do app: desligadas"),
            r.SoltarCache ? T("Soltar o cache da memória: ligado") : T("Soltar o cache da memória: desligado"));
        Janela.Confirmar(T("Usar o recomendado para este PC?"), linhas + "\n\n" + T("Você pode mudar cada um depois, na aba dele."), T("Usar"), () =>
        {
            var roblox = MeuPc.Aplicar(r, Config);
            Aplicativo.Gravador.Aplicar();
            Janela.AtualizarTema();
            Janela.Refazer("limpeza", "temas");
            Janela.Avisar(roblox == SituacaoRoblox.Falhou
                ? T("Não consegui mudar os arquivos do Roblox. Detalhes em registro.txt.")
                : T("Pronto: ajustes aplicados."));
        });
    }

    public override void AoMostrar()
    {
        Examinar();
        MontarEscolha();
        MostrarAfetados();
        MontarWindows();
    }

    private void MontarEscolha()
    {
        escolha.Content = Ui.Segmentos(new[] { T("Não mexer"), T("Economia"), T("Congelar"), T("Fechar") }, (int)Config.Fundo, Escolher);
        explicacao.Text = T(Explicacoes[(int)Config.Fundo]);
    }

    private void Escolher(int indice)
    {
        var modo = (ModoFundo)indice;
        void Definir()
        {
            Config.Fundo = modo;
            Config.Salvar();
            explicacao.Text = T(Explicacoes[indice]);
        }

        if (modo == ModoFundo.Fechar)
            Janela.Confirmar(T("Fechar os apps ao jogar?"),
                T("Quando um jogo abrir, o Free North vai pedir para os programas com janela fecharem. Salve seus trabalhos antes de jogar."),
                T("Usar Fechar"), Definir, MontarEscolha);
        else
            Definir();
    }

    private void MostrarAfetados()
    {
        afetados.Children.Clear();
        var grupos = Motor.Alvos().GroupBy(p => p.Nome)
            .Select(g => (Nome: g.Key, Quantos: g.Count(), Mb: g.Sum(p => p.Memoria) / 1048576.0))
            .OrderByDescending(g => g.Mb)
            .ToList();

        var resumo = Ui.Texto(grupos.Count == 0
            ? T("Nenhum app para mexer no momento.")
            : F($"{grupos.Count} programas, {Ui.Memoria(grupos.Sum(g => g.Mb))} de memória em uso."), 13);
        resumo.Margin = new Thickness(0, 10, 0, 4);
        afetados.Children.Add(resumo);

        foreach (var g in grupos.Take(30))
        {
            var poupar = Ui.Botao(T("Nunca mexer"), () => Poupar(g.Nome), principal: false);
            poupar.Padding = new Thickness(10, 4, 10, 4);
            var memoria = Ui.Suave(Ui.Memoria(g.Mb));
            var linha = Ui.Colunas(new double[] { 0, 90, 80, 110 },
                Ui.Texto(g.Nome, 13), Ui.Suave(g.Quantos == 1 ? T("1 processo") : F($"{g.Quantos} processos")), memoria, poupar);
            linha.Margin = new Thickness(0, 4, 0, 4);
            afetados.Children.Add(linha);
        }

        Selos(T("Sua lista (clique para tirar)"), Config.NuncaMexer, nome => Config.NuncaMexer = Config.NuncaMexer.Where(x => x != nome).ToList());
        Selos(T("Ficam abertos porque atrasavam o teclado (clique para tirar)"), Config.EscutamTeclado,
            nome => Config.EscutamTeclado = Config.EscutamTeclado.Where(x => x != nome).ToList());
    }

    private void Selos(string titulo, System.Collections.Generic.List<string> nomes, Action<string> tirarDaLista)
    {
        if (nomes.Count == 0) return;
        var minha = Ui.Texto(titulo, 12.5, "TextoSuave");
        minha.Margin = new Thickness(0, 12, 0, 6);
        afetados.Children.Add(minha);
        var selos = new WrapPanel();
        foreach (var nome in nomes)
        {
            var tirar = Ui.Botao(nome + "  ✕", () =>
            {
                tirarDaLista(nome);
                Config.Salvar();
                MostrarAfetados();
            }, principal: false);
            tirar.Padding = new Thickness(10, 4, 10, 4);
            tirar.Margin = new Thickness(0, 0, 6, 6);
            selos.Children.Add(tirar);
        }
        afetados.Children.Add(selos);
    }

    private void Poupar(string nome)
    {
        Config.NuncaMexer = Config.NuncaMexer.Append(nome).Distinct().ToList();
        Config.Salvar();
        MostrarAfetados();
    }

    private void MontarWindows()
    {
        windows.Children.Clear();
        windows.Children.Add(Ui.Titulo(T("Windows")));
        windows.Children.Add(Ui.Linha(T("Modo de Jogo do Windows"), T("Reduz tarefas do sistema durante a partida."),
            Ui.Chave(AjustesWindows.ModoJogo, AjustesWindows.DefinirModoJogo)));
        windows.Children.Add(Ui.Linha(T("Desligar captura da Xbox Game Bar"), T("Para a gravação em segundo plano. Você perde o atalho de gravar clipes dela."),
            Ui.Chave(AjustesWindows.CapturaDesligada, v => AjustesWindows.DesligarCaptura(v, Config))));
        windows.Children.Add(Ui.Linha(T("Reduzir efeitos visuais"), T("Tira a transparência e as animações do Windows. Ajuda mais em PCs fracos."),
            Ui.Chave(AjustesWindows.EfeitosReduzidos, v =>
            {
                if (Reversivel.QuantosCongelados > 0) Motor.Desfazer();
                AjustesWindows.ReduzirEfeitos(v);
            })));
        windows.Children.Add(Ui.Linha(T("Agendamento de GPU por hardware"), T("Só o Windows muda isso, e ele pede para reiniciar."),
            Ui.Botao(T("Abrir"), () => AbrirNoWindows("ms-settings:display-advancedgraphics"), principal: false)));
        windows.Children.Add(Ui.Linha(T("Taxa de atualização do monitor"), T("Monitor de 144 Hz configurado em 60 Hz é mais comum do que parece."),
            Ui.Botao(T("Abrir"), () => AbrirNoWindows("ms-settings:display-advanced"), principal: false), separar: false));
    }
}
