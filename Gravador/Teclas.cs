using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Gravacao;

public enum ModoTeclas { Desligado, SoNoVideo, TelaEVideo }
public enum EstiloTeclas { Moderno, Contorno, Riscado, Tatico, Retro, Veloz }
public enum FormaDoMouse { Classico, Gamer, Ergonomico, SoBotoes }
public enum LadoDoMouse { Direita, EmCima, Esquerda }

// O keypad: o mouse e as teclas que acendem quando são apertadas.
public sealed class OpcoesTeclas
{
    public const int Mouse = 1, Laterais = 5;          // códigos do Windows: botão esquerdo e o 4º botão
    public static readonly int[] Padrao = { Mouse, 'Q', 'W', 'E', 'R', 'A', 'S', 'D', 'F', 0x10, 0x11, 0x20 };

    public ModoTeclas Modo { get; set; } = ModoTeclas.Desligado;
    public List<int> Teclas { get; set; } = new(Padrao);
    public double X { get; set; }                      // 0 = encostado à esquerda, 1 = à direita
    public double Y { get; set; } = 1;                 // 0 = em cima, 1 = embaixo
    public int Tamanho { get; set; } = 100;            // %
    public int Opacidade { get; set; } = 80;           // %
    public string Cor { get; set; } = "#5B8DFF";       // a cor da tecla apertada
    public EstiloTeclas Estilo { get; set; }
    public FormaDoMouse Formato { get; set; }
    public LadoDoMouse Lado { get; set; }
    public int Inclinacao { get; set; }                // 0 reto, 1 itálico, 2 girado
    public bool Juntas { get; set; }                   // sem o desencontro das fileiras do teclado
}

// Combinações prontas: um clique troca o visual inteiro (as teclas escolhidas e o lugar ficam).
public sealed record ModeloDeKeypad(string Nome, EstiloTeclas Estilo, FormaDoMouse Formato, LadoDoMouse Lado, int Inclinacao, bool Juntas, string Cor)
{
    public static readonly ModeloDeKeypad[] Todos =
    {
        new("Clássico", EstiloTeclas.Moderno, FormaDoMouse.Classico, LadoDoMouse.Direita, 0, false, "#5B8DFF"),
        new("Veloz", EstiloTeclas.Veloz, FormaDoMouse.Gamer, LadoDoMouse.EmCima, 1, true, "#B5B23C"),
        new("Contorno", EstiloTeclas.Contorno, FormaDoMouse.Gamer, LadoDoMouse.Direita, 0, false, "#F2F4FA"),
        new("Riscado", EstiloTeclas.Riscado, FormaDoMouse.Gamer, LadoDoMouse.EmCima, 2, false, "#B5B23C"),
        new("Tático", EstiloTeclas.Tatico, FormaDoMouse.Ergonomico, LadoDoMouse.Direita, 2, false, "#E5484D"),
        new("Retrô", EstiloTeclas.Retro, FormaDoMouse.Classico, LadoDoMouse.Direita, 0, false, "#F08C2E"),
    };

    public void Aplicar(OpcoesTeclas o) =>
        (o.Estilo, o.Formato, o.Lado, o.Inclinacao, o.Juntas, o.Cor) = (Estilo, Formato, Lado, Inclinacao, Juntas, Cor);

    public bool Igual(OpcoesTeclas o) => (o.Estilo, o.Formato, o.Lado, o.Inclinacao, o.Juntas, o.Cor) == (Estilo, Formato, Lado, Inclinacao, Juntas, Cor);
}

// onde cada tecla fica num teclado, medido em teclas
public sealed record TeclaConhecida(int Codigo, string Nome, float X, float Y, float Largura);

public static class Teclado
{
    private const float Passo = 1.08f;

    public static readonly TeclaConhecida[] Conhecidas = Fileira(0, new(0x1B, "Esc", 0, 0, 1), "12345")
        .Concat(Fileira(1, new(0x09, "Tab", 0, 0, 1.45f), "QWERT"))
        .Concat(Fileira(2, new(0x14, "Caps", 0, 0, 1.7f), "ASDFG"))
        .Concat(Fileira(3, new(0x10, "Shift", 0, 0, 2.2f), "ZXCVB"))
        .Concat(new TeclaConhecida[]
        {
            new(0x11, "Ctrl", 0, 4 * Passo, 1.45f), new(0x12, "Alt", 1.53f, 4 * Passo, 1.2f), new(0x20, "Espaço", 2.81f, 4 * Passo, 4.8f),
        })
        .ToArray();

