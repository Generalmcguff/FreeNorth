using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace FreeNorth.Nucleo;

public sealed record Congelado(int Pid, long Criado, string Nome);
public sealed record Rebaixado(int Pid, long Criado, uint Prioridade);

public sealed class EstadoTemporario
{
    public List<Congelado> Congelados { get; set; } = new();
    public List<Rebaixado> Rebaixados { get; set; } = new();
    public string? PlanoAnterior { get; set; }
    public List<string> ServicosParados { get; set; } = new();     // serviços do Windows parados pelo Focus
    public List<string> MicrofonesMutados { get; set; } = new();   // só os que o Free North mutou
}

// Tudo que é temporário passa por aqui e fica anotado em disco antes de ser feito,
// para poder ser desfeito mesmo depois de uma queda.
public static class Reversivel
{
    private const string Arquivo = "estado.json";
    private const uint Normal = 0x20, AcimaDoNormal = 0x8000, Alta = 0x80, AbaixoDoNormal = 0x4000;

    private static readonly object Trava = new();
    private static EstadoTemporario? estado;

    private static EstadoTemporario Estado => estado ??= Config.Ler<EstadoTemporario>(Arquivo);
    private static void Gravar() => Config.Gravar(Arquivo, Estado);

    public static int QuantosCongelados { get { lock (Trava) return Estado.Congelados.Count; } }
    public static int QuantosRebaixados { get { lock (Trava) return Estado.Rebaixados.Count; } }
    public static bool EstaCongelado(int pid) { lock (Trava) return Estado.Congelados.Any(c => c.Pid == pid); }

