# Plano: conferência automática depois de cada escrita

> **Estado (2026-12-26):** fases 0, 1 (peça e chapa) e 2 (montagem) feitas no SE 226.00.11.04 e publicadas na 1.7.0. Fase 3 (ferramentas do AutoEDM) publicada na 1.8.0. Superfícies: na 1.10.0. Ideia vinda do [bob](https://github.com/bndrwe/bob), que devolve as medidas de cada peça a cada execução.

## Objetivo

Toda ferramenta que altera o modelo passa a dizer **o que mudou de fato**, sem a IA ter de lembrar de medir. O Solid Edge não lança erro
quando uma feature falha, e a skill já registrou os dois enganos: `Status` OK com volume errado, e exceção com a geometria criada.

Hoje cada ferramenta confere do seu jeito: `se_new_block` conta faces, `se_relate` mostra se a peça andou, e o `se_call` só olha o `.Status` do
objeto devolvido. Se a chamada devolve nulo, ou quebra outra feature, ninguém avisa.

## O que a IA recebe

Um campo novo, `conferencia`, com uma linha de texto. `avisos` só aparece quando há algo errado.

```json
"conferencia": "Peça2: volume 40000 → 39214,6 mm³ (−785,4); faces 6 → 7; caixa igual; features 1 → 2",
"avisos": ["Recorte 2 (ExtrudedCutout_2) entrou com FALHA na árvore. Apague antes de tentar de novo."]
```

| Situação | Texto |
|---|---|
| Nada mudou | `Peça2: sem mudança no sólido nem na árvore` |
| Documento novo, aberto ou trocado | `documento ativo agora é Peça3: 6 faces, 40000 mm³`, sem comparar um com o outro |
| Não deu para ler | `Peça2: não medido: <motivo>`. **Nunca** "sem mudança" |
| A chamada deu erro, mas mudou algo | a mensagem de erro e, junto, o que mudou |

## O que se mede

| Documento | Leituras |
|---|---|
| Peça e chapa | por corpo: `Body.Volume`, `Body.IsSolid`, `Faces(1).Count`, `GetExactRange`; quantidade de `Models`, de `Constructions` e de features; nomes das que estão com falha; `UndoTransactionCount` |
| Montagem | quantidade de ocorrências e de relações; ocorrências por situação (bem definida, fixa, sobredefinida); relações não satisfeitas; quais peças andaram |
| Desenho | nada na primeira versão: responde `não medido: desenho` |

`Body.Volume`, `Body.IsSolid` e `UndoTransactionCount` estão no dump do SE 2026 (226.00.11.04). Os dois primeiros foram lidos ao vivo nesta data.

**Avisos:**

1. Feature nova com falha, ou feature antiga que passou a falhar.
2. Feature criada sem mudar volume, faces nem caixa.
3. O corpo sumiu ou deixou de ser sólido.
4. Surgiu um corpo separado, quando se esperava unir.
5. O histórico de desfazer foi a zero **e o documento continua com alterações não salvas** (armadilha medida na skill: apagar esboço que nenhuma feature
   usou). Salvar também zera a contagem, e aí não há aviso.
6. Montagem: peça que passou a sobredefinida, relação que deixou de ser satisfeita, peça que andou sem ser a do pedido.

O aviso 4 é só informativo: criar corpo separado pode ser a intenção.

## Como encaixa no código

Um lugar só, sem mexer em cada ferramenta:

- **Classe nova `src\Tools\ChangeCheck.cs`:** tira a foto (`Snapshot`), compara duas e escreve a linha. A comparação não usa COM; por isso se testa sem o Solid Edge.
- **Foto de antes:** no primeiro `WriteGate.Demand` aceito, que já é a porta de toda escrita do `se_call`, e no `Execute` para as que têm `Writes = true`.
  Leitura nunca passa por aí e continua sem custo.
- **Foto de depois:** no `McpServer.Execute`, com sucesso **ou** com exceção.
- Tudo dentro da mesma vez no `SeQueue`: outro programa de IA não entra entre as duas fotos.

Regras:

- A conferência **não muda o resultado**: falha ao medir não vira erro da ferramenta, e aviso não vira `isError`.
- Ela só lê. Não registra handles, não atualiza a vista, não recalcula nem troca o documento ativo.
- Mede o documento **ativo** e diz o nome dele. Um handle de outro documento altera algo que ela não vê, e o nome deixa isso claro.
- Nada de rejeitar ou desfazer sozinha. Quem decide é a IA e o usuário.

## Custo

| Medido | Tempo |
|---|---|
| `Body.Volume`, bloco de 6 faces, 1ª leitura da sessão / seguintes | 333 ms / 11 ms |
| `se_part_geometry` e `se_feature_tree`, mesmo bloco | 34 e 33 ms |
| Médias no log desde 30/09: geometria (49 usos), árvore (20), `se_call` (1308) | 94, 48 e 77 ms |

Estimativa: 20 a 50 ms por foto em peça simples, duas fotos por escrita. **Peça de molde grande ainda não foi medida.** Se duas fotos
seguidas passarem de 1 s, as seguintes daquele documento leem só quantidade de corpos, faces e features, e a linha diz `conferência resumida`.

Em montagem com mais de 500 itens (peças + relações), só as quantidades são lidas, e a linha avisa. Medido na fase 2.

## Provas antes de construir

Em peça descartável, com a escrita liberada pelo usuário:

1. Ler volume, faces e árvore **com um esboço aberto**, antes do `Profile.End`, atrapalha a feature seguinte?
2. A leitura altera `UndoTransactionCount` ou o indicador de não salvo?
3. Tempo da foto numa placa de molde real e numa montagem de porta-molde (só leitura).
4. Peça editada dentro da montagem: a skill registra `Body.Faces` com `E_FAIL`. Confirmar que sai `não medido`.
5. Ruído do volume entre duas leituras sem mudança, para definir a tolerância do "igual".

### Respostas (2026-12-25, SE 226.00.11.04)

| Prova | Resposta | Medida |
|---|---|---|
| 1 | **Não atrapalha**, no ordenado e no síncrono | Volume, faces, caixa e árvore lidos depois de criar o perfil e depois do círculo, antes do `End`. No ordenado, o furo Ø6 × 25 tirou 706,86 mm³ com e sem as leituras; no síncrono só foi feito com elas, e tirou o mesmo |
| 2 | **Não altera** nenhum dos dois | Peça salva: `Dirty` seguiu falso e a contagem em 0. Com 2 passos no histórico: seguiu em 2. Medido só no ordenado |
| 3 | Peça: rápido. Montagem: perto do limite | Tabela abaixo |
| 4 | **Dá para medir.** O `E_FAIL` da skill (SE 2023) não se repetiu | Peça ordenada simples, `InPlaceActivated` verdadeiro: volume e 8 faces lidos; ao suprimir um furo, 7 faces e o volume certo |
| 5 | Ruído relativo de até 4 × 10⁻¹⁵ | Bloco: idêntico, mesmo após recalcular. Placa e flange: só os últimos dígitos |

| Documento (cópia temporária) | Leitura | Tempo |
|---|---|---|
| Placa de molde, 372 faces, 15 itens na árvore | volume / contagem de faces / caixa / árvore | 11 a 18 / 11 a 19 / 5 a 6 / 81 ms |
| Flange, 772 faces, 4 itens na árvore | volume / contagem de faces | 36 a 41 / 25 ms |
| Molde montado, 91 peças e 91 fixações | posições / relações e situações | 316 / 436 ms |

São os tempos das ferramentas atuais, que leem mais do que a foto precisa: valem como teto.

**O que isso define:**

- A foto **não** precisa ser suspensa com esboço aberto.
- "Igual" no volume: diferença relativa menor que 10⁻⁹.
- `não medido` continua existindo para o `E_FAIL`: a causa dele no SE 2023 não é conhecida, e a prova foi numa peça só.
- Da árvore, ler só nome e situação. A ferramenta atual gasta uns 5 ms por item, o que daria meio segundo em 100 features.
- Montagem: no ritmo medido, 200 peças dariam cerca de 1,7 s por foto. Recomendado baixar o limite de 200 para 100 até medir a leitura enxuta, na fase 2.

**Não medido:** peça ordenada com muitas features, montagem com relações além de fixação, e leitura com esboço aberto dentro da montagem.

**Achado para a skill:** o comando 57872 (editar no lugar) só ativa a janela da peça quando ela já está aberta sozinha, e `InPlaceActivated` fica falso.

## Fases

| Fase | Entrega | Pronto quando |
|---|---|---|
| **0** | As cinco provas (**feitas**) | Respostas anotadas aqui |
| **1** | Peça e chapa, no `se_call` e no `se_new_block` (**feita**) | Furo certo, feature com falha, feature sem efeito e erro com mudança: cada um com a linha correta, no SE 2026 |
| **2** | Montagem: `se_place_part`, `se_relate`, `se_unground` e `se_call` (**feita**) | Uma peça sobredefinida de propósito gera o aviso |
| **3** | Ferramentas do AutoEDM que escrevem, medidas por fora (**feita**) | Contrato do pipe sem mudança; sem repetir o que a ferramenta já informa |

Testes automáticos da comparação: igual, mudou, falha nova, falha antiga, documento trocado, foto ausente antes ou depois, tolerância.

### Fase 1, como ficou (2026-12-26)

Provada com o exe compilado, em peças descartáveis; os casos estão no README ("Estado da validação"). O que a prova mudou no desenho:

- **"features" vem de `Model.Features`.** A árvore (`DesignEdgebarFeatures`) conta também os 3 planos de referência; ela serve para nomes e falhas. Assim, criar
  um plano não passa por "feature sem efeito".
- **Feature sem efeito é rara:** o SE 2026 já marca como falha o corte no ar, o corte repetido, a saliência dentro do sólido e o espelho sobre si mesmo.
  O caso com status OK que se achou foi a escala 1:1.
- **O aviso traz dois nomes:** o que o usuário vê (`EdgebarName`, "Recorte 2") e o da API.
- **`Undo` também baixa a contagem de passos**, de propósito: não gera o aviso 5.
- **Resumida só depois de duas fotos lentas seguidas.** Logo após trocar de documento, uma foto chegou a 646 ms por causa da janela.
- **Logo após um `Close`, `ActiveDocument` dá `E_FAIL`** mesmo com outra peça aberta: saía `não medido`; desde a fase 3, a foto de depois espera (abaixo).
- Com a leitura falhando, os handles da IA são mantidos, e a espera por um Solid Edge ocupado cai de 60 para 5 s durante a foto.
- Custo: 20 ms por foto em peça simples, 82 a 102 ms com 52 features.

Limites: um corpo com pedaços soltos dentro do mesmo `Model` não gera o aviso 4, e renomear uma feature que já falhava a mostra como falha nova.

### Fase 2, como ficou (2026-12-26)

Provada com o exe compilado, em montagens descartáveis; os casos estão no README. O que a prova mudou no desenho:

- **O limite é de peças + relações (500), não de posições.** Cada peça custa cinco leituras e cada relação três, a 0,5 ms: a posição é uma das oito. Deixar só ela
  de fora quase não economiza. Medido: 100 peças e 100 fixações, 0,4 s por foto; 250 e 250, 1 s.
- **Identidade:** peça pelo `OccurrenceID`. Relação não tem identificador; a que não governa é reconhecida por tipo, situação e peças, lidos só dela.
- **Quem contradiz derruba a antiga:** ao criar uma relação em conflito, a nova fica "não satisfeita" e a **antiga** cai para "desconhecida" (0). As duas geram aviso.
- **Giro pela diferença das matrizes**, porque os ângulos do `GetTransform` podem saltar sem a peça girar.
- **"Andou sem ser a do pedido" só quando a ferramenta diz quem pode andar** (`ChangeCheck.Movers`). O `se_call` não sabe, então só mostra quem andou.
- **Achado:** ao soltar peças com `se_unground`, uma relação que estava "entre fixas" passou a governar e puxou uma peça 60 mm. Antes ninguém avisava.
- Montagem não tem contagem de desfazer: o aviso 5 não vale nela.
- **Prova num molde real, depois do merge:** com o molde como submontagem, mudar a extração dentro dele saía como "sem mudança nas peças". A linha agora diz "mesmas
  peças, posições e situações nesta montagem; o interior das peças e submontagens não é medido".
- Trocar uma peça por outra (`Occurrence.Replace`) mantém o `OccurrenceID`: aparece como "nome ou arquivo", não como entrada e saída.
- **Achado:** fechar por API uma montagem cuja exibição mudou abre a pergunta "Salvar Configuração" e trava a chamada até alguém responder. Com
  `Application.DisplayAlerts = false` ela não aparece.

Limites: só o primeiro nível, mudança de folga que não move ninguém não aparece, e as features da própria montagem não são lidas. O `se_relate` ainda repete em
`warnings` o que a conferência diz em `avisos`.

O item 8 do `PLANO_CHAT_E_CONFIGURADOR.md` (desfazer)
aproveita a contagem de passos que a foto já faz.

### Fase 3, como ficou (2026-12-26)

Provada com o exe compilado e o add-in real, em documentos descartáveis; os casos estão no README. O contrato do pipe não mudou e o AutoEDM não foi tocado.

- **Onde:** em `AutoEdmTools.Call`. A foto de antes sai depois de a trava aceitar e antes de o pedido ir pelo pipe; a de depois, com a resposta, a recusa do add-in ou a
  conexão perdida. Ferramenta de leitura não é medida; nome fora do catálogo conta como escrita, como na trava.
- **Qual Solid Edge:** o do PID que hospeda a ponte. Se for o já conectado, aproveita a conexão; senão, acha a aplicação só para as fotos, sem trocar a das nativas. Não
  alcançou: `não medido`.
- **Bloco à parte:** a resposta do add-in é texto, não JSON. Ela vai intacta, e a conferência sai em outro bloco.
- **Repetição:** só a `se_contracao` repete algo, a caixa. Tirar a linha exigiria conhecer cada ferramenta; ficou. Nas de planejar, a linha confirma que nada mudou.
- **Espera pelo documento ativo:** ao criar um eletrodo, o AutoEDM fecha a peça dele e o SE fica um instante sem documento ativo; a conferência saía `não medido` em
  todas as criações. A foto de depois agora tenta de novo por até 5 s (2 s na 1.8.0). Medido: de 0,76 a 1,24 s ao criar eletrodo, 0,39 s ao fechar uma peça, nada nos outros casos. A espera não
  conta para a conferência resumida.
- **Porta-molde:** criado (15 arquivos) sai como uma peça nova na montagem. Na troca, as placas mudam dentro da submontagem, e a linha só diz que o interior não é medido.
- **Sem documento antes e depois:** nada a dizer. Sem conexão passou a sair como `não medido`, também nas nativas.
- Custo: cerca de 20 ms por foto em peça simples; 340 ms logo depois de trocar o ambiente.

Limites: vale o documento ativo, então a peça criada ou alterada em segundo plano por uma ferramenta de montagem só aparece se mudar as peças da montagem.

### Superfícies, na 1.10.0 (2026-12-26)

Até a 1.9.0, das construções só se contava a quantidade. Provado com o exe compilado, em blocos descartáveis, nos dois ambientes.

- **Aviso falso corrigido:** em peça síncrona, copiar uma superfície soma uma feature em `Model.Features`, e a 1.9.0 dizia "entrou na árvore sem mudar volume, faces nem caixa".
- **Superfície alterada passava por "sem mudança"** (mudar a distância de um offset, por exemplo). Agora se comparam faces, área, caixa e se fechou em sólido, construção por construção.
- **Achado:** `OffsetSurfaces.Add` em peça síncrona devolve `igFeatureOK`, mas a superfície fica sem corpo utilizável: `Faces` até mostra a face certa, só que o `Body` da construção dá `E_FAIL`, ela não entra na árvore e não pode ser copiada. O `LoftedSurfaces.Add` também fica sem corpo e sem cópia. Virou aviso.
- **`Body` com `E_FAIL`** é também o normal de uma superfície suprimida ou já unida ao sólido. Sai como `não respondeu`, sem derrubar o resto da foto.
- **Área:** `Face.Area`, face a face, até 300 faces somadas. A resumida não lê construções.
- Custo: de 17 a 45 ms por foto, com até 7 faces de construção.

**Não medido:** tempo com centenas de faces, malha importada, e a leitura com esboço aberto.

### Planos de referência (2026-12-28, ainda sem versão)

Um plano criado ou apagado saía como "sem mudança", também quando a chamada dava erro e deixava o plano. Agora a foto lê `RefPlanes.Count` (peça e chapa) e
`AsmRefPlanes.Count` (montagem). Provado com o exe compilado no SE 226.00.11.04, em documentos descartáveis:

| Caso | Linha |
|---|---|
| `AddParallelByDistance` certo: peça síncrona e ordenada, chapa, montagem | `planos de referência 6 → 7` |
| Objeto errado no lugar do plano: `E_NOINTERFACE`, mas o plano entra (peça nos dois modos e chapa) | o erro e `planos de referência 7 → 8` |
| O mesmo erro em montagem | o SE não cria plano nenhum, e a linha diz mesma quantidade |
| Apagar plano global (peça) e plano de montagem | `planos de referência 9 → 8` |
| Extrusão em peça síncrona | `features 1 → 2; planos de referência 9 → 13 (a feature pode criar os dela)` |

- **Só na linha, nunca aviso:** a feature síncrona cria planos internos (o bloco novo já tem 6), sem nome e fora da árvore, como o plano local. `Visible`, `Global`,
  `Status` e `ModelingModeType` não os separam de um esquecido. Por isso a ressalva entre parênteses quando entra feature junto.
- **Plano local não se apaga:** `Delete` dá `E_INVALIDARG` nos dois modos e na chapa. O global (`Local` = false) se apaga.
- Trocar o modo da peça também muda a contagem (13 → 9).
- `se_new_block` não ganhou texto: abre documento novo, e aí as fotos não se comparam. A resumida também conta os planos.

Limite: só a quantidade. Plano que mudou de lugar, ou um que sai e outro que entra na mesma chamada, só aparece se mudar a árvore; a linha diz "na quantidade de planos".

## Fora do escopo

Medir folga e interferência entre peças, executar várias operações numa chamada e reduzir a lista de ferramentas. São ideias separadas.

## Decisões em aberto

| Pergunta | Recomendação |
|---|---|
| Dá para desligar? | Não na primeira versão. Só criar a opção se a prova 3 mostrar demora |
| Conferir também o AutoEDM? | Sim, mas por último: várias ferramentas dele já devolvem medida própria |
