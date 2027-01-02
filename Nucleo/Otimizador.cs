using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

public enum Peso { Ajustar, Conferir, Bom }

// Um conselho: o que foi visto, por que importa e onde costuma ficar no roteador.
public sealed record Conselho(Peso Peso, string Titulo, string Porque, string? Onde = null);

public sealed record SinalWifi(int Canal, int Sinal, string Padrao);

public sealed record TempoDeDns(string Nome, string Primario, string Secundario, double Ms);

public sealed class DnsAnterior
{
    public string Placa { get; set; } = "";
    public string Fixo { get; set; } = "";     // vazio = vinha do roteador
}

// Mede o que atrapalha jogo na rede da casa e monta a configuração recomendada.
// O roteador só pode ser mudado pela página dele, com a senha dele; aqui nada disso é pedido.
public static class Otimizador
{
    private static readonly string[] Nomes = { "www.roblox.com", "riotgames.com", "store.steampowered.com", "discord.com", "www.google.com" };

    private static readonly (string Nome, string Primario, string Secundario)[] Publicos =
    {
        ("Cloudflare", "1.1.1.1", "1.0.0.1"), ("Google", "8.8.8.8", "8.8.4.4"), ("Quad9", "9.9.9.9", "149.112.112.112"),
    };

    // nos testes os comandos só são anotados, nada muda no Windows
    internal static Action<string, string>? Simular = null;

    // ---- Wi-Fi ----

    public static SinalWifi? Wifi()
    {
        try
        {
            using var processo = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            })!;
            var saida = processo.StandardOutput.ReadToEnd();
            processo.WaitForExit(3000);
            return LerWifi(saida);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    // O netsh escreve no idioma do Windows (Channel, Canal, Kanal...). O sinal é a única linha em %.
    internal static SinalWifi? LerWifi(string saida)
    {
        var canal = Regex.Match(saida, @"(?m)^\s*(?:Channel|[CK]ana\w*)\s*:\s*(\d+)");
        var sinal = Regex.Match(saida, @"(?m)^[^:\r\n]+:\s*(\d+)\s*%");
        if (!canal.Success || !sinal.Success) return null;
        return new SinalWifi(int.Parse(canal.Groups[1].Value), int.Parse(sinal.Groups[1].Value),
            Regex.Match(saida, @"802\.11\w+").Value);
    }

    // ---- DNS ----

    public static async Task<List<TempoDeDns>> CompararDns(Conexao conexao, CancellationToken cancelar)
    {
        var lista = new List<(string Nome, string Primario, string Secundario)>();
        var atual = conexao.Placa.GetIPProperties().DnsAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        if (atual is not null && Publicos.All(p => p.Primario != atual.ToString())) lista.Add((atual.ToString() == conexao.Roteador.ToString() ? T("O do roteador") : T("O atual"), atual.ToString(), ""));
        lista.AddRange(Publicos);
        var tempos = await Task.WhenAll(lista.Select(async s =>
            new TempoDeDns(s.Nome, s.Primario, s.Secundario, await MedirDns(IPAddress.Parse(s.Primario), cancelar))));
        return tempos.ToList();
    }

    // o endereço de DNS em uso, para saber qual linha da comparação é a atual
    public static string DnsEmUso(Conexao conexao) =>
        conexao.Placa.GetIPProperties().DnsAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString() ?? "";

    private static async Task<double> MedirDns(IPAddress servidor, CancellationToken cancelar)
    {
        var tempos = new List<double>();
        foreach (var nome in Nomes.Concat(Nomes))
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            using var prazo = CancellationTokenSource.CreateLinkedTokenSource(cancelar);
            prazo.CancelAfter(1000);
            var numero = (ushort)Random.Shared.Next(1, 65535);
            var relogio = Stopwatch.StartNew();
            try
            {
                await udp.SendAsync(Pergunta(numero, nome), new IPEndPoint(servidor, 53), prazo.Token);
                while (true)
                {
                    var resposta = await udp.ReceiveAsync(prazo.Token);
                    if (resposta.Buffer.Length > 12 && resposta.Buffer[0] == numero >> 8 && resposta.Buffer[1] == (byte)numero) break;
                }
                tempos.Add(relogio.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException) when (!cancelar.IsCancellationRequested) { }
            catch (SocketException) { }
        }
        if (tempos.Count < 6) return double.NaN;
        tempos.Sort();
        return tempos[tempos.Count / 2];
    }

