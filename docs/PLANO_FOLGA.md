# Plano: folga e "quase encosta" em montagem (`se_clearance`)

Item 5 de `PENDENCIAS.md`, primeira parte. Escrito em 2026-12-27. Aprovado pelo Carlos no mesmo dia, com as recomendações da última seção.
**Ferramenta feita; a fase 2 não.**

## Resultado (2026-12-27, SE 226.00.11.04, exe compilado, cópias fechadas sem salvar)

| Prova | Resultado |
|---|---|
| Folgas conhecidas (0,01 a 0,5 mm), encosto, invasão de 0,001 e 0,002 mm, peça enterrada | todas no grupo certo; 12 pares em 0,1 s |
| Peça dentro de submontagem deslocada e girada 90° | 0,3 mm e os dois pontos na posição certa |
| Molde inteiro, 171 peças ativas em 3 níveis | 169 invasões, o mesmo total do `CheckInterference` da montagem toda; 30 quase encostos |
| Tempo no molde inteiro | 64 s: 1 s lendo, 582 distâncias em 23 s, 389 interferências em 38 s |
| Só uma peça (14 pares) / só uma submontagem (77 pares) | 3 s / 7 s |
| Peças inativas | nada foi ativado; a invasão foi verificada e a folga saiu como não medida |

Diferenças para o plano:
- **Correção:** peça inativa não aceita `MinimumDistance` (`E_FAIL`). O ensaio pequeno dizia que sim porque a peça seguia carregada.
- **Correção:** a peça interna vai pela `SubOccurrence.Reference`, num array de `SolidEdgeFramework.Reference`. O `ThisAsOccurrence` responde na posição da
  submontagem: em 60 pares, 21 distâncias impossíveis; a `Reference`, nenhuma. A caixa vem da própria `SubOccurrence`.
- **Rosca:** as opções do `CheckInterference2` não ignoraram nenhum parafuso. O grupo `possivelRosca` é um palpite pelo diâmetro (70 das 169 invasões do molde).
  Conexão NPT e furo sem rosca registrada continuam em `invade`.
- **Marca de alterada:** a resposta traz `aviso` quando foi a medida que marcou a montagem. A `Reference` só é pedida na hora de medir o par; folga entre
  peças do primeiro nível, sem interferência a testar, não marca nada.
- **Tempo padrão:** 40 s, e não 20.

Limite conhecido: peça com mais de um corpo não teve a folga medida (47 pares de uma placa); sai em `naoMedido`.

## O que a API mede (SE 226.00.11.04, montagens descartáveis fechadas sem salvar)

**`CheckInterference` não mede folga.** Só diz se há invasão, e quantas.

| Situação real | `MinimumDistance` | `CheckInterference` |
|---|---|---|
| Folga 0,5 / 0,1 / 0,02 mm entre planos | 0,5 / 0,1 / 0,02 | sem interferência |
| Pino Ø9,98 centrado em furo Ø10 | 0,01 | sem interferência |
| Encostado | 0 | sem interferência |
| Invade 0,00001 a 0,001 mm | 0 | **sem interferência** |
| Invade 0,002 mm ou mais | 0 | interferência |
| Peça inteira dentro da outra | **5 mm** (distância até a superfície) | interferência |
| Peça girada 45°, folga 0,1 | 0,10003 (posta com 4 casas) | — |

- Um sozinho engana: a distância 0 não separa encosto de invasão, e a peça enterrada parece ter folga. É preciso usar os dois.
- **Quem invade quem:** as listas de saída voltaram vazias. Só o relatório em arquivo traz os nomes e o volume, em português e com
  vírgula. Testar par a par dá os nomes sem depender do texto.
- **Submontagem:** `MinimumDistance` com a submontagem inteira dá `E_FAIL`. Com cada peça interna funciona (qual referência usar: ver o resultado).
  `CheckInterference` aceita a submontagem, e o relatório cita as peças internas.
- **Oculta:** as duas chamadas respondem igual. **`IncludeInInterference = false`:** `CheckInterference` dá `E_FAIL`; a distância funciona.
- **Marca a montagem como alterada** (corrigido em 2026-12-27: aqui dizia o contrário). `CheckInterference`, com ou sem invasão, e a simples leitura da
  `SubOccurrence.Reference` põem `Dirty` em verdadeiro, sem mudar peça nem posição. `MinimumDistance` e `GetRangeBox` não. O Solid Edge recusou `Dirty = false`.

| Tempo | |
|---|---|
| Caixa de cada peça (`GetRangeBox`, já na posição da montagem, justa também na girada) | 3 ms |
| Distância de um par, inclusive entre peças reais de molde | 60 a 90 ms |
| Interferência de um par | 55 a 120 ms |
| Interferência de 60 peças de uma vez | 0,5 s |

Medir todos os pares de 60 peças (1.770) levaria mais de 2 minutos. Com as caixas, só os pares próximos são medidos.

## A ferramenta

`se_clearance`, só leitura, na montagem ativa. Não escreve, não gera relatório em disco e funciona com a escrita desligada.

- `limit_mm` (padrão 0,5): folga abaixo disso é listada.
- `occurrences` (opcional): só os pares que envolvem essas peças. Sem isso, a montagem toda.
- `max_seconds` (padrão 40).

Como mede:
1. Lê a caixa de cada peça, entrando nas submontagens.
2. Separa os pares cujas caixas estão a menos de `limit_mm`.
3. Mede a distância de cada um. Deu 0, ou uma caixa cabe dentro da outra: testa a interferência.
4. Devolve em três grupos: **invade**, **encosta** e **quase encosta** (com a folga em mm e os dois pontos). Encosto sai só como contagem, porque
   num molde quase tudo encosta; `touching: true` lista.
5. Diz o que ficou de fora: tempo esgotado, peça excluída da interferência, caixa não lida. Isso é "não medido", nunca "sem problema".

Invasão de até 0,001 mm sai como encosto: é o limite do Solid Edge, e a resposta diz isso.

Código: `src\Tools\ClearanceTool.cs`, com a escolha de pares e a classificação sem COM, testáveis sem o Solid Edge.

## Fase 2: aviso na conferência

Depois de `se_place_part` e `se_relate`, medir só a peça que se moveu e avisar se ela **passou** a invadir outra. O que já invadia antes não gera aviso.
Custa duas medidas por escrita. Só entra depois de a ferramenta provar o tempo num molde inteiro.

## A medir antes de escrever (feito)

- **Parafuso em furo roscado.** O modelo costuma ter o corpo do parafuso maior que o furo, e isso apareceria como invasão em todo parafuso. `CheckInterference`
  tem `IgnoreThreadInterferences`; falta ver o que ele ignora. Sem isso a lista de um molde seria só parafuso.
- **Tempo num molde inteiro**, em cópia: quantos pares sobram depois das caixas. A placa grande tem caixa que envolve quase tudo dentro dela.

## Decisões para o Carlos

1. **Limite padrão de 0,5 mm.** Recomendo.
2. **Parafusos e roscas:** recomendo juntar num grupo próprio, "rosca", com a contagem, em vez de esconder.
3. **Fase 2:** recomendo deixar para depois da ferramenta, e decidir com o tempo medido.
