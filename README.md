# Free North

Otimizador de jogos para Windows 10 e 11: reconhece o jogo aberto, congela os outros aplicativos, mostra FPS, ping e processador numa barra no topo, grava a tela, salva e edita clipes e guarda o histórico de cada partida.

**[Baixar o instalador](../../releases/latest/download/FreeNorthSetup.exe)**

O instalador baixa sempre a versão mais nova e, se faltar, o .NET 10 da Microsoft. O programa procura atualizações toda vez que abre.

Como o executável não tem assinatura digital paga, o Windows pode mostrar "O Windows protegeu o computador". Nesse caso: **Mais informações → Executar assim mesmo**.

## O que ele faz no computador

- Pede permissão de administrador ao abrir e fica instalado em Arquivos de Programas.
- Só usa funções do próprio Windows: não injeta nada nos jogos nem lê a memória deles.
- Tudo o que muda (apps congelados, plano de energia, serviços pausados, microfone mutado) é desfeito quando o jogo fecha, quando o programa fecha ou se ele travar.
- Apps congelados saem da memória RAM: o Windows guarda o conteúdo comprimido ou no arquivo de paginação e devolve quando eles voltam. Se o PC desligar ou faltar energia, o que não estava salvo se perde, como com qualquer programa aberto.
- Fora do modo Focus, Windows, anti-cheat, drivers e tudo que roda como administrador ou como o sistema nunca é congelado.
- O desbloqueio de FPS do Roblox muda arquivos de configuração do próprio Roblox e desfaz quando você desliga a opção.
- O FPS vem dos eventos que o Windows publica (ETW).

## Modo Focus

- Só liga com um jogo aberto e em tela cheia. Sair do jogo, da tela cheia (F11) ou apertar Ctrl+Alt+F11 desliga.
- Congela os outros programas, inclusive Discord, Spotify e navegador, e partes do Windows como busca e widgets. Pausa serviços dispensáveis (busca, atualizações, impressão) e religa depois.
- Continuam funcionando: o jogo, o anti-cheat, drivers, antivírus, som, vídeo, rede, teclado, mouse e o gravador do Free North.

## Gravador

- Grava em até 1440p, 144 fps e 144 Mbps (o que o PC aguenta depende da placa de vídeo). A imagem é codificada pela placa (H.264), então pesa pouco no processador.
- Clipes: com eles ligados, os últimos minutos (de 1 min a 1 hora) ficam numa pasta temporária `.reserva` dentro da pasta dos vídeos e são apagados sozinhos.
- Grava só o jogo ou uma tela inteira; som do jogo, de tudo ou nenhum; microfone opcional.
- Atalhos padrão, que dá para trocar: Ctrl+Alt+R grava, Ctrl+Alt+S salva o clipe, Ctrl+Alt+V abre as opções, Ctrl+Alt+M muta o microfone.
- Som separado por programa (opcional), com cada um podendo ficar mudo.
- O player corta o começo e o fim, muta programas e compacta. A edição vira um arquivo novo.
- A barrinha, o aviso de gravação e as opções rápidas não saem no vídeo.
- Em jogo em tela cheia exclusiva o aviso não aparece por cima; um som avisa.

## Para quem programa

```powershell
dotnet build -c Release
```

Lançar uma versão nova: escreva o que mudou em [NOVIDADES.md](NOVIDADES.md) e rode (o GitHub compila e publica sozinho):

```powershell
powershell -ExecutionPolicy Bypass -File .\publicar.ps1 1.6.0
```