    // uma consulta DNS simples: "qual o endereço deste nome?"
    private static byte[] Pergunta(ushort numero, string nome)
    {
        var bytes = new List<byte> { (byte)(numero >> 8), (byte)numero, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var parte in nome.Split('.'))
        {
            bytes.Add((byte)parte.Length);
            bytes.AddRange(Encoding.ASCII.GetBytes(parte));
        }
        bytes.AddRange(new byte[] { 0, 0, 1, 0, 1 });
        return bytes.ToArray();
    }

    public static bool UsarDns(Conexao conexao, string primario, string secundario, Config config)
    {
        var placa = conexao.Placa.Name;
        if (placa.Contains('"') || !IPAddress.TryParse(primario, out _)) return false;
        if (config.DnsAntes is null || config.DnsAntes.Placa != conexao.Placa.Id)
            config.DnsAntes = new DnsAnterior { Placa = conexao.Placa.Id, Fixo = DnsFixo(conexao.Placa.Id) };
        var certo = Netsh($"interface ipv4 set dnsservers name=\"{placa}\" static {primario} primary validate=no");
        if (certo && IPAddress.TryParse(secundario, out _))
            Netsh($"interface ipv4 add dnsservers name=\"{placa}\" {secundario} index=2 validate=no");
        Executar("ipconfig", "/flushdns");
        config.Salvar();
        return certo;
    }

    public static bool VoltarDns(Config config)
    {
        if (config.DnsAntes is not { } antes) return false;
        var placa = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(p => p.Id == antes.Placa);
        if (placa is null || placa.Name.Contains('"')) return false;
        var fixos = antes.Fixo.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(a => IPAddress.TryParse(a, out _)).ToArray();
        var certo = fixos.Length == 0
            ? Netsh($"interface ipv4 set dnsservers name=\"{placa.Name}\" source=dhcp")
            : Netsh($"interface ipv4 set dnsservers name=\"{placa.Name}\" static {fixos[0]} primary validate=no");
        for (var i = 1; certo && i < fixos.Length; i++)
            Netsh($"interface ipv4 add dnsservers name=\"{placa.Name}\" {fixos[i]} index={i + 1} validate=no");
        Executar("ipconfig", "/flushdns");
        if (certo) config.DnsAntes = null;
        config.Salvar();
        return certo;
    }

    private static string DnsFixo(string placa)
    {
        using var chave = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{placa}");
        return chave?.GetValue("NameServer") as string ?? "";
    }

    private static bool Netsh(string argumentos) => Executar("netsh", argumentos);

