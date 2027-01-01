using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed partial class PaginaRede : Pagina
{
    // roteador
    private readonly DesenhoRoteador desenho = new() { Height = 300 };
    private readonly TextBlock nome = Ui.Texto("", 21, negrito: true);
    private readonly TextBlock origem = Ui.Suave("", 12.5);
    private readonly TextBlock ligacao = Ui.Suave("", 12);
    private readonly Button escolher, deNovo;
    private readonly WrapPanel modelos = new() { Margin = new Thickness(0, 8, -8, 0) };
    private readonly Button usarDetectado;
    private readonly ContentControl cartaoModelos;
    private CancellationTokenSource? analise;
    private Conexao? conexao;
    private List<Pista> pistas = new();

    // gráficos: um ponto por segundo, só com a aba na tela
    private const int Pontos = 60;
    private readonly DispatcherTimer relogio = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch cronometro = Stopwatch.StartNew();
    private readonly List<double> pingInternet = new(), pingRoteador = new(), desce = new(), sobe = new();
    private readonly Grafico graficoPing = new() { Height = 128, Capacidade = Pontos };
    private readonly Grafico graficoDesce = new() { Height = 128, Capacidade = Pontos };
    private readonly Grafico graficoSobe = new() { Height = 128, Capacidade = Pontos };
    private readonly TextBlock agoraPing = Ui.Texto("—", 20, negrito: true);
    private readonly TextBlock agoraRoteador = Ui.Suave(T("roteador —"), 11.5);
    private readonly TextBlock agoraDesce = Ui.Texto("—", 20, negrito: true);
    private readonly TextBlock agoraSobe = Ui.Texto("—", 20, negrito: true);
    private long recebidos, enviados;
    private double quando;
    private bool medindo;

    // teste de internet
    private readonly TextBlock testePing = Numero(), testeDesce = Numero(), testeSobe = Numero();
    private readonly TextBlock situacao = Ui.Suave("", 12.5);
    private readonly ContentControl andamento = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed, Focusable = false };
    private readonly Button testar;
    private CancellationTokenSource? teste;

    internal long TetoDownload { get; set; } = TesteDeInternet.TetoDownload;
    internal long TetoUpload { get; set; } = TesteDeInternet.TetoUpload;

    public PaginaRede(MainWindow janela) : base(janela, T("Rede"), T("Seu roteador, a latência e a velocidade da sua internet."))
    {
        escolher = Ui.Botao(T("Não é o seu?"), AbrirModelos, principal: false);
        deNovo = Ui.Botao(T("Analisar de novo"), () => _ = Analisar(), principal: false);
        deNovo.Margin = new Thickness(8, 0, 0, 0);
        testar = Ui.Botao(T("Testar agora"), Testar);
        usarDetectado = Ui.Botao(T("Voltar ao detectado"), () => Escolher(null), principal: false);
        AutomationProperties.SetAutomationId(escolher, "Rede_escolher");
        AutomationProperties.SetAutomationId(deNovo, "Rede_analisar");
        AutomationProperties.SetAutomationId(testar, "Rede_testar");
        AutomationProperties.SetAutomationId(usarDetectado, "Rede_detectado");

        var botoes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
        botoes.Children.Add(escolher);
        botoes.Children.Add(deNovo);
        var topo = new DockPanel();
        DockPanel.SetDock(botoes, Dock.Right);
        topo.Children.Add(botoes);
        topo.Children.Add(Ui.Pilha(nome, origem));
        ligacao.HorizontalAlignment = HorizontalAlignment.Center;
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(topo, desenho, ligacao)));

        var cabecaModelos = new DockPanel();
        DockPanel.SetDock(usarDetectado, Dock.Right);
        cabecaModelos.Children.Add(usarDetectado);
        cabecaModelos.Children.Add(Ui.Pilha(Ui.Titulo(T("Qual é o seu roteador?")),
            Ui.Suave(T("O modelo costuma estar escrito na etiqueta embaixo dele."), 12)));
        cartaoModelos = Ui.Cartao(Ui.Pilha(cabecaModelos, modelos));
        cartaoModelos.Visibility = Visibility.Collapsed;
        Conteudo.Children.Add(cartaoModelos);

        var graficos = new UniformGrid { Columns = 3, Margin = new Thickness(-6, 16, -6, 0) };
        var legenda = new WrapPanel();
        legenda.Children.Add(Ui.Ponto("SerieCpu"));
        var internet = Ui.Suave(T("internet"), 11.5);
        internet.Margin = new Thickness(0, 0, 12, 0);
        legenda.Children.Add(internet);
        legenda.Children.Add(Ui.Ponto("SerieRam"));
        legenda.Children.Add(agoraRoteador);
        graficos.Children.Add(CartaoDeGrafico(T("Latência"), agoraPing, legenda, graficoPing));
        graficos.Children.Add(CartaoDeGrafico(T("Recebendo"), agoraDesce, Ui.Suave(T("o que chega agora"), 11.5), graficoDesce));
        graficos.Children.Add(CartaoDeGrafico(T("Enviando"), agoraSobe, Ui.Suave(T("o que sai agora"), 11.5), graficoSobe));
        Conteudo.Children.Add(graficos);

        var cabecaTeste = new DockPanel();
        DockPanel.SetDock(testar, Dock.Right);
        cabecaTeste.Children.Add(testar);
        cabecaTeste.Children.Add(Ui.Pilha(Ui.Titulo(T("Teste de internet")),
            Ui.Suave(T("Leva uns 15 segundos, usa os servidores de teste da Cloudflare e gasta até 200 MB."), 12)));
        var numeros = new UniformGrid { Columns = 3, Margin = new Thickness(0, 14, 0, 0) };
        numeros.Children.Add(Medida("Ping", testePing, "ms"));
        numeros.Children.Add(Medida("Download", testeDesce, "Mbps"));
        numeros.Children.Add(Medida("Upload", testeSobe, "Mbps"));
        situacao.Margin = new Thickness(0, 10, 0, 0);
        situacao.HorizontalAlignment = HorizontalAlignment.Center;
        Conteudo.Children.Add(Ui.Cartao(Ui.Pilha(cabecaTeste, numeros, andamento, situacao)));
        Conteudo.Children.Add(CartaoDeOtimizacao());

        relogio.Tick += async (_, _) => await Amostrar();
        Loaded += (_, _) => relogio.Start();
        Unloaded += (_, _) => relogio.Stop();
        Redesenhar();
    }

    public override void AoMostrar() => _ = Abrir();

    // Roteador já visto: o desenho aparece na hora, sem apresentação. Roteador novo: análise completa.
    private async Task Abrir()
    {
        if (Salvo(Config.RoteadorUltimo) is not { } salvo)
        {
            await Analisar();
            return;
        }
        analise?.Cancel();
        var esta = analise = new CancellationTokenSource();
        MostrarSalvo(salvo);

        var achada = await Task.Run(Rede.Atual);
        if (analise != esta) return;
        if (achada?.Mac != conexao?.Mac) quando = 0;
        conexao = achada;
        if (achada is null || achada.Mac != Config.RoteadorUltimo)
        {
            if (achada is not null && Salvo(achada.Mac) is { } outro) Guardar(achada.Mac, outro);
            else
            {
                await Analisar();
                return;
            }
            MostrarSalvo(outro);
        }
        ligacao.Text = F($"{achada.Resumo} · roteador em {achada.Roteador}");

        // se da outra vez o modelo não foi reconhecido, pergunta de novo em silêncio
        if (Salvo(achada.Mac) is { Reconhecido: false })
        {
            var respostas = await Rede.Perguntar(achada, esta.Token);
            if (analise != esta) return;
            pistas = respostas;
            if (Detectado().Modelo is not null) Mostrar(apresentar: false);
        }
    }

    private RoteadorSalvo? Salvo(string mac) =>
        mac.Length > 0 && Config.RoteadoresSalvos.TryGetValue(mac, out var salvo) ? salvo : null;

    private void Guardar(string mac, RoteadorSalvo salvo)
    {
        Config.RoteadoresSalvos[mac] = salvo;
        Config.RoteadorUltimo = mac;
        Config.Salvar();
    }

    private void MostrarSalvo(RoteadorSalvo salvo)
    {
        marca = Roteadores.Um(salvo.Desenho).Marca;
        nome.Text = (salvo.Nome ?? Antiga(salvo.Titulo)).Texto();
        origem.Text = (salvo.Origem ?? Antiga(salvo.Explicacao)).Texto();
        escolher.IsEnabled = deNovo.IsEnabled = true;
        desenho.Animar = Config.Animacoes;
        desenho.Abrir(Roteadores.Um(salvo.Desenho).Forma);
    }

    // troca de idioma: o que estiver medindo nesta aba para
    public override void Descartar()
    {
        analise?.Cancel();
        teste?.Cancel();
    }

    // ---- o roteador ----

    private async Task Analisar()
    {
        analise?.Cancel();
        var esta = analise = new CancellationTokenSource();
        desenho.Animar = Config.Animacoes;
        desenho.Analisar();
        nome.Text = T("Analisando sua rede…");
        origem.Text = T("Procurando o roteador");
        ligacao.Text = " ";
        escolher.IsEnabled = deNovo.IsEnabled = false;
        cartaoModelos.Visibility = Visibility.Collapsed;

        // o radar aparece por um instante mesmo quando a resposta é imediata
        var radar = Task.Delay(Config.Animacoes ? 1900 : 0);
        var achada = await Task.Run(Rede.Atual);
        if (analise != esta) return;
        if (achada?.Mac != conexao?.Mac) quando = 0;
        conexao = achada;

        var respostas = new List<Pista>();
        if (achada is not null)
        {
            origem.Text = T("Perguntando o modelo a ele");
            ligacao.Text = F($"{achada.Resumo} · roteador em {achada.Roteador}");
            respostas = await Rede.Perguntar(achada, esta.Token);
        }
        await radar;
        if (analise != esta) return;
        pistas = respostas;
        escolher.IsEnabled = deNovo.IsEnabled = true;
        Mostrar();
    }

    // o que foi detectado: o melhor reconhecimento entre as respostas do roteador
    private (ModeloDeRoteador? Modelo, bool Exato, Pista? Pista) Detectado()
    {
        (ModeloDeRoteador? Modelo, bool Exato, Pista? Pista) melhor = (null, false, pistas.FirstOrDefault());
        foreach (var pista in pistas)
            if (Roteadores.Reconhecer(pista.Texto) is { } r && (melhor.Modelo is null || (r.Exato && !melhor.Exato)))
                melhor = (r.Modelo, r.Exato, pista);
        return melhor;
    }

    // a escolha manual vale só para o mesmo roteador
    private ModeloDeRoteador? Escolhido() =>
        conexao is not null && Config.RoteadorEscolhido.Length > 0 && Config.RoteadorEscolhidoEm == conexao.Mac
            ? Roteadores.Um(Config.RoteadorEscolhido) : null;

    // monta o título e o desenho do que foi descoberto (ou escolhido) e guarda para a próxima vez
    private void Mostrar(bool apresentar = true)
    {
        var (modelo, exato, pista) = Detectado();
        if (Escolhido() is { } meu)
        {
            Terminar(meu, true, apresentar, Frase.Com($"{meu.Marca} {meu.Nome}"), Frase.De("Escolhido por você"));
            return;
        }

        Frase titulo, explicacao;
        if (conexao is null)
        {
            titulo = Frase.De("Sem rede");
            explicacao = Frase.De("Ligue o cabo ou o Wi-Fi e clique em Analisar de novo.");
        }
        else if (modelo is not null && exato)
        {
            titulo = Frase.Com($"{modelo.Marca} {modelo.Nome}");
            explicacao = Frase.Com($"Reconhecido: {pista!.Origem} informou “{pista.Nome}”.");
        }
        else if (modelo is not null)
        {
            titulo = Frase.Com($"Roteador {modelo.Marca}");
            explicacao = Frase.De("Deu para saber a marca, não o modelo. O desenho é o formato mais comum dela.");
        }
        else
        {
            titulo = Frase.De(pista is { Nome.Length: > 0 } ? pista.Nome : "Modelo não identificado");
            explicacao = Frase.De("Este roteador não diz o modelo. Clique em “Não é o seu?” e escolha o desenho.");
        }
        Terminar(modelo ?? Roteadores.Um("generico-4"), modelo is not null, apresentar, titulo, explicacao);
    }

    private void Terminar(ModeloDeRoteador modelo, bool reconhecido, bool apresentar, Frase titulo, Frase explicacao)
    {
        nome.Text = titulo.Texto();
        origem.Text = explicacao.Texto();
        marca = reconhecido ? modelo.Marca : "";
        if (apresentar) desenho.Mostrar(modelo.Forma);
        else desenho.Abrir(modelo.Forma);
        if (conexao is { Mac.Length: > 0 })
            Guardar(conexao.Mac, new RoteadorSalvo { Desenho = modelo.Id, Titulo = nome.Text, Explicacao = origem.Text, Nome = titulo, Origem = explicacao, Reconhecido = reconhecido });
    }

    // roteador guardado pela versão anterior só tem o texto em português: remonta a frase para dar para traduzir
    private static Frase Antiga(string texto)
    {
        if (Roteadores.Todos.FirstOrDefault(m => texto == $"{m.Marca} {m.Nome}") is { } modelo)
            return Frase.Com($"{modelo.Marca} {modelo.Nome}");
        var achado = Regex.Match(texto, "^Reconhecido: (.+) informou “(.*)”\\.$");
        if (achado.Success) return Frase.Com($"Reconhecido: {achado.Groups[1].Value} informou “{achado.Groups[2].Value}”.");
        achado = Regex.Match(texto, @"^Roteador (\S+)$");
        return achado.Success ? Frase.Com($"Roteador {achado.Groups[1].Value}") : Frase.De(texto);
    }

    private void AbrirModelos()
    {
        if (cartaoModelos.Visibility == Visibility.Visible)
        {
            cartaoModelos.Visibility = Visibility.Collapsed;
            return;
        }
        if (modelos.Children.Count == 0)        // os desenhos só são montados quando alguém pede
            foreach (var modelo in Roteadores.Todos)
            {
                var miniatura = new DesenhoRoteador { Miniatura = true, Width = 132, Height = 74 };
                miniatura.Mostrar(modelo.Forma);
                var texto = Ui.Texto(modelo.Marca is "Outro" or "Operadora" ? modelo.Nome : $"{modelo.Marca} {Tentar(modelo.Nome)}", 11);
                texto.TextAlignment = TextAlignment.Center;
                texto.Width = 132;
                texto.Height = 32;
                var botao = new Button { Content = Ui.Pilha(miniatura, texto), Padding = new Thickness(6), Margin = new Thickness(0, 0, 8, 8) };
                botao.SetResourceReference(StyleProperty, "BotaoSuave");
                botao.Padding = new Thickness(6);
                AutomationProperties.SetAutomationId(botao, "Roteador_" + modelo.Id);
                botao.Click += (_, _) => Escolher(modelo);
                modelos.Children.Add(botao);
            }
        usarDetectado.Visibility = Escolhido() is null ? Visibility.Collapsed : Visibility.Visible;
        cartaoModelos.Visibility = Visibility.Visible;
        cartaoModelos.BringIntoView();
    }

    private void Escolher(ModeloDeRoteador? modelo)
    {
        Config.RoteadorEscolhido = modelo?.Id ?? "";
        Config.RoteadorEscolhidoEm = modelo is null ? "" : conexao?.Mac ?? "";
        Config.Salvar();
        cartaoModelos.Visibility = Visibility.Collapsed;
        desenho.Animar = Config.Animacoes;
        desenho.BringIntoView();
        // aberto pelo que estava salvo, ainda não há respostas do roteador: analisa para voltar ao detectado
        if (modelo is null && pistas.Count == 0) _ = Analisar();
        else Mostrar();
    }

    // ---- gráficos ----

    private static ContentControl CartaoDeGrafico(string titulo, TextBlock agora, FrameworkElement abaixo, Grafico grafico)
    {
        abaixo.Margin = new Thickness(0, 0, 0, 4);
        var cartao = Ui.Cartao(Ui.Pilha(Ui.Suave(titulo), agora, abaixo, grafico), 0);
        cartao.Margin = new Thickness(6, 0, 6, 0);
        return cartao;
    }

    private static async Task<double> Pingar(IPAddress destino)
    {
        try
        {
            using var ping = new Ping();
            var resposta = await ping.SendPingAsync(destino, 900);
            return resposta.Status == IPStatus.Success ? resposta.RoundtripTime : double.NaN;
        }
        catch (PingException) { return double.NaN; }
    }

    private static void Guardar(List<double> lista, double valor)
    {
        lista.Add(valor);
        if (lista.Count > Pontos) lista.RemoveAt(0);
    }

    private async Task Amostrar()
    {
        if (medindo || conexao is not { } atual) return;
        if (System.Windows.Window.GetWindow(this) is not { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            quando = 0;     // na volta, não dividir os bytes acumulados por um segundo só
            return;
        }
        medindo = true;
        try
        {
            var agora = cronometro.Elapsed.TotalSeconds;
            var dados = atual.Placa.GetIPStatistics();
            if (quando > 0 && agora - quando < 5)
            {
                Guardar(desce, Math.Max(0, dados.BytesReceived - recebidos) * 8 / 1e6 / (agora - quando));
                Guardar(sobe, Math.Max(0, dados.BytesSent - enviados) * 8 / 1e6 / (agora - quando));
            }
            (recebidos, enviados, quando) = (dados.BytesReceived, dados.BytesSent, agora);

            var tempos = await Task.WhenAll(Pingar(IPAddress.Parse("1.1.1.1")), Pingar(atual.Roteador));
            Guardar(pingInternet, tempos[0]);
            Guardar(pingRoteador, tempos[1]);
            Redesenhar();
        }
        catch (NetworkInformationException) { quando = 0; }     // a placa sumiu (cabo puxado)
        finally { medindo = false; }
    }

    // o topo do eixo em números redondos
    private static double Teto(IEnumerable<double> valores, double piso)
    {
        var alvo = Math.Max(piso, valores.Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Max() * 1.15);
        var casa = Math.Pow(10, Math.Floor(Math.Log10(alvo)));
        return new[] { 1.0, 2, 4, 8, 10 }.Select(m => m * casa).First(v => v >= alvo);
    }

    private static string Milis(double v) => double.IsNaN(v) ? T("sem resposta") : v < 1 ? "<1 ms" : $"{v:0} ms";
    private static string Banda(double v) => v >= 100 ? $"{v:0} Mbps" : $"{v:0.0} Mbps";

    private void Redesenhar()
    {
        if (pingInternet.Count > 0) agoraPing.Text = Milis(pingInternet[^1]);
        if (pingRoteador.Count > 0) agoraRoteador.Text = T("roteador ") + Milis(pingRoteador[^1]);
        if (desce.Count > 0) agoraDesce.Text = Banda(desce[^1]);
        if (sobe.Count > 0) agoraSobe.Text = Banda(sobe[^1]);
        graficoPing.Definir(Teto(pingInternet.Concat(pingRoteador), 40),
            new Serie(T("Internet"), "SerieCpu", pingInternet.ToList(), " ms"), new Serie(T("Roteador"), "SerieRam", pingRoteador.ToList(), " ms"));
        graficoDesce.Definir(Teto(desce, 4), new Serie(T("Recebendo"), "SerieCpu", desce.ToList(), " Mbps"));
        graficoSobe.Definir(Teto(sobe, 4), new Serie(T("Enviando"), "SerieCpu", sobe.ToList(), " Mbps"));
    }

    // ---- teste de internet ----

    private static TextBlock Numero()
    {
        var bloco = Ui.Texto("—", 30, negrito: true);
        bloco.HorizontalAlignment = HorizontalAlignment.Center;
        return bloco;
    }

    private static StackPanel Medida(string titulo, TextBlock numero, string unidade)
    {
        var acima = Ui.Suave(titulo);
        var abaixo = Ui.Suave(unidade, 11.5);
        acima.HorizontalAlignment = abaixo.HorizontalAlignment = HorizontalAlignment.Center;
        return Ui.Pilha(acima, numero, abaixo);
    }

    private void Testar()
    {
        if (teste is not null) teste.Cancel();
        else if (Janela.Foto.Jogo is { } jogo)
            Janela.Confirmar(T("Testar durante o jogo?"),
                F($"{jogo.Nome} está aberto. O teste ocupa a internet por uns 15 segundos e pode dar lag na partida."),
                T("Testar mesmo assim"), () => _ = RodarTeste());
        else _ = RodarTeste();
    }

    private async Task<ResultadoDeInternet?> RodarTeste()
    {
        if (teste is not null) return null;
        var este = teste = new CancellationTokenSource();
        testar.Content = T("Cancelar");
        testePing.Text = testeDesce.Text = testeSobe.Text = "—";
        andamento.Visibility = Visibility.Visible;

        static string Valor(double v) => v >= 100 ? $"{v:0}" : $"{v:0.0}";
        var avanco = new Progress<Andamento>(a =>
        {
            if (teste != este) return;
            situacao.Text = a.Etapa;
            andamento.Content = Ui.Barra(a.Fracao, "Destaque");
            if (a.Ping is { } p) testePing.Text = $"{p:0}";
            if (a.Download is { } d) testeDesce.Text = Valor(d);
            if (a.Upload is { } u) testeSobe.Text = Valor(u);
        });

        string fim;
        ResultadoDeInternet? resultado = null;
        try
        {
            var (tetoDesce, tetoSobe) = (TetoDownload, TetoUpload);
            var r = resultado = await Task.Run(() => TesteDeInternet.Rodar(avanco, este.Token, tetoDesce, tetoSobe));
            var ocupado = Math.Max(double.IsNaN(r.PingDescendo) ? 0 : r.PingDescendo, double.IsNaN(r.PingSubindo) ? 0 : r.PingSubindo);
            testePing.Text = $"{r.Ping:0}";
            testeDesce.Text = Valor(r.Download);
            testeSobe.Text = Valor(r.Upload);
            fim = F($"{Opiniao(r)} Oscilação do ping: {r.Oscilacao:0} ms. Perda: {r.Perda:0}%.")
                + (ocupado > 0 ? F($" Com a internet ocupada o ping vai a {ocupado:0} ms.") : "")
                + (conexao?.SemFio == true ? T(" No Wi-Fi: um cabo costuma baixar a latência nos jogos.") : "");
        }
        catch (OperationCanceledException) { fim = este.IsCancellationRequested ? T("Teste cancelado.") : T("O teste demorou demais e parou."); }
        catch (Exception e) when (e is HttpRequestException or System.IO.IOException)
        {
            fim = T("Não deu para testar: ") + (e is AvisoDoServidor ? e.Message : T("confira sua internet e tente de novo."));
        }
        teste = null;
        testar.Content = T("Testar agora");
        andamento.Visibility = Visibility.Collapsed;
        situacao.Text = fim;
        return resultado;
    }

    private static string Opiniao(ResultadoDeInternet r) =>
        r.Perda >= 10 ? T("Há pacotes se perdendo, o que causa travadas e teleporte nos jogos.")
        : r.Ping <= 40 && r.Oscilacao <= 8 ? T("Ótima para jogar online.")
        : r.Ping <= 80 && r.Oscilacao <= 20 ? T("Boa para jogar online.")
        : T("Pode dar lag em jogos online.");
}
