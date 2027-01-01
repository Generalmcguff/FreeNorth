using System;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaAjustes : Pagina
{
    public PaginaAjustes(MainWindow janela) : base(janela, T("Ajustes"), T("Comportamento do programa")) { }

    public override void AoMostrar()
    {
        Conteudo.Children.Clear();

        var testar = Ui.Botao(T("Testar"), () => Aplicativo.Bandeja.Avisar(App.AvisoDeJogo), principal: false);
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo(T("Avisos")),
            Ui.Linha(T("Avisar quando um jogo abrir"), T("Notificação do Windows: \"Jogo Aberto!, programa conectado e funcionando\"."),
                Ui.Chave(Config.Notificar, v => { Config.Notificar = v; Config.Salvar(); })),
            Ui.Linha(T("Testar a notificação"), T("Se o Assistente de Foco do Windows estiver ligado, o aviso vai direto para a Central de Ações."),
                testar, separar: false))));

        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo(T("Barrinha no jogo")),
            Ui.Linha(T("Mostrar no topo da tela enquanto joga"), T("FPS, ping, processador e os botões de congelar e descongelar."),
                Ui.Chave(Config.BarraNoJogo, v => { Config.BarraNoJogo = v; Config.Salvar(); })),
            Ui.Linha(T("Aparecer nas gravações e clipes"), T("Desligado, a barrinha fica só na sua tela e não sai nos vídeos."),
                Ui.Chave(Config.BarraNasGravacoes, v => { Config.BarraNasGravacoes = v; Config.Salvar(); Aplicativo.Barra.AplicarNasGravacoes(); })),
            Ui.Linha(T("Ver como ela é"), T("Aparece por 8 segundos."),
                Ui.Botao(T("Ver"), () => Aplicativo.Barra.Previa(8), principal: false)),
            Ui.Linha(T("Atalhos"), T("Ctrl+Alt+F9 esconde ou mostra  ·  Ctrl+Alt+F10 congela  ·  Ctrl+Alt+F11 descongela. Úteis quando o jogo prende o mouse.")),
            Ui.Linha(T("Não apareceu no jogo?"), T("Use o modo \"tela cheia em janela\" (sem bordas). Em tela cheia exclusiva o Windows não desenha nada por cima. O ping é até a internet (1.1.1.1), não até o servidor do jogo."),
                separar: false))));

        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(
            Ui.Titulo(T("Funcionamento")),
            Ui.Linha(T("Iniciar com o Windows"), T("Abre escondido, perto do relógio. O Windows pede a permissão de administrador nessa hora."),Ui.Chave(AutoInicio.Ligado, AutoInicio.Definir)),
            Ui.Linha(T("Fechar manda para a bandeja"), T("O programa precisa estar rodando para reconhecer os jogos."),
                Ui.Chave(Config.FecharParaBandeja, v => { Config.FecharParaBandeja = v; Config.Salvar(); })),
            Ui.Linha(T("Atalho de emergência: Ctrl + Alt + F11"),
                Janela.AtalhoAtivo ? T("Solta todos os apps congelados, de qualquer lugar.") : T("Outro programa já usa este atalho. Use o ícone perto do relógio."),
                Ui.Selo(Janela.AtalhoAtivo ? T("Ativo") : T("Indisponível"), Janela.AtalhoAtivo ? "Bom" : "Aviso")),
            Ui.Linha(T("Pasta de dados"), Config.Pasta, Ui.Botao(T("Abrir"), () => AbrirNoWindows(Config.Pasta), principal: false), separar: false))));

        Conteudo.Children.Add(Atualizacoes());

        var sobre = Ui.Pilha(
            Ui.Titulo(T("Sobre")),
            Ui.Texto(F($"Free North {Atualizador.Atual}"), 13),
            Ui.Suave(T("Não injeta nada nos jogos nem lê a memória deles: usa apenas funções do próprio Windows. Nenhum programa pode garantir como cada anti-cheat vai reagir no futuro."), 12));
        var marca = Ui.Logo(44);
        marca.HorizontalAlignment = HorizontalAlignment.Left;
        marca.Margin = new Thickness(0, 0, 0, 8);
        sobre.Children.Insert(1, marca);
        Conteudo.Children.Add(Ui.Cartao(sobre));
    }

    private UIElement Atualizacoes()
    {
        var estado = Ui.Suave(F($"Versão instalada: {Atualizador.Atual}. O programa também procura toda vez que abre."), 12);
        Button botao = null!;
        botao = Ui.Botao(T("Procurar agora"), async () =>
        {
            botao.IsEnabled = false;
            estado.Text = T("Procurando...");
            var novidade = await Atualizador.Procurar();
            botao.IsEnabled = true;
            if (novidade is null)
            {
                estado.Text = F($"Nenhuma versão mais nova que a {Atualizador.Atual} encontrada.");
                return;
            }
            estado.Text = F($"A versão {novidade.Versao} está disponível.");
            Janela.Confirmar(F($"Atualizar para a {novidade.Versao}?"), T("O Free North baixa, fecha e abre de novo já atualizado."), T("Atualizar"),
                async () =>
                {
                    estado.Text = T("Baixando...");
                    if (!await Aplicativo.Atualizar(novidade, null, false)) estado.Text = T("Não deu para atualizar agora.");
                });
        }, principal: false);

        var linha = new DockPanel();
        DockPanel.SetDock(botao, Dock.Right);
        botao.Margin = new Thickness(16, 0, 0, 0);
        linha.Children.Add(botao);
        estado.VerticalAlignment = VerticalAlignment.Center;
        linha.Children.Add(estado);
        return Ui.Cartao(Ui.Pilha(Ui.Titulo(T("Atualizações")), linha));
    }
}
