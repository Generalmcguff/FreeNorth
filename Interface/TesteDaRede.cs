#if AUTOTESTE
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FreeNorth.Nucleo;
using FreeNorth.Paginas;
using static FreeNorth.Interface.TesteDaTela;

namespace FreeNorth.Interface;

// --teste-rede <pasta>: detecção na rede real, catálogo, desenhos e a aba dentro do programa (janela fora do monitor).
// O teste de internet usa tetos minúsculos para não ocupar a conexão de quem está usando o PC.
internal static class TesteDaRede
{
    public static int Rodar(string pasta)
    {
        Directory.CreateDirectory(pasta);
        var relato = new StringBuilder();
        var falhas = 0;
        void Anotar(string linha)
        {
            relato.AppendLine(linha);
            File.WriteAllText(Path.Combine(pasta, "rede.txt"), relato.ToString());
        }
        void Conferir(string o, bool certo)
        {
            if (!certo) falhas++;
            Anotar((certo ? "OK    " : "FALHA ") + o);
        }

        // catálogo: o texto que cada roteador costuma informar tem de cair no desenho certo
        foreach (var (texto, id, exato) in new[]
        {
            ("HUAWEI HUAWEI WiFi AX2S", "huawei-ax2s", true), ("TP-Link Archer C6", "tplink-c6", true),
            ("TP-Link Archer C60", "tplink-c50", false), ("Archer C20 AC750", "tplink-c20", true), ("Archer AX55", "tplink-ax", true),
            ("Archer AX73", "tplink-ax73", true), ("TP-LINK Wireless N Router WR841N", "tplink-wr841", true),
            ("TP-Link TL-WR940N", "tplink-wr940", true), ("MERCUSYS MR30G", "mercusys-4", true), ("MERCUSYS MR50G", "mercusys-6", true),
            ("Intelbras ACtion RG 1200", "intelbras-rg", true), ("IWR 3000N", "intelbras-iwr", true), ("Twibi Giga", "intelbras-twibi", true),
            ("FiberHome HG6145F", "fiberhome-ont", true), ("Huawei EG8145V5", "huawei-ont", true), ("ZTE ZXHN F670L", "zte-ont", true),
            ("Nokia G-1425G-A", "nokia-ont", true), ("DIR-842", "dlink-4", true), ("DIR-615", "dlink-2", true),
            ("ASUS RT-AX55", "asus-ax", true), ("ASUS GT-AX11000", "asus-rog", true), ("NETGEAR R7000", "netgear-nighthawk", true),
            ("TP-Link Deco M4", "tplink-deco", true), ("Xiaomi MiWiFi", "xiaomi", true), ("TP-LINK", "tplink-c50", false),
            ("Program Decoder Gateway", "", false),
        })
        {
            var r = Roteadores.Reconhecer(texto);
            var certo = id.Length == 0 ? r is null : r is { } a && a.Modelo.Id == id && a.Exato == exato;
            if (!certo) Conferir($"catálogo: '{texto}' -> {r?.Modelo.Id ?? "nada"} (esperado {id})", false);
        }
        Conferir($"catálogo: {Roteadores.Todos.Count} desenhos, ids sem repetição", Roteadores.Todos.Select(m => m.Id).Distinct().Count() == Roteadores.Todos.Count);

        // detecção na rede de verdade
        var conexao = Rede.Atual();
        Anotar(conexao is null ? "sem rede" : $"conexão: {conexao.Resumo}, roteador {conexao.Roteador}, placa '{conexao.Placa.Description}'");
        if (conexao is not null)
        {
            var relogio = System.Diagnostics.Stopwatch.StartNew();
            var pistas = Rede.Perguntar(conexao, CancellationToken.None).GetAwaiter().GetResult();
            Anotar($"respostas em {relogio.Elapsed.TotalSeconds:0.0} s: {pistas.Count}");
            foreach (var p in pistas)
                Anotar($"  {p.Origem}: '{p.Nome}' -> {Roteadores.Reconhecer(p.Texto)?.Modelo.Id ?? "não reconheceu"}");
        }

        var config = Config.Carregar();
        config.Gravador.Clipes = Gravacao.ModoClipes.Desligados;      // o teste não grava a tela de ninguém
        config.Notificar = false;
        config.Animacoes = true;
        config.RoteadorEscolhido = config.RoteadorEscolhidoEm = config.RoteadorUltimo = "";
        config.RoteadoresSalvos.Clear();
        config.VersaoVista = Atualizador.Atual.ToString();
        config.Salvar();

        var comandos = new System.Collections.Generic.List<string>();
        Otimizador.Simular = (programa, argumentos) => comandos.Add(programa + " " + argumentos);   // o teste não muda o DNS de ninguém

        var app = new App
        {
            ParaTeste = async app =>
            {
                try
                {
                    Desenhos(pasta);
                    var janela = (MainWindow)typeof(App).GetField("janela", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(app)!;
                    janela.WindowStartupLocation = WindowStartupLocation.Manual;
                    (janela.Left, janela.Top, janela.ShowActivated, janela.ShowInTaskbar) = (-20000, 0, false, false);
                    janela.Show();

                    void Tirar(string nome)
                    {
                        janela.UpdateLayout();
                        var imagem = new RenderTargetBitmap((int)janela.ActualWidth, (int)janela.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        imagem.Render(janela);
                        Salvar(imagem, Path.Combine(pasta, nome + ".png"));
                    }
                    string[] Textos(DependencyObject raiz) => Tudo<TextBlock>(raiz).Select(t => t.Text).ToArray();
                    ScrollViewer Rolagem() => Tudo<ScrollViewer>(Tudo<PaginaRede>(janela).First()).First();

                    // entrar e sair do modo Focus antes: sair apagava as cores "Borda" e "Caixa" e os gráficos quebravam
                    var registro = Path.Combine(Config.Pasta, "registro.txt");
                    long antesDoErro = File.Exists(registro) ? new FileInfo(registro).Length : 0;
                    Clicar(janela, "Botao_focus");
                    await Task.Delay(700);
                    Clicar(janela, "Botao_focus");
                    await Task.Delay(700);
                    Conferir("cores do tema continuam depois do Focus", Application.Current.TryFindResource("Borda") is Brush
                        && Application.Current.TryFindResource("Caixa") is Brush);
                    Tudo<RadioButton>(janela).First(r => AutomationProperties.GetAutomationId(r) == "Menu_rede").IsChecked = true;
                    await Task.Delay(900);
                    Tirar("1-analisando");
                    var pagina = Tudo<PaginaRede>(janela).First();
                    (pagina.TetoDownload, pagina.TetoUpload) = (300_000, 100_000);

                    var botao = Tudo<Button>(janela).First(b => AutomationProperties.GetAutomationId(b) == "Rede_analisar");
                    for (var i = 0; i < 100 && !botao.IsEnabled; i++) await Task.Delay(100);
                    Conferir("análise termina", botao.IsEnabled);
                    await Task.Delay(800);
                    Tirar("2-de-perto");
                    await Task.Delay(1500);
                    Tirar("3-afastando");
                    await Task.Delay(7000);
                    Tirar("4-girando");
                    var textos = Textos(pagina);
                    Anotar("na tela: " + string.Join(" | ", textos.Take(6)));
                    Conferir("gráficos recebendo pontos", textos.Any(t => t.EndsWith(" ms") || t == "<1 ms") && textos.Any(t => t.EndsWith(" Mbps")));

                    Rolagem().ScrollToEnd();
                    await Task.Delay(1200);
                    Tirar("5-graficos");
                    Conferir("clicar em testar", Clicar(janela, "Rede_testar"));
                    for (var i = 0; i < 150; i++)
                    {
                        await Task.Delay(200);
                        if (i > 5 && (string)Tudo<Button>(janela).First(b => AutomationProperties.GetAutomationId(b) == "Rede_testar").Content == "Testar agora") break;
                    }
                    await Task.Delay(300);
                    Rolagem().ScrollToEnd();
                    await Task.Delay(300);
                    Tirar("6-teste");
                    var resultado = Textos(pagina).FirstOrDefault(t => t.Contains("Oscilação") || t.StartsWith("Não deu") || t.StartsWith("O teste")) ?? "";
                    Conferir("teste de internet: " + resultado, resultado.Contains("Oscilação"));
                    Anotar("números: " + string.Join(" / ", Textos(pagina).SkipWhile(t => t != "Teste de internet").Skip(1)));

                    // procurar a melhor configuração
                    var procurar = Tudo<Button>(janela).First(b => AutomationProperties.GetAutomationId(b) == "Rede_otimizar");
                    Conferir("clicar em procurar", Clicar(janela, "Rede_otimizar"));
                    await Task.Delay(500);
                    for (var i = 0; i < 200 && !procurar.IsEnabled; i++) await Task.Delay(200);
                    await Task.Delay(300);
                    var achados = Textos(pagina).SkipWhile(x => x != "Melhor configuração para jogos").ToArray();
                    Anotar("conselhos: " + string.Join(" | ", achados.Skip(2)));
                    Conferir("conselhos na tela", achados.Any(x => x.Contains("cabo")) && achados.Any(x => x.StartsWith("DNS")));
                    procurar.BringIntoView();
                    Rolagem().ScrollToVerticalOffset(Rolagem().VerticalOffset + procurar.TranslatePoint(new Point(0, 0), Rolagem()).Y - 20);
                    await Task.Delay(400);
                    Tirar("6b-conselhos");
                    Rolagem().ScrollToEnd();
                    await Task.Delay(400);
                    Tirar("6c-dns");
                    // o DNS: os comandos só são anotados
                    var usar = Tudo<Button>(janela).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "Rede_dns");
                    if (usar is null)
                    {
                        Anotar("DNS: não ofereceu troca (o atual já está rápido)");
                        Conferir("troca simulada", Otimizador.UsarDns(conexao!, "1.1.1.1", "1.0.0.1", app.Config));
                    }
                    else
                    {
                        Clicar(janela, "Rede_dns");
                        await Task.Delay(800);
                    }
                    Conferir("DNS guardado para desfazer", app.Config.DnsAntes is not null);
                    Conferir("voltar o DNS", Otimizador.VoltarDns(app.Config) && app.Config.DnsAntes is null);
                    Anotar("comandos que rodariam: " + string.Join(" ;; ", comandos));

                    Rolagem().ScrollToTop();
                    Conferir("abrir a lista de desenhos", Clicar(janela, "Rede_escolher"));
                    await Task.Delay(900);
                    Tirar("7-lista");
                    Rolagem().ScrollToVerticalOffset(760);
                    await Task.Delay(300);
                    Tirar("8-lista-fim");
                    Conferir("escolher o Archer C6", Clicar(janela, "Roteador_tplink-c6"));
                    await Task.Delay(6000);
                    Rolagem().ScrollToTop();
                    await Task.Delay(300);
                    Tirar("9-escolhido");
                    Conferir("escolha salva", app.Config.RoteadorEscolhido == "tplink-c6" && app.Config.RoteadorEscolhidoEm == conexao?.Mac);

                    // sair da aba e voltar: analisa de novo e mantém a escolha
                    janela.Ir("painel");
                    await Task.Delay(600);
                    janela.Ir("rede");
                    await Task.Delay(250);
                    Conferir("reabre direto, sem analisar de novo", !Textos(pagina).Any(x => x.StartsWith("Analisando"))
                        && Textos(pagina).Any(x => x == "Escolhido por você"));
                    Tirar("9b-reaberto");
                    await Task.Delay(1200);
                    Conferir("escolha mantida ao voltar", Textos(pagina).Any(t => t == "Escolhido por você"));
                    Clicar(janela, "Rede_escolher");
                    await Task.Delay(300);
                    Conferir("voltar ao detectado", Clicar(janela, "Rede_detectado") && app.Config.RoteadorEscolhido == "");

                    // a janela no menor tamanho
                    (janela.Width, janela.Height) = (janela.MinWidth, janela.MinHeight);
                    await Task.Delay(6000);
                    Tirar("10-menor");
                    Rolagem().ScrollToEnd();
                    await Task.Delay(1500);
                    Tirar("11-menor-fim");
                    Conferir("nenhum erro no registro", (File.Exists(registro) ? new FileInfo(registro).Length : 0) == antesDoErro);
                }
                catch (Exception e) { Conferir("ERRO " + e, false); }
                Anotar($"falhas: {falhas}");
                app.Sair();
            },
        };
        app.InitializeComponent();
        app.Run();
        return falhas;
    }

    private static void Salvar(BitmapSource imagem, string caminho)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(imagem));
        using var saida = File.Create(caminho);
        png.Save(saida);
    }

    // uma folha com todos os desenhos e outra com os quadros da animação
    private static void Desenhos(string pasta)
    {
        void Folha(string arquivo, int colunas, double largura, double altura, System.Collections.Generic.IEnumerable<(string Nome, DesenhoRoteador Desenho)> itens)
        {
            var grade = new System.Windows.Controls.Primitives.UniformGrid { Columns = colunas };
            var quantos = 0;
            foreach (var (nome, desenho) in itens)
            {
                (desenho.Width, desenho.Height) = (largura, altura);
                var texto = Ui.Texto(nome, 12);
                texto.HorizontalAlignment = HorizontalAlignment.Center;
                grade.Children.Add(Ui.Pilha(desenho, texto));
                quantos++;
            }
            var linhas = (quantos + colunas - 1) / colunas;
            var janela = Janela(grade, colunas * largura, linhas * (altura + 20));
            janela.Show();
            janela.UpdateLayout();
            Foto(janela, Path.Combine(pasta, arquivo));
            janela.Close();
        }

        Folha("desenhos.png", 6, 220, 150, Roteadores.Todos.Select(m =>
        {
            var d = new DesenhoRoteador { Instante = 60, Animar = false };
            d.Mostrar(m.Forma);
            return ($"{m.Marca} {m.Nome}", d);
        }));

        Folha("animacao.png", 3, 420, 280, new[] { 0.35, 1.0, 1.9, 2.5, 3.1, 7.0 }.Select(t =>
        {
            var d = new DesenhoRoteador { Instante = t };
            d.Mostrar(Roteadores.Um("huawei-ax2s").Forma);
            return ($"t = {t:0.00} s", d);
        }));
    }
}
#endif
