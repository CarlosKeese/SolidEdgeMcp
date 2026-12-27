# Plano: captura de tela nativa (`se_screenshot`)

Item 5 de `PENDENCIAS.md`, segunda parte. Escrito em 2026-12-27. **Aprovado, feito e provado no mesmo dia** (resultado no fim).

Hoje só há captura pelo `se_captura` do AutoEDM, com o add-in carregado. Esta funciona sem ele.

## O que foi medido (SE 226.00.11.04, documentos descartáveis fechados sem salvar)

| Pergunta | Resposta |
|---|---|
| Chamada | peça e montagem: `Window.View.SaveAsImage`; desenho: a própria janela, `SheetWindow.SaveAsImage` |
| Formatos | JPG, PNG, BMP e TIF gravam. No SE 2023 o PNG não gravava, sem erro (nota da skill): usar JPG |
| Tempo | 0,1 a 0,2 s, mesmo em 2560 × 1600 |
| Tamanho em disco | 2560 × 1600: cerca de 70 KB; folha A2 em 3200 px: 160 KB |
| Suja o documento? | a captura não; **`Fit` sim** |
| Mudar a câmera (`SetCamera`) e devolver | não suja, e a imagem volta idêntica |
| Janela do Solid Edge minimizada | captura igual |
| Documento aberto em segundo plano | captura sem ativá-lo |
| Peça ou face selecionada | aparece na imagem, com as cotas dela |

**Enquadrar sem o `Fit`:** `GetModelRange` dá a caixa, `TransformModelToDC` diz quanto ela ocupa na janela com escala 1000, e daí sai a escala da
`SetCamera`. `UsableWidth` e `UsableHeight` vêm em pontos: dividir por 0,75 para ter pixels. A imagem mostra a janela centrada, limitada pelo lado que aperta.

**Desenho:** `ZoomAreaEx` enquadra a folha ou um pedaço dela sem sujar. `Zoom` e `SetOrigin` devolvem a vista com até 0,3 mm de folha de diferença
(cerca de 1 pixel); idêntica, não. A folha ocupa só 60% da imagem, então é preciso recortar.

**Tamanho para a IA** (tokens estimados por largura × altura ÷ 750):

| Lado maior | JPG | Tokens | Leitura |
|---|---|---|---|
| 1568 px | 50 a 65 KB | 2.000 a 2.300 | não avaliada nesta rodada |
| 1024 px | 27 a 35 KB | 870 a 990 | montagem de 12 peças nítida; na folha A2 inteira a legenda não se lê |
| 800 px | 19 a 25 KB | 530 a 600 | não avaliada nesta rodada |

Um pedaço da folha em 1024 px (a legenda da A2) fica perfeitamente legível: melhor aproximar do que aumentar a imagem.

## A ferramenta

`se_screenshot`, só leitura. Devolve a imagem reduzida e, no texto, o caminho da original.

- `view`: `atual` (padrão, como o usuário deixou), `iso`, `topo`, `frente`, `direita`, e as opostas (`fundo`, `tras`, `esquerda`). As nomeadas enquadram o modelo.
- `fit`: enquadra sem mudar a direção. Em desenho, a folha inteira.
- `area_mm`: em desenho, o pedaço da folha, `[x1, y1, x2, y2]`.
- `document`: outro documento aberto, pelo nome. Sem isso, o ativo.
- `max_px`: lado maior da imagem para a IA (padrão 1024, até 1568).

Regras:
1. A vista do usuário volta sempre, também se a captura falhar. Nunca usa `Fit`, nunca ativa documento nem muda a janela.
2. A original vai em JPG de 2560 px (até 3840 em desenho, para o pedaço ficar legível) para `%LOCALAPPDATA%\SolidEdgeMcp\capturas`, com data e nome do documento. Ficam as 50 últimas.
3. Confere se o arquivo foi gravado e não está vazio: o Solid Edge aceita a chamada e às vezes não grava.
4. Com a guia em "Desligado", é recusada como qualquer leitura.
5. A descrição diz que a imagem sai do computador e vai para a IA, como já acontece com as medidas.

Código: `src\Tools\ScreenshotTool.cs`; redução com `System.Drawing`, já referenciado. As contas de enquadramento e recorte ficam sem COM, com testes.

## O que faltava provar (respostas no resultado)

- Vista em perspectiva: `ScaleOrAngle` passa a ser ângulo.
- Um comando do usuário em andamento, e peça em edição dentro da montagem.
- A pasta das capturas visível fora do aplicativo do Claude: ele pode mostrar só para si o que cria em `%LOCALAPPDATA%`.
- Um molde grande, em tempo e em nitidez.

## Decisões (aprovadas pelo Carlos)

1. **1024 px como padrão.** Recomendo: menos da metade dos tokens de 1568 px, e o modelo continua nítido.
2. **Guardar as 50 últimas originais** nessa pasta, e não em Imagens, que pode sincronizar com a nuvem. Recomendo.
3. **Vista padrão "atual".** Recomendo: é o que você está vendo quando pergunta.

## Resultado (2026-12-27)

`se_screenshot` pronta. 368 testes passaram, 12 deles novos (enquadramento, recorte da folha, nome do arquivo, limpeza e redução).

| Ao vivo | Resultado |
|---|---|
| Sete vistas padrão numa peça com furos só em alguns cantos | orientação certa em todas, modelo inteiro na imagem |
| Vista em perspectiva | captura e devolve igual; as enquadradas saem em paralela |
| Comando do usuário em andamento (medir, girar) | captura e troca de câmera funcionam |
| Peça em edição dentro da montagem | a imagem mostra o que está na tela: a peça ativa sólida, as vizinhas translúcidas |
| Documento de fundo, pelo nome; Solid Edge minimizado | captura sem ativar nem restaurar a janela |
| Desenho | folha inteira recortada na borda; a legenda da A2 legível em 1024 px |
| Molde de 171 peças (cópia) | 0,3 a 0,45 s, nítido até nos parafusos em 1024 px |
| Peça e montagens pequenas | 0,1 a 0,3 s |
| Vista e documento depois | câmera idêntica e nada marcado como alterado; em desenho, até 0,36 mm de folha de diferença |

- O botão "com a tela" da janela de conversa passou a usar a nativa: não depende mais do AutoEDM.
- A pasta das capturas foi criada pelo servidor dentro do aplicativo do Claude e o Solid Edge gravou nela. Só foi medido com `%LOCALAPPDATA%\SolidEdgeMcp` já existente.
- **Não é efeito da captura:** depois de editar uma peça no contexto, `Close(False)` da montagem abre a pergunta "Salvar Configuração" e a chamada COM fica parada até alguém responder.
  Acontece igual sem captura nenhuma; abrir, capturar e fechar não pergunta.
- Não provado: tela com ampliação do Windows diferente de 100% (o modelo deve sair menor na imagem, nunca cortado), chapa e soldagem.
