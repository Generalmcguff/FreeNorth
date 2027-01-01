using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

// Todo o som da gravação. A trilha 0 é o que se ouve no vídeo (tudo junto). Com o som separado,
// cada programa e o microfone ganham também a própria trilha, para dar para mutar depois.
internal sealed class Sons : IDisposable
{
    public const string Principal = "Tudo junto", DoMicrofone = "Microfone";
    private const int MaximoDeProgramas = 8;

    private sealed class Faixa
    {
        public required string Chave;            // nome do .exe, ou vazio para jogo, principal e microfone
        public required string Nome;
        public required Misturador Mistura;
        public CodificadorDeSom? Codificador;    // só nasce quando a trilha faz algum som
        public int Numero = -1;
    }

    private sealed class Fonte
    {
        public required FonteDeSom Som;
        public int Pid;
        public volatile bool NoPrincipal;
    }

    private readonly OpcoesGravador opcoes;
    private readonly Action<Pacote> entregar;
    private readonly Action<string, Exception?> avisar;
    private readonly long inicio;
    private readonly object trava = new();
    private readonly Misturador principal = new();
    private readonly CodificadorDeSom codificador;
    private readonly List<Faixa> faixas = new();                    // trilhas separadas
    private readonly List<string> nomes = new() { Principal };      // por número da trilha
    private readonly Dictionary<string, Fonte> programas = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> semAcesso = new(StringComparer.OrdinalIgnoreCase);
    private readonly ManualResetEventSlim parar = new(), acordar = new();
    private readonly Thread vigia;
    private Fonte? jogo, sistema;
    private FonteDeSom? microfone;
    private Faixa? faixaDoJogo, faixaDoMicrofone;
    private HashSet<string> mudos;
    private int pidJogo;
    private string nomeJogo;
    private bool mudo, descartado;

    public Sons(OpcoesGravador opcoes, long inicio, int pidJogo, string nomeJogo, Action<Pacote> entregar, Action<string, Exception?> avisar)
    {
        (this.opcoes, this.inicio, this.pidJogo, this.nomeJogo, this.entregar, this.avisar) = (opcoes, inicio, pidJogo, nomeJogo, entregar, avisar);
        mudos = new HashSet<string>(opcoes.ProgramasMudos, StringComparer.OrdinalIgnoreCase);
        codificador = new CodificadorDeSom(entregar);

        if (opcoes.Microfone) AbrirMicrofone();
        lock (trava) Ajustar();
        vigia = new Thread(Vigiar) { IsBackground = true, Name = "Programas com som" };
        vigia.Start();
    }

    public string NomeDaFaixa(int numero)
    {
        lock (trava) return numero >= 0 && numero < nomes.Count ? nomes[numero] : "Som";
    }

    private bool Separar => opcoes.SepararSom;

    private void AbrirMicrofone()
    {
        var propria = Separar ? new Faixa { Chave = "", Nome = DoMicrofone, Mistura = new Misturador() } : null;
        try
        {
            microfone = FonteDeSom.Microfone(opcoes.MicrofoneId, (posicao, amostras, quadros) =>
            {
                principal.Somar(posicao, amostras, quadros);
                propria?.Mistura.Somar(posicao, amostras, quadros);
            }, inicio);
            if (propria is null) return;
            faixaDoMicrofone = propria;
            faixas.Add(propria);
        }
        catch (InvalidOperationException e)
        {
            avisar(T("Não consegui abrir o microfone. Gravando sem ele."), e);
        }
    }

    // Abre e fecha as fontes do som do computador conforme as opções. Chamar com a trava.
    private void Ajustar()
    {
        if (descartado) return;
        switch (opcoes.Som)
        {
            case OrigemSom.Jogo:
                AjustarJogo();
                break;
            case OrigemSom.Tudo:
                // Sem ninguém mutado, a trilha principal é a saída inteira do Windows (com os avisos dele).
                // Com algum mutado, ela passa a ser a soma só dos programas permitidos.
                if (mudos.Count == 0 && sistema is null) sistema = AbrirSistema();
                else if (mudos.Count > 0 && sistema is not null)
                {
                    sistema.Som.Dispose();
                    sistema = null;
                }
                break;
        }
    }

    private Fonte? AbrirSistema()
    {
        try { return new Fonte { Som = FonteDeSom.Sistema(principal.Somar, inicio), NoPrincipal = true }; }
        catch (InvalidOperationException e)
        {
            avisar(T("Não consegui abrir o som. Gravando sem ele."), e);
            return null;
        }
    }

    private void AjustarJogo()
    {
        if (jogo is not null && jogo.Pid != pidJogo)
        {
            jogo.Som.Dispose();
            jogo = null;
        }
        if (pidJogo <= 0)                       // sem jogo aberto grava o som do PC
        {
            sistema ??= AbrirSistema();
            return;
        }
        if (jogo is not null) return;

        var titulo = nomeJogo.Length > 0 ? nomeJogo : "Jogo";
        if (Separar && faixaDoJogo?.Nome != titulo)       // outro jogo ganha a própria trilha
        {
            faixaDoJogo = new Faixa { Chave = "", Nome = titulo, Mistura = new Misturador(principal.Entregue) };
            faixas.Add(faixaDoJogo);
        }
        var propria = faixaDoJogo?.Mistura;
        try
        {
            var som = FonteDeSom.Processo(pidJogo, "jogo", (posicao, amostras, quadros) =>
            {
                principal.Somar(posicao, amostras, quadros);
                propria?.Somar(posicao, amostras, quadros);
            }, inicio);
            jogo = new Fonte { Som = som, Pid = pidJogo };
            sistema?.Som.Dispose();
            sistema = null;
        }
        catch (InvalidOperationException e)
        {
            avisar(T("Este Windows não deixou separar o som do jogo. Gravando o som do PC."), e);
            sistema ??= AbrirSistema();
        }
    }