    private static IEnumerable<TeclaConhecida> Fileira(int linha, TeclaConhecida primeira, string letras)
    {
        yield return primeira with { Y = linha * Passo };
        for (var i = 0; i < letras.Length; i++)
            yield return new TeclaConhecida(letras[i], letras[i].ToString(), primeira.Largura + 0.08f + i * Passo, linha * Passo, 1);
    }

    // Em grade, sem o desencontro das fileiras. Sem Z X C V B, o Shift sobe para o lado do A; o Espaço
    // preenche o resto da última fileira.
    public static List<TeclaConhecida> EmGrade(List<TeclaConhecida> teclas)
    {
        var fileiras = new[] { "12345", "QWERT", "ASDFG", "ZXCVB" };
        var lugares = teclas.Select(t =>
        {
            var linha = (int)Math.Round(t.Y / Passo);
            var coluna = t.Codigo == 0x12 ? 1 : linha < 4 ? fileiras[linha].IndexOf((char)t.Codigo) + 1 : 0;
            return (Tecla: t, Linha: linha, Coluna: coluna);
        }).ToList();

        if (!lugares.Any(l => l.Linha == 3 && l.Coluna > 0) && !lugares.Any(l => l.Tecla.Codigo == 0x14))
            lugares = lugares.Select(l => l.Tecla.Codigo == 0x10 ? (l.Tecla, 2, 0) : l).ToList();

        var ultima = lugares.Where(l => l.Linha < 4).Select(l => l.Coluna).DefaultIfEmpty(3).Max();
        var usadas = lugares.Select(l => l.Linha).Distinct().OrderBy(l => l).ToList();
        const float primeira = 1.35f;
        return lugares.Select(l =>
        {
            var coluna = l.Tecla.Codigo == 0x20 ? (lugares.Any(a => a.Tecla.Codigo == 0x12) ? 2 : 1) : l.Coluna;
            var x = coluna == 0 ? 0 : primeira + 0.08f + (coluna - 1) * Passo;
            var largura = coluna == 0 ? primeira : l.Tecla.Codigo == 0x20 ? Math.Max(1, ultima - coluna) * Passo + 1 : 1;
            return l.Tecla with { X = x, Y = usadas.IndexOf(l.Linha) * Passo, Largura = largura };
        }).ToList();
    }

    public static string Nome(int codigo)
    {
        if (codigo == OpcoesTeclas.Mouse) return T("Mouse");
        if (codigo == OpcoesTeclas.Laterais) return T("Botões laterais");
        if (Conhecidas.FirstOrDefault(t => t.Codigo == codigo) is { } conhecida) return Tentar(conhecida.Nome);
        if (codigo is >= 0x25 and <= 0x28) return new[] { "←", "↑", "→", "↓" }[codigo - 0x25];
        var letra = (char)(MapVirtualKey((uint)codigo, 2) & 0xFFFF);
        return letra > ' ' && !char.IsControl(letra) ? char.ToUpperInvariant(letra).ToString() : ((System.Windows.Forms.Keys)codigo).ToString();
    }

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")] private static extern uint MapVirtualKey(uint codigo, uint modo);
}

// Desenha o keypad numa imagem (BGRA com as cores já multiplicadas pela transparência). A mesma imagem vai
// para o vídeo, para a janela por cima do jogo e para a tela de ajustes.
internal sealed class DesenhoDasTeclas : IDisposable
{
    // Base = a parte de baixo de uma tecla alta (estilo retrô); Letra = o nome já em forma de desenho
    private sealed record Parte(int Codigo, GraphicsPath Forma, GraphicsPath? Base = null, GraphicsPath? Letra = null);

    public int Largura { get; }
    public int Altura { get; }
    public byte[] Pontos { get; }

    private readonly List<Parte> partes = new();
    private readonly GraphicsPath? corpo;                 // o corpo do mouse, que não aperta
    private readonly bool[] apertadas;
    private readonly Bitmap imagem;
    private readonly Color cor;
    private readonly EstiloTeclas estilo;
    private readonly float alfa, unidade, traco;
    private readonly PointF afundar;                      // quanto a tecla retrô desce ao ser apertada
    private readonly bool opaco;

#if AUTOTESTE
    internal static HashSet<int>? Simuladas;             // os testes "apertam" por aqui
#endif

