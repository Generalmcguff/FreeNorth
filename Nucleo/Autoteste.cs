#if AUTOTESTE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace FreeNorth.Nucleo;

// Só existe na versão de teste. Congela apenas o processo cujo PID for passado.
internal static class Autoteste
{
    public static int Rodar(string[] args)
    {
        if (args[0] == "--teste-gancho") return TesteDoGancho.Rodar(args[1]);
        if (args[0] == "--teste-escuta") return TesteDoGancho.Escutar(int.Parse(args[1]));
        if (args[0] == "--teste-quieto") { Thread.Sleep(int.Parse(args[1]) * 1000); return 0; }
        if (args[0] == "--teste-qualidade")
            return Gravacao.TesteDeQualidade.Rodar(args[1], Enum.Parse<Gravacao.Qualidade>(args[2]), int.Parse(args[3]));
        if (args[0] == "--teste-teclado") return Gravacao.TesteDoTeclado.Rodar(args[1]);
        if (args[0] == "--teste-cursor") return Gravacao.TesteDeQualidade.Cursores(args[1]);
        if (args[0] == "--teste-resolucao") return Gravacao.TesteDeQualidade.Resolucao(args[1]);
        if (args[0] == "--teste-falhas") return Gravacao.TesteDeQualidade.Falhas(args[1]);
        if (args[0] == "--teste-faxina") return TesteDaFaxina.Rodar(args[1]);
        if (args[0] == "--teste-faxina-tela") return TesteDaFaxina.Tela(args[1]);
        if (args[0] == "--teste-pc") return TesteDaFaxina.Computador(args[1]);
        // <arquivo de um drive sem Lixeira> <relato>: excluir tem de perguntar antes de apagar de vez
        if (args[0] == "--teste-excluir") return TesteExcluir(args[1], args[2]);
        if (args[0] == "--teste-codificador")
            return Gravacao.TesteDeQualidade.Capacidade(args[1], int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5]));
        if (args[0] == "--teste-fps") return TesteFps(args[1]);
        // janelas escondidas, nada aparece: quais delas contam como tela cheia
        if (args[0] == "--teste-tela") return TesteTela(args[1]);
        if (args[0] == "--teste-tom") return Gravacao.TesteDeTrilhas.Tom(int.Parse(args[1]), int.Parse(args[2]));
        if (args[0] == "--teste-trilhas") return Gravacao.TesteDeTrilhas.Rodar(args[1]);
        if (args[0] == "--teste-blur") return args.Length > 2 && !args[2].StartsWith("--") ? Gravacao.TesteDeBorrao.Medir(args[2], args[1]) : Gravacao.TesteDeBorrao.Rodar(args[1]);
        if (args[0] == "--teste-cortes") return Gravacao.TesteDeCortes.Rodar(args[1]);
        if (args[0] == "--teste-edicao") return Gravacao.TesteDeTrilhas.Edicao(args[1], args[2]);
        if (args[0] == "--teste-gerar")
            return Gravacao.TesteDeTrilhas.Gerar(args[1], int.Parse(args[2]), int.Parse(args[3]), args.Length > 4 && int.TryParse(args[4], out var fps) ? fps : 144);
        if (args[0] == "--teste-discord") return Gravacao.TesteDeTrilhas.Discord(args[1], args[2]);
        if (args[0] == "--teste-barra") return Interface.TesteDaBarra.Rodar(args[1]);
        if (args[0] == "--teste-peso") return Interface.TesteDoPeso.Rodar(args[1]);
        if (args[0] == "--teste-rede") return Interface.TesteDaRede.Rodar(args[1]);
        if (args[0] == "--teste-idioma") return Interface.TesteDeIdioma.Rodar(args[1], args[2]);
        if (args[0] == "--teste-busca") return Interface.TesteDaTela.Busca(args[1], args[2]);
        if (args[0] == "--teste-editor") return Interface.TesteDaTela.Editor(args[1], args[2]);
        if (args[0] == "--teste-cliques") return Interface.TesteDaTela.Cliques(args[1], args[2]);
        if (args[0] == "--teste-telas") return Interface.TesteDaTela.Telas(args[1], args[2]);
        if (args[0] == "--teste-janela") return Interface.TesteDaTela.JanelaFalsa(args[1], int.Parse(args[2]));
        if (args[0] == "--teste-focus") return Interface.TesteDaTela.Focus(args[1], int.Parse(args[2]), int.Parse(args[3]), args[4] == "matar");
        // muta e desmuta um microfone por menos de um segundo e deixa como estava
        if (args[0] == "--teste-mudo") return TesteMudo(args[1]);
        // FN_ROBLOX aponta para uma cópia da pasta do Roblox: liga, confere, desliga, confere
        if (args[0] == "--teste-roblox")
        {
            if (Environment.GetEnvironmentVariable("FN_ROBLOX") is null) return 1;
            var config = new Config { RobloxFps = true, RobloxAjustes = new() { "grama", "texturas" } };
            var relato = new StringBuilder();
            void Relatar(string quando)
            {
                relato.AppendLine($"{quando}: {Roblox.Aplicar(config)}");
                foreach (var arquivo in Directory.GetFiles(Roblox.PastaDoRoblox, "*", SearchOption.AllDirectories))
                {
                    if (arquivo.EndsWith(".xml"))
                        relato.AppendLine($"  {Path.GetFileName(arquivo)}: {System.Text.RegularExpressions.Regex.Match(File.ReadAllText(arquivo), "FramerateCap\">-?\\d+").Value} ({new FileInfo(arquivo).Length} bytes)");
                    else if (arquivo.EndsWith(".json"))
                        relato.AppendLine($"  {Path.GetRelativePath(Roblox.PastaDoRoblox, arquivo)}: {File.ReadAllText(arquivo).ReplaceLineEndings(" ")}");
                }
            }
            Relatar("ligado");
            config.RobloxLimite = 360;
            Relatar("trocou para 360");
            config.RobloxAjustes = new() { "bordas" };
            Relatar("outros ajustes");
            config.RobloxFps = false;
            Relatar("FPS desligado");
            config.RobloxAjustes = new();
            Relatar("tudo desligado");
            relato.AppendLine($"guardados={config.RobloxAntes.Count} limiteAntes={config.RobloxLimiteAntes}");
            File.WriteAllText(args[1], relato.ToString());
            return 0;
        }
        // procura, baixa ao lado do próprio exe de teste e confere; não troca nada
        if (args[0] == "--teste-atualizador")
        {
            var linha = System.Threading.Tasks.Task.Run(async () =>
            {
                if (await Atualizador.Procurar() is not { } nova) return "nenhuma versão nova";
                await Atualizador.Baixar(nova, new Progress<double>());
                return $"achou {nova.Versao}, {nova.Tamanho} bytes, impressão digital: {(nova.Sha256 is null ? "não" : "sim")}, baixou e conferiu";
            });
            try { File.WriteAllText(args[1], linha.GetAwaiter().GetResult()); }
            catch (Exception e) { File.WriteAllText(args[1], "ERRO " + e.Message); }
            Atualizador.LimparSobras();
            return 0;
        }
        // um servidor só deste PC manda o começo do arquivo e para: o download tem de desistir sozinho
        if (args[0] == "--teste-download") return TesteDownload(args[1]);
        if (args[0] == "--teste-admin") return TesteAdmin(args[1], int.Parse(args[2]), args[3]);

        if (args[0] == "--teste-guardiao")
        {
            Reversivel.Congelar(new[] { Achar(int.Parse(args[1])) });
            Thread.Sleep(Timeout.Infinite);
        }

        var texto = new StringBuilder();
        var amostrador = new Amostrador();
        using var gpu = new MedidorGpu();
        amostrador.Listar();
        gpu.Ler();
        Thread.Sleep(1500);
        var lista = amostrador.Listar();
        var (total, porPid) = gpu.Ler();

        var alvos = Protecao.Candidatos(lista, new Config(), new HashSet<int>());
        texto.AppendLine($"processos={lista.Count} com_caminho={lista.Count(p => p.Caminho != null)} gpu={total:0.0} pids_na_gpu={porPid.Count}");
        texto.AppendLine("SERIAM CONGELADOS: " + string.Join(", ", alvos.GroupBy(p => p.Nome).OrderBy(g => g.Key).Select(g => $"{g.Key} x{g.Count()}")));
        texto.AppendLine("DIAGNOSTICO: " + string.Join(" | ", Diagnostico.Examinar().Select(a => $"{(a.Bom ? "ok" : "AVISO")} {a.Titulo}")));
        texto.AppendLine($"INICIALIZACAO: {Inicializacao.Listar().Count} itens");

        var pid = int.Parse(args[2]);
        var feitos = Reversivel.Congelar(new[] { Achar(pid) });
        texto.AppendLine($"congelados={feitos} suspenso={Suspenso(pid)}");
        Reversivel.Descongelar();
        Thread.Sleep(300);
        texto.AppendLine($"apos_soltar_suspenso={Suspenso(pid)}");

        File.WriteAllText(args[1], texto.ToString());
        return 0;
    }

    private static int TesteMudo(string saida)
    {
        var texto = new StringBuilder();
        var microfones = Gravacao.AudioWindows.Microfones();
        var padroes = Gravacao.AudioWindows.MicrofonesDaTecla("");
        // de preferência um que não seja o padrão, para não atrapalhar quem está numa chamada
        var escolhido = microfones.Select(m => m.Id).FirstOrDefault(id => !padroes.Contains(id)) ?? "";
        var ids = Gravacao.AudioWindows.MicrofonesDaTecla(escolhido);
        string Estado() => string.Join(",", ids.Select(id => Gravacao.AudioWindows.EstaMudo(id)?.ToString() ?? "?"));
        texto.AppendLine($"microfones ativos={microfones.Count} do padrao={padroes.Count} testando o padrao={escolhido.Length == 0}");
        texto.AppendLine($"antes: mudo={Estado()}");
        if (ids.Count > 0 && ids.All(id => Gravacao.AudioWindows.EstaMudo(id) == false))
        {
            var config = new Config();
            config.Gravador.MudoNoPc = true;
            config.Gravador.MicrofoneId = escolhido;
            var controle = new Gravacao.ControleGravador(config);
            try
            {
                controle.AlternarMicrofone();
                texto.AppendLine($"tecla 1: mudo={Estado()} programa diz={controle.MicrofoneMudo}");
                controle.AlternarMicrofone();
                texto.AppendLine($"tecla 2: mudo={Estado()} programa diz={controle.MicrofoneMudo}");
                controle.AlternarMicrofone();
                texto.AppendLine($"tecla 3: mudo={Estado()}");
                Reversivel.SoltarMicrofone();
                texto.AppendLine($"programa fechando: mudo={Estado()}");
            }
            finally
            {
                foreach (var id in ids) Gravacao.AudioWindows.Mutar(id, false);
            }
        }
        File.WriteAllText(saida, texto.ToString());
        return 0;
    }

    // Roda como administrador. Congela só o programa de mentira; instalação e início automático
    // são testados com outros nomes e em pastas de teste, e apagados no fim.
    private static int TesteAdmin(string saida, int pid, string pasta)
    {
        var texto = new StringBuilder();
        void Anotar(string linha)
        {
            texto.AppendLine(linha);
            File.WriteAllText(saida, texto.ToString());
        }

        try
        {
            Anotar($"elevado={Elevacao.Sou}");
            Anotar($"falso_comum={Elevacao.AppComum(pid)}  eu_comum={Elevacao.AppComum(Environment.ProcessId)}");

            var amostrador = new Amostrador();
            var lista = amostrador.Listar();
            var alvos = Protecao.Candidatos(lista, new Config(), new HashSet<int>());
            Anotar("SERIAM CONGELADOS (so lista): " + string.Join(", ", alvos.GroupBy(p => p.Nome).OrderBy(g => g.Key).Select(g => g.Key)));

            using (var medidor = new MedidorFps()) Anotar($"fps={medidor.Iniciar()}");

            (double Conjunto, double Privada) Uso()
            {
                using var p = Process.GetProcessById(pid);
                return (p.WorkingSet64 / 1048576.0, p.PrivateMemorySize64 / 1048576.0);
            }

            var antes = Uso();
            var livreAntes = MedidorSistema.Memoria().Usada;
            var feitos = Reversivel.Congelar(new[] { Achar(pid) });
            Anotar($"congelados={feitos} suspenso={Suspenso(pid)} antes_MB={antes.Conjunto:0} privada_MB={antes.Privada:0}");
            var liberados = Reversivel.LiberarMemoria();
            Anotar($"depois_MB={Uso().Conjunto:0}  liberado_GB={liberados:0.00}  ram_em_uso={livreAntes:0.00}->{MedidorSistema.Memoria().Usada:0.00}");
            Reversivel.Descongelar();
            Thread.Sleep(500);
            Anotar($"suspenso_depois={Suspenso(pid)}");
            File.WriteAllText(Path.Combine(pasta, "conferir.txt"), "1");
            var resposta = Path.Combine(pasta, "conferido.txt");
            for (var i = 0; i < 100 && !File.Exists(resposta); i++) Thread.Sleep(200);
            Thread.Sleep(200);
            Anotar("dados_do_app: " + (File.Exists(resposta) ? File.ReadAllText(resposta) : "SEM RESPOSTA"));

            TesteInstalacao(Anotar, pasta);
        }
        catch (Exception e)
        {
            Anotar("ERRO " + e);
        }
        finally
        {
            Reversivel.RestaurarTudo();
        }
        Anotar("FIM");
        return 0;
    }

    private static void TesteInstalacao(Action<string> anotar, string pasta)
    {
        AutoInicio.Nome = "FreeNorthTeste";
        Instalacao.Nome = "FreeNorthTeste";
        Instalacao.Atalho = "Free North Teste";
        Instalacao.Pasta = Path.Combine(pasta, "novo");
        Instalacao.PastaAntiga = Path.Combine(pasta, "antiga");
        var atalhos = new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs }
            .Select(o => Path.Combine(Environment.GetFolderPath(o), "Free North Teste.lnk")).ToArray();
        try
        {
            Instalacao.Mudar(Environment.ProcessPath!);
            using (var chave = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Instalacao.Chave))
                anotar($"mudar: exe={File.Exists(Instalacao.Exe)} registro={chave?.GetValue("DisplayVersion")} atalhos={atalhos.Count(File.Exists)}");

            // agora como se este exe já estivesse no lugar novo, com sobra no lugar antigo
            Directory.CreateDirectory(Instalacao.PastaAntiga);
            File.WriteAllText(Path.Combine(Instalacao.PastaAntiga, "FreeNorth.exe"), "velho");
            AutoInicio.Apontar(Path.Combine(Instalacao.PastaAntiga, "FreeNorth.exe"));
            Instalacao.Pasta = Path.GetDirectoryName(Environment.ProcessPath)!;
            Instalacao.Arrumar();
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            anotar($"arrumar: sobra_apagada={!Directory.Exists(Instalacao.PastaAntiga)} inicio_aponta={run?.GetValue("FreeNorthTeste")}");
        }
        finally
        {
            AutoInicio.Definir(false);
            Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(Instalacao.Chave, false);
            foreach (var atalho in atalhos) File.Delete(atalho);
            anotar($"limpo: atalhos={atalhos.Count(File.Exists)} inicio={AutoInicio.Ligado}");
        }
    }

    private static int TesteTela(string saida)
    {
        var (largura, altura) = (GetSystemMetrics(0), GetSystemMetrics(1));
        var texto = new StringBuilder($"monitor {largura}x{altura}\r\n");
        foreach (var (nome, estilo, w, h) in new[]
        {
            ("sem moldura, monitor inteiro", 0x80000000u, largura, altura),
            ("com barra de titulo, monitor inteiro", 0x00CF0000u, largura, altura),
            ("sem moldura, menor", 0x80000000u, largura - 40, altura - 40),
            ("maximizada com titulo", 0x00CF0000u, largura + 16, altura - 24),
        })
        {
            var (x, y) = nome.StartsWith("maximizada") ? (-8, -8) : (0, 0);
            var janela = CreateWindowEx(0, "STATIC", "", estilo, x, y, w, h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            texto.AppendLine($"{nome}: {Janelas.CobreOMonitor(janela)}");
            DestroyWindow(janela);
        }
        File.WriteAllText(saida, texto.ToString());
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetSystemMetrics(int qual);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(int extra, string classe, string nome, uint estilo, int x, int y, int largura, int altura, IntPtr pai, IntPtr menu, IntPtr modulo, IntPtr dados);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr janela);

    // Mede os próprios quadros (janela que redesenha sem parar) e lista quem mais está desenhando.
    private static int TesteFps(string saida)
    {
        var texto = new StringBuilder();
        using var medidor = new MedidorFps();
        var estado = medidor.Iniciar();
        texto.AppendLine($"estado={estado}");
        if (estado == EstadoFps.Medindo)
        {
            var app = new System.Windows.Application();
            var quadro = new System.Windows.Shapes.Rectangle();
            var desenhos = 0;
            System.Windows.Media.CompositionTarget.Rendering += (_, _) =>
                quadro.Fill = desenhos++ % 2 == 0 ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.DarkBlue;
            var janela = new System.Windows.Window { Title = "Teste de FPS", Width = 260, Height = 130, Content = quadro, Topmost = true };

            var relogio = new Stopwatch();
            var cronometro = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            var passo = 0;
            cronometro.Tick += (_, _) =>
            {
                if (++passo == 1)
                {
                    medidor.Ler(new[] { 0 });
                    desenhos = 0;
                    relogio.Restart();
                    return;
                }
                var doWpf = desenhos / relogio.Elapsed.TotalSeconds;
                foreach (var (pid, reserva, fps) in medidor.Todos())
                {
                    var nome = "?";
                    try { nome = Process.GetProcessById(pid).ProcessName; }
                    catch (ArgumentException) { }
                    texto.AppendLine($"{nome} pid={pid} via={(reserva ? "kernel" : "dxgi/d3d9")} fps={fps:0}");
                }
                texto.AppendLine($"MEDIDO={medidor.Ler(new[] { Environment.ProcessId }):0}  WPF_DESENHOU={doWpf:0}  meu_pid={Environment.ProcessId}");
                app.Shutdown();
            };
            cronometro.Start();
            app.Run(janela);
        }
        File.WriteAllText(saida, texto.ToString());
        return 0;
    }

    // Anota cada janela que o próprio teste abrir (o aviso do Windows) e responde "não".
    private static int TesteDownload(string saida)
    {
        var ouvinte = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        ouvinte.Start();
        var porta = ((System.Net.IPEndPoint)ouvinte.LocalEndpoint).Port;
        System.Net.Sockets.TcpClient? cliente = null;
        var servidor = System.Threading.Tasks.Task.Run(async () =>
        {
            cliente = await ouvinte.AcceptTcpClientAsync();
            var fio = cliente.GetStream();
            await fio.ReadAtLeastAsync(new byte[4096], 1);
            await fio.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 100000\r\n\r\n"));
            await fio.WriteAsync(new byte[1000]);       // e nunca mais
        });

        var novidade = new Novidade(new Version(9, 9, 9), $"http://127.0.0.1:{porta}/FreeNorth.exe", 100000, null);
        var relogio = Stopwatch.StartNew();
        var download = System.Threading.Tasks.Task.Run(() => Atualizador.Baixar(novidade, new Progress<double>()));
        var terminou = ((System.Threading.Tasks.Task)System.Threading.Tasks.Task.WhenAny(download, System.Threading.Tasks.Task.Delay(45000))).ContinueWith(_ => download.IsCompleted).GetAwaiter().GetResult();
        var erro = !terminou ? "ainda esperando" : download.IsCanceled ? "cancelado" : download.Exception?.InnerException?.GetType().Name ?? "sem erro";
        var certo = terminou && download.IsCanceled;
        var relato = $"{(certo ? "OK  " : "ERRO")} download parado desiste sozinho ({erro}, {relogio.Elapsed.TotalSeconds:0} s)";
        cliente?.Dispose();

        // lento, mas chegando: passa dos 30 s no total e tem de terminar e conferir
        var conteudo = new byte[40_000];
        new Random(1).NextBytes(conteudo);
        var lento = System.Threading.Tasks.Task.Run(async () =>
        {
            using var outro = await ouvinte.AcceptTcpClientAsync();
            var fio = outro.GetStream();
            await fio.ReadAtLeastAsync(new byte[4096], 1);
            await fio.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {conteudo.Length}\r\nConnection: close\r\n\r\n"));
            for (var parte = 0; parte < 4; parte++)
            {
                await System.Threading.Tasks.Task.Delay(9000);
                await fio.WriteAsync(conteudo.AsMemory(parte * 10_000, 10_000));
            }
        });
        var soma = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(conteudo));
        relogio.Restart();
        var inteiro = certo;
        try
        {
            System.Threading.Tasks.Task.Run(() => Atualizador.Baixar(novidade with { Tamanho = conteudo.Length, Sha256 = soma }, new Progress<double>())).GetAwaiter().GetResult();
            relato += $"\r\nOK   download lento termina e confere ({relogio.Elapsed.TotalSeconds:0} s)";
        }
        catch (Exception e)
        {
            inteiro = false;
            relato += $"\r\nERRO download lento termina e confere ({e.GetType().Name}: {e.Message})";
        }
        Atualizador.LimparSobras();
        ouvinte.Stop();
        File.WriteAllText(saida, relato);
        return inteiro ? 0 : 1;
    }

    private static int TesteExcluir(string arquivo, string saida)
    {
        var avisos = new List<string>();
        var parar = new ManualResetEventSlim();
        var vigia = new Thread(() =>
        {
            var vistas = new HashSet<IntPtr>();
            while (!parar.Wait(100))
                EnumWindows((janela, _) =>
                {
                    GetWindowThreadProcessId(janela, out var pid);
                    if (pid != Environment.ProcessId || !IsWindowVisible(janela)) return true;
                    var texto = new char[200];
                    var titulo = new string(texto, 0, GetWindowText(janela, texto, texto.Length));
                    if (vistas.Add(janela)) avisos.Add($"janela: '{titulo}'");
                    PostMessage(janela, 0x0010 /* WM_CLOSE: fechar no X, que é o mesmo que "não" */, 0, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
        }) { IsBackground = true };
        vigia.Start();
        var resposta = Gravacao.Videos.Excluir(arquivo);
        parar.Set();
        vigia.Join();
        File.WriteAllText(saida, $"resposta={resposta}\r\naindaExiste={File.Exists(arquivo)}\r\navisos={avisos.Count}\r\n{string.Join("\r\n", avisos)}");
        return 0;
    }

    private delegate bool CadaJanela(IntPtr janela, IntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(CadaJanela cada, IntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr janela, out int pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr janela);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr janela, [System.Runtime.InteropServices.Out] char[] texto, int maximo);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr janela, uint mensagem, nint p1, nint p2);

    private static Proc Achar(int pid) => new Amostrador().Listar().First(p => p.Id == pid);

    private static bool Suspenso(int pid)
    {
        using var processo = Process.GetProcessById(pid);
        return processo.Threads.Cast<ProcessThread>().All(t =>
            t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
    }
}
#endif
