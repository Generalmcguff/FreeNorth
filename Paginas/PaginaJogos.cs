using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FreeNorth.Interface;
using FreeNorth.Nucleo;
using static FreeNorth.Nucleo.Idioma;

namespace FreeNorth.Paginas;

public sealed class PaginaJogos : Pagina
{
    private readonly WrapPanel ladrilhos = new() { Margin = new Thickness(-6, 12, -6, 0) };
    private readonly StackPanel detalhe = new();
    private readonly string grupo = Guid.NewGuid().ToString("N");
    private string escolhido = "roblox";
    private string? aberto;

    public PaginaJogos(MainWindow janela) : base(janela, T("Jogos"), T("Perfis prontos. O Free North reconhece o jogo quando ele abre."))
    {
        Conteudo.Children.Add(ladrilhos);
        Conteudo.Children.Add(detalhe);
    }

    public override void AoMostrar() => Montar();

    public override void AoAtualizar(Instantaneo foto)
    {
        if (aberto == foto.Jogo?.Id) return;
        aberto = foto.Jogo?.Id;
        Montar();
    }

    private void Montar()
    {
        var jogos = Catalogo.Todos(Config);
        if (jogos.All(j => j.Id != escolhido)) escolhido = jogos[0].Id;

        ladrilhos.Children.Clear();
        foreach (var jogo in jogos)
        {
            var sigla = new Border
            {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(11), HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Temas.Cor(jogo.Cor)),
                Child = new TextBlock
                {
                    Text = jogo.Sigla, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 12.5,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var nome = Ui.Texto(jogo.Nome, 12, negrito: true);
            nome.Margin = new Thickness(0, 8, 0, 0);
            nome.TextWrapping = TextWrapping.NoWrap;
            nome.TextTrimming = TextTrimming.CharacterEllipsis;
            var situacao = jogo.Id == aberto ? Ui.Texto(T("Aberto agora"), 11, "Bom")
                : Ui.Suave(Config.Perfil(jogo.Id).Ativo ? T("Perfil ligado") : T("Desligado"), 11);

            var ladrilho = new RadioButton
            {
                Width = 134, Height = 108, GroupName = grupo, IsChecked = jogo.Id == escolhido,
                Content = Ui.Pilha(sigla, nome, situacao), ToolTip = jogo.Nome,
            };
            ladrilho.SetResourceReference(StyleProperty, "Ladrilho");
            var atual = jogo;
            ladrilho.Checked += (_, _) => { escolhido = atual.Id; Detalhar(atual); };
            ladrilhos.Children.Add(ladrilho);
        }

        var novo = Ui.Botao("", Adicionar, principal: false);
        var mais = Ui.Texto("+", 26, "TextoSuave");
        var legenda = Ui.Texto(T("Adicionar jogo"), 12);
        mais.HorizontalAlignment = legenda.HorizontalAlignment = HorizontalAlignment.Center;
        novo.Content = Ui.Pilha(mais, legenda);
        System.Windows.Automation.AutomationProperties.SetName(novo, T("Adicionar jogo"));
        novo.Padding = new Thickness(6);
        novo.Width = 134;
        novo.Height = 108;
        novo.Margin = new Thickness(6);
        ladrilhos.Children.Add(novo);

        Detalhar(jogos.First(j => j.Id == escolhido));
    }

    private void Detalhar(Jogo jogo)
    {
        var perfil = Config.Perfil(jogo.Id);
        void Mudar(Action<PerfilJogo> mudanca) => Config.MudarPerfil(jogo.Id, mudanca);

        var opcoes = Ui.Pilha(
            Ui.Titulo(F($"Perfil: {jogo.Nome}")),
            Ui.Suave(T("Reconhecido por ") + string.Join(", ", jogo.Executaveis), 11.5),
            Ui.Linha(T("Otimizar este jogo"), T("Desligado, o Free North ignora o jogo."), Ui.Chave(perfil.Ativo, v => Mudar(p => p.Ativo = v))));

        // 0 = segue o padrão geral; os outros são os modos na ordem da lista
        var modos = Ui.Segmentos(new[] { T("Padrão"), T("Não mexer"), T("Economia"), T("Congelar"), T("Fechar") },
            perfil.Modo is { } m ? (int)m + 1 : 0,
            i => Mudar(p => p.Modo = i == 0 ? null : (ModoFundo)(i - 1)));
        modos.Margin = new Thickness(0, 6, 0, 0);
        opcoes.Children.Add(new Border
        {
            Padding = new Thickness(0, 11, 0, 5),
            Child = Ui.Pilha(Ui.Texto(T("Apps em segundo plano neste jogo"), 13.5),
                Ui.Suave(T("\"Padrão\" segue o que você escolheu na tela Otimizar."), 12), modos),
        });

        opcoes.Children.Add(Ui.Linha(T("Prioridade acima do normal"), T("O processador atende o jogo primeiro. Alguns anti-cheats não deixam."),
            Ui.Chave(perfil.PrioridadeAlta, v => Mudar(p => p.PrioridadeAlta = v))));
        opcoes.Children.Add(Ui.Linha(T("Plano de energia Alto desempenho"), T("Volta ao seu plano quando o jogo fecha."),
            Ui.Chave(perfil.PlanoDesempenho, v => Mudar(p => p.PlanoDesempenho = v))));
        opcoes.Children.Add(Ui.Linha(T("Placa de vídeo de alto desempenho"), T("Importa em notebooks com duas placas. Vale da próxima vez que o jogo abrir."),
            Ui.Chave(perfil.GpuDesempenho, v => Mudar(p => p.GpuDesempenho = v))));
        opcoes.Children.Add(Ui.Linha(T("Desligar otimizações de tela cheia"), T("Para testar: ajuda em alguns PCs e em outros não. Vale da próxima vez."),
            Ui.Chave(perfil.SemTelaCheiaOtimizada, v => Mudar(p => p.SemTelaCheiaOtimizada = v)), separar: false));

        if (jogo.Adicionado)
        {
            var remover = Ui.Botao(T("Remover este jogo"), () =>
            {
                Config.Adicionados = Config.Adicionados.Where(a => "meu:" + a.Executavel.ToLowerInvariant() != jogo.Id).ToList();
                Config.Salvar();
                Montar();
            }, principal: false);
            remover.HorizontalAlignment = HorizontalAlignment.Left;
            remover.Margin = new Thickness(0, 8, 0, 0);
            opcoes.Children.Add(remover);
        }

        var dicas = Ui.Pilha(Ui.Titulo(T("Ajustes recomendados dentro do jogo")));
        foreach (var dica in jogo.Dicas)
        {
            var linha = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
            var icone = Ui.Icone("\uE76C", 11, "Destaque");
            icone.Margin = new Thickness(0, 4, 10, 0);
            icone.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(icone, Dock.Left);
            linha.Children.Add(icone);
            linha.Children.Add(Ui.Texto(dica, 13));
            dicas.Children.Add(linha);
        }
        // no Roblox os cartões de cima mudam arquivos dele: a frase não pode dizer o contrário
        var nota = Ui.Suave(jogo.Id == "roblox"
            ? T("Estes ajustes são no menu do próprio jogo. É daqui que vem o maior ganho de FPS.")
            : T("O Free North não mexe nos arquivos do jogo: faça estes ajustes no menu dele. É daqui que vem o maior ganho de FPS."), 11.5);
        nota.Margin = new Thickness(0, 8, 0, 0);
        dicas.Children.Add(nota);

        detalhe.Children.Clear();
        if (jogo.Id == "roblox")
        {
            detalhe.Children.Add(Ui.Cartao(FpsDoRoblox()));
            detalhe.Children.Add(AjustesDoRoblox());
        }
        detalhe.Children.Add(Ui.Cartao(dicas));
        detalhe.Children.Add(Ui.Cartao(opcoes));
    }

    private UIElement FpsDoRoblox()
    {
        var situacao = Ui.Suave("", 12);
        situacao.Margin = new Thickness(0, 8, 0, 0);
        void Aplicar()
        {
            Config.Salvar();
            var (texto, cor) = Roblox.Aplicar(Config) switch
            {
                SituacaoRoblox.Aplicado => (T("Aplicado. Abra o Roblox e confira o FPS com Shift + F5."), "Bom"),
                SituacaoRoblox.EsperandoFechar => (T("O Roblox está aberto: vale quando você fechar e abrir de novo."), "TextoSuave"),
                SituacaoRoblox.SemArquivo => (T("Abra e feche o Roblox uma vez para ele criar as configurações; o Free North aplica sozinho."), "TextoSuave"),
                SituacaoRoblox.NaoInstalado => (T("Não achei o Roblox instalado neste usuário."), "Perigo"),
                SituacaoRoblox.Falhou => (T("Não consegui mudar os arquivos do Roblox. Detalhes em registro.txt."), "Perigo"),
                _ => (T("Desligado: o Roblox usa o limite escolhido no menu dele."), "TextoSuave"),
            };
            situacao.Text = texto;
            situacao.SetResourceReference(TextBlock.ForegroundProperty, cor);
        }

        var rotulos = Roblox.Limites.Select(l => l == Roblox.SemLimite ? T("Sem limite") : l + " fps").ToArray();
        var limite = Ui.Segmentos(rotulos, Math.Max(0, Array.IndexOf(Roblox.Limites, Config.RobloxLimite)), i =>
        {
            Config.RobloxLimite = Roblox.Limites[i];
            Aplicar();
        });
        var chave = Ui.Chave(Config.RobloxFps, v => { Config.RobloxFps = v; Aplicar(); });
        System.Windows.Automation.AutomationProperties.SetAutomationId(chave, "Jogos_robloxFps");
        var cartao = Ui.Pilha(
            Ui.Titulo(T("Desbloquear o FPS do Roblox")),
            Ui.Linha(T("Passar do limite do Roblox"), T("Muda o limite de quadros nas configurações do próprio Roblox. Nada é injetado no jogo. Com isto ligado, não mexa na Taxa máxima de quadros no menu dele."), chave),
            limite,
            situacao);
        Aplicar();
        return cartao;
    }

    // As FastFlags que o Roblox libera, em forma de chaves, com dois conjuntos prontos.
    private ContentControl AjustesDoRoblox()
    {
        var cartao = Ui.Cartao(new StackPanel());
        Preencher();
        return cartao;

        void Preencher()
        {
            var ajustes = new[]
            {
                ("grama", T("Sem grama"), T("Tira a grama do terreno.")),
                ("texturas", T("Texturas leves"), T("Texturas em qualidade menor: usa menos memória de vídeo.")),
                ("bordas", T("Sem suavizar as bordas"), T("Desliga o anti-aliasing. As bordas ficam serrilhadas.")),
                ("detalhe", T("Peças com menos detalhe"), T("Peças unidas ficam mais simples quando estão longe.")),
                ("qualidade", T("Gráficos no mínimo"), T("Trava a qualidade no nível 1, mesmo que o menu do jogo mostre outra.")),
                ("ceu", T("Céu liso"), T("Troca o céu por um cinza liso.")),
                ("luz", T("Luz parada"), T("A iluminação para de ser recalculada. Pode deixar sombras erradas em jogos com dia e noite.")),
            };
            bool E(string[] conjunto) => conjunto.Length == Config.RobloxAjustes.Count && conjunto.All(Config.RobloxAjustes.Contains);

            var pilha = Ui.Pilha(
                Ui.Titulo(T("Mais FPS no Roblox (FastFlags)")),
                Ui.Suave(T("Só as FastFlags que o próprio Roblox libera: as outras ele ignora. Nada é injetado no jogo, e desligar devolve o que estava antes. O ganho depende do jogo e do PC."), 12));
            var conjuntos = Ui.Segmentos(new[] { T("Nenhum"), T("Equilibrado"), T("Máximo de FPS") },
                Config.RobloxAjustes.Count == 0 ? 0 : E(Roblox.Equilibrado) ? 1 : E(Roblox.Maximo) ? 2 : -1,
                i => Escolher(i == 0 ? Array.Empty<string>() : i == 1 ? Roblox.Equilibrado : Roblox.Maximo));
            conjuntos.Margin = new Thickness(0, 10, 0, 4);
            for (var i = 0; i < conjuntos.Children.Count; i++) System.Windows.Automation.AutomationProperties.SetAutomationId(conjuntos.Children[i], "Jogos_conjunto_" + i);
            pilha.Children.Add(conjuntos);

            foreach (var (id, nome, descricao) in ajustes)
            {
                var chave = Ui.Chave(Config.RobloxAjustes.Contains(id),
                    v => Escolher(v ? Config.RobloxAjustes.Append(id) : Config.RobloxAjustes.Where(x => x != id)));
                System.Windows.Automation.AutomationProperties.SetAutomationId(chave, "Jogos_ajuste_" + id);
                pilha.Children.Add(Ui.Linha(nome, descricao, chave));
            }

            var (texto, cor) = !Roblox.Instalado ? (T("Não achei o Roblox instalado neste usuário."), "Perigo")
                : Config.RobloxAjustes.Count == 0 ? (T("Nenhum ajuste ligado."), "TextoSuave")
                : (T("Vale da próxima vez que o Roblox abrir. Depois de uma atualização dele, pode ser preciso abrir duas vezes."), "Bom");
            var situacao = Ui.Texto(texto, 12, cor);
            situacao.Margin = new Thickness(0, 8, 0, 0);
            pilha.Children.Add(situacao);
            cartao.Content = pilha;
        }

        void Escolher(System.Collections.Generic.IEnumerable<string> ids)
        {
            Config.RobloxAjustes = ids.Distinct().ToList();
            Config.Salvar();
            if (Roblox.Aplicar(Config) == SituacaoRoblox.Falhou) Janela.Avisar(T("Não consegui mudar os arquivos do Roblox. Detalhes em registro.txt."));
            Preencher();
        }
    }

    private void Adicionar()
    {
        var janela = new Microsoft.Win32.OpenFileDialog { Filter = T("Programas (*.exe)|*.exe"), Title = T("Escolha o .exe do jogo") };
        if (janela.ShowDialog() != true) return;

        var caminho = janela.FileName;
        var arquivo = Path.GetFileNameWithoutExtension(caminho);
        if (Catalogo.Todos(Config).Any(j => j.CombinaNome(arquivo)))
        {
            Janela.Avisar(T("Este jogo já está na lista"));
            return;
        }
        var produto = FileVersionInfo.GetVersionInfo(caminho).ProductName;
        var nome = string.IsNullOrWhiteSpace(produto) ? arquivo : produto.Trim();
        Config.Adicionados = Config.Adicionados.Append(new JogoAdicionado { Nome = nome, Executavel = caminho }).ToList();
        Config.Salvar();
        escolhido = "meu:" + caminho.ToLowerInvariant();
        Montar();
    }
}
