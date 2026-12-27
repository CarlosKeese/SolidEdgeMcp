# Plano: lote de operações (`se_batch`)

Item 2 de `PENDENCIAS.md`. Escrito em 2026-12-27. Aprovado pelo Carlos no mesmo dia, com as recomendações da última seção. **Feito; resultados abaixo.**

## Resultado (2026-12-27, SE 226.00.11.04, exe compilado, peças descartáveis fechadas sem salvar)

| Prova | Resultado |
|---|---|
| 2 furos M8, síncrono e ordenado, em lote e em chamadas soltas | mesmo volume, faces, features e contagem do Ctrl+Z; `Undo` voltou ao bloco |
| `E_FAIL` no meio (dados de furo recusados pelo `AddSync`) | parou na operação 10 de 11, com a assinatura real; sólido intacto |
| Feature com falha (corte para o lado errado) | parou nela; as chamadas soltas seguiram e deixaram duas quebradas |
| `$array` com item de outro tipo, método que não existe | parou, sem chamar o Solid Edge no primeiro caso |
| Nome com erro de digitação | lote inteiro recusado, nada executado |
| `se_inspect` com `members: false` | 4.832 → 888 caracteres num `Body`, com os mesmos valores |
| Escrita desligada pelo clique do usuário no meio | num lote de 38, a operação 1 foi feita e a 2 já saiu recusada; as outras 36 não chegaram ao Solid Edge. Num clique entre dois lotes, o seguinte foi recusado inteiro |

**Tokens, informados pela API:** a mesma tarefa (4 furos M8) dada a um Claude Sonnet, uma vez em cada jeito. As duas peças saíram iguais.

| | Chamadas soltas | Lote | Diferença |
|---|---|---|---|
| Chamadas de ferramenta | 27 | 1 | |
| Tokens novos na conversa (escritos e lidos) | 8.319 | 2.612 | **−69%** |
| Só os escritos pela IA | 4.472 | 2.217 | −50% |
| Entrada somada de todas as rodadas (quase toda em cache) | 740 mil | 87 mil | −88% |
| Tempo | 34 s | 16 s | |

É uma rodada de cada, com a receita já pronta no pedido. Nas chamadas soltas a IA abriu o segundo perfil antes de fechar o primeiro e
zerou o Ctrl+Z da peça; no lote, não. Isso é da ordem que ela escolheu, não uma garantia do lote.

Diferenças para o plano: a resposta sai sem espaços, `naoExecutadas` é um intervalo ("8 a 15"), e handle que não existe recusa o lote antes de começar.

## O que é

Uma ferramenta que executa várias operações do `se_call` numa chamada só, usando o resultado de uma na seguinte.

A ideia vem do <https://github.com/bndrwe/bob> (MIT): o agente paga tokens por cada chamada, então junta-se o trabalho.
Nada é copiado de lá. O lote do `bob` monta vários modelos separados, e a falha de um não para os outros. Aqui é o
contrário: as operações dependem uma da outra, e a primeira falha para tudo.

## Quanto economiza

Medido na própria sessão do furo M8, com os tokens que a API informou (não é contagem de caracteres):

| Custo | Fixo por chamada | Por caractere |
|---|---|---|
| Escrever a chamada | 83 tokens | 0,77 |
| Ler a resposta | 50 tokens | 0,47 |

Refazendo no papel os 10 blocos daquela sessão (106 operações), com as mesmas operações dentro de lotes:

| | Tokens |
|---|---|
| Como foi feito, uma chamada por operação | 34.100 |
| Em lote, 10 chamadas | 11.700 |
| **Economia estimada** | **66%** (de 58% a 71%, conforme o bloco) |

É **estimativa**: o ajuste vem de 16 mensagens, e a resposta do lote foi simulada. A medida de verdade fica na fase 3.

Dois ganhos que a conta não inclui:

- **Menos adivinhação.** Para mandar chamadas juntas, precisei prever os números dos handles ("o próximo será o h81"). Errar a conta
  é mexer no objeto errado. No lote, o resultado tem nome.
- **Menos idas e voltas**, quando o agente manda uma chamada por vez.

O tempo no Solid Edge quase não muda: são cerca de 60 ms a menos por operação, das fotos da conferência.

## Como se usa

```json
{ "ops": [
  { "as": "topo",   "target": "doc.RefPlanes", "member": "AddParallelByDistance", "args": ["@h3", 0.03, 2] },
  { "as": "esboco", "target": "doc.ProfileSets", "member": "Add" },
  { "as": "perfil", "target": "esboco.Profiles", "member": "Add", "args": ["@topo"] },
  {                 "target": "perfil.Holes2d", "member": "Add", "args": [0, 0] },
  {                 "target": "perfil", "member": "End", "args": [1] },
  { "as": "furo",   "target": "doc.Models.Item(1).Holes", "member": "AddSync",
                    "args": [1, {"$array": "SolidEdgePart.Profile", "items": ["@perfil"]}, 1, 13, 0.02, "@h2"] },
  {                 "target": "h2.ThreadDescription" }
] }
```

- `target`, `member`, `kind` e `args`: iguais aos do `se_call`.
- `as`: nome do resultado. Depois, `nome.Caminho` no alvo e `"@nome"` nos argumentos, em qualquer lugar onde hoje vale `@h5`.
- Sem `member`: só lê o caminho, como o `se_get`.
- O nome vale só dentro do lote. A resposta diz o handle de cada um, que serve depois.

Resposta quando dá certo, só com o que importa:

```json
{ "feitas": "7 de 7",
  "objetos": { "topo": "h5 RefPlane", "esboco": "h6 ProfileSet", "perfil": "h7 Profile", "furo": "h9 Hole igFeatureOK" },
  "valores": { "5": 0, "7": "M8" },
  "conferencia": "Peça2: volume 720000 → 719282,88 mm³ (−717,12); faces 6 → 9; caixa igual; features 1 → 2" }
```

Quando para no meio, vem como erro e diz onde:

```json
{ "feitas": "5 de 7",
  "parou": { "op": 6, "chamada": "doc.Models.Item(1).Holes.AddSync", "erro": "E_FAIL ... assinatura real: ..." },
  "naoExecutadas": "7",
  "objetos": { "...": "..." }, "conferencia": "..." }
```

## Regras

### Trava de escrita

- Cada operação passa pelo mesmo caminho do `se_call`, com `WriteGate.Demand` e `ReadGuard`. O lote não cria caminho novo.
- A guia é perguntada **a cada** operação que altera. Se você desligar a escrita no meio, a próxima já é recusada.
- Antes de começar, o lote confere as operações que com certeza alteram (`put` e método fora de `Get*`, `Is*`...). Sem escrita liberada,
  recusa tudo sem executar nada, em vez de parar na metade.
- Para os programas de IA, ela se anuncia como ferramenta que pode alterar e apagar, igual ao `se_call`.
- Na janela "Conversar", o pedido mostra a lista inteira de operações, e "Permitir nesta conversa" não é oferecido.

### Parar

Para na primeira destas, e as seguintes não chegam ao Solid Edge:

- erro COM, recusa da trava, ou handle e nome que não existem;
- operação que **alterou** e devolveu feature com `igFeatureFailed` (ler uma feature que já falhava não para);
- `$array` que descartou um item do tipo errado: hoje isso vira só uma nota e seria fácil de não ver;
- cancelamento pelo programa de IA, entre uma operação e outra;
- limite de tempo.

### Não desfaz sozinho

O que já foi feito **fica**, e a resposta diz o que foi. Desfazer mexeria no Ctrl+Z do usuário, a contagem muda com o ambiente
(1 por feature no ordenado, 3 no síncrono) e montagem não tem `Undo`. Quem decide é o agente, com o usuário.

### Vez do Solid Edge

- Um lote é uma ferramenta só para o `SeQueue`: pega a vez uma vez e solta no fim. Outro programa de IA não entra no meio.
- **Limites:** 40 operações e 60 s. Passou do tempo, não começa a próxima. Quem espera a vez desiste em 120 s, então o lote tem de caber nisso.
  Uma operação que já está no Solid Edge não tem como ser interrompida.

### Conferência única

- Uma foto antes da primeira escrita aceita e outra no fim, também quando para com erro. Já é assim que `ChangeCheck` funciona.
- **Limite a deixar claro na descrição:** ela mostra a soma. Um erro e outro que o compense passariam, e o furo M8 com rosca errada só
  apareceria no volume. Para isso existem o `status` de cada feature e as leituras dentro do lote.
- Lote que abre, fecha ou troca de documento: a conferência diz só qual é o documento ativo no fim, como hoje.

### Conferido antes de executar qualquer coisa

Lista vazia ou longa demais, `member` faltando com `args`, `kind` inválido, nome repetido, nome usado antes de existir, e nome reservado
(`app`, `doc`, `sel`, `h` + número). Um `"@texto"` que não é nome nem handle é recusado no lote; no `se_call` continua passando como texto.

## Onde mexe

| Arquivo | Mudança |
|---|---|
| `src\Tools\BatchTool.cs` (novo) | validação, laço e resposta compacta |
| `src\Tools\ExploreTools.cs` | separar o miolo do `Call` da montagem da resposta, para os dois usarem o mesmo |
| `src\Com\Se.cs`, `src\Com\Args.cs` | nomes do lote em `Handles`, limpos sempre no fim; aviso quando o `$array` descarta item |
| `src\McpServer.cs` | levar o cancelamento até a ferramenta; "é Undo?" olhar também as operações do lote |
| `src\Instructions.cs`, `README.md`, `CLAUDE.md` | quando usar o lote e quando não |

Nada muda no pipe da guia, no AutoEDM, no `GuideProtocol` nem no `se_call` que já existe.

**Fora:** laço, condição e conta dentro do lote; chamar outras ferramentas (`se_relate`, `se_place_part`, AutoEDM). Se fizer falta, é outra conversa.

## Fases

1. **Núcleo**, com testes sem Solid Edge: nome passando de uma para outra, parada em cada caso acima, trava negada antes e no meio, uma foto antes e uma
   depois, limite de tempo, nomes que não vazam para a chamada seguinte.
2. **Prova ao vivo**, em peça descartável: os furos M8 num lote (síncrono e ordenado), parada com `E_FAIL` e com feature falhada, escrita desligada por
   você no meio de um lote, e o Ctrl+Z igual ao das chamadas soltas.
3. **Medida de verdade:** a mesma tarefa em `se_call` e em lote, com os tokens informados pela API.
4. Mostrar o resultado e só então abrir o PR. Sai na 1.12.0, junto com o item 6.

## Para decidir

| Pergunta | Recomendação |
|---|---|
| Nome | `se_batch`, no padrão das outras |
| Desfazer sozinho ao falhar? | Não, pelos motivos acima |
| Limites de 40 operações e 60 s? | Sim. O maior bloco medido teve 19 |
| Incluir também um jeito de o `se_inspect` trazer só os valores? | Sim. Foi o maior gasto da sessão, e 60% da resposta eram assinaturas repetidas. É uma opção a mais, pequena, e não muda o padrão |