    // alturaDaTela: a do vídeo ou a do monitor, para o tamanho ser o mesmo em qualquer resolução.
    // opaco: para a janela por cima do jogo, que não tem transparência ponto a ponto.
    public DesenhoDasTeclas(OpcoesTeclas opcoes, int alturaDaTela, bool opaco = false)
    {
        this.opaco = opaco;
        estilo = Enum.IsDefined(opcoes.Estilo) ? opcoes.Estilo : EstiloTeclas.Moderno;
        alfa = opaco ? 1 : Math.Clamp(opcoes.Opacidade, 20, 100) / 100f;
        unidade = 46f * Math.Clamp(opcoes.Tamanho, 50, 200) / 100 * alturaDaTela / 1080;
        traco = Math.Max(1, unidade * estilo switch
        {
            EstiloTeclas.Contorno => 0.075f, EstiloTeclas.Riscado => 0.055f, EstiloTeclas.Tatico => 0.05f, EstiloTeclas.Retro => 0.035f,
            EstiloTeclas.Veloz => 0.045f, _ => 0.04f,
        });
        try { cor = ColorTranslator.FromHtml(opcoes.Cor); }
        catch (Exception e) when (e is ArgumentException or FormatException) { cor = Color.FromArgb(0x5B, 0x8D, 0xFF); }

        var escolhidas = opcoes.Teclas.Distinct().ToList();
        var teclas = Teclado.Conhecidas.Where(t => escolhidas.Contains(t.Codigo)).ToList();
        if (opcoes.Juntas) teclas = Teclado.EmGrade(teclas);
        // as que não estão no desenho do teclado vão numa fileira em cima
        var outras = escolhidas.Where(c => c is not (OpcoesTeclas.Mouse or OpcoesTeclas.Laterais) && teclas.All(t => t.Codigo != c)).ToList();
        if (outras.Count > 0)
        {
            var x = teclas.Count > 0 ? teclas.Min(t => t.X) : 0;
            var y = (teclas.Count > 0 ? teclas.Min(t => t.Y) : 1.08f) - 1.08f;
            foreach (var codigo in outras)
            {
                var nome = Teclado.Nome(codigo);
                var largura = nome.Length > 3 ? 1.6f : 1;
                teclas.Add(new TeclaConhecida(codigo, nome, x, y, largura));
                x += largura + 0.08f;
            }
        }

        // ---- o teclado, ainda reto ----
        var profundidade = estilo == EstiloTeclas.Retro ? unidade * 0.12f : 0;
        if (teclas.Count > 0)
        {
            var esquerda = teclas.Min(t => t.X);
            var topo = teclas.Min(t => t.Y);
            using var familia = Familia();
            foreach (var t in teclas)
            {
                var area = new RectangleF((t.X - esquerda) * unidade, (t.Y - topo) * unidade, t.Largura * unidade, unidade - profundidade);
                var embaixo = profundidade > 0 ? Tecla(new RectangleF(area.X, area.Y + profundidade, area.Width, area.Height), t.Codigo) : null;
                partes.Add(new Parte(t.Codigo, Tecla(area, t.Codigo), embaixo, Letra(Tentar(t.Nome), area, familia)));
            }
        }

        // ---- a inclinação: letras e teclas juntas ----
        var desce = new[] { new PointF(0, profundidade) };
        var nivel = Math.Clamp(opcoes.Inclinacao, 0, 2);
        if (nivel > 0)
        {
            using var inclinar = new Matrix();
            inclinar.Shear(nivel == 1 ? -0.24f : -0.12f, 0);                  // o topo pende para a direita
            if (nivel == 2) inclinar.Rotate(-9, MatrixOrder.Append);          // e o lado direito sobe
            Transformar(inclinar);
            inclinar.TransformVectors(desce);
        }
        afundar = desce[0];
        var doTeclado = Contornar(partes.SelectMany(p => new[] { p.Forma, p.Base }));

        // ---- o mouse, ao lado ou em cima do teclado ----
        var temMouse = escolhidas.Contains(OpcoesTeclas.Mouse);
        var temLaterais = escolhidas.Contains(OpcoesTeclas.Laterais);
        if (temMouse || temLaterais)
        {
            var formato = Enum.IsDefined(opcoes.Formato) ? opcoes.Formato : FormaDoMouse.Classico;
            float largura = 2.5f * unidade, altura = (formato == FormaDoMouse.SoBotoes ? 1.5f : 3.7f) * unidade;
            var folga = unidade * 0.5f;
            var sobra = formato == FormaDoMouse.SoBotoes && temLaterais ? largura * 0.22f : 0;       // os laterais saem para a esquerda
            var lugar = doTeclado is not { } t ? new PointF(sobra, 0) : opcoes.Lado switch
            {
                LadoDoMouse.Esquerda => new PointF(t.Left - folga - largura, t.Bottom - altura),
                LadoDoMouse.EmCima => new PointF(t.Left + (t.Width - largura) / 2, t.Top - unidade * 0.35f - altura),
                _ => new PointF(t.Right + folga + sobra, t.Bottom - altura),
            };
            corpo = Mouse(new RectangleF(lugar.X, lugar.Y, largura, altura), formato, temMouse, temLaterais);
        }

        // ---- tudo encostado no canto da imagem, com folga para o traço ----
        var tudo = Contornar(partes.SelectMany(p => new[] { p.Forma, p.Base }).Append(corpo)) ?? new RectangleF();
        var margem = (float)Math.Ceiling(traco) + 2;
        using (var mover = new Matrix())
        {
            mover.Translate(margem - tudo.Left, margem - tudo.Top);
            Transformar(mover);
            corpo?.Transform(mover);
        }
        Largura = Math.Max(4, ((int)Math.Ceiling(tudo.Width + 2 * margem) + 1) & ~1);
        Altura = Math.Max(4, ((int)Math.Ceiling(tudo.Height + 2 * margem) + 1) & ~1);

        apertadas = new bool[partes.Count];
        imagem = new Bitmap(Largura, Altura, PixelFormat.Format32bppPArgb);
        Pontos = new byte[Largura * Altura * 4];
        Desenhar();
    }

