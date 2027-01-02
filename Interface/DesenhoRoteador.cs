using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace FreeNorth.Interface;

// Desenho 3D do roteador, só contornos brancos e meio transparentes.
// Analisando: um radar. Depois: começa bem de perto, se afasta girando, abre as antenas e fica rodando.
public sealed class DesenhoRoteador : FrameworkElement
{
    private enum Fase { Vazio, Analisando, Mostrando }

    // linhas, faces e luzes do modelo, em centímetros (x para o lado, y para cima, z para a frente)
    private sealed class Malha
    {
        public readonly List<(Point3D A, Point3D B, double Peso)> Linhas = new();
        public readonly List<Point3D[]> Faces = new();
        public readonly List<Point3D> Luzes = new();
        public Vector3D FrenteDasLuzes = new(0, 0, 1);

        public void Traco(bool fechado, double peso, params Point3D[] p)
        {
            for (var i = 0; i + 1 < p.Length; i++) Linhas.Add((p[i], p[i + 1], peso));
            if (fechado) Linhas.Add((p[^1], p[0], peso));
        }
    }

    private Fase fase = Fase.Vazio;
    private Forma? forma;
    private Point3D centro;
    private double raio = 1, meiaLargura = 1, meiaAltura = 1;
    private readonly Stopwatch relogio = new();
    private double ultimoQuadro, giroDaMao, pegouEm, giroAoPegar;
    private double? congelado;
    private bool ligado;
    private readonly Dictionary<int, Pen> canetas = new();

    public bool Animar { get; set; } = true;
    public bool Miniatura { get; init; }
    public double? Instante { get; set; }     // fixa o tempo da animação (miniaturas e testes)

    public DesenhoRoteador()
    {
        ClipToBounds = true;
        Loaded += (_, _) => Ligar();
        Unloaded += (_, _) => Desligar();
        IsVisibleChanged += (_, _) => { if (IsVisible) Ligar(); else Desligar(); };
    }

    public void Analisar()
    {
        fase = Fase.Analisando;
        adiantado = 0;
        Recomecar();
    }

    // com a apresentação: de perto, se afastando
    public void Mostrar(Forma nova) => Por(nova, 0);

    // já aberto e girando, sem a apresentação
    public void Abrir(Forma nova) => Por(nova, Apresentacao);

    private void Por(Forma nova, double desde)
    {
        forma = nova;
        fase = Fase.Mostrando;
        giroDaMao = 0;
        adiantado = desde;
        Enquadrar();
        Recomecar();
    }

    private void Recomecar()
    {
        relogio.Restart();
        ultimoQuadro = 0;
        Ligar();
        InvalidateVisual();
    }

    private void Ligar()
    {
        if (ligado || !Animar || Miniatura || !IsVisible || fase == Fase.Vazio) return;
        CompositionTarget.Rendering += Quadro;
        ligado = true;
    }

    private void Desligar()
    {
        if (!ligado) return;
        CompositionTarget.Rendering -= Quadro;
        ligado = false;
    }

    // 30 quadros por segundo bastam, e o giro para com a janela minimizada ou atrás de outra
    private void Quadro(object? origem, EventArgs e)
    {
        var agora = relogio.Elapsed.TotalSeconds;
        var janela = Window.GetWindow(this);
        if (agora - ultimoQuadro < 0.030 || janela is { WindowState: WindowState.Minimized }) return;
        // a apresentação vai até o fim; depois dela, só gira com a janela na frente
        if (fase == Fase.Mostrando && Tempo > Apresentacao + 1 && janela is { IsActive: false }) return;
        ultimoQuadro = agora;
        InvalidateVisual();
    }

