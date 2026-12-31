// Instalador pequeno: baixa sempre a versão mais nova publicada no GitHub.
// Compilado com o csc que já vem no Windows (C# 5), para rodar em PC sem .NET 10.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Instalador do Free North")]
[assembly: AssemblyProduct("Free North")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace FreeNorthInstalador
{
    internal sealed class Versao
    {
        public string Numero;
        public string Endereco;
        public long Tamanho;
        public string Sha256;
    }

    internal sealed class Janela : Form
    {
        private const string Arquivo = "FreeNorth.exe";
        private const string Runtime = "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe";
        private const int LarguraBarra = 280;

        private readonly Label estado = new Label();
        private readonly Panel trilho = new Panel();
        private readonly Panel cheio = new Panel();
        private readonly Button fechar = new Button();

        // Arquivos de Programas: o Free North roda como administrador, então o exe fica protegido.
        private static readonly string Pasta = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FreeNorth");

        public Janela()
        {
            Text = "Instalar Free North";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(360, 380);
            BackColor = Color.FromArgb(11, 17, 37);
            ForeColor = Color.FromArgb(238, 242, 255);
            Font = new Font("Segoe UI", 10f);
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            DoubleBuffered = true;

            var nome = Rotulo("Free North", new Font("Segoe UI Semibold", 20f), 190, 40);
            estado.SetBounds(20, 250, 320, 62);
            estado.TextAlign = ContentAlignment.TopCenter;
            estado.ForeColor = Color.FromArgb(163, 175, 204);

            trilho.SetBounds(40, 325, LarguraBarra, 6);
            trilho.BackColor = Color.FromArgb(40, 50, 80);
            cheio.SetBounds(0, 0, 0, 6);
            cheio.BackColor = Color.FromArgb(91, 140, 255);
            trilho.Controls.Add(cheio);

            fechar.Text = "✕";
            fechar.SetBounds(318, 8, 34, 28);
            fechar.FlatStyle = FlatStyle.Flat;
            fechar.FlatAppearance.BorderSize = 0;
            fechar.TabStop = false;
            fechar.Click += delegate { Close(); };

            Controls.AddRange(new Control[] { nome, estado, trilho, fechar });
        }

        private Label Rotulo(string texto, Font fonte, int topo, int altura)
        {
            var rotulo = new Label();
            rotulo.Text = texto;
            rotulo.Font = fonte;
            rotulo.TextAlign = ContentAlignment.MiddleCenter;
            rotulo.SetBounds(0, topo, ClientSize.Width, altura);
            return rotulo;
        }

        // A logo: triângulo com uma estrela de quatro pontas.
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var escala = DeviceDpi / 96f;
            g.ScaleTransform(escala, escala);
            g.TranslateTransform(120, 55);
            g.ScaleTransform(3f, 3f);
            using (var caneta = new Pen(Color.FromArgb(110, 155, 255), 2.8f))
            {
                caneta.LineJoin = LineJoin.Round;
                g.DrawPolygon(caneta, new[] { new PointF(20, 4), new PointF(37, 34), new PointF(3, 34) });
            }
            using (var estrela = new GraphicsPath())
            {
                estrela.AddBezier(20, 15, 20.8f, 20.7f, 22.3f, 22.3f, 27, 23.5f);
                estrela.AddBezier(27, 23.5f, 22.3f, 24.7f, 20.8f, 26.3f, 20, 31.5f);
                estrela.AddBezier(20, 31.5f, 19.2f, 26.3f, 17.7f, 24.7f, 13, 23.5f);
                estrela.AddBezier(13, 23.5f, 17.7f, 22.3f, 19.2f, 20.7f, 20, 15);
                g.FillPath(Brushes.White, estrela);
            }
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                await Instalar();
            }
            catch (Exception erro)
            {
                Dizer("Não deu para instalar:\n" + erro.Message);
                cheio.Width = 0;
            }
        }

        private void Dizer(string texto) { estado.Text = texto; }

        private async Task Instalar()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Dizer("Procurando a versão mais recente...");
            var versao = await Procurar();

            if (!TemRuntime())
            {
                Dizer("Baixando o .NET 10 da Microsoft...");
                var runtime = Path.Combine(Path.GetTempPath(), "windowsdesktop-runtime-10.exe");
                await Baixar(Runtime, runtime);
                Dizer("Instalando o .NET 10.\nO Windows vai pedir permissão.");
                var codigo = await Rodar(runtime, "/install /quiet /norestart");
                if (codigo != 0 && codigo != 3010) throw new Exception("O .NET 10 não foi instalado.");
            }

            Dizer("Baixando o Free North " + versao.Numero + "...");
            Directory.CreateDirectory(Pasta);
            var destino = Path.Combine(Pasta, Arquivo);
            var novo = destino + ".novo";
            await Baixar(versao.Endereco, novo);
            Conferir(novo, versao);

            Dizer("Instalando...");
            await Task.Run(new Action(FecharSeAberto));
            var antigo = destino + ".antigo";
            if (File.Exists(antigo)) File.Delete(antigo);
            if (File.Exists(destino)) File.Move(destino, antigo);
            File.Move(novo, destino);
            try { if (File.Exists(antigo)) File.Delete(antigo); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            Atalho(Environment.SpecialFolder.DesktopDirectory, destino);
            Atalho(Environment.SpecialFolder.Programs, destino);
            Registrar(destino, versao.Numero);

            Dizer("Pronto! Abrindo o Free North...");
            cheio.Width = trilho.Width;
            Process.Start(destino);
            await Task.Delay(1500);
            Close();
        }

        private static WebClient Cliente()
        {
            var cliente = new WebClient();
            cliente.Headers[HttpRequestHeader.UserAgent] = "FreeNorth-Instalador";
            cliente.Encoding = System.Text.Encoding.UTF8;
            return cliente;
        }

        private static async Task<Versao> Procurar()
        {
            string texto;
            using (var cliente = Cliente())
                texto = await cliente.DownloadStringTaskAsync("https://api.github.com/repos/" + Repo.Nome + "/releases/latest");

            var raiz = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(texto);
            foreach (Dictionary<string, object> item in (object[])raiz["assets"])
            {
                if ((string)item["name"] != Arquivo) continue;
                object digital;
                if (!item.TryGetValue("digest", out digital) || digital == null || !((string)digital).StartsWith("sha256:"))
                    throw new Exception("A versão publicada não tem a impressão digital do arquivo.");
                return new Versao
                {
                    Numero = ((string)raiz["tag_name"]).TrimStart('v', 'V'),
                    Endereco = (string)item["browser_download_url"],
                    Tamanho = Convert.ToInt64(item["size"]),
                    Sha256 = ((string)digital).Substring(7),
                };
            }
            throw new Exception("Nenhuma versão publicada ainda.");
        }

        private async Task Baixar(string endereco, string destino)
        {
            cheio.Width = 0;
            using (var cliente = Cliente())
            {
                cliente.DownloadProgressChanged += delegate(object s, DownloadProgressChangedEventArgs e)
                {
                    cheio.Width = trilho.Width * e.ProgressPercentage / 100;
                };
                await cliente.DownloadFileTaskAsync(new Uri(endereco), destino);
            }
        }

        private static void Conferir(string arquivo, Versao versao)
        {
            string soma;
            using (var sha = SHA256.Create())
            using (var fluxo = File.OpenRead(arquivo))
                soma = BitConverter.ToString(sha.ComputeHash(fluxo)).Replace("-", "");
            if (new FileInfo(arquivo).Length == versao.Tamanho && soma.Equals(versao.Sha256, StringComparison.OrdinalIgnoreCase)) return;
            File.Delete(arquivo);
            throw new Exception("O arquivo baixado não confere com o publicado.");
        }

        private static bool TemRuntime()
        {
            var programas = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pasta = Path.Combine(programas, "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            return Directory.Exists(pasta) && Directory.GetDirectories(pasta, "10.*").Length > 0;
        }

        private static Task<int> Rodar(string programa, string argumentos)
        {
            return Task.Run(delegate
            {
                var inicio = new ProcessStartInfo(programa, argumentos);
                inicio.UseShellExecute = true;
                using (var processo = Process.Start(inicio))
                {
                    processo.WaitForExit();
                    return processo.ExitCode;
                }
            });
        }

        // Pede para o Free North aberto fechar antes de trocar o arquivo.
        private static void FecharSeAberto()
        {
            EventWaitHandle sair;
            if (!EventWaitHandle.TryOpenExisting("FreeNorth.Sair", out sair)) return;
            sair.Set();
            sair.Dispose();
            foreach (var processo in Process.GetProcessesByName("FreeNorth")) processo.WaitForExit(8000);
        }

        private static void Atalho(Environment.SpecialFolder onde, string destino)
        {
            var tipo = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(tipo);
            dynamic atalho = shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(onde), "Free North.lnk"));
            atalho.TargetPath = destino;
            atalho.WorkingDirectory = Pasta;
            atalho.Description = "Otimizador de jogos";
            atalho.Save();
        }

        private static void Registrar(string destino, string versao)
        {
            const string lista = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FreeNorth";
            Registry.CurrentUser.DeleteSubKeyTree(lista, false);       // a entrada das versões antigas
            using (var chave = Registry.LocalMachine.CreateSubKey(lista))
            {
                chave.SetValue("DisplayName", "Free North");
                chave.SetValue("DisplayVersion", versao);
                chave.SetValue("Publisher", Repo.Nome.Split('/')[0]);
                chave.SetValue("DisplayIcon", destino);
                chave.SetValue("InstallLocation", Pasta);
                chave.SetValue("UninstallString", "\"" + destino + "\" --desinstalar");
                chave.SetValue("EstimatedSize", (int)(new FileInfo(destino).Length / 1024), RegistryValueKind.DWord);
                chave.SetValue("NoModify", 1, RegistryValueKind.DWord);
                chave.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.Run(new Janela());
        }
    }
}
