using System;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;

namespace FreeNorth.Paginas;

public sealed class PaginaAjustes : Pagina
{
    private static bool pediuFps;

    public PaginaAjustes(MainWindow janela) : base(janela, "Ajustes", "Comportamento do programa") { }

    public override void AoMostrar()
    {
        Conteudo.Children.Clear();

        var testar = Ui.Botao("Testar", () => Aplicativo.Bandeja.Avisar(App.AvisoDeJogo), principal: false);
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo("Avisos"),
            Ui.Linha("Avisar quando um jogo abrir", "Notificação do Windows: \"Jogo Aberto!, programa conectado e funcionando\".",
                Ui.Chave(Config.Notificar, v => { Config.Notificar = v; Config.Salvar(); })),
            Ui.Linha("Testar a notificação", "Se o Assistente de Foco do Windows estiver ligado, o aviso vai direto para a Central de Ações.",
                testar, separar: false))));

        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo("Barrinha no jogo"),
            Ui.Linha("Mostrar no topo da tela enquanto joga", "FPS, ping, processador e os botões de congelar e descongelar.",
                Ui.Chave(Config.BarraNoJogo, v => { Config.BarraNoJogo = v; Config.Salvar(); })),
            Ui.Linha("Ver como ela é", "Aparece por 8 segundos.",
                Ui.Botao("Ver", () => Aplicativo.Barra.Previa(8), principal: false)),
            MedidorDeFps(),
            Ui.Linha("Atalhos", "Ctrl+Alt+F9 esconde ou mostra  ·  Ctrl+Alt+F10 congela  ·  Ctrl+Alt+F11 descongela. Úteis quando o jogo prende o mouse."),
            Ui.Linha("Não apareceu no jogo?", "Use o modo \"tela cheia em janela\" (sem bordas). Em tela cheia exclusiva o Windows não desenha nada por cima. O ping é até a internet (1.1.1.1), não até o servidor do jogo.",
                separar: false))));

        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo("Funcionamento"),
            Ui.Linha("Iniciar com o Windows", "Abre escondido, perto do relógio.", Ui.Chave(AutoInicio.Ligado, AutoInicio.Definir)),
            Ui.Linha("Fechar manda para a bandeja", "O programa precisa estar rodando para reconhecer os jogos.",
                Ui.Chave(Config.FecharParaBandeja, v => { Config.FecharParaBandeja = v; Config.Salvar(); })),
            Ui.Linha("Atalho de emergência: Ctrl + Alt + F11",
                Janela.AtalhoAtivo ? "Solta todos os apps congelados, de qualquer lugar." : "Outro programa já usa este atalho. Use o ícone perto do relógio.",
                Ui.Selo(Janela.AtalhoAtivo ? "Ativo" : "Indisponível", Janela.AtalhoAtivo ? "Bom" : "Aviso")),
            Ui.Linha("Pasta de dados", Config.Pasta, Ui.Botao("Abrir", () => AbrirNoWindows(Config.Pasta), principal: false), separar: false))));

        Conteudo.Children.Add(Atualizacoes());

        var sobre = Ui.Pilha(
            Ui.Titulo("Sobre"),
            Ui.Texto($"Free North {Atualizador.Atual}", 13),
            Ui.Suave("Não injeta nada nos jogos nem lê a memória deles: usa apenas funções do próprio Windows. Nenhum programa pode garantir como cada anti-cheat vai reagir no futuro.", 12));
        var marca = Ui.Logo(44);
        marca.HorizontalAlignment = HorizontalAlignment.Left;
        marca.Margin = new Thickness(0, 0, 0, 8);
        sobre.Children.Insert(1, marca);
        Conteudo.Children.Add(Ui.Cartao(sobre));
    }

    private FrameworkElement MedidorDeFps()
    {
        if (PermissaoFps.NoGrupo)
            return Ui.Linha("Medidor de FPS", "Pronto para medir.", Ui.Selo("Ativo", "Bom"));
        if (pediuFps)
            return Ui.Linha("Medidor de FPS", "Permissão dada. Saia da sua conta do Windows e entre de novo (ou reinicie) para valer.",
                Ui.Selo("Falta reiniciar", "Aviso"));

        return Ui.Linha("Medidor de FPS",
            "O Windows só deixa medir quem está no grupo \"Usuários de log de desempenho\". O botão pede a permissão de administrador uma vez.",
            Ui.Botao("Ativar", () =>
            {
                pediuFps = PermissaoFps.Pedir();
                if (!pediuFps) Janela.Avisar("A permissão não foi dada");
                AoMostrar();
            }));
    }

    private UIElement Atualizacoes()
    {
        var estado = Ui.Suave($"Versão instalada: {Atualizador.Atual}. O programa também procura toda vez que abre.", 12);
        Button botao = null!;
        botao = Ui.Botao("Procurar agora", async () =>
        {
            botao.IsEnabled = false;
            estado.Text = "Procurando...";
            var novidade = await Atualizador.Procurar();
            botao.IsEnabled = true;
            if (novidade is null)
            {
                estado.Text = $"Nenhuma versão mais nova que a {Atualizador.Atual} encontrada.";
                return;
            }
            estado.Text = $"A versão {novidade.Versao} está disponível.";
            Janela.Confirmar($"Atualizar para a {novidade.Versao}?", "O Free North baixa, fecha e abre de novo já atualizado.", "Atualizar",
                async () =>
                {
                    estado.Text = "Baixando...";
                    if (!await Aplicativo.Atualizar(novidade, null, false)) estado.Text = "Não deu para atualizar agora.";
                });
        }, principal: false);

        var linha = new DockPanel();
        DockPanel.SetDock(botao, Dock.Right);
        botao.Margin = new Thickness(16, 0, 0, 0);
        linha.Children.Add(botao);
        estado.VerticalAlignment = VerticalAlignment.Center;
        linha.Children.Add(estado);
        return Ui.Cartao(Ui.Pilha(Ui.Titulo("Atualizações"), linha));
    }
}
