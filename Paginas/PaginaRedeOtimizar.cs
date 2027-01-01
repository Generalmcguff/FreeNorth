using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

// O cartão "melhor configuração para jogos" da aba Rede.
public sealed partial class PaginaRede
{
    private readonly StackPanel conselhos = new();
    private readonly StackPanel dns = new();
    private readonly TextBlock passo = Ui.Suave("", 12.5);
    private Button otimizar = null!;
    private string marca = "";

    private ContentControl CartaoDeOtimizacao()
    {
        otimizar = Ui.Botao(T("Procurar"), Otimizar);
        AutomationProperties.SetAutomationId(otimizar, "Rede_otimizar");
        var cabeca = new DockPanel();
        DockPanel.SetDock(otimizar, Dock.Right);
        cabeca.Children.Add(otimizar);
        cabeca.Children.Add(Ui.Pilha(Ui.Titulo(T("Melhor configuração para jogos")),
            Ui.Suave(T("Mede a sua rede (uns 25 segundos, até 200 MB) e diz o que ajustar no seu roteador."), 12)));

        var abrir = Ui.Botao(T("Abrir a página do roteador"), () =>
        {
            if (conexao is not null) AbrirNoWindows($"http://{conexao.Roteador}/");
        }, principal: false);
        abrir.HorizontalAlignment = HorizontalAlignment.Left;
        abrir.Margin = new Thickness(0, 12, 0, 6);
        AutomationProperties.SetAutomationId(abrir, "Rede_pagina");

        passo.Margin = new Thickness(0, 8, 0, 0);
        return Ui.Cartao(Ui.Pilha(cabeca, passo, conselhos, dns, abrir,
            Ui.Suave(T("Os ajustes do roteador são feitos na página dele, que pede a senha do roteador (costuma estar na etiqueta). O Free North não pede nem guarda essa senha."), 11.5)));
    }

    private void Otimizar()
    {
        if (teste is not null) Janela.Avisar(T("Espere o teste de internet terminar."));
        else if (Janela.Foto.Jogo is { } jogo)
            Janela.Confirmar(T("Procurar durante o jogo?"),
                F($"{jogo.Nome} está aberto. A medição ocupa a internet por uns 15 segundos e pode dar lag na partida."),
                T("Procurar mesmo assim"), () => _ = RodarOtimizacao());
        else _ = RodarOtimizacao();
    }

    private async Task RodarOtimizacao()
    {
        if (conexao is not { } atual)
        {
            passo.Text = T("Sem rede: ligue o cabo ou o Wi-Fi e clique em Analisar de novo.");
            return;
        }
        otimizar.IsEnabled = testar.IsEnabled = false;
        conselhos.Children.Clear();
        dns.Children.Clear();
        try
        {
            passo.Text = T("Olhando a ligação com o roteador…");
            var wifi = atual.SemFio ? await Task.Run(Otimizador.Wifi) : null;
            var tempos = new List<double>();
            for (var i = 0; i < 8; i++)
            {
                var t = await Pingar(atual.Roteador);
                if (!double.IsNaN(t)) tempos.Add(t);
                await Task.Delay(60);
            }
            var pingRoteador = tempos.Count > 0 ? tempos.Average() : 0;

            passo.Text = T("Comparando os servidores de DNS…");
            var servidores = await Task.Run(() => Otimizador.CompararDns(atual, CancellationToken.None));

            passo.Text = T("Testando a internet…");
            testar.IsEnabled = true;       // dá para cancelar pelo cartão do teste
            var internet = await RodarTeste();

            passo.Text = T("Perguntando ao roteador…");
            var respostas = await Rede.Perguntar(atual, CancellationToken.None);
            var upnp = respostas.Any(p => p.Origem == "UPnP");

            Listar(Otimizador.Aconselhar(atual, wifi, internet, pingRoteador, upnp, marca), internet is null);
            ListarDns(atual, servidores);
            passo.Text = "";
        }
        finally { otimizar.IsEnabled = testar.IsEnabled = true; }
    }