    private void Transformar(Matrix como)
    {
        foreach (var p in partes)
        {
            p.Forma.Transform(como);
            p.Base?.Transform(como);
            p.Letra?.Transform(como);
        }
    }

    private static RectangleF? Contornar(IEnumerable<GraphicsPath?> formas)
    {
        RectangleF? area = null;
        foreach (var forma in formas)
        {
            if (forma is null) continue;
            var r = forma.GetBounds();
            area = area is { } a ? RectangleF.Union(a, r) : r;
        }
        return area;
    }

    // ---- as formas ----

    private GraphicsPath Tecla(RectangleF r, int codigo)
    {
        var u = unidade;
        switch (estilo)
        {
            case EstiloTeclas.Riscado:
            {
                // cantos um pouco fora do lugar, sempre iguais para a mesma tecla
                float Torto(int i) => ((codigo * 37 + i * 53) % 13 - 6) / 6f * u * 0.075f;
                return Poligono(u * 0.09f,
                    new PointF(r.Left + Torto(1), r.Top + Torto(2)), new PointF(r.Right + Torto(3), r.Top + Torto(4)),
                    new PointF(r.Right + Torto(5), r.Bottom + Torto(6)), new PointF(r.Left + Torto(7), r.Bottom + Torto(8)));
            }
            case EstiloTeclas.Tatico:
            {
                var c = u * 0.26f;
                return Poligono(u * 0.04f,
                    new PointF(r.Left + c, r.Top), new PointF(r.Right, r.Top), new PointF(r.Right, r.Bottom - c),
                    new PointF(r.Right - c, r.Bottom), new PointF(r.Left, r.Bottom), new PointF(r.Left, r.Top + c));
            }
            case EstiloTeclas.Contorno: return Arredondado(r, u * 0.24f);
            case EstiloTeclas.Retro: return Arredondado(r, u * 0.09f);
            case EstiloTeclas.Veloz: return Arredondado(r, u * 0.11f);
            default: return Arredondado(r, u * 0.18f);
        }
    }

    private FontFamily Familia()
    {
        var nomes = estilo switch
        {
            EstiloTeclas.Riscado => new[] { "Ink Free", "Segoe Print" },
            EstiloTeclas.Tatico => new[] { "Bahnschrift" },
            EstiloTeclas.Veloz => new[] { "Bahnschrift" },
            EstiloTeclas.Retro => new[] { "Consolas" },
            _ => Array.Empty<string>(),
        };
        foreach (var nome in nomes)
            try { return new FontFamily(nome); }
            catch (ArgumentException) { }      // este Windows não tem a fonte
        return new FontFamily("Segoe UI");
    }