    // Procura quem está fazendo som e abre uma fonte por programa.
    private void Vigiar()
    {
        while (!parar.IsSet)
        {
            try
            {
                bool precisa;
                lock (trava) precisa = opcoes.Som == OrigemSom.Tudo && (Separar || mudos.Count > 0);
                var lista = precisa ? Programas.Listar() : new List<ProgramaComSom>();
                lock (trava)
                {
                    if (descartado) return;
                    Acompanhar(lista, precisa);
                }
            }
            catch (Exception e) when (e is COMException or SharpGenException or InvalidOperationException)
            {
                Registro.Anotar("Som por programa: " + e.Message);
            }
            acordar.Wait(1000);
            acordar.Reset();
        }
    }

    private void Acompanhar(List<ProgramaComSom> lista, bool precisa)
    {
        var comSomNoPrincipal = sistema is null;       // a saída inteira já cobre a trilha principal
        foreach (var chave in programas.Keys.ToList())
        {
            var fonte = programas[chave];
            var atual = lista.FirstOrDefault(p => p.Chave.Equals(chave, StringComparison.OrdinalIgnoreCase));
            if (!precisa || mudos.Contains(chave) || atual is null || atual.Pid != fonte.Pid)
            {
                fonte.Som.Dispose();
                programas.Remove(chave);
            }
            else fonte.NoPrincipal = comSomNoPrincipal;
        }
        if (!precisa) return;

        foreach (var programa in lista)
        {
            if (mudos.Contains(programa.Chave) || programas.ContainsKey(programa.Chave) || semAcesso.Contains(programa.Chave)) continue;
            if (programas.Count >= MaximoDeProgramas) break;

            var faixa = Separar ? faixas.FirstOrDefault(f => f.Chave.Equals(programa.Chave, StringComparison.OrdinalIgnoreCase)) : null;
            var nova = faixa is null && Separar;
            if (nova) faixa = new Faixa { Chave = programa.Chave, Nome = programa.Nome, Mistura = new Misturador(principal.Entregue) };

            var propria = faixa?.Mistura;
            Fonte? fonte = null;
            try
            {
                var som = FonteDeSom.Processo(programa.Pid, programa.Nome, (posicao, amostras, quadros) =>
                {
                    if (fonte is { NoPrincipal: true }) principal.Somar(posicao, amostras, quadros);
                    propria?.Somar(posicao, amostras, quadros);
                }, inicio);
                fonte = new Fonte { Som = som, Pid = programa.Pid, NoPrincipal = comSomNoPrincipal };
                programas[programa.Chave] = fonte;
                if (nova) faixas.Add(faixa!);
            }
            catch (InvalidOperationException e)
            {
                Registro.Anotar($"Som de {programa.Nome}: {e.Message}");
                semAcesso.Add(programa.Chave);
            }
        }
    }

    public void MudarAlvo(int pid, string nome)
    {
        lock (trava)
        {
            (pidJogo, nomeJogo) = (pid, nome);
            Ajustar();
        }
    }

    // Os programas que a pessoa não quer no vídeo; vale na hora, sem perder o que já está guardado.
    public void MudarMudos(IEnumerable<string> lista)
    {
        lock (trava)
        {
            mudos = new HashSet<string>(lista, StringComparer.OrdinalIgnoreCase);
            Ajustar();
        }
        acordar.Set();
    }

    public void MudarMicrofone(bool novo)
    {
        mudo = novo;
        if (microfone is not null) microfone.Mudo = mudo;
    }

    // Fecha o pedaço de cada trilha até a posição pedida (em amostras) e manda codificar.
    public void Codificar(long ate)
    {
        codificador.Codificar(principal.Retirar(ate));
        Faixa[] agora;
        lock (trava) agora = faixas.ToArray();
        foreach (var faixa in agora)
        {
            var antes = faixa.Mistura.Entregue;
            var amostras = faixa.Mistura.Retirar(ate);
            if (faixa.Codificador is null)
            {
                if (!faixa.Mistura.Soou) continue;         // programa calado não ganha trilha
                lock (trava)
                {
                    faixa.Numero = nomes.Count;
                    var nome = faixa.Nome;      // dois programas podem ter o mesmo nome
                    for (var i = 2; nomes.Contains(nome); i++) nome = $"{faixa.Nome} {i}";
                    nomes.Add(nome);
                }
                faixa.Codificador = new CodificadorDeSom(entregar, faixa.Numero, antes);
            }
            faixa.Codificador.Codificar(amostras);
        }
    }

    public void Dispose()
    {
        parar.Set();
        acordar.Set();
        vigia.Join(3000);
        lock (trava)
        {
            descartado = true;
            foreach (var fonte in programas.Values) fonte.Som.Dispose();
            programas.Clear();
            jogo?.Som.Dispose();
            sistema?.Som.Dispose();
            microfone?.Dispose();
            foreach (var faixa in faixas) faixa.Codificador?.Dispose();
            codificador.Dispose();
        }
    }
}
