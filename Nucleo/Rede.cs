using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

// Por qual placa o PC sai para a internet, e quem é o roteador do outro lado.
public sealed record Conexao(NetworkInterface Placa, IPAddress Local, IPAddress Roteador, string Mac)
{
    public bool SemFio => Placa.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;

    public string Resumo
    {
        get
        {
            var velocidade = Placa.Speed >= 1_000_000_000 ? $"{Placa.Speed / 1e9:0.#} Gbps"
                : Placa.Speed > 0 ? $"{Placa.Speed / 1e6:0} Mbps" : "";
            return (SemFio ? "Wi-Fi" : T("Cabo")) + (velocidade.Length > 0 ? " · " + velocidade : "");
        }
    }
}

// Uma resposta do roteador sobre si mesmo. Texto junta tudo o que ele disse, para o catálogo reconhecer.
public sealed record Pista(string Origem, string Nome, string Texto);

// Tudo aqui fala só com o roteador, dentro da rede de casa, sem senha.
public static class Rede
{
    public static Conexao? Atual()
    {
        try
        {
            var opcoes = NetworkInterface.GetAllNetworkInterfaces()
                .Where(p => p.OperationalStatus == OperationalStatus.Up
                    && p.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Select(p =>
                {
                    var dados = p.GetIPProperties();
                    return (Placa: p,
                        Roteador: dados.GatewayAddresses.Select(g => g.Address)
                            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any)),
                        Local: dados.UnicastAddresses.Select(u => u.Address)
                            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork));
                })
                .Where(o => o.Roteador is not null && o.Local is not null)
                .ToList();
            if (opcoes.Count == 0) return null;

            // com VPN ligada, o roteador continua sendo o da placa de verdade
            var melhor = GetBestInterface(Numero(IPAddress.Parse("1.1.1.1")), out var indice) == 0 ? (int)indice : -1;
            var escolhida = opcoes.OrderBy(o => Virtual(o.Placa))
                .ThenByDescending(o => o.Placa.GetIPProperties().GetIPv4Properties().Index == melhor)
                .First();

