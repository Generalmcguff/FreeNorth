using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using FreeNorth.Nucleo;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace FreeNorth.Gravacao;

// A força do som ao longo do vídeo, para desenhar as ondas na linha do tempo. Lida numa linha à parte;
// o desenho vai aparecendo conforme chega.
internal sealed class Ondas : IDisposable
{
    private const int PorSegundo = 50;

    private readonly Dispatcher tela = Dispatcher.CurrentDispatcher;
    private readonly float[][] picos;
    private readonly float[] maiores;
    private volatile bool fim;

    public bool Pronta { get; private set; }
    public event Action? Chegou;

    // trilhas: quais das trilhas de som do arquivo, na ordem em que aparecem na tela
    public Ondas(string caminho, IReadOnlyList<int> trilhas, double segundos)
    {
        picos = new float[trilhas.Count][];
        maiores = new float[trilhas.Count];
        for (var i = 0; i < picos.Length; i++) picos[i] = new float[(int)(segundos * PorSegundo) + 1];
        new Thread(() => Ler(caminho, trilhas)) { IsBackground = true, Name = "Ondas do som", Priority = ThreadPriority.BelowNormal }.Start();
    }

    // O ponto mais forte da faixa até agora.
    public float Maior(int faixa) => maiores[faixa];

    // O mais forte entre dois tempos (0 a 1).
    public float Pico(int faixa, double de, double ate)
    {
        var lista = picos[faixa];
        var i = Math.Clamp((int)(de * PorSegundo), 0, lista.Length - 1);
        var j = Math.Clamp((int)(ate * PorSegundo), i + 1, lista.Length);
        var forte = 0f;
        for (; i < j; i++) forte = Math.Max(forte, lista[i]);
        return forte;
    }

    private void Avisar() => tela.BeginInvoke(() => { if (!fim) Chegou?.Invoke(); });

    private void Ler(string caminho, IReadOnlyList<int> trilhas)
    {
        try
        {
            MediaFactory.MFStartup(false).CheckError();
            var sons = LeitorMp4.Abrir(caminho).Sons;
            using var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 12);
            for (var faixa = 0; faixa < trilhas.Count; faixa++)
            {
                if (trilhas[faixa] >= sons.Count) continue;
                var (lista, esta) = (picos[faixa], faixa);
                using var decodificador = new DecodificadorDeSom();
                var feitas = 0;
                foreach (var amostra in sons[trilhas[faixa]].Amostras)
                {
                    if (fim) return;
                    var dados = new byte[amostra.Tamanho];
                    arquivo.Position = amostra.Posicao;
                    arquivo.ReadExactly(dados);
                    decodificador.Decodificar(dados, amostra.Tempo, (posicao, pcm) =>
                    {
                        var comeco = posicao / (double)Misturador.Taxa;
                        for (var i = 0; i < pcm.Length; i += 2)
                        {
                            var onde = (int)((comeco + i / 2 / (double)Misturador.Taxa) * PorSegundo);
                            if (onde < 0 || onde >= lista.Length) continue;
                            var forte = Math.Max(Math.Abs(pcm[i]), Math.Abs(pcm[i + 1]));
                            if (forte > lista[onde]) lista[onde] = forte;
                            if (forte > maiores[esta]) maiores[esta] = forte;
                        }
                    });
                    if (++feitas % 500 == 0) Avisar();      // uns 10 s de som
                }
                Avisar();
            }
            tela.BeginInvoke(() => Pronta = true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or SharpGenException or COMException)
        {
            Registro.Anotar("Ondas do som: " + e.Message);      // sem elas a faixa fica lisa
        }
    }

    public void Dispose() => fim = true;
}
