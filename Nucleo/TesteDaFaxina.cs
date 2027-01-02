#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FreeNorth.Interface;

namespace FreeNorth.Nucleo;

// --teste-faxina <pasta>, com FN_FAXINA=<pasta>\falso: a limpeza num PC de mentira. Nada fora dali é tocado.
internal static class TesteDaFaxina
{
    public static int Rodar(string pasta)
    {
        var falso = Environment.GetEnvironmentVariable("FN_FAXINA");
        if (falso is null || !falso.StartsWith(pasta, StringComparison.OrdinalIgnoreCase)) return 99;

        var relato = new StringBuilder();
        var falhas = 0;
        void Conferir(string o, bool certo, string detalhe = "")
        {
            if (!certo) falhas++;
            relato.AppendLine($"{(certo ? "OK  " : "ERRO")} {o} {detalhe}");
        }

        string Criar(string relativo, int dias, long tamanho = 1000)
        {
            var caminho = Path.Combine(pasta, relativo);
            Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
            using (var arquivo = File.Create(caminho)) arquivo.SetLength(tamanho);
            var quando = DateTime.Now.AddDays(-dias);
            File.SetCreationTime(caminho, quando);
            File.SetLastWriteTime(caminho, quando);
            return caminho;
        }
        void Atalho(string onde, string para)
        {
            onde = Path.Combine(pasta, onde);
            para = Path.Combine(pasta, para);
            Directory.CreateDirectory(Path.GetDirectoryName(onde)!);
            Directory.CreateDirectory(para);
            using var processo = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{onde}\" \"{para}\"") { CreateNoWindow = true, UseShellExecute = false })!;
            processo.WaitForExit();
        }

        var velho = Criar(@"falso\local\Temp\velho.bin", 3);
        var velhoNaSubpasta = Criar(@"falso\local\Temp\sub\velho.bin", 3);
        var novo = Criar(@"falso\local\Temp\novo.bin", 0);
        var doNet = Criar(@"falso\local\Temp\.net\app\biblioteca.dll", 30);
        var doWindows = Criar(@"falso\windows\Temp\velho.tmp", 3);
        var despejo = Criar(@"falso\local\CrashDumps\antigo.dmp", 10);
        var despejoRecente = Criar(@"falso\local\CrashDumps\recente.dmp", 2);
        var registro = Criar(@"falso\local\Roblox\logs\antigo.log", 10);
        var relatorio = Criar(@"falso\programdata\Microsoft\Windows\WER\ReportQueue\um\Report.wer", 10);
        var shader = Criar(@"falso\local\D3DSCache\a\cache.bin", 0);
        // o que não pode ser tocado
        var precioso = Criar(@"precioso\importante.txt", 300);
        var precioso2 = Criar(@"precioso2\importante.txt", 300);
        Atalho(@"falso\local\Temp\atalho", "precioso");
        Atalho(@"falso\local\Microsoft\Windows\WER\ReportArchive", "precioso2");      // a própria raiz é um atalho

        var automaticas = Faxina.Tipos.Where(t => t.Sozinha).ToList();
        var medido = automaticas.Sum(t => (long)Faxina.Medir(t).Arquivos);
        Conferir("conta só as sobras velhas", medido == 6, $"({medido} arquivos)");

        var (apagados, bytes) = Faxina.Limpar(automaticas);
        Conferir("apaga as sobras velhas", apagados == 6 && bytes == 6000 && new[] { velho, velhoNaSubpasta, doWindows, despejo, registro, relatorio }.All(c => !File.Exists(c)), $"({apagados}, {bytes} bytes)");
        Conferir("guarda o que é recente", File.Exists(novo) && File.Exists(despejoRecente));
        Conferir("não mexe na pasta .net dos programas", File.Exists(doNet));
        Conferir("não atravessa atalho de pasta", File.Exists(precioso));
        Conferir("não mexe quando a própria pasta é um atalho", File.Exists(precioso2));
        Conferir("shader não entra na automática", File.Exists(shader));
        var (deShader, _) = Faxina.Limpar(Faxina.Tipos.Where(t => t.Id == "shaders"));
        Conferir("shader sai quando pedido", deShader == 1 && !File.Exists(shader));

        var parados = Criar(@"falso\local\Temp\outro.bin", 3);
        var (nada, _) = Faxina.Limpar(automaticas, () => true);
        Conferir("para quando um jogo abre", nada == 0 && File.Exists(parados));

        // quando a automática pode rodar
        var agora = DateTime.Now;
        var config = new Config();
        bool Hora(TimeSpan aberto, bool jogo = false, bool grava = false) => Zelador.HoraDeLimpar(config, agora, agora - aberto, jogo, grava);
        var dez = TimeSpan.FromMinutes(10);
        Conferir("desligada não roda", !Hora(dez));
        config.LimparSozinho = true;
        Conferir("ligada roda depois de 5 minutos", Hora(dez) && !Hora(TimeSpan.FromMinutes(1)));
        Conferir("não roda com jogo nem gravando", !Hora(dez, jogo: true) && !Hora(dez, grava: true));
        config.FaxinaUltima = agora.AddHours(-1);
        Conferir("espera 6 horas entre uma e outra", !Hora(dez));
        config.FaxinaUltima = agora.AddHours(-7);
        Conferir("depois de 6 horas roda de novo", Hora(dez));

        // as escolhas da pessoa
        config = new Config { LimparSozinho = true, FaxinaUltima = agora.AddHours(-2), LimparACadaHoras = 1 };
        Conferir("respeita o intervalo escolhido", Hora(dez));
        config.LimparACadaHoras = 24;
        Conferir("e espera mais quando escolhem mais", !Hora(dez));
        var escolhidas = Faxina.Escolhidas(new Config { NaoLimpar = new() { "temp" } });
        Conferir("o tipo desligado fica de fora", escolhidas.Count == 3 && escolhidas.All(t => t.Id != "temp"));
        const long gb = 1L << 30;
        Conferir("o limite do cache acompanha a memória do PC", Zelador.LimiteDoCache(0, 4 * gb) == gb / 2 && Zelador.LimiteDoCache(0, 16 * gb) == gb
            && Zelador.LimiteDoCache(0, 64 * gb) == 2 * gb && Zelador.LimiteDoCache(4096, 4 * gb) == 4 * gb);

        // um erro inesperado no meio da limpeza automática não pode derrubar o programa
        Criar(@"falso\local\Temp\mais-um.bin", 3);
        using (var zelador = new Zelador(config, () => throw new NotSupportedException("erro de teste"), () => false))
        {
            var linha = new System.Threading.Thread(zelador.Faxinar);
            linha.Start();
            linha.Join();
            Conferir("um erro na limpeza automática não derruba o programa", true);
        }

        // arquivos pesados
        var grande = Criar(@"falso\usuario\Downloads\grande.iso", 5, 250L << 20);
        var maior = Criar(@"falso\usuario\Videos\maior.mp4", 5, 300L << 20);
        Criar(@"falso\usuario\Downloads\pequeno.txt", 5);
        var naNuvem = Criar(@"falso\usuario\Downloads\na-nuvem.iso", 5, 260L << 20);
        File.SetAttributes(naNuvem, FileAttributes.Offline);
        Criar(@"precioso3\escondido.iso", 5, 400L << 20);
        Atalho(@"falso\usuario\Downloads\atalho", "precioso3");
        var pesados = Faxina.Pesados(200L << 20, 25);
        Conferir("acha os pesados, o maior primeiro", pesados.Select(p => p.Caminho).SequenceEqual(new[] { maior, grande }, StringComparer.OrdinalIgnoreCase),
            "(" + string.Join(", ", pesados.Select(p => Path.GetFileName(p.Caminho))) + ")");
        foreach (var sobra in new[] { maior, grande, naNuvem, Path.Combine(pasta, @"precioso3\escondido.iso") }) File.Delete(sobra);

        using (var memoria = new MemoriaEmEspera())
        {
            var lida = memoria.Ler();
            Conferir("lê a memória livre e o cache em espera", lida is { Livre: > 0, EmEspera: > 0 },
                lida is { } l ? $"(livre {l.Livre >> 20} MB, em espera {l.EmEspera >> 20} MB)" : "(sem leitura)");
        }

        File.WriteAllText(Path.Combine(pasta, "faxina.txt"), relato.ToString());
        return falhas;
    }

    // --teste-pc <pasta>: a sugestão para PCs de vários portes e o que foi lido deste.
    public static int Computador(string pasta)
    {
        var relato = new StringBuilder();
        var falhas = 0;
        void Conferir(string o, Pc pc, Porte porte, int altura, int fps, Gravacao.Qualidade qualidade, int roblox, bool animacoes, bool cache)
        {
            var r = MeuPc.Para(pc);
            var certo = pc.Porte == porte && r.Altura == altura && r.Fps == fps && r.Qualidade == qualidade
                && r.AjustesRoblox.Length == roblox && r.Animacoes == animacoes && r.SoltarCache == cache;
            if (!certo) falhas++;
            relato.AppendLine($"{(certo ? "OK  " : "ERRO")} {o}: {pc.Porte}, {r.Altura}p {r.Fps} fps {r.Qualidade}, {r.AjustesRoblox.Length} ajustes, animações {r.Animacoes}, cache {r.SoltarCache}");
        }
        var q = (leve: Gravacao.Qualidade.Leve, boa: Gravacao.Qualidade.Boa, alta: Gravacao.Qualidade.Alta);
        Conferir("notebook fraco", new Pc(4, 3.9, "integrada", 0.1, 768, 60), Porte.Basico, 720, 30, q.leve, 5, false, true);
        Conferir("8 GB com vídeo integrado", new Pc(8, 7.8, "integrada", 0.5, 1080, 60), Porte.Basico, 720, 30, q.leve, 5, false, true);
        Conferir("16 GB com vídeo integrado", new Pc(12, 15.4, "integrada", 0.5, 1080, 144), Porte.Intermediario, 1080, 60, q.boa, 3, true, false);
        Conferir("8 GB com placa própria", new Pc(8, 7.9, "própria", 4, 1080, 75), Porte.Intermediario, 1080, 60, q.boa, 3, true, true);
        Conferir("PC forte em monitor 1440p", new Pc(16, 31.9, "própria", 8, 1440, 165), Porte.Forte, 1440, 120, q.alta, 0, true, false);
        Conferir("PC forte em monitor de 60 Hz", new Pc(16, 31.9, "própria", 8, 1080, 60), Porte.Forte, 1080, 60, q.alta, 0, true, false);
        Conferir("tela baixa não grava maior que ela", new Pc(12, 15.4, "integrada", 0.5, 768, 60), Porte.Intermediario, 720, 60, q.boa, 3, true, false);

        // o netsh escreve no idioma do Windows de cada pessoa
        foreach (var (idioma, canal, sinal) in new[]
        {
            ("inglês", "Channel", "Signal"), ("português", "Canal", "Sinal"), ("espanhol", "Canal", "Señal"),
            ("espanhol sem acento certo", "Canal", "Se¤al"), ("alemão", "Kanal", "Signal"), ("francês", "Canal", "Signal"),
        })
        {
            var lido = Otimizador.LerWifi($"    Radio type             : 802.11ac\r\n    {canal}                  : 44\r\n    Receive rate (Mbps)    : 866.7\r\n    {sinal}                 : 87% \r\n    Profile                : Casa\r\n");
            var certo = lido is { Canal: 44, Sinal: 87 };
            if (!certo) falhas++;
            relato.AppendLine($"{(certo ? "OK  " : "ERRO")} lê o Wi-Fi num Windows em {idioma}: {lido}");
        }

        var este = MeuPc.Examinar();
        var leu = este.Nucleos > 0 && este.MemoriaGb > 1 && este.Placa.Length > 0 && este.TelaAltura > 0 && este.TelaHz > 0;
        if (!leu) falhas++;
        relato.AppendLine($"{(leu ? "OK  " : "ERRO")} lê este PC: {este.Nucleos} núcleos, {este.MemoriaGb:0.0} GB, {este.Placa} ({este.MemoriaDaPlacaGb:0.0} GB), {este.TelaAltura}p {este.TelaHz} Hz -> {este.Porte}");
        Directory.CreateDirectory(pasta);
        File.WriteAllText(Path.Combine(pasta, "pc.txt"), relato.ToString());
        return falhas;
    }

    // --teste-faxina-tela <pasta>: os botões da aba Limpeza, sobre o mesmo PC de mentira.
    public static int Tela(string pasta)
    {
        var falso = Environment.GetEnvironmentVariable("FN_FAXINA");
        if (falso is null || !falso.StartsWith(pasta, StringComparison.OrdinalIgnoreCase)) return 99;
        // o botão "usar o recomendado" mexe no Roblox: sem a cópia de mentira o teste não roda
        if (Environment.GetEnvironmentVariable("FN_ROBLOX")?.StartsWith(pasta, StringComparison.OrdinalIgnoreCase) != true) return 98;

        var velho = Path.Combine(falso, @"local\Temp\velho.bin");
        var grande = Path.Combine(falso, @"usuario\Downloads\instalador-antigo-com-um-nome-bem-comprido.iso");
        foreach (var (caminho, tamanho) in new[] { (velho, 300L << 20), (grande, 250L << 20) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
            using (var arquivo = File.Create(caminho)) arquivo.SetLength(tamanho);
            File.SetCreationTime(caminho, DateTime.Now.AddDays(-5));
            File.SetLastWriteTime(caminho, DateTime.Now.AddDays(-5));
        }

        var relato = new StringBuilder();
        var falhas = 0;
        void Conferir(string o, bool certo, string detalhe = "")
        {
            if (!certo) falhas++;
            relato.AppendLine($"{(certo ? "OK  " : "ERRO")} {o} {detalhe}");
        }

        var programa = new App
        {
            ParaTeste = async app =>
            {
                try
                {
                    var janela = (MainWindow)typeof(App).GetField("janela", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(app)!;
                    janela.WindowStartupLocation = WindowStartupLocation.Manual;
                    (janela.Left, janela.Top, janela.ShowActivated, janela.ShowInTaskbar) = (-20000, 0, false, false);
                    janela.Show();
                    janela.Ir("limpeza");

                    static IEnumerable<T> Tudo<T>(DependencyObject raiz) where T : DependencyObject
                    {
                        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(raiz); i++)
                        {
                            var filho = VisualTreeHelper.GetChild(raiz, i);
                            if (filho is T achado) yield return achado;
                            foreach (var neto in Tudo<T>(filho)) yield return neto;
                        }
                    }
                    Button? Botao(string id) => Tudo<Button>(janela).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == id);
                    static void Clicar(ButtonBase? botao) => botao?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    bool Escrito(string trecho) => Tudo<TextBlock>(janela).Any(t => t.Text.Contains(trecho));
                    async Task Esperar(Func<bool> condicao)
                    {
                        for (var i = 0; i < 50 && !condicao(); i++) await Task.Delay(100);
                    }

                    await Esperar(() => Botao("Limpeza_agora") is { IsEnabled: true });
                    Conferir("mede as sobras e libera o botão", Botao("Limpeza_agora") is { IsEnabled: true } && Escrito("300 MB"));
                    Conferir("mostra a memória", Escrito("Cache em espera"));

                    Clicar(Botao("Limpeza_procurar"));
                    await Esperar(() => Escrito("instalador-antigo"));
                    Conferir("procura os arquivos pesados", Escrito("instalador-antigo"));
                    TesteDeIdioma.Pagina(janela, Path.Combine(pasta, "limpeza.png"));

                    Clicar(Tudo<Button>(janela).FirstOrDefault(b => b.Content as string == "Lixeira"));
                    await Task.Delay(200);
                    Conferir("pergunta antes de mandar para a Lixeira", janela.Veu.Visibility == Visibility.Visible && janela.VeuTexto.Text.Contains("instalador-antigo"));
                    TesteDeIdioma.Tirar(janela, Path.Combine(pasta, "pergunta.png"));
                    Clicar(janela.VeuNao);
                    await Task.Delay(200);
                    Conferir("cancelar não apaga", File.Exists(grande) && janela.Veu.Visibility != Visibility.Visible);

                    Clicar(Botao("Limpeza_agora"));
                    await Task.Delay(200);
                    Conferir("pergunta antes de limpar", janela.Veu.Visibility == Visibility.Visible && File.Exists(velho));
                    Clicar(janela.VeuSim);
                    await Esperar(() => !File.Exists(velho) && Escrito("No total já foram 300 MB"));
                    Conferir("limpa e anota quanto liberou", !File.Exists(velho) && app.Config.FaxinaTotal == 300L << 20 && Escrito("No total já foram 300 MB"));
                    Conferir("não toca no arquivo pesado", File.Exists(grande));
                    await Task.Delay(300);
                    TesteDeIdioma.Tirar(janela, Path.Combine(pasta, "depois.png"));

                    var chave = Tudo<ToggleButton>(janela).First(b => AutomationProperties.GetAutomationId(b) == "Limpeza_sozinho");
                    Conferir("vem desligada", chave.IsChecked == false && !app.Config.LimparSozinho);
                    chave.IsChecked = true;
                    Conferir("ligar fica salvo", Config.Carregar().LimparSozinho);
                    chave.IsChecked = false;

                    // as escolhas da aba
                    Clicar(Botao("Limpeza_intervalo_1"));
                    ButtonBase Opcao(string id) => Tudo<ButtonBase>(janela).First(b => AutomationProperties.GetAutomationId(b) == id);
                    ((ToggleButton)Opcao("Limpeza_intervalo_24")).IsChecked = true;
                    ((ToggleButton)Opcao("Limpeza_limite_2048")).IsChecked = true;
                    ((ToggleButton)Opcao("Limpeza_minimo_500")).IsChecked = true;
                    var salvo = Config.Carregar();
                    Conferir("intervalo, limite e tamanho ficam salvos", salvo.LimparACadaHoras == 24 && salvo.SoltarAbaixoMb == 2048 && salvo.PesadoMinimoMb == 500);
                    var temp = (ToggleButton)Opcao("Limpeza_tipo_temp");
                    temp.IsChecked = false;
                    Conferir("desligar um tipo fica salvo", Config.Carregar().NaoLimpar.Contains("temp"));
                    temp.IsChecked = true;
                    Conferir("religar tira da lista", Config.Carregar().NaoLimpar.Count == 0);
                    TesteDeIdioma.Pagina(janela, Path.Combine(pasta, "limpeza-opcoes.png"));

                    // deixa o cache ao contrário do recomendado, para ver a aba acompanhar a mudança
                    var esperado = MeuPc.Para(MeuPc.Examinar());
                    ((ToggleButton)Opcao("Limpeza_cache")).IsChecked = !esperado.SoltarCache;

                    // Seu PC: pergunta antes, e só então muda (o Roblox aqui é a cópia de mentira)
                    janela.Ir("otimizar");
                    await Esperar(() => Botao("Otimizar_recomendado") is { IsEnabled: true });
                    var antes = string.Join(",", app.Config.RobloxAjustes);
                    Clicar(Botao("Otimizar_recomendado"));
                    await Task.Delay(200);
                    Conferir("mostra o que vai mudar antes de mudar", janela.Veu.Visibility == Visibility.Visible && janela.VeuTexto.Text.Contains("Gravador:") && string.Join(",", app.Config.RobloxAjustes) == antes);
                    TesteDeIdioma.Tirar(janela, Path.Combine(pasta, "recomendado.png"));
                    Clicar(janela.VeuSim);
                    await Task.Delay(500);
                    var lido = Config.Carregar();
                    Conferir("aplica o recomendado", lido.RobloxAjustes.SequenceEqual(esperado.AjustesRoblox) && lido.Gravador.Altura == esperado.Altura
                        && lido.Gravador.Fps == esperado.Fps && lido.Animacoes == esperado.Animacoes && lido.SoltarCache == esperado.SoltarCache);
                    await Task.Delay(300);
                    TesteDeIdioma.Pagina(janela, Path.Combine(pasta, "otimizar.png"));

                    janela.Ir("limpeza");
                    await Task.Delay(300);
                    Conferir("a aba Limpeza mostra o valor novo", ((ToggleButton)Opcao("Limpeza_cache")).IsChecked == esperado.SoltarCache);

                    // notebook 1366x768 a 125%: cabe na tela e o menu rola até o último item
                    janela.Ir("limpeza");
                    janela.CaberNaTela(1093, 574);
                    await Task.Delay(500);
                    var menu = Tudo<ScrollViewer>(janela).First(v => v.Content is Grid g && g.Children.Contains(janela.Menu));
                    Conferir("a janela cabe na tela pequena", janela.ActualHeight <= 574 && janela.ActualWidth <= 1093, $"({janela.ActualWidth:0}x{janela.ActualHeight:0})");
                    Conferir("o menu rola até o fim", menu.ScrollableHeight > 0, $"({menu.ScrollableHeight:0})");
                    menu.ScrollToEnd();
                    await Task.Delay(200);
                    TesteDeIdioma.Tirar(janela, Path.Combine(pasta, "tela-pequena.png"));
                }
                catch (Exception e) { Conferir("sem erro", false, e.ToString()); }
                File.WriteAllText(Path.Combine(pasta, "tela.txt"), relato.ToString());
                File.Delete(grande);
                app.Sair();
            },
        };
        programa.InitializeComponent();
        programa.Run();
        return falhas;
    }
}
#endif
