using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;

namespace FreeNorth.Paginas;

// A aba do modo Focus: um aviso e o botão.
public sealed class PaginaFocus : Pagina
{
    private readonly TextBlock situacao = Ui.Texto("", 15, negrito: true);
    private readonly TextBlock detalhe = Ui.Suave("", 13);
    private readonly Button botao;

    public PaginaFocus(MainWindow janela) : base(janela, "Focus", "Só o jogo rodando.")
    {
        botao = Ui.Botao("Ativar Focus", Alternar);
        botao.HorizontalAlignment = HorizontalAlignment.Left;
        botao.Padding = new Thickness(34, 13, 34, 13);
        botao.FontSize = 15;
        botao.Margin = new Thickness(0, 16, 0, 0);
        AutomationProperties.SetAutomationId(botao, "Focus_ativar");

        var aviso = Ui.Pilha(Ui.Titulo("Aviso"), Ui.Lista(new[]
        {
            "O Focus congela tudo o que não é essencial, inclusive coisas do próprio Windows. Discord, Spotify e navegador param até ele desligar.",
            "Continuam funcionando: o jogo, o anti-cheat, vídeo, som, internet, teclado, mouse e o gravador do Free North.",
            "Nada é fechado: tudo volta de onde parou. Gravações e transmissões de outros programas param no meio.",
            "Desliga sozinho se você sair do jogo ou da tela cheia (F11). Ctrl+Alt+F11 também desliga.",
        }));
        Conteudo.Children.Add(Ui.Cartao(aviso));
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(situacao, detalhe, botao)));
    }

    public override void AoMostrar() => Atualizar();
    public override void AoAtualizar(Instantaneo foto) => Atualizar();

    private void Alternar()
    {
        if (Motor.Foco != EstadoFoco.Desligado) Motor.DesligarFoco();
        else if (Motor.AtivarFoco() is { } motivo) Janela.Avisar(motivo);
        Atualizar();
    }

    private void Atualizar()
    {
        var jogo = Motor.Ultimo.Jogo?.Nome;
        var sessao = Motor.FocoAtual;
        (situacao.Text, detalhe.Text) = Motor.Foco switch
        {
            EstadoFoco.Esperando => ($"Esperando você voltar para o {jogo ?? "jogo"}",
                "Deixe o jogo em tela cheia (no Roblox, F11). O Focus liga sozinho."),
            EstadoFoco.Medindo => ("Medindo o FPS antes de congelar", "Leva uns 10 segundos. Continue no jogo."),
            EstadoFoco.Ativo => ("Focus ligado",
                sessao is null ? "" : $"{sessao.Processos} processos parados  ·  {sessao.Servicos} serviços pausados  ·  {Ui.Memoria(sessao.GbLiberados * 1024)} de RAM livres a mais"),
            _ when jogo is null => ("Abra um jogo", "O Focus só funciona com um jogo aberto."),
            _ => ($"{jogo} aberto", Motor.AvisoFoco.Length > 0 ? Motor.AvisoFoco : "Pronto para ativar."),
        };
        botao.Content = Motor.Foco == EstadoFoco.Desligado ? "Ativar Focus" : "Desligar Focus";
        botao.IsEnabled = Motor.Foco != EstadoFoco.Desligado || jogo is not null;
    }
}