    // o nome da tecla como desenho, para inclinar junto com ela
    private GraphicsPath Letra(string nome, RectangleF area, FontFamily familia)
    {
        var texto = estilo is EstiloTeclas.Riscado or EstiloTeclas.Tatico or EstiloTeclas.Retro or EstiloTeclas.Veloz ? nome.ToUpperInvariant() : nome;
        var tamanho = unidade * (texto.Length > 2 ? 0.34f : 0.45f)
            * estilo switch { EstiloTeclas.Riscado => 1.12f, EstiloTeclas.Tatico => 1.06f, EstiloTeclas.Veloz => 1.2f, _ => 1 };
        var peso = (int)(familia.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular);
        var em = Math.Max(4, tamanho);
        // fontes variáveis (Bahnschrift) sobrepõem os traços: sem o Winding a letra sai furada
        var letra = new GraphicsPath(FillMode.Winding);
        letra.AddString(texto, familia, peso, em, PointF.Empty, StringFormat.GenericTypographic);
        using var regua = new GraphicsPath();
        regua.AddString("H", familia, peso, em, PointF.Empty, StringFormat.GenericTypographic);
        // no meio da tecla pelo desenho da letra (cada fonte põe a linha de base num lugar); nome comprido encolhe
        RectangleF tinta = letra.GetBounds(), maiuscula = regua.GetBounds();
        var aperto = estilo == EstiloTeclas.Veloz ? 0.82f : 1;                       // o Veloz usa letra estreita
        var escala = Math.Min(1, area.Width * 0.84f / Math.Max(1, tinta.Width * aperto));
        using var assentar = new Matrix();
        assentar.Translate(area.X + area.Width / 2, area.Y + area.Height / 2);
        assentar.Scale(escala * aperto, escala);
        assentar.Translate(-(tinta.X + tinta.Width / 2), -(maiuscula.Y + maiuscula.Height / 2));
        letra.Transform(assentar);
        return letra;
    }

