using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Nucleo;

public enum EstadoFoco { Desligado, Esperando, Medindo, Ativo }

public sealed class SessaoFoco
{
    public string Jogo { get; set; } = "";
    public DateTime Quando { get; set; }
    public double Segundos { get; set; }
    public double FpsAntes { get; set; }          // 0 = sem medição
    public double FpsDepois { get; set; }
    public double GbLiberados { get; set; }
    public int Processos { get; set; }
    public int Servicos { get; set; }
    public List<double> Serie { get; set; } = new();   // um FPS por segundo, antes e durante
}

public static class HistoricoFoco
{
    private const string Arquivo = "focus.json";

    public static List<SessaoFoco> Ler() => Config.Ler<List<SessaoFoco>>(Arquivo);

    public static void Adicionar(SessaoFoco sessao)
    {
        var lista = Ler();
        lista.Insert(0, sessao);
        if (lista.Count > 20) lista.RemoveRange(20, lista.Count - 20);
        Config.Gravar(Arquivo, lista);
    }
}

// O modo Focus: com o jogo em tela cheia, mede o FPS, congela quase tudo e mede de novo.
// Sair do jogo ou da tela cheia desliga na hora, porque o resto do PC está parado.
public sealed partial class Motor
{
    private const int MeiosAteMedir = 6, AmostrasAntes = 8, MeiosForaParaDesligar = 3;

    private Timer? vigiaFoco;
    private int meios, fora, amostrasDepois;
    private double somaAntes, somaDepois;
    private int nAntes;

    private double? FpsAgora
    {
        get
        {
#if AUTOTESTE
            // sem administrador não há medidor: o teste informa "antes,depois"
            if (Environment.GetEnvironmentVariable("FN_FPS") is { } falso)
                return double.Parse(falso.Split(',')[Foco == EstadoFoco.Ativo ? 1 : 0]);
#endif
            return Fps;
        }
    }

    public EstadoFoco Foco { get; private set; }
    public SessaoFoco? FocoAtual { get; private set; }
    public string AvisoFoco { get; private set; } = "";     // por que desligou
    public event Action? FocoMudou;

    // Devolve o motivo quando não dá para armar.
    public string? AtivarFoco()
    {
        lock (trava)
        {
            if (ativa is null) return T("Abra um jogo primeiro.");
            if (Foco != EstadoFoco.Desligado) return null;
            // o "antes" é medido com tudo rodando
            Reversivel.Descongelar();
            ativa.Aplicado = false;
            manual = false;
            Foco = EstadoFoco.Esperando;
            AvisoFoco = "";
            FocoAtual = new SessaoFoco { Jogo = ativa.Jogo.Nome, Quando = DateTime.Now };
            Zerar();
            vigiaFoco = new Timer(_ => PassoDoFoco(), null, 500, 500);
        }
        FocoMudou?.Invoke();
        return null;
    }

    public void DesligarFoco(string motivo = "")
    {
        lock (trava)
        {
            if (Foco == EstadoFoco.Desligado) return;
            EncerrarFoco(motivo);
        }
        FocoMudou?.Invoke();
    }

    private void Zerar()
    {
        (meios, fora, amostrasDepois, nAntes, somaAntes, somaDepois) = (0, 0, 0, 0, 0, 0);
        FocoAtual?.Serie.Clear();
    }

    private void PassoDoFoco()
    {
        var mudou = false;
        try
        {
            lock (trava)
            {
                if (Foco == EstadoFoco.Desligado) return;
                if (ativa is null)
                {
                    EncerrarFoco(T("O jogo fechou."));
                    mudou = true;
                }
                else mudou = Avancar(ativa, Janelas.TelaCheia(ativa.Pids));
            }
        }
        catch (Exception e)
        {
            // num erro o certo é soltar tudo
            Registro.Anotar("Focus: " + e);
            DesligarFoco(T("Deu um erro."));
            return;
        }
        if (mudou) FocoMudou?.Invoke();
    }