    private static bool Executar(string programa, string argumentos)
    {
        if (Simular is not null)
        {
            Simular(programa, argumentos);
            return true;
        }
        try
        {
            using var processo = Process.Start(new ProcessStartInfo(programa, argumentos) { CreateNoWindow = true, UseShellExecute = false })!;
            return processo.WaitForExit(8000) && processo.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    // ---- conselhos ----

    // marca: a do roteador reconhecido; upnp: ele respondeu à procura UPnP
    public static List<Conselho> Aconselhar(Conexao conexao, SinalWifi? wifi, ResultadoDeInternet? internet, double pingRoteador,
        bool upnp, string marca)
    {
        var lista = new List<Conselho>();
        var menus = Menus(marca);

        if (!conexao.SemFio)
            lista.Add(new(Peso.Bom, T("PC ligado por cabo"), T("É o melhor para jogar: sem interferência e com o ping mais estável.")));
        else
        {
            lista.Add(new(Peso.Ajustar, T("Use um cabo de rede no PC"), T("No Wi-Fi o ping oscila. O cabo é a mudança que mais ajuda.")));
            if (wifi is { Canal: <= 14 })
                lista.Add(new(Peso.Ajustar, F($"Você está no Wi-Fi de 2,4 GHz (canal {wifi.Canal})"),
                    wifi.Canal is 1 or 6 or 11 ? T("Conecte na rede de 5 GHz, que sofre bem menos interferência.")
                        : T("Conecte na rede de 5 GHz. Se ficar no 2,4 GHz, use o canal 1, 6 ou 11."), menus.Wifi));
            else if (wifi is not null)
                lista.Add(new(Peso.Bom, F($"Wi-Fi de 5 GHz (canal {wifi.Canal})"), T("É a faixa certa para jogar.")));
            if (wifi is { Sinal: < 60 })
                lista.Add(new(Peso.Ajustar, F($"Sinal fraco ({wifi.Sinal}%)"), T("Deixe o roteador alto, em lugar aberto e mais perto do PC.")));
        }

        if (!conexao.SemFio && pingRoteador > 3)
            lista.Add(new(Peso.Ajustar, F($"O roteador demora {pingRoteador:0} ms para responder"),
                T("Por cabo o normal é menos de 1 ms. Troque o cabo ou a porta do roteador e reinicie o aparelho.")));

        if (internet is { Perda: >= 10 })
            lista.Add(new(Peso.Ajustar, F($"Perda de pacotes: {internet.Perda:0}%"),
                T("Causa travadas e teleporte. Confira os cabos e, se continuar, chame a operadora.")));

        var ocupado = internet is null ? double.NaN : Math.Max(Ou(internet.PingDescendo, 0), Ou(internet.PingSubindo, 0));
        if (internet is not null && ocupado > 0)
        {
            var subiu = Math.Max(0, ocupado - internet.Ping);
            if (subiu >= 40)
                lista.Add(new(Peso.Ajustar, F($"O ping sobe {subiu:0} ms quando a internet está ocupada"),
                    F($"Ligue o controle de banda (QoS) com limite de uns 90% do que o teste mediu: {internet.Download * 0.9:0} Mbps para baixar e {internet.Upload * 0.9:0} Mbps para enviar. Dê prioridade ao seu PC."),
                    menus.Qos));
            else
                lista.Add(new(Peso.Bom, F($"O ping aguenta a internet ocupada (sobe {subiu:0} ms)"),
                    T("Download de outra pessoa da casa quase não atrapalha o seu jogo. Não precisa de QoS.")));
        }

        if (!upnp)
            lista.Add(new(Peso.Conferir, T("Ligue o UPnP se o jogo mostrar NAT restrito"),
                T("O roteador não respondeu à procura por UPnP. Ele ajuda voz e partidas entre jogadores; desligado é um pouco mais seguro."), menus.Upnp));

        lista.Add(new(Peso.Conferir, T("5 GHz com largura de 80 MHz"), T("Para o Wi-Fi do celular e do console. Se a rede ficar instável, volte para 40 MHz."), menus.Wifi));
        lista.Add(new(Peso.Conferir, T("Segurança WPA2 ou WPA3"), T("WEP e TKIP seguram o Wi-Fi em 54 Mbps."), menus.Wifi));
        lista.Add(new(Peso.Conferir, T("TWT desligado, se a opção existir"), T("É uma economia de energia do Wi-Fi 6 que pode aumentar o ping."), menus.Wifi));
        lista.Add(new(Peso.Conferir, T("Firmware atualizado"), T("Atualizações do roteador corrigem quedas e lentidão."), menus.Atualizar));

        return lista.OrderBy(c => c.Peso).ToList();
    }

    private static double Ou(double v, double senao) => double.IsNaN(v) ? senao : v;

    // onde cada ajuste costuma ficar na página do roteador; muda um pouco entre versões
    private static (string Wifi, string Qos, string Upnp, string Atualizar) Menus(string marca) => marca switch
    {
        "Huawei" => (T("Mais funções > Configurações de Wi-Fi > Avançadas"), T("Mais funções > Gerenciamento de largura de banda"),
            T("Mais funções > Configurações de rede > UPnP"), T("Mais funções > Manutenção > Atualização")),
        "TP-Link" or "Mercusys" => (T("Avançado > Sem fio"), T("Avançado > QoS ou Controle de banda"),
            T("Avançado > Encaminhamento NAT > UPnP"), T("Avançado > Ferramentas do sistema > Atualização de firmware")),
        "Intelbras" => (T("Wi-Fi > Configurações"), T("Avançado > Controle de banda ou QoS"), T("Avançado > UPnP"), T("Sistema > Atualização")),
        _ => (T("menu Wi-Fi ou Sem fio"), T("menu QoS ou Controle de banda"), T("menu Avançado > UPnP"), T("menu Sistema ou Manutenção")),
    };
}