    // Os desenhos do mouse, medidos de 0 a 1 dentro de "m". Devolve o corpo (ou nada).
    private GraphicsPath? Mouse(RectangleF m, FormaDoMouse formato, bool botoes, bool laterais)
    {
        PointF Em(float x, float y) => new(m.X + x * m.Width, m.Y + y * m.Height);
        RectangleF Caixa(float x, float y, float largura, float altura) => new(m.X + x * m.Width, m.Y + y * m.Height, largura * m.Width, altura * m.Height);
        // cada canto com o seu arredondamento, em fração da largura
        GraphicsPath Forma(params (float X, float Y, float R)[] pontos) =>
            Poligono(pontos.Select(p => Em(p.X, p.Y)).ToArray(), pontos.Select(p => p.R * m.Width).ToArray());
        GraphicsPath Capsula(RectangleF r) => Arredondado(r, Math.Min(r.Width, r.Height) / 2);
        void Botoes(GraphicsPath esquerdo, GraphicsPath direito, RectangleF roda)
        {
            if (!botoes)
            {
                esquerdo.Dispose();
                direito.Dispose();
                return;
            }
            partes.Add(new Parte(1, esquerdo));
            partes.Add(new Parte(2, direito));
            partes.Add(new Parte(4, Capsula(roda)));
        }
        void Lado(int codigo, GraphicsPath forma)
        {
            if (laterais) partes.Add(new Parte(codigo, forma));
            else forma.Dispose();
        }
        // os botões que abraçam a rodinha; "baixo" é onde eles terminam
        void Abracando(float baixo)
        {
            var quina = baixo * 0.4f;
            Botoes(
                Forma((0.147f, 0, 0.07f), (0.475f, 0, 0.05f), (0.475f, quina, 0.02f), (0.375f, quina, 0.10f), (0.375f, baixo, 0.05f), (0.004f, baixo, 0.07f)),
                Forma((0.853f, 0, 0.07f), (0.525f, 0, 0.05f), (0.525f, quina, 0.02f), (0.625f, quina, 0.10f), (0.625f, baixo, 0.05f), (0.996f, baixo, 0.07f)),
                Caixa(0.42f, baixo * 0.49f, 0.16f, baixo * 0.51f));
        }

        switch (formato)
        {
            case FormaDoMouse.Gamer:
            {
                Abracando(0.40f);
                // o corpo tem um recorte onde entram os botões de lado
                var desenho = laterais
                    ? Forma((0.004f, 0.44f, 0.05f), (0.996f, 0.44f, 0.05f), (0.855f, 0.965f, 0.06f), (0.81f, 1, 0.04f), (0.19f, 1, 0.04f),
                        (0.15f, 0.965f, 0.04f), (0.115f, 0.825f, 0.01f), (0.22f, 0.825f, 0.02f), (0.12f, 0.49f, 0.02f), (0.008f, 0.49f, 0.03f))
                    : Forma((0.004f, 0.44f, 0.05f), (0.996f, 0.44f, 0.05f), (0.855f, 0.965f, 0.06f), (0.81f, 1, 0.04f), (0.19f, 1, 0.04f), (0.145f, 0.965f, 0.06f));
                Lado(6, Forma((0, 0.505f, 0.03f), (0.09f, 0.505f, 0.03f), (0.132f, 0.645f, 0.03f), (0.042f, 0.648f, 0.03f)));
                Lado(5, Forma((0.04f, 0.668f, 0.03f), (0.133f, 0.662f, 0.03f), (0.175f, 0.795f, 0.03f), (0.083f, 0.80f, 0.03f)));
                return desenho;
            }
            case FormaDoMouse.Ergonomico:
            {
                Botoes(Forma((0.24f, 0.07f, 0.12f), (0.46f, 0.055f, 0.04f), (0.46f, 0.40f, 0.04f), (0.13f, 0.42f, 0.06f)),
                    Forma((0.54f, 0.055f, 0.04f), (0.78f, 0.08f, 0.14f), (0.89f, 0.40f, 0.06f), (0.54f, 0.40f, 0.04f)), Caixa(0.43f, 0.12f, 0.14f, 0.22f));
                // curvas soltas, com o apoio do polegar para a esquerda
                var desenho = new GraphicsPath();
                desenho.AddClosedCurve(new[]
                {
                    Em(0.22f, 0.025f), Em(0.50f, 0), Em(0.80f, 0.035f), Em(0.95f, 0.22f), Em(0.99f, 0.50f), Em(0.92f, 0.80f), Em(0.74f, 0.97f),
                    Em(0.48f, 1), Em(0.25f, 0.93f), Em(0.11f, 0.79f), Em(-0.08f, 0.70f), Em(-0.10f, 0.55f), Em(0.01f, 0.44f), Em(0.05f, 0.20f),
                }, 0.45f);
                Lado(6, Forma((-0.01f, 0.485f, 0.05f), (0.13f, 0.52f, 0.05f), (0.13f, 0.61f, 0.05f), (-0.02f, 0.575f, 0.05f)));
                Lado(5, Forma((-0.01f, 0.61f, 0.05f), (0.14f, 0.645f, 0.05f), (0.19f, 0.74f, 0.05f), (0.04f, 0.71f, 0.05f)));
                return desenho;
            }
            case FormaDoMouse.SoBotoes:
            {
                Abracando(1);
                Lado(6, Capsula(Caixa(-0.22f, 0.06f, 0.16f, 0.40f)));
                Lado(5, Capsula(Caixa(-0.22f, 0.54f, 0.16f, 0.40f)));
                return null;
            }
            default:
            {
                float canto = m.Width * 0.46f, pequeno = m.Width * 0.06f;
                Botoes(Arredondado(Caixa(0, 0, 0.47f, 0.4f), canto, pequeno, pequeno, pequeno),
                    Arredondado(Caixa(0.53f, 0, 0.47f, 0.4f), pequeno, canto, pequeno, pequeno), Caixa(0.42f, 0.09f, 0.16f, 0.22f));
                Lado(6, Arredondado(Caixa(-0.06f, 0.46f, 0.17f, 0.13f), m.Width * 0.068f));
                Lado(5, Arredondado(Caixa(-0.06f, 0.62f, 0.17f, 0.13f), m.Width * 0.068f));
                return Arredondado(m, canto, canto, canto, canto);
            }
        }
    }

    private static GraphicsPath Arredondado(RectangleF r, float raio) => Arredondado(r, raio, raio, raio, raio);