    // ---- girar com o mouse ----

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Miniatura || fase != Fase.Mostrando) return;
        (pegouEm, giroAoPegar, congelado) = (e.GetPosition(this).X, giroDaMao, Tempo);
        CaptureMouse();
        Cursor = Cursors.SizeWE;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (congelado is null) return;
        giroDaMao = giroAoPegar + (e.GetPosition(this).X - pegouEm) * 0.6;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (congelado is not { } parado) return;
        giroDaMao += Pose(parado).Giro - Pose(Tempo).Giro;      // continua de onde a mão soltou
        congelado = null;
        Cursor = null;
    }

    // ---- câmera ----

    private const double Apresentacao = 3.6;     // segundos até ficar só girando
    private double adiantado;

    private double Tempo => Instante ?? (Animar ? relogio.Elapsed.TotalSeconds + adiantado : 60);

    private static double Entre(double a, double b, double u) => a + (b - a) * u;
    private static double Suave(double x) => 1 - Math.Pow(1 - Math.Clamp(x, 0, 1), 3);
    private static double SuaveNasPontas(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;
    }
    // passa um pouquinho e volta, como uma dobradiça
    private static double ComVolta(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return 1 + 2.4 * Math.Pow(x - 1, 3) + 1.4 * Math.Pow(x - 1, 2);
    }

    private (double Giro, double Inclinacao, double Zoom, double Caminho, double Traçado, double Abertura) Pose(double t)
    {
        if (Miniatura) return (28, 22, 1, 1, 1, 1);
        if (!Animar && Instante is null) return (25, 20, 1, 1, 1, 1);
        if (t < 1.1) return (-28 + 10 * t, 12, 3.1, 0, Suave(t / 0.95), 0);
        if (t < 3.6)
        {
            var u = SuaveNasPontas((t - 1.1) / 2.5);
            return (Entre(-17, 385, u), Entre(12, 20, u), Math.Exp(Entre(Math.Log(3.1), 0, u)), u, 1, ComVolta(SuaveNasPontas((t - 2.0) / 1.5)));
        }
        var s = t - Apresentacao;
        return (385 + 16 * (s - (1 - Math.Exp(-s))), 20, 1, 1, 1, 1);
    }

    // ---- desenho ----

    protected override void OnRender(DrawingContext tela)
    {
        double w = ActualWidth, h = ActualHeight;
        tela.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (w < 10 || h < 10) return;
        var t = congelado ?? Tempo;

        if (fase == Fase.Analisando) Radar(tela, w, h, t);
        else if (fase == Fase.Mostrando && forma is not null) Roteador(tela, w, h, t);
    }

    private static Brush Branco(byte alfa)
    {
        var pincel = new SolidColorBrush(Color.FromArgb(alfa, 255, 255, 255));
        pincel.Freeze();
        return pincel;
    }

    private Pen Caneta(double alfa, double grossura)
    {
        var nivel = (int)Math.Round(Math.Clamp(alfa, 0, 1) * 32);
        var chave = nivel * 100 + (int)(grossura * 10);
        if (canetas.TryGetValue(chave, out var caneta)) return caneta;
        caneta = new Pen(Branco((byte)(nivel * 255 / 32)), grossura) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        caneta.Freeze();
        return canetas[chave] = caneta;
    }

    private void Radar(DrawingContext tela, double w, double h, double t)
    {
        var meio = new Point(w / 2, h / 2);
        var r = Math.Min(w, h) * 0.44;
        for (var i = 1; i <= 3; i++) tela.DrawEllipse(null, Caneta(0.09, 1), meio, r * i / 3, r * i / 3);
        tela.DrawLine(Caneta(0.07, 1), new Point(meio.X - r, meio.Y), new Point(meio.X + r, meio.Y));
        tela.DrawLine(Caneta(0.07, 1), new Point(meio.X, meio.Y - r), new Point(meio.X, meio.Y + r));

        for (var i = 0; i < 3; i++)
        {
            var onda = (t * 0.55 + i / 3.0) % 1;
            tela.DrawEllipse(null, Caneta((1 - onda) * 0.6, 1.4), meio, r * onda, r * onda);
        }

        var varredura = t * 3.6;
        for (var i = 0; i < 34; i++)
        {
            var a = varredura - i * 0.028;
            tela.DrawLine(Caneta(0.5 * (1 - i / 34.0), 1.2), meio, new Point(meio.X + r * Math.Cos(a), meio.Y + r * Math.Sin(a)));
        }

        // pontinhos que acendem quando a varredura passa
        foreach (var (angulo, distancia) in new[] { (0.7, 0.62), (2.5, 0.84), (3.9, 0.45), (5.4, 0.74) })
        {
            var desde = ((varredura - angulo) % (Math.PI * 2) + Math.PI * 2) % (Math.PI * 2);
            var brilho = Math.Max(0, 1 - desde / 3.2);
            if (brilho <= 0.02) continue;
            var onde = new Point(meio.X + r * distancia * Math.Cos(angulo), meio.Y + r * distancia * Math.Sin(angulo));
            tela.DrawEllipse(Branco((byte)(220 * brilho)), null, onde, 3, 3);
        }
        tela.DrawEllipse(Branco(230), null, meio, 4, 4);
    }

    private void Enquadrar()
    {
        var malha = Montar(forma!, 1);
        double x0 = 1e9, x1 = -1e9, y0 = 1e9, y1 = -1e9, z0 = 1e9, z1 = -1e9;
        foreach (var (a, b, _) in malha.Linhas)
            foreach (var p in new[] { a, b })
            {
                x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X);
                y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y);
                z0 = Math.Min(z0, p.Z); z1 = Math.Max(z1, p.Z);
            }
        centro = new Point3D((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2);
        (meiaLargura, meiaAltura) = (0, (y1 - y0) / 2);
        foreach (var (a, b, _) in malha.Linhas)
            foreach (var p in new[] { a, b })
                meiaLargura = Math.Max(meiaLargura, Math.Sqrt(Math.Pow(p.X - centro.X, 2) + Math.Pow(p.Z - centro.Z, 2)));
        raio = Math.Max(meiaLargura, meiaAltura);
    }

    private void Roteador(DrawingContext tela, double w, double h, double t)
    {
        var pose = Pose(t);
        var malha = Montar(forma!, pose.Abertura);

        var perto = new Point3D(0, forma!.Corpo == Corpo.EmPe ? 0 : -forma.Altura * 0.08, forma.Fundo / 2);
        var alvo = new Point3D(Entre(perto.X, centro.X, pose.Caminho), Entre(perto.Y, centro.Y, pose.Caminho), Entre(perto.Z, centro.Z, pose.Caminho));

        var giro = Matrix3D.Identity;
        giro.Translate(new Vector3D(-alvo.X, -alvo.Y, -alvo.Z));
        giro.Rotate(new Quaternion(new Vector3D(0, 1, 0), (pose.Giro + giroDaMao) % 360));
        giro.Rotate(new Quaternion(new Vector3D(1, 0, 0), pose.Inclinacao));

        var distancia = raio * 5.5;
        var folga = Miniatura ? 0.90 : 0.80;
        var escala = Math.Min(w / 2 * folga / meiaLargura, h / 2 * folga / (meiaAltura * 0.94 + meiaLargura * 0.36)) * pose.Zoom;

        (Point Ponto, double Fundo) Projetar(Point3D p)
        {
            var q = giro.Transform(p);
            var k = distancia / Math.Max(distancia * 0.2, distancia - q.Z);
            return (new Point(w / 2 + q.X * escala * k, h / 2 - q.Y * escala * k), q.Z);
        }

        // quanto mais perto de quem olha, mais forte a linha
        double Forca(double fundo) => 0.22 + 0.62 * Math.Clamp((fundo + raio) / (2 * raio), 0, 1);

        if (!Miniatura) Palco(tela, Projetar, t, pose.Traçado * pose.Caminho);

        var vidro = Branco((byte)((Miniatura ? 10 : 7) * pose.Traçado));
        foreach (var face in malha.Faces)
        {
            var forma3 = new StreamGeometry();
            using (var c = forma3.Open())
            {
                c.BeginFigure(Projetar(face[0]).Ponto, true, true);
                for (var i = 1; i < face.Length; i++) c.LineTo(Projetar(face[i]).Ponto, false, false);
            }
            forma3.Freeze();
            tela.DrawGeometry(vidro, null, forma3);
        }

        // o traçado aparece aos poucos, como se fosse desenhado na hora
        var total = pose.Traçado * malha.Linhas.Count;
        for (var i = 0; i < malha.Linhas.Count && i < total; i++)
        {
            var (a, b, peso) = malha.Linhas[i];
            var (pa, za) = Projetar(a);
            var (pb, zb) = Projetar(b);
            if (i + 1 > total) pb = pa + (pb - pa) * (total - i);
            var grossura = Miniatura ? (peso >= 0.9 ? 1.0 : 0.7) : peso >= 0.9 ? 1.4 : 0.9;
            tela.DrawLine(Caneta(Forca((za + zb) / 2) * (0.35 + 0.65 * peso) * (Miniatura ? 1.1 : 1), grossura), pa, pb);
        }

        if (pose.Traçado < 0.6) return;
        var olhando = giro.Transform(malha.FrenteDasLuzes).Z;
        for (var i = 0; i < malha.Luzes.Count; i++)
        {
            var (onde, _) = Projetar(malha.Luzes[i]);
            var pisca = !Miniatura && i > 0 && (int)(t * 4 + i * 1.7) % (3 + i % 4) == 0 ? 0.3 : 1.0;
            var brilho = (olhando > 0 ? 1.0 : 0.22) * pisca;
            var tamanho = (Miniatura ? 1.1 : 1.9) * Math.Sqrt(pose.Zoom);
            if (!Miniatura) tela.DrawEllipse(Branco((byte)(40 * brilho)), null, onde, tamanho * 3, tamanho * 3);
            tela.DrawEllipse(Branco((byte)(235 * brilho)), null, onde, tamanho, tamanho);
        }
    }

    // anéis no chão e ondas de sinal saindo de cima
    private void Palco(DrawingContext tela, Func<Point3D, (Point Ponto, double Fundo)> projetar, double t, double forca)
    {
        if (forca <= 0.02) return;

        void Anel(double r, double y, double alfa)
        {
            var anterior = projetar(new Point3D(centro.X + r, y, centro.Z)).Ponto;
            for (var i = 1; i <= 48; i++)
            {
                var a = i * Math.PI * 2 / 48;
                var ponto = projetar(new Point3D(centro.X + r * Math.Cos(a), y, centro.Z + r * Math.Sin(a))).Ponto;
                tela.DrawLine(Caneta(alfa, 1), anterior, ponto);
                anterior = ponto;
            }
        }

        var chao = centro.Y - meiaAltura - raio * 0.08;
        Anel(meiaLargura * 1.08, chao, 0.14 * forca);
        Anel(meiaLargura * 0.82, chao, 0.08 * forca);
        var teto = centro.Y + meiaAltura + raio * 0.05;
        for (var i = 0; i < 2; i++)
        {
            var onda = (t * 0.42 + i * 0.5) % 1;
            Anel(meiaLargura * (0.15 + 0.75 * onda), teto + raio * 0.14 * onda, (1 - onda) * 0.22 * forca);
        }
    }

    // ---- as peças ----

    private static Point3D[] Contorno(double largura, double fundo, double canto, double y, double cx = 0, double cz = 0)
    {
        var r = Math.Max(0.05, Math.Min(canto, Math.Min(largura, fundo) / 2));
        var pontos = new List<Point3D>(24);
        foreach (var (sx, sz, de) in new[] { (1, 1, 0.0), (-1, 1, 90.0), (-1, -1, 180.0), (1, -1, 270.0) })
        {
            double x = cx + sx * (largura / 2 - r), z = cz + sz * (fundo / 2 - r);
            for (var i = 0; i <= 5; i++)
            {
                var a = (de + i * 18) * Math.PI / 180;
                pontos.Add(new Point3D(x + r * Math.Cos(a), y, z + r * Math.Sin(a)));
            }
        }
        return pontos.ToArray();
    }

    // anéis empilhados (de cima para baixo) ligados pelos cantos, com as faces de vidro
    private static void Bloco(Malha m, double[] pesos, params Point3D[][] aneis)
    {
        for (var k = 0; k < aneis.Length; k++) m.Traco(true, pesos[k], aneis[k]);
        for (var k = 0; k + 1 < aneis.Length; k++)
        {
            for (var canto = 0; canto < 4; canto++)
                m.Traco(false, 0.8, aneis[k][canto * 6 + 2], aneis[k + 1][canto * 6 + 2]);
            for (var i = 0; i < 24; i += 3)
            {
                var j = (i + 3) % 24;
                m.Faces.Add(new[] { aneis[k][i], aneis[k][j], aneis[k + 1][j], aneis[k + 1][i] });
            }
        }
        m.Faces.Add(aneis[0]);
    }

    private static void Quadro2D(Malha m, double peso, double x, double y, double z, double largura, double altura) =>
        m.Traco(true, peso, new(x - largura / 2, y - altura / 2, z), new(x + largura / 2, y - altura / 2, z),
            new(x + largura / 2, y + altura / 2, z), new(x - largura / 2, y + altura / 2, z));

    // tomada de força, porta da internet e as portas de cabo
    private static void Portas(Malha m, double largura, double altura, double y, double z, int cabos)
    {
        var (w, h) = (largura * 0.07, Math.Min(1.4, altura * 0.4));
        var circulo = new Point3D[12];
        for (var i = 0; i < 12; i++)
        {
            var a = i * Math.PI / 6;
            circulo[i] = new(-largura * 0.33 + h * 0.4 * Math.Cos(a), y + h * 0.4 * Math.Sin(a), z);
        }
        m.Traco(true, 0.45, circulo);
        Quadro2D(m, 0.7, -largura * 0.17, y, z, w, h);
        for (var i = 0; i < cabos; i++) Quadro2D(m, 0.45, -largura * 0.04 + i * largura * 0.095, y, z, w, h);
    }

    // Uma antena chata presa numa dobradiça. Os ângulos vão do fechado (0) ao aberto (1).
    private static void Antena(Malha m, Point3D pe, double haste, double grossura, double virar,
        (double Fechada, double Aberta) frente, (double Fechada, double Aberta) lado, double abertura)
    {
        var matriz = Matrix3D.Identity;
        matriz.Rotate(new Quaternion(new Vector3D(1, 0, 0), Entre(frente.Fechada, frente.Aberta, abertura)));
        matriz.Rotate(new Quaternion(new Vector3D(0, 0, 1), -Entre(lado.Fechada, lado.Aberta, abertura)));
        matriz.Rotate(new Quaternion(new Vector3D(0, 1, 0), virar));
        matriz.Translate(new Vector3D(pe.X, pe.Y, pe.Z));

        var (meia, e) = (grossura / 2 + 0.15, grossura * 0.28);
        var lados = new (double X, double Y)[]
        {
            (-meia * 0.6, 1.3), (-meia, 2.8), (-meia * 0.86, haste - 0.9), (-meia * 0.5, haste),
            (meia * 0.5, haste), (meia * 0.86, haste - 0.9), (meia, 2.8), (meia * 0.6, 1.3),
        };
        var frenteDaPa = new Point3D[lados.Length];
        var costas = new Point3D[lados.Length];
        for (var i = 0; i < lados.Length; i++)
        {
            frenteDaPa[i] = matriz.Transform(new Point3D(lados[i].X, lados[i].Y, e));
            costas[i] = matriz.Transform(new Point3D(lados[i].X, lados[i].Y, -e));
        }
        m.Traco(true, 1, frenteDaPa);
        m.Traco(true, 0.5, costas);
        foreach (var i in new[] { 1, 3, 4, 6 }) m.Traco(false, 0.5, frenteDaPa[i], costas[i]);
        m.Faces.Add(frenteDaPa);

        var baixo = Contorno(meia * 1.5, e * 3.2, e, 0);
        var cima = Contorno(meia * 1.3, e * 2.8, e, 1.3);
        for (var i = 0; i < 24; i++) (baixo[i], cima[i]) = (matriz.Transform(baixo[i]), matriz.Transform(cima[i]));
        m.Traco(true, 0.45, baixo);
        m.Traco(true, 0.45, cima);
    }

    private static Malha Montar(Forma f, double abertura)
    {
        var m = new Malha();
        switch (f.Corpo)
        {
            case Corpo.Deitado: Deitado(m, f, abertura); break;
            case Corpo.EmPe: EmPe(m, f, abertura); break;
            case Corpo.Torre: Torre(m, f); break;
            case Corpo.Disco: Disco(m, f); break;
            case Corpo.Cunha: Cunha(m, f, abertura); break;
            case Corpo.Aranha: Aranha(m, f, abertura); break;
        }
        return m;
    }

    private static void Deitado(Malha m, Forma f, double abertura)
    {
        var (l, a, p) = (f.Largura, f.Altura, f.Fundo);
        Bloco(m, new[] { 1.0, 0.4, 1.0 },
            Contorno(l * 0.95, p * 0.93, f.Canto, a / 2),
            Contorno(l, p, f.Canto, a * 0.16),
            Contorno(l * 0.98, p * 0.97, f.Canto, -a / 2));

        for (var i = 0; i < 6; i++)     // saídas de ar
        {
            var z = -p * 0.30 + i * p * 0.075;
            m.Traco(false, 0.25, new Point3D(-l * 0.3, a / 2, z), new Point3D(l * 0.3, a / 2, z));
        }
        m.Traco(true, 0.5, Contorno(l * 0.2, p * 0.07, p * 0.035, a / 2, 0, p * 0.3));   // onde vai o nome

        for (var i = 0; i < f.Luzes; i++)
            m.Luzes.Add(new Point3D(f.Luzes == 1 ? 0 : -l * 0.2 + i * l * 0.4 / (f.Luzes - 1), -a * 0.12, p / 2 + 0.05));
        Quadro2D(m, 0.35, 0, -a * 0.12, p / 2, l * 0.5, a * 0.34);
        Portas(m, l, a, -a * 0.1, -p / 2, l < 14 ? 3 : 4);

        var atras = f.Antenas >= 6 ? 4 : f.Antenas;
        for (var i = 0; i < atras; i++)
        {
            var u = atras == 1 ? 0 : i / (atras - 1.0) * 2 - 1;      // -1 na esquerda, +1 na direita
            Antena(m, new Point3D(u * l * 0.43, a * 0.05, -p / 2 - 0.5), f.Haste, f.Grossura, 0,
                (87 - Math.Abs(u) * 2, -9), (0, u * 7), abertura);
        }
        for (var lado = -1; f.Antenas >= 6 && lado <= 1; lado += 2)
            Antena(m, new Point3D(lado * (l / 2 + 0.5), a * 0.05, -p * 0.08), f.Haste, f.Grossura, -lado * 90,
                (84, -12), (0, 0), abertura);
    }

    private static void EmPe(Malha m, Forma f, double abertura)
    {
        var (l, a, p) = (f.Largura, f.Altura, f.Fundo);
        Bloco(m, new[] { 1.0, 1.0 }, Contorno(l, p, f.Canto, a / 2), Contorno(l, p, f.Canto, -a / 2));
        Quadro2D(m, 0.45, 0, 0, p / 2 + 0.02, l - f.Canto * 2 - 0.8, a - 1.6);

        // apoio
        Bloco(m, new[] { 0.6, 0.8 }, Contorno(l * 0.46, p * 1.5, p * 0.5, -a / 2 - 0.4), Contorno(l * 0.62, p * 2.1, p * 0.8, -a / 2 - 1.5));

        for (var i = 0; i < 5; i++)
        {
            var y = a * 0.34 - i * a * 0.05;
            m.Traco(false, 0.25, new Point3D(-l * 0.08, y, p / 2 + 0.03), new Point3D(l * 0.32, y, p / 2 + 0.03));
        }
        for (var i = 0; i < f.Luzes; i++)
            m.Luzes.Add(new Point3D(-l * 0.3, f.Luzes == 1 ? 0 : a * 0.3 - i * a * 0.55 / (f.Luzes - 1), p / 2 + 0.06));
        Portas(m, l, 3.4, -a * 0.3, -p / 2, 4);

        for (var i = 0; i < f.Antenas; i++)
        {
            var u = f.Antenas == 1 ? 0 : i / (f.Antenas - 1.0) * 2 - 1;
            Antena(m, new Point3D(u * l * 0.42, a / 2, -p * 0.2), f.Haste, f.Grossura, 0, (0, -5), (u < 0 ? 86 : -86, u * 6), abertura);
        }
    }

    private static void Torre(Malha m, Forma f)
    {
        var (l, a) = (f.Largura, f.Altura);
        var r = l / 2;
        foreach (var (y, raio, peso) in new[]
                 { (a / 2, r * 0.96, 1.0), (a / 2, r * 0.62, 0.35), (a * 0.36, r, 0.6), (-a * 0.4, r, 0.35), (-a / 2, r * 0.98, 1.0) })
            m.Traco(true, peso, Contorno(raio * 2, raio * 2, raio, y));
        m.Faces.Add(Contorno(l * 0.96, l * 0.96, r, a / 2));
        for (var i = 0; i < 14; i++)
        {
            var (b, c) = (i * Math.PI / 7, (i + 1) * Math.PI / 7);
            Point3D Em(double angulo, double y) => new(r * Math.Cos(angulo), y, r * Math.Sin(angulo));
            m.Traco(false, i % 7 == 0 ? 0.8 : 0.22, Em(b, a / 2), Em(b, -a / 2));
            m.Faces.Add(new[] { Em(b, a / 2), Em(c, a / 2), Em(c, -a / 2), Em(b, -a / 2) });
        }
        for (var i = 0; i < f.Luzes; i++) m.Luzes.Add(new Point3D(0, -a * 0.31, r + 0.05));
        Quadro2D(m, 0.35, 0, -a * 0.22, r, l * 0.22, a * 0.05);
    }

    private static void Disco(Malha m, Forma f)
    {
        var (l, a, p) = (f.Largura, f.Altura, f.Fundo);
        Bloco(m, new[] { 0.8, 1.0, 1.0 },
            Contorno(l * 0.84, p * 0.84, f.Canto * 0.84, a / 2),
            Contorno(l, p, f.Canto, a * 0.12),
            Contorno(l * 0.94, p * 0.94, f.Canto * 0.94, -a / 2));
        m.Traco(true, 0.35, Contorno(l * 0.42, p * 0.42, Math.Min(f.Canto, l * 0.21), a / 2));
        for (var i = 0; i < f.Luzes; i++) m.Luzes.Add(new Point3D(0, -a * 0.2, p / 2 + 0.05));
        Portas(m, l, a, -a * 0.18, -p / 2, 2);
    }

    private static void Cunha(Malha m, Forma f, double abertura)
    {
        var (l, a, p) = (f.Largura, f.Altura, f.Fundo);
        var baixo = new Point3D[] { new(l * 0.36, -a / 2, p / 2), new(-l * 0.36, -a / 2, p / 2), new(-l / 2, -a / 2, -p / 2), new(l / 2, -a / 2, -p / 2) };
        var cima = new Point3D[] { new(l * 0.29, -a * 0.1, p * 0.42), new(-l * 0.29, -a * 0.1, p * 0.42), new(-l * 0.43, a / 2, -p * 0.42), new(l * 0.43, a / 2, -p * 0.42) };
        m.Traco(true, 1, cima);
        m.Traco(true, 1, baixo);
        m.Faces.Add(cima);
        for (var i = 0; i < 4; i++)
        {
            m.Traco(false, 0.9, cima[i], baixo[i]);
            m.Faces.Add(new[] { cima[i], cima[(i + 1) % 4], baixo[(i + 1) % 4], baixo[i] });
        }
        for (var lado = -1; lado <= 1; lado += 2)       // vincos em V
        {
            m.Traco(false, 0.6, new Point3D(lado * l * 0.04, -a * 0.1, p * 0.42), new Point3D(lado * l * 0.2, a / 2, -p * 0.42));
            m.Traco(false, 0.3, new Point3D(lado * l * 0.14, -a * 0.1, p * 0.42), new Point3D(lado * l * 0.31, a / 2, -p * 0.42));
        }
        for (var i = 0; i < f.Luzes; i++)
            m.Luzes.Add(new Point3D(-l * 0.2 + i * l * 0.4 / Math.Max(1, f.Luzes - 1), -a * 0.3, p * 0.465));
        Portas(m, l, a, -a * 0.18, -p / 2 - 0.02, 4);
        for (var i = 0; i < f.Antenas; i++)
        {
            var u = f.Antenas == 1 ? 0 : i / (f.Antenas - 1.0) * 2 - 1;
            Antena(m, new Point3D(u * l * 0.42, a * 0.18, -p / 2 - 0.4), f.Haste, f.Grossura, 0, (80, -14), (0, u * 14), abertura);
        }
    }

    private static void Aranha(Malha m, Forma f, double abertura)
    {
        var (l, a, p) = (f.Largura, f.Altura, f.Fundo);
        Bloco(m, new[] { 1.0, 0.5, 1.0 },
            Contorno(l * 0.74, p * 0.74, f.Canto, a / 2),
            Contorno(l, p, f.Canto, 0),
            Contorno(l * 0.9, p * 0.9, f.Canto, -a / 2));

        // losango e riscos no tampo
        var y = a / 2 + 0.02;
        m.Traco(true, 0.8, new(0, y, p * 0.2), new(-l * 0.2, y, 0), new(0, y, -p * 0.2), new(l * 0.2, y, 0));
        m.Traco(true, 0.4, new(0, y, p * 0.1), new(-l * 0.1, y, 0), new(0, y, -p * 0.1), new(l * 0.1, y, 0));
        for (var lado = -1; lado <= 1; lado += 2)
            for (var i = 0; i < 3; i++)
                m.Traco(false, 0.35, new Point3D(lado * l * (0.22 + i * 0.045), y, -p * 0.24), new Point3D(lado * l * (0.22 + i * 0.045), y, p * 0.24));

        for (var i = 0; i < f.Luzes; i++)
            m.Luzes.Add(new Point3D(-l * 0.18 + i * l * 0.36 / Math.Max(1, f.Luzes - 1), -a * 0.16, p * 0.485));
        Portas(m, l, a * 0.8, -a * 0.16, -p * 0.48, 4);

        for (var lado = -1; lado <= 1; lado += 2)
        {
            foreach (var z in new[] { -0.28, 0.0, 0.28 })
                Antena(m, new Point3D(lado * (l / 2 + 0.3), 0, z * p), f.Haste, f.Grossura, -lado * 90, (82, -24), (0, z * 30 * lado), abertura);
            Antena(m, new Point3D(lado * l * 0.22, 0, -p / 2 - 0.3), f.Haste, f.Grossura, 0, (82, -24), (0, lado * 8), abertura);
        }
    }
}