    // Chamado a cada meio segundo. true = mudou de estado.
    private bool Avancar(PartidaAtiva partida, bool noJogo)
    {
        var sessao = FocoAtual!;
        switch (Foco)
        {
            case EstadoFoco.Esperando:
                meios = noJogo ? meios + 1 : 0;
                if (meios < MeiosAteMedir) return false;     // o jogo acabou de voltar: deixa assentar
                Zerar();
                Foco = EstadoFoco.Medindo;
                return true;

            case EstadoFoco.Medindo:
                if (!noJogo)
                {
                    Zerar();
                    Foco = EstadoFoco.Esperando;
                    return true;
                }
                if (++meios % 2 != 0) return false;
                if (FpsAgora is { } antes && antes > 0)
                {
                    somaAntes += antes;
                    nAntes++;
                    sessao.Serie.Add(Math.Round(antes));
                }
                // sem medidor de FPS não fica esperando para sempre
                if (nAntes < AmostrasAntes && meios < AmostrasAntes * 4) return false;
                sessao.FpsAntes = nAntes > 0 ? somaAntes / nAntes : 0;
                CongelarNoFoco(partida, sessao);
                return true;

            default:
                fora = noJogo ? 0 : fora + 1;
                if (fora >= MeiosForaParaDesligar)
                {
                    EncerrarFoco(T("Você saiu do jogo ou da tela cheia."));
                    return true;
                }
                if (!noJogo || ++meios % 2 != 0) return false;
                sessao.Segundos += 1;
                if (FpsAgora is not { } agora || agora <= 0) return false;
                sessao.Serie.Add(Math.Round(agora));
                if (sessao.Serie.Count > 180) sessao.Serie.RemoveAt(nAntes);     // guarda o "antes" e o mais recente
                if (++amostrasDepois <= 3) return false;                          // o PC ainda está se ajeitando
                somaDepois += agora;
                sessao.FpsDepois = somaDepois / (amostrasDepois - 3);
                return false;
        }
    }

    private void CongelarNoFoco(PartidaAtiva partida, SessaoFoco sessao)
    {
        var usada = MedidorSistema.Memoria().Usada;
        var alvos = Protecao.CandidatosFocus(Ultimo.Processos, config, partida.Pids);
        var servicos = (IEnumerable<string>)Servicos.DispensaveisNoFocus;
#if AUTOTESTE
        // nos testes só os processos e serviços que o próprio teste indicar
        var permitidos = (Environment.GetEnvironmentVariable("FN_FOCO_SO") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        alvos = alvos.Where(p => permitidos.Contains(p.Id)).ToList();
        servicos = (Environment.GetEnvironmentVariable("FN_FOCO_SERVICOS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
#endif
        Foco = EstadoFoco.Ativo;
        (meios, fora) = (0, 0);
#if !AUTOTESTE
        Reversivel.PlanoAlto();      // o teste não mexe no plano de energia
#endif
        sessao.Processos = Reversivel.Congelar(alvos);
        sessao.Servicos = Reversivel.PararServicos(servicos);
        Task.Run(() =>
        {
            try
            {
                Reversivel.LiberarMemoria();
                sessao.GbLiberados = Math.Max(0, usada - MedidorSistema.Memoria().Usada);
                FocoMudou?.Invoke();
            }
            catch (Exception e)
            {
                Registro.Anotar("Focus, memória: " + e);
            }
        });
    }

    // Só com a trava.
    private void EncerrarFoco(string motivo)
    {
        if (Foco == EstadoFoco.Desligado) return;
        var estava = Foco;
        Foco = EstadoFoco.Desligado;
        AvisoFoco = motivo;
        vigiaFoco?.Dispose();
        vigiaFoco = null;
        if (ativa is not null) ativa.Aplicado = false;
        if (estava != EstadoFoco.Ativo) return;

        Reversivel.Descongelar();
        Reversivel.RestaurarServicos();
        if (ativa is null || !ativa.Perfil.PlanoDesempenho) Reversivel.RestaurarPlano();
        if (FocoAtual is { Segundos: >= 10 } sessao) HistoricoFoco.Adicionar(sessao);
    }
}