    private void Listar(List<Conselho> lista, bool semInternet)
    {
        conselhos.Children.Clear();
        var ajustar = lista.Count(c => c.Peso == Peso.Ajustar);
        var resumo = Ui.Texto(ajustar == 0 ? T("Nada urgente: sua rede já está boa para jogar.")
            : ajustar == 1 ? T("1 ajuste vale a pena.") : F($"{ajustar} ajustes valem a pena."), 15, negrito: true);
        resumo.Margin = new Thickness(0, 6, 0, 2);
        conselhos.Children.Add(resumo);
        if (semInternet) conselhos.Children.Add(Ui.Suave(T("O teste de internet não terminou, então faltam os itens de velocidade."), 12));

        foreach (var c in lista)
        {
            var ponto = Ui.Ponto(c.Peso switch { Peso.Ajustar => "Aviso", Peso.Conferir => "Destaque", _ => "Bom" });
            ponto.VerticalAlignment = VerticalAlignment.Top;
            ponto.Margin = new Thickness(1, 6, 11, 0);
            var textos = Ui.Pilha(Ui.Texto(c.Titulo, 13, negrito: true), Ui.Suave(c.Porque, 12));
            if (c.Onde is not null) textos.Children.Add(Ui.Suave(T("Onde costuma ficar: ") + c.Onde, 11.5));
            var linha = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(ponto, Dock.Left);
            linha.Children.Add(ponto);
            linha.Children.Add(textos);
            conselhos.Children.Add(linha);
        }
    }

    private void ListarDns(Conexao atual, List<TempoDeDns> servidores)
    {
        dns.Children.Clear();
        var emUso = Otimizador.DnsEmUso(atual);
        var titulo = Ui.Texto(T("DNS: quem encontra os servidores"), 13, negrito: true);
        titulo.Margin = new Thickness(0, 18, 0, 2);
        dns.Children.Add(titulo);

        foreach (var s in servidores.OrderBy(s => double.IsNaN(s.Ms) ? double.MaxValue : s.Ms))
        {
            var nomeDele = s.Primario == emUso ? F($"{s.Nome} · em uso") : s.Nome;
            var linha = Ui.Colunas(new double[] { 0, 130, 90 }, Ui.Texto(nomeDele, 12.5), Ui.Suave(s.Primario, 12),
                Ui.Texto(double.IsNaN(s.Ms) ? T("sem resposta") : $"{s.Ms:0} ms", 12.5));
            linha.Margin = new Thickness(0, 4, 0, 0);
            dns.Children.Add(linha);
        }

        var melhor = servidores.Where(s => !double.IsNaN(s.Ms)).OrderBy(s => s.Ms).FirstOrDefault();
        var agora = servidores.FirstOrDefault(s => s.Primario == emUso);
        var botoes = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        // só oferece a troca quando a diferença é de verdade
        if (melhor is not null && melhor.Primario != emUso && melhor.Secundario.Length > 0
            && (agora is null || double.IsNaN(agora.Ms) || agora.Ms - melhor.Ms >= 5))
        {
            var usar = Ui.Botao(F($"Usar {melhor.Nome} neste PC"), () => TrocarDns(servidores, melhor));
            AutomationProperties.SetAutomationId(usar, "Rede_dns");
            usar.Margin = new Thickness(0, 0, 8, 0);
            botoes.Children.Add(usar);
        }
        else if (melhor is not null) dns.Children.Add(Ui.Suave(T("O DNS que você usa já está rápido; não vale trocar."), 12));
        if (Config.DnsAntes is not null)
        {
            var voltar = Ui.Botao(T("Voltar ao DNS de antes"), () => TrocarDns(servidores, null), principal: false);
            AutomationProperties.SetAutomationId(voltar, "Rede_dns_voltar");
            botoes.Children.Add(voltar);
        }
        dns.Children.Add(botoes);
        dns.Children.Add(Ui.Suave(T("Vale só para este PC. Muda a rapidez para achar os servidores, não o ping dentro da partida."), 11.5));
    }

    // nulo = voltar ao que era
    private async void TrocarDns(List<TempoDeDns> servidores, TempoDeDns? novo)
    {
        if (conexao is not { } atual) return;
        dns.IsEnabled = false;
        var certo = await Task.Run(() => novo is null ? Otimizador.VoltarDns(Config) : Otimizador.UsarDns(atual, novo.Primario, novo.Secundario, Config));
        await Task.Delay(Otimizador.Simular is null ? 1200 : 0);      // o Windows leva um instante para mostrar o novo
        dns.IsEnabled = true;
        Janela.Avisar(!certo ? T("Não consegui mudar o DNS.") : novo is null ? T("DNS de antes de volta.") : F($"DNS trocado para {novo.Nome}."));
        ListarDns(atual, servidores);
    }
}
