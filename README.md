# Free North

Otimizador de jogos para Windows 10 e 11: reconhece o jogo aberto, congela os outros aplicativos, mostra FPS, ping e processador numa barra no topo e guarda o histórico de cada partida.

**[Baixar o instalador](../../releases/latest/download/FreeNorthSetup.exe)**

O instalador baixa sempre a versão mais nova e, se faltar, o .NET 10 da Microsoft. O programa procura atualizações toda vez que abre.

Como o executável não tem assinatura digital paga, o Windows pode mostrar "O Windows protegeu o computador". Nesse caso: **Mais informações → Executar assim mesmo**.

## O que ele faz no computador

- Pede permissão de administrador ao abrir e fica instalado em Arquivos de Programas.
- Só usa funções do próprio Windows: não injeta nada nos jogos nem lê a memória deles.
- Tudo o que muda (apps congelados, plano de energia) é desfeito quando o jogo fecha, quando o programa fecha ou se ele travar.
- Apps congelados saem da memória RAM: o Windows guarda o conteúdo comprimido ou no arquivo de paginação e devolve quando eles voltam. Se o PC desligar ou faltar energia, o que não estava salvo se perde, como com qualquer programa aberto.
- Windows, anti-cheat, drivers e tudo que roda como administrador ou como o sistema nunca é congelado.
- O FPS vem dos eventos que o Windows publica (ETW).

## Para quem programa

```powershell
dotnet build -c Release
```

Lançar uma versão nova: escreva o que mudou em [NOVIDADES.md](NOVIDADES.md) e rode (o GitHub compila e publica sozinho):

```powershell
powershell -ExecutionPolicy Bypass -File .\publicar.ps1 1.3.0
```