    // Só devolve a alça se o PID ainda for o mesmo processo (o Windows reaproveita números).
    private static IntPtr Abrir(int pid, long criado, uint acesso)
    {
        var alca = Nativo.OpenProcess(acesso | Nativo.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (alca == IntPtr.Zero) return alca;
        if (Nativo.GetProcessTimes(alca, out var real, out _, out _, out _) && real == criado) return alca;
        Nativo.CloseHandle(alca);
        return IntPtr.Zero;
    }

    // Um programa foi deixado aberto porque, parado, atrasava o teclado ou o mouse do PC.
    public static event Action<string>? PrendeuEntrada;

    public static int Congelar(IEnumerable<Proc> alvos)
    {
        var culpados = new List<string>();
        var feitos = Suspender(alvos, culpados);
        foreach (var nome in culpados) PrendeuEntrada?.Invoke(nome);     // fora da trava
        return feitos;
    }

    private static int Suspender(IEnumerable<Proc> alvos, List<string> culpados)
    {
        lock (Trava)
        {
            var ja = Estado.Congelados.Select(c => (c.Pid, c.Criado)).ToHashSet();
            var novos = alvos.Where(a => a.Criado != 0 && !ja.Contains((a.Id, a.Criado))).ToList();
            if (novos.Count == 0) return 0;

            Guardiao.Garantir();
            Estado.Congelados.AddRange(novos.Select(a => new Congelado(a.Id, a.Criado, a.Nome)));
            Gravar();

            // um programa de cada vez (todos os processos dele), conferindo o teclado depois de cada um
            var conferir = !SondaDeEntrada.Presa();     // já lento antes de mexer: não dá para saber de quem é a culpa
            var enganos = 0;
            var feitos = 0;
            foreach (var programa in novos.GroupBy(a => a.Nome, StringComparer.OrdinalIgnoreCase))
            {
                var parados = new List<Proc>();
                foreach (var alvo in programa)
                {
                    var alca = Abrir(alvo.Id, alvo.Criado, Nativo.PROCESS_SUSPEND_RESUME);
                    if (alca != IntPtr.Zero && Nativo.NtSuspendProcess(alca) == 0) parados.Add(alvo);
                    else Estado.Congelados.RemoveAll(c => c.Pid == alvo.Id && c.Criado == alvo.Criado);
                    if (alca != IntPtr.Zero) Nativo.CloseHandle(alca);
                }
                if (!conferir || parados.Count == 0 || !SondaDeEntrada.Presa())
                {
                    feitos += parados.Count;
                    continue;
                }
                foreach (var alvo in parados)
                {
                    var alca = Abrir(alvo.Id, alvo.Criado, Nativo.PROCESS_SUSPEND_RESUME);
                    if (alca != IntPtr.Zero)
                    {
                        Nativo.NtResumeProcess(alca);
                        Nativo.CloseHandle(alca);
                    }
                    Estado.Congelados.RemoveAll(c => c.Pid == alvo.Id && c.Criado == alvo.Criado);
                }
                if (!SondaDeEntrada.Presa()) culpados.Add(programa.Key);     // soltou e voltou ao normal: era ele
                else if (++enganos >= 2) conferir = false;                    // o PC está lento por outro motivo
            }
            Gravar();
            return feitos;
        }
    }

    // Tira da RAM os apps que estão parados. Devolve quantos GB a mais ficaram livres.
    public static double LiberarMemoria()
    {
        List<Congelado> parados;
        lock (Trava) parados = Estado.Congelados.ToList();
        if (parados.Count == 0) return 0;

        var antes = MedidorSistema.Memoria().Usada;
        foreach (var c in parados)
        {
            var alca = Abrir(c.Pid, c.Criado, Paginacao.PROCESS_SET_QUOTA);
            if (alca == IntPtr.Zero) continue;
            Paginacao.Aparar(alca);
            Nativo.CloseHandle(alca);
        }
        Paginacao.GravarAlteradas();
        Thread.Sleep(1500);      // o Windows termina de gravar antes de medir
        return Math.Max(0, antes - MedidorSistema.Memoria().Usada);
    }

    // Modo economia: o app continua funcionando, mas fica atrás do jogo na fila do processador.
    public static int Rebaixar(IEnumerable<Proc> alvos)
    {
        lock (Trava)
        {
            var ja = Estado.Rebaixados.Select(c => (c.Pid, c.Criado)).ToHashSet();
            var feitos = 0;
            foreach (var alvo in alvos.Where(a => a.Criado != 0 && !ja.Contains((a.Id, a.Criado))))
            {
                var alca = Abrir(alvo.Id, alvo.Criado, Nativo.PROCESS_SET_INFORMATION);
                if (alca == IntPtr.Zero) continue;
                var antes = Nativo.GetPriorityClass(alca);
                if (antes is Normal or AcimaDoNormal or Alta)
                {
                    Guardiao.Garantir();
                    Estado.Rebaixados.Add(new Rebaixado(alvo.Id, alvo.Criado, antes));
                    Gravar();
                    Nativo.SetPriorityClass(alca, AbaixoDoNormal);
                    Economia(alca, true);
                    feitos++;
                }
                Nativo.CloseHandle(alca);
            }
            return feitos;
        }
    }

    private static void Economia(IntPtr alca, bool ligar)
    {
        var info = new Nativo.PowerThrottling { Version = 1, ControlMask = ligar ? 1u : 0u, StateMask = ligar ? 1u : 0u };
        Nativo.SetProcessInformation(alca, 4 /* ProcessPowerThrottling */, ref info, Marshal.SizeOf<Nativo.PowerThrottling>());
    }

    public static void Descongelar()
    {
        lock (Trava)
        {
            if (Estado.Congelados.Count == 0 && Estado.Rebaixados.Count == 0) return;
            foreach (var c in Estado.Congelados)
            {
                var alca = Abrir(c.Pid, c.Criado, Nativo.PROCESS_SUSPEND_RESUME);
                if (alca == IntPtr.Zero) continue;
                Nativo.NtResumeProcess(alca);
                Nativo.CloseHandle(alca);
            }
            foreach (var r in Estado.Rebaixados)
            {
                var alca = Abrir(r.Pid, r.Criado, Nativo.PROCESS_SET_INFORMATION);
                if (alca == IntPtr.Zero) continue;
                Nativo.SetPriorityClass(alca, r.Prioridade);
                Economia(alca, false);
                Nativo.CloseHandle(alca);
            }
            Estado.Congelados.Clear();
            Estado.Rebaixados.Clear();
            Gravar();
        }
    }

    private static int vezServicos;     // uma pausa nova cancela as tentativas de religar que ficaram pendentes

    public static bool ServicosPendentes { get { lock (Trava) return Estado.ServicosParados.Count > 0; } }

    // Anota antes de parar: se o programa cair, o guardião religa.
    public static int PararServicos(IEnumerable<string> nomes)
    {
        lock (Trava)
        {
            vezServicos++;
            var feitos = 0;
            foreach (var nome in nomes)
            {
                if (Estado.ServicosParados.Contains(nome) || !Servicos.Rodando(nome)) continue;
                Guardiao.Garantir();
                Estado.ServicosParados.Add(nome);
                Gravar();
                if (Servicos.Parar(nome)) feitos++;
                else Estado.ServicosParados.Remove(nome);
            }
            Gravar();
            return feitos;
        }
    }

    public static void RestaurarServicos(int tentativas = 6)
    {
        lock (Trava)
        {
            if (Estado.ServicosParados.Count == 0) return;
            // um serviço que ainda está parando não religa na hora: tenta de novo logo, e o que sobrar fica anotado
            Estado.ServicosParados.RemoveAll(nome => Servicos.Iniciar(nome) || Servicos.Ligado(nome));
            Gravar();
            if (Estado.ServicosParados.Count == 0 || tentativas == 0) return;
            var vez = vezServicos;
            System.Threading.Tasks.Task.Delay(5000).ContinueWith(_ =>
            {
                lock (Trava)
                    if (vez == vezServicos) RestaurarServicos(tentativas - 1);
            });
        }
    }

    // Muta no Windows e anota, para o microfone não ficar mudo se o programa cair.
    // Fica fora do RestaurarTudo: soltar os apps congelados não deve abrir o microfone de ninguém.
    public static bool MutarMicrofone(IEnumerable<string> ids)
    {
        lock (Trava)
        {
            var feito = false;
            foreach (var id in ids)
            {
                if (Gravacao.AudioWindows.EstaMudo(id) != false) continue;     // já estava mudo: não é nosso para abrir depois
                Guardiao.Garantir();
                Estado.MicrofonesMutados.Add(id);
                Gravar();
                if (Gravacao.AudioWindows.Mutar(id, true)) feito = true;
            }
            return feito;
        }
    }

    public static void SoltarMicrofone()
    {
        lock (Trava)
        {
            if (Estado.MicrofonesMutados.Count == 0) return;
            foreach (var id in Estado.MicrofonesMutados) Gravacao.AudioWindows.Mutar(id, false);
            Estado.MicrofonesMutados.Clear();
            Gravar();
        }
    }

    public static bool PlanoAlto()
    {
        lock (Trava)
        {
            if (!Energia.Ativo(out var atual)) return false;
            if (atual == Energia.AltoDesempenho) return true;
            Guardiao.Garantir();
            Estado.PlanoAnterior ??= atual.ToString();
            Gravar();
            if (Energia.Ativar(Energia.AltoDesempenho)) return true;
            Estado.PlanoAnterior = null;
            Gravar();
            return false;
        }
    }

    public static void RestaurarPlano()
    {
        lock (Trava)
        {
            if (Estado.PlanoAnterior is null) return;
            if (Guid.TryParse(Estado.PlanoAnterior, out var plano)) Energia.Ativar(plano);
            Estado.PlanoAnterior = null;
            Gravar();
        }
    }

    // Solta os apps primeiro: mudar o plano com apps parados pode deixar avisos presos.
    public static void RestaurarTudo()
    {
        Descongelar();
        RestaurarServicos();
        RestaurarPlano();
    }
}

public static class Guardiao
{
    private static Process? filho;

    public static void Garantir()
    {
        if (filho is { HasExited: false }) return;
        var inicio = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        inicio.ArgumentList.Add("--guardiao");
        inicio.ArgumentList.Add(Environment.ProcessId.ToString());
        inicio.ArgumentList.Add("--dados");
        inicio.ArgumentList.Add(Config.Pasta);
        filho = Process.Start(inicio);
    }

    public static void Vigiar(int pai)
    {
        try
        {
            using var processo = Process.GetProcessById(pai);
            processo.WaitForExit();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            // o pai já tinha saído
        }
        Reversivel.RestaurarTudo();
        Reversivel.SoltarMicrofone();
        MedidorFps.PararSessaoAntiga();
        // o guardião sai em seguida, então ele mesmo insiste nos serviços
        for (var i = 0; i < 6 && Reversivel.ServicosPendentes; i++)
        {
            System.Threading.Thread.Sleep(5000);
            Reversivel.RestaurarServicos(0);
        }
    }
}