            var mac = new byte[6];
            var tamanho = mac.Length;
            var temMac = SendARP(Numero(escolhida.Roteador!), 0, mac, ref tamanho) == 0;
            return new Conexao(escolhida.Placa, escolhida.Local!, escolhida.Roteador!,
                temMac ? string.Join(":", mac.Take(tamanho).Select(b => b.ToString("X2"))) : "");
        }
        catch (Exception e) when (e is NetworkInformationException or SocketException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool Virtual(NetworkInterface placa) => Regex.IsMatch(placa.Description + " " + placa.Name,
        "virtual|vpn|tap-|tunnel|wireguard|hyper-v|vmware|zerotier|tailscale|radmin|hamachi", RegexOptions.IgnoreCase);

    // Pergunta de três jeitos ao mesmo tempo; a ordem da lista é da resposta mais exata para a menos.
    public static async Task<List<Pista>> Perguntar(Conexao conexao, CancellationToken cancelar)
    {
        var respostas = await Task.WhenAll(
            Tentar(() => PeloHuawei(conexao, cancelar)),
            Tentar(() => PeloUPnP(conexao, cancelar)),
            Tentar(() => PelaPagina(conexao, cancelar)));
        return respostas.OfType<Pista>().ToList();
    }

    private static async Task<Pista?> Tentar(Func<Task<Pista?>> pergunta)
    {
        try { return await Task.Run(pergunta); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or SocketException
            or IOException or XmlException or InvalidOperationException or UriFormatException) { return null; }
    }

    private static HttpClient Local() => new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1.5),
    })
    { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 512 * 1024 };

    // Os roteadores Huawei contam o próprio nome numa página aberta.
    private static async Task<Pista?> PeloHuawei(Conexao conexao, CancellationToken cancelar)
    {
        using var http = Local();
        var texto = await http.GetStringAsync($"http://{conexao.Roteador}/api/system/deviceinfo", cancelar);
        var nome = Regex.Match(texto, "\"FriendlyName\"\\s*:\\s*\"([^\"<>]{1,60})\"").Groups[1].Value.Trim();
        return nome.Length == 0 ? null : new Pista("o próprio roteador", nome, "HUAWEI " + nome);
    }

    // UPnP: a maioria dos roteadores de casa responde com fabricante e modelo.
    private static async Task<Pista?> PeloUPnP(Conexao conexao, CancellationToken cancelar)
    {
        using var udp = new UdpClient(new IPEndPoint(conexao.Local, 0));
        var todos = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        foreach (var tipo in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
                     "urn:schemas-upnp-org:device:InternetGatewayDevice:2", "upnp:rootdevice" })
        {
            var pedido = Encoding.ASCII.GetBytes(
                $"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {tipo}\r\n\r\n");
            await udp.SendAsync(pedido, todos, cancelar);
        }

        var enderecos = new HashSet<string>();
        using (var prazo = CancellationTokenSource.CreateLinkedTokenSource(cancelar))
        {
            prazo.CancelAfter(2200);
            try
            {
                while (enderecos.Count < 4)
                {
                    var resposta = await udp.ReceiveAsync(prazo.Token);
                    // só vale o que vier do roteador e apontar para ele mesmo
                    if (!resposta.RemoteEndPoint.Address.Equals(conexao.Roteador)) continue;
                    var onde = Regex.Match(Encoding.ASCII.GetString(resposta.Buffer), @"(?im)^LOCATION:\s*(\S+)").Groups[1].Value;
                    if (Uri.TryCreate(onde, UriKind.Absolute, out var uri) && uri.Scheme == "http" && uri.Host == conexao.Roteador.ToString())
                        enderecos.Add(uri.ToString());
                }
            }
            catch (OperationCanceledException) when (!cancelar.IsCancellationRequested) { }
        }

        using var http = Local();
        foreach (var endereco in enderecos)
        {
            var xml = await http.GetStringAsync(endereco, cancelar);
            using var leitor = XmlReader.Create(new StringReader(xml),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var aparelho = XDocument.Load(leitor).Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
            if (aparelho is null) continue;

            string Campo(string nome) => aparelho.Elements().FirstOrDefault(e => e.Name.LocalName == nome)?.Value.Trim() ?? "";
            var (fabricante, modelo, numero, apelido) = (Campo("manufacturer"), Campo("modelName"), Campo("modelNumber"), Campo("friendlyName"));
            var tudo = $"{fabricante} {modelo} {numero} {apelido}".Trim();
            if (tudo.Length == 0) continue;
            var generico = modelo.Length == 0 || Regex.IsMatch(modelo, "^(igd|router|gateway|wandevice|internet gateway.*)$", RegexOptions.IgnoreCase);
            return new Pista("UPnP", Curto(generico ? apelido : modelo), tudo);
        }
        return null;
    }

    // A página de entrada costuma trazer o modelo no título ou no pedido de senha (que não é respondido).
    private static async Task<Pista?> PelaPagina(Conexao conexao, CancellationToken cancelar)
    {
        using var http = Local();
        var endereco = new Uri($"http://{conexao.Roteador}/");
        var resposta = await http.GetAsync(endereco, cancelar);
        if ((int)resposta.StatusCode is >= 300 and < 400 && resposta.Headers.Location is { } para)
        {
            var destino = new Uri(endereco, para);
            if (destino.Scheme == "http" && destino.Host == endereco.Host)
            {
                resposta.Dispose();
                resposta = await http.GetAsync(destino, cancelar);
            }
        }

        using (resposta)
        {
            var pagina = await resposta.Content.ReadAsStringAsync(cancelar);
            var titulo = Regex.Match(pagina, @"<title[^>]*>([^<]{1,90})</title>", RegexOptions.IgnoreCase).Groups[1].Value.Trim();
            titulo = WebUtility.HtmlDecode(titulo);
            if (Regex.IsMatch(titulo, "^(success|login|log in|index|document|router|home|redirect|untitled|web ?(ui|server)?|\\d{3}.*)$", RegexOptions.IgnoreCase))
                titulo = "";
            var aviso = Regex.Match(resposta.Headers.WwwAuthenticate.ToString(), "realm=\"([^\"]{1,90})\"").Groups[1].Value;
            var servidor = resposta.Headers.Server.ToString();
            var texto = $"{titulo} {aviso} {servidor}".Trim();
            return texto.Length == 0 ? null : new Pista("a página do roteador", Curto(aviso.Length > 0 ? aviso : titulo), texto);
        }
    }

    private static string Curto(string nome) => nome.Length > 48 ? nome[..48] : nome;

    private static uint Numero(IPAddress endereco) => BitConverter.ToUInt32(endereco.GetAddressBytes(), 0);

    [DllImport("iphlpapi.dll")]
    private static extern int GetBestInterface(uint destino, out uint indice);

    [DllImport("iphlpapi.dll")]
    private static extern int SendARP(uint destino, uint origem, byte[] mac, ref int tamanho);
}
