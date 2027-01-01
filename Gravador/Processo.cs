using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using FreeNorth.Nucleo;
using Vortice.MediaFoundation;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

// O gravador roda num processo separado (o mesmo .exe com --gravador): se algo der errado na placa
// de vídeo, o programa continua aberto, e a memória que ele gasta aparece sozinha.
// Os pedidos chegam pela entrada e as respostas saem pela saída, uma linha de JSON cada.
public static class ProcessoGravador
{
    public static int Rodar()
    {
        var codigo = 0;
#if AUTOTESTE
        // nos testes o gravador de verdade não olha a tela nem o teclado de ninguém
        if (Environment.GetEnvironmentVariable("FN_TELA_DE_TESTE") == "1") TesteDoTeclado.Inventar();
#endif
        // linha nova = apartamento livre (MTA), que é o que o áudio e o vídeo do Windows pedem
        var linha = new Thread(() => codigo = Trabalhar());
        linha.Start();
        linha.Join();
        return codigo;
    }

    private static int Trabalhar()
    {
        var trava = new object();
        var saida = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Responder(Resposta resposta)
        {
            lock (trava)
            {
                try { saida.WriteLine(JsonSerializer.Serialize(resposta)); }
                catch (IOException) { }      // o programa principal já fechou
            }
        }

        Sessao? sessao = null;
        try
        {
            // acima do normal para a gravação não engasgar quando o jogo puxa tudo
            using (var eu = Process.GetCurrentProcess()) eu.PriorityClass = ProcessPriorityClass.AboveNormal;
            MediaFactory.MFStartup(false).CheckError();

            using var entrada = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            while (entrada.ReadLine() is { } texto)
            {
                if (texto.Length == 0) continue;
                var pedido = JsonSerializer.Deserialize<Pedido>(texto)!;
                if (pedido.Tipo == "sair") break;
                Idioma.Atual = pedido.Lingua;
                switch (pedido.Tipo)
                {
                    case "ligar":
                        sessao?.Dispose();
                        sessao = null;
                        try { sessao = new Sessao(pedido, Responder); }
                        catch (Exception e)
                        {
                            Registro.Anotar("Ligar o gravador: " + e);
                            Responder(new Resposta { Tipo = "falha", Texto = T("Não consegui ligar o gravador: ") + e.Message });
                        }
                        break;
                    case "gravar": sessao?.Iniciar(pedido.Jogo); break;
                    case "parar": sessao?.Parar(); break;
                    case "clipe": sessao?.SalvarClipe(pedido.Opcoes.MinutosDoClipe, pedido.Jogo); break;
                    case "alvo": sessao?.MudarAlvo(pedido.Janela, pedido.PidJogo, pedido.Jogo); break;
                    case "mudo": sessao?.MudarMicrofone(pedido.Mudo); break;
                    case "sons": sessao?.MudarMudos(pedido.Opcoes.ProgramasMudos); break;
                    case "teclado": sessao?.MudarTeclado(pedido.Opcoes.Teclado); break;
                }
            }
            sessao?.Dispose();
            return 0;
        }
        catch (Exception e)
        {
            Registro.Anotar("Gravador: " + e);
            Responder(new Resposta { Tipo = "falha", Texto = T("O gravador parou: ") + e.Message });
            sessao?.Dispose();
            return 1;
        }
    }
}