    private static GraphicsPath Arredondado(RectangleF r, float ce, float cd, float bd, float be)
    {
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, ce * 2, ce * 2, 180, 90);
        p.AddArc(r.Right - cd * 2, r.Y, cd * 2, cd * 2, 270, 90);
        p.AddArc(r.Right - bd * 2, r.Bottom - bd * 2, bd * 2, bd * 2, 0, 90);
        p.AddArc(r.X, r.Bottom - be * 2, be * 2, be * 2, 90, 90);
        p.CloseFigure();
        return p;
    }

    // polígono com os cantos arredondados
    private static GraphicsPath Poligono(float raio, params PointF[] pontos) => Poligono(pontos, Enumerable.Repeat(raio, pontos.Length).ToArray());

    private static GraphicsPath Poligono(PointF[] pontos, float[] raios)
    {
        static PointF Rumo(PointF de, PointF para, float parte) => new(de.X + (para.X - de.X) * parte, de.Y + (para.Y - de.Y) * parte);
        static float Parte(PointF a, PointF b, float raio) => Math.Min(0.5f, raio / Math.Max(1, MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y))));
        var p = new GraphicsPath();
        var n = pontos.Length;
        for (var i = 0; i < n; i++)
        {
            PointF v = pontos[i], antes = pontos[(i + n - 1) % n], depois = pontos[(i + 1) % n];
            var chega = Rumo(v, antes, Parte(v, antes, raios[i]));
            var sai = Rumo(v, depois, Parte(v, depois, raios[i]));
            p.AddBezier(chega, Rumo(chega, v, 0.66f), Rumo(sai, v, 0.66f), sai);       // a reta até o próximo canto entra sozinha
        }
        p.CloseFigure();
        return p;
    }

    // onde há desenho, para a janela por cima do jogo não ter fundo
    public Region Forma()
    {
        var regiao = new Region();
        regiao.MakeEmpty();
        using var caneta = new Pen(Color.Black, traco + 2) { LineJoin = LineJoin.Round };
        foreach (var forma in partes.SelectMany(p => new[] { p.Forma, p.Base }).Append(corpo))
        {
            if (forma is null) continue;
            using var folgada = (GraphicsPath)forma.Clone();
            regiao.Union(folgada);
            folgada.Widen(caneta);
            regiao.Union(folgada);
        }
        return regiao;
    }

    // Lê o estado das teclas escolhidas (só delas; nada é guardado). Devolve true quando o desenho mudou.
    public bool Ler(bool permitido)
    {
        var mudou = false;
        for (var i = 0; i < partes.Count; i++)
        {
            var agora = permitido && Apertada(partes[i].Codigo);
            mudou |= agora != apertadas[i];
            apertadas[i] = agora;
        }
        if (mudou) Desenhar();
        return mudou;
    }

    // acende as teclas dadas, para os desenhos de amostra
    public void Marcar(params int[] codigos)
    {
        for (var i = 0; i < partes.Count; i++) apertadas[i] = codigos.Contains(partes[i].Codigo);
        Desenhar();
    }

    private static bool Apertada(int codigo)
    {
#if AUTOTESTE
        if (Simuladas is not null) return Simuladas.Contains(codigo);
#endif
        return (GetAsyncKeyState(codigo) & 0x8000) != 0;
    }

    private void Desenhar()
    {
        using (var tela = Graphics.FromImage(imagem))
        {
            tela.Clear(Color.Transparent);
            tela.SmoothingMode = SmoothingMode.AntiAlias;
            tela.PixelOffsetMode = PixelOffsetMode.HighQuality;

            // parte: de 0 a 255, já pesada pela transparência escolhida
            Color Com(int parte, Color qual) => Color.FromArgb((int)Math.Clamp(parte * alfa, 0, 255), qual);
            // a janela por cima do jogo não tem transparência por ponto: o traço fraco vira mistura com o fundo
            Color Traco(int parte, Color frente, Color fundo) => !opaco ? Com(parte, frente) : Color.FromArgb(
                (frente.R * parte + fundo.R * (255 - parte)) / 255, (frente.G * parte + fundo.G * (255 - parte)) / 255, (frente.B * parte + fundo.B * (255 - parte)) / 255);
            var escuro = Color.FromArgb(0x0E, 0x12, 0x22);
            var claro = Color.White;

            var (fundo, forca, corDoTraco, forcaDoTraco) = estilo switch
            {
                EstiloTeclas.Contorno => (Color.Black, 55, claro, 240),
                EstiloTeclas.Riscado => (escuro, 130, Color.FromArgb(0xF4, 0xF1, 0xE4), 230),
                EstiloTeclas.Tatico => (Color.FromArgb(0x08, 0x0A, 0x12), 205, cor, 215),
                EstiloTeclas.Retro => (Color.FromArgb(0x2B, 0x32, 0x52), 240, claro, 90),
                EstiloTeclas.Veloz => (Color.FromArgb(0x04, 0x05, 0x09), 205, claro, 205),
                _ => (escuro, 190, claro, 120),
            };
            var fundoSemTransparencia = estilo == EstiloTeclas.Retro ? fundo : escuro;
            using var solto = new SolidBrush(opaco ? fundoSemTransparencia : Com(forca, fundo));
            using var aceso = new SolidBrush(opaco ? cor : Color.FromArgb((int)Math.Min(255, 255 * alfa * 1.2f), cor));
            using var fundoDoMouse = new SolidBrush(opaco ? Color.FromArgb(0x17, 0x1D, 0x33) : Com(forca * 3 / 4, fundo));
            using var sombra = new SolidBrush(opaco ? Color.FromArgb(0x06, 0x08, 0x10) : Com(235, Color.FromArgb(0x06, 0x08, 0x10)));
            using var contorno = new Pen(Traco(forcaDoTraco, corDoTraco, fundoSemTransparencia), traco) { LineJoin = LineJoin.Round };
            using var contornoAceso = new Pen(Com(240, claro), traco * 1.15f) { LineJoin = LineJoin.Round };
            using var rabisco = new Pen(Traco(95, corDoTraco, fundoSemTransparencia), Math.Max(1, traco * 0.6f)) { LineJoin = LineJoin.Round };
            using var tinta = new SolidBrush(Com(240, claro));
            // letra escura quando a cor escolhida é clara (amarelo, branco)
            using var tintaNaCor = new SolidBrush(0.299 * cor.R + 0.587 * cor.G + 0.114 * cor.B > 172 ? escuro : Com(250, claro));
            // o mouse leva um traço mais fino: as peças dele ficam muito perto umas das outras
            using var contornoDoMouse = new Pen(contorno.Color, Math.Max(1, traco * 0.75f)) { LineJoin = LineJoin.Round };

            void Riscar(GraphicsPath forma)
            {
                if (estilo != EstiloTeclas.Riscado) return;
                var antes = tela.Save();
                tela.TranslateTransform(unidade * 0.045f, -unidade * 0.035f);
                tela.DrawPath(rabisco, forma);
                tela.Restore(antes);
            }

            if (corpo is not null)
            {
                tela.FillPath(fundoDoMouse, corpo);
                tela.DrawPath(contornoDoMouse, corpo);
                Riscar(corpo);
            }
            for (var i = 0; i < partes.Count; i++)
            {
                var p = partes[i];
                var apertada = apertadas[i];
                if (p.Base is not null) tela.FillPath(sombra, p.Base);
                if (apertada && p.Base is not null) tela.TranslateTransform(afundar.X, afundar.Y);
                tela.FillPath(apertada ? aceso : solto, p.Forma);
                tela.DrawPath(apertada ? contornoAceso : p.Codigo < 7 ? contornoDoMouse : contorno, p.Forma);
                Riscar(p.Forma);
                if (p.Letra is not null) tela.FillPath(apertada ? tintaNaCor : tinta, p.Letra);
                tela.ResetTransform();
            }
        }

        var travado = imagem.LockBits(new Rectangle(0, 0, Largura, Altura), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        Marshal.Copy(travado.Scan0, Pontos, 0, Pontos.Length);
        imagem.UnlockBits(travado);
    }

    // o canto onde o desenho entra numa área: fx/fy de 0 a 1, com uma folga das bordas
    public (int X, int Y) Lugar(double fx, double fy, int larguraDaTela, int alturaDaTela)
    {
        var folga = alturaDaTela / 40;
        var x = folga + (int)Math.Round((larguraDaTela - Largura - 2 * folga) * Math.Clamp(fx, 0, 1));
        var y = folga + (int)Math.Round((alturaDaTela - Altura - 2 * folga) * Math.Clamp(fy, 0, 1));
        return (Math.Max(0, x), Math.Max(0, y));
    }

    public void Dispose()
    {
        foreach (var p in partes)
        {
            p.Forma.Dispose();
            p.Base?.Dispose();
            p.Letra?.Dispose();
        }
        corpo?.Dispose();
        imagem.Dispose();
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int codigo);
}
