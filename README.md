# Conector Solid Edge para o Claude e outras IAs (MCP)

Servidor MCP **local** que liga o Claude, ou outro programa de IA, ao Solid Edge aberto no seu PC. A IA passa a
ler peças, montagens, árvore de features e a sua seleção, a explorar a API COM ao vivo e,
se você liberar, a criar geometria.

```
Claude Desktop ──stdio/JSON-RPC──► SolidEdgeMcp.exe (x64, STA) ──COM/ROT──► Edge.exe (sua sessão)
```

- C# puro, **.NET Framework 4.8** (já vem no Windows), nenhum pacote NuGet. Compila com o
  `csc.exe` que vem no Windows (`build.cmd`), sem precisar do Visual Studio. Funciona com qualquer cliente MCP por stdio.
- Conecta à instância **já aberta** pela Running Object Table. Não abre um SE novo.
- **Somente-leitura por padrão.** A escrita só funciona depois do botão "Liberar escrita" da guia MCP do Solid Edge
  (e com `SE_MCP_MODE=write`, que o instalador já grava).

## Instalação

Baixe o ZIP da [versão mais recente](https://github.com/CarlosKeese/SolidEdgeMcp/releases/latest).

1. Extraia `SolidEdgeMcp-<versão>.zip` inteiro numa pasta sua.
2. Feche o Solid Edge e dê dois cliques em `instalar.cmd`. Não precisa de administrador.
3. Feche o Claude **por completo** (inclusive perto do relógio) e abra de novo.
4. Com um documento aberto no Solid Edge, peça: *"chame se_status"*.

O instalador copia o servidor para `%LOCALAPPDATA%\SolidEdgeMcp`, registra a guia **MCP** no Solid Edge e liga o Claude:
se a extensão "Solid Edge" já existe, troca o servidor dela; senão, grava `solid-edge` no `claude_desktop_config.json`
(com `.bak`, sem mexer nos outros servidores). Para atualizar, rode o `instalar.cmd` da versão nova.

Remover: "Aplicativos instalados" do Windows, ou `desinstalar.cmd`. A extensão do Claude se remove no próprio Claude.

Opções, num terminal: `instalar.cmd -Leitura` (o Claude nunca altera, nem com a guia liberada), `-Escrita` (desfaz) e
`-ClaudeCode` (registra também no Claude Code do terminal e do VS Code; dentro do app do Claude não precisa).

Alternativas para a ligação com o Claude, com a guia já instalada: arrastar o `.mcpb` da pasta `claude\` para
Configurações → Extensões e ligar *Permitir alterações*, ou usar `claude_desktop_config.example.json` como modelo.

### Ligar outras IAs

Com um documento aberto, clique em **Configurar IA** na guia MCP. A janela mostra os programas de IA deste computador e liga, testa ou desliga cada um:

| Programa | Onde grava |
|---|---|
| Claude (aplicativo) | `claude_desktop_config.json`; com a extensão "Solid Edge" instalada, nada a fazer |
| Claude Code | pelo comando `claude mcp` dele |
| Codex | `~/.codex/config.toml` |
| Gemini CLI | `~/.gemini/settings.json` |
| Google Antigravity | `~/.gemini/config/mcp_config.json` |
| Cursor / Grok Build | `~/.cursor/mcp.json` |
| GitHub Copilot (VS Code e CLI) | `~/.copilot/mcp-config.json` |
| Outro (LM Studio etc.) | "Copiar configuração", para colar no programa |

Antes de gravar, a janela mostra o arquivo e o trecho. Só a entrada `solid-edge` muda, e o arquivo anterior fica com o final `.solid-edge.bak`.
Arquivo com comentário ou erro não é alterado: use "Copiar configuração". A opção **Esta IA só lê** vale mesmo com a escrita liberada na guia.
As instruções das skills chegam a qualquer uma pela ferramenta `se_guia`. O desinstalador também desfaz essas ligações.
Sem a guia: `SolidEdgeMcp.exe --configurar`.

### Conversar

Com um documento aberto, clique em **Conversar** na guia MCP. A janela roda o Claude Code instalado neste computador, com a conta de quem já entrou nele;
ela não vê a senha nem guarda credencial. Sem o Claude Code, ela explica o que instalar.

- A IA recebe **só** as ferramentas do Solid Edge: sem terminal, arquivos ou internet. As configurações e os outros servidores do usuário ficam de fora.
- **Cada operação que altera pede confirmação,** com os argumentos inteiros, mesmo com a escrita liberada: permitir, permitir nesta conversa ou negar. "Permitir nesta
  conversa" não existe para o que pode apagar qualquer coisa, como `se_call`. Nenhum botão da janela libera a escrita: quem libera é a guia.
- **Parar** interrompe a resposta. O que já começou no Solid Edge vai até o fim, e a janela avisa enquanto isso.
- "Usar a seleção" e "Ver a tela" (esta com a ponte do AutoEDM ligada) dizem à IA para onde olhar.
- Uma conversa por documento salvo, em `%LOCALAPPDATA%\SolidEdgeMcp\chat`. A que começou antes de salvar passa para o documento em "Continuar nele". O histórico que a IA lembra fica com o Claude Code, em `~/.claude/projects`.
- O que a IA lê (geometria, nomes, imagens da tela) vai para a Anthropic. A janela diz isso antes da primeira conversa.

### Gerar o pacote

```powershell
powershell -ExecutionPolicy Bypass -File tools\empacotar.ps1          # compila, testa e grava em dist\
powershell -ExecutionPolicy Bypass -File tools\testar-instalador.ps1  # instala o ZIP numa pasta temporária e confere
```

## Ferramentas

| Ferramenta | O que faz | Escreve? |
|---|---|---|
| `se_status` | versão, documentos abertos, doc ativo, modo síncrono/ordenado, caminhos de log e dump | não |
| `se_reconnect` | refaz a conexão e descarta os handles (após `RPC_E_DISCONNECTED`) | não |
| `se_document_properties` | PropertySets do documento (cuidado: "Número da Revisão" é contador de salvamentos) | não |
| `se_feature_tree` | árvore do PathFinder com `Status` (acha as features em vermelho) e grupos | não |
| `se_part_geometry` | caixa de cada corpo em mm, faces por tipo e **tabela de diâmetros** (indica se é furo/pino 360° ou só canto) | não |
| `se_selection` | o que está selecionado no SE: tipo, geometria, Ø, área, caixa, handle | não |
| `se_assembly_occurrences` | componentes com origem (mm) e rotação (°) + quantidade por arquivo (base de BOM do molde) | não |
| `se_inspect` | o "Spy": membros com assinatura completa (`[out]`, `[in,out]`, `[opt]`) e valores ao vivo; com `members: false`, só os valores | não |
| `se_get` | avalia um caminho como `doc.Models.Item(1).Body` | não |
| `se_call` | chama método/propriedade com marshaling correto | **pode**: anunciada como escrita destrutiva; sem escrita liberada, só `Get*/Is*/Has*/Convert*/Find*/Item` |
| `se_batch` | executa até 40 operações do `se_call` numa chamada só, o resultado de uma servindo à seguinte ([ver](#lote-de-operações)) | **pode**, como o `se_call`: a trava vale para cada operação |
| `se_guia` | consulta as [skills do Solid Edge](https://github.com/CarlosKeese/solid-edge-skills), por assunto ou busca. Começa pela `solid-edge-mcp`, que ensina a operar por estas ferramentas; as outras trazem receitas, armadilhas e erros | não |
| `se_api_search` | busca por regex em toda a API do Solid Edge instalado: assinatura, descrição oficial, biblioteca e as notas medidas da skill sobre o membro; funciona também com ele fechado | não |
| `se_api_dump` | regera o arquivo que a busca consulta (raro: a busca gera sozinha, uma vez por versão do Solid Edge) | não |
| `se_hole_table` | HOLES.TXT e bancos `.xlsx` de furos, com as strings exatas que a API aceita | não |
| `se_occurrence_faces` | faces de uma ocorrência com handle, Ø, caixa e **ponto sobre a face já em coordenadas da montagem** (vértice → aresta → parâmetro u,v; `pointFrom` diz qual) | não |
| `se_relations` | diagnóstico das relações e do status de cada ocorrência (bem definida / fixa / subdefinida / **sobredefinida**), detecta fixações automáticas | não |
| `se_clearance` | pares de peças que **invadem**, **encostam** ou **quase encostam** (folga em mm e os dois pontos), entrando nas submontagens; parafuso em furo roscado sai à parte, e o que não foi medido é dito. Não altera nada, mas o Solid Edge pode marcar a montagem como alterada; a resposta avisa | não |
| `se_screenshot` | **imagem** da vista em peça, chapa, montagem ou desenho, sem o AutoEDM: como você a deixou, numa vista padrão enquadrada, ou um pedaço da folha em mm. Reduzida para a IA; as 50 últimas originais ficam em `%LOCALAPPDATA%\SolidEdgeMcp\capturas`. Não muda a sua vista nem marca o documento como alterado | não |
| `se_place_part` | insere peça na montagem, posiciona e **remove a fixação automática** do `AddByFilename` | sim |
| `se_relate` | cria encosto (`contact`), nivelamento (`flush`) ou `axial` com `NormalsAligned` e pontos corretos, e mostra se a peça andou ou girou; `flipAxial` inverte o sentido da peça no eixo | sim |
| `se_unground` | apaga as fixações de todas as ocorrências menos a peça-base | sim |
| `se_new_block` | **peça nova**, não salva, com bloco ou cilindro (receita esboço+extrusão validada) | sim |
| `autoedm_ferramentas` | estado da ponte do AutoEDM e lista das ferramentas dele | não |
| `autoedm_chamar` | executa uma ferramenta do AutoEDM pelo nome | o add-in decide |
| `se_save_copy_as` | `SaveCopyAs` do doc ativo (não renomeia a peça dentro da montagem como faria o `SaveAs`) | sim |

### Com o add-in [AutoEDM](https://github.com/CarlosKeese/AutoEDM)

Com o AutoEDM carregado no Solid Edge, as ferramentas do add-in aparecem na lista com
`[AutoEDM]` na descrição. A lista vem do add-in que está rodando. Nome repetido ganha o prefixo `autoedm_`
(hoje só `autoedm_se_status`). Sem a ponte, sobram as nativas e as duas `autoedm_*` fixas.

O Claude Code lista as ferramentas ao conectar e não repete. Se o SE foi aberto depois, reconecte em `/mcp` ou use
`autoedm_ferramentas` e `autoedm_chamar`.

### A guia MCP e a trava

O add-in de `addin\` cria a guia **MCP** no Solid Edge: Ligar, Somente leitura, Liberar escrita, Desligar, Status
(onde também se escolhe em que modo ela começa), Configurar IA e Conversar. O servidor pergunta o modo à guia a cada ferramenta:

| Guia MCP | Leitura | Escrita |
|---|---|---|
| escrita liberada | sim | sim, com `SE_MCP_MODE=write` |
| somente leitura | sim | não |
| desligado | não (só `se_status` e `se_reconnect`) | não |
| não instalada, não carregada ou sem resposta | só as nativas | não |

O AutoEDM obedece à mesma guia. Uma versão antiga dele, que ainda tem botões de MCP na aba AutoEDM, exige a liberação
nas duas. O Solid Edge só
carrega add-ins com um documento aberto: sem nenhum, a guia não existe e a escrita fica recusada.

Ferramenta que se anuncia como só leitura (`readOnlyHint`) não altera nada nem com a escrita liberada: um caminho com método
no `se_get` é recusado e tem de ir pelo `se_call`.

### Vários programas de IA e vários Solid Edge

Cada programa de IA abre o próprio servidor. Os servidores (todos da 1.5.0 em diante) se revezam por Solid Edge, uma ferramenta por vez: quem chega depois
espera até 120 s, com aviso de quem está usando, e então desiste sem executar nada. `se_status`, `se_guia`,
`autoedm_ferramentas` e `autoedm_se_status` não esperam; o `se_status` traz `ocupadoPor`. A trava é conferida depois da espera.

Com mais de um Solid Edge aberto, `--se-pid N` (ou `SE_MCP_SE_PID`) prende o servidor a um deles. Se ele fechar ou não for
alcançado, o servidor recusa em vez de usar outro. Sem a opção, vale o que o Windows entregar, e o `se_status` lista os demais.
Quem leva o servidor a cada um é a guia MCP, que registra no Windows o PID do Solid Edge em que está. Sem a guia, o segundo só é alcançado
se tiver aberto um documento cujo nome não se repita no primeiro: duas "Peça1" não salvas bastam para a recusa.

### Pedidos em andamento

Dentro de um servidor, uma operação por vez no SE, na ordem de chegada; a lista de ferramentas e o `ping` respondem enquanto isso. Cancelar um
pedido que está na fila impede que ele chegue ao SE. Se ele já começou, **termina no SE** e só a resposta é descartada.
Quem pede progresso recebe um aviso a cada 5 s e a cada etapa das ferramentas do AutoEDM.

Protocolo MCP: revisão 2026-07-28 (sem `initialize`) e as anteriores, de 2024-11-05 a 2025-11-25.

### Linguagem de argumentos do `se_call`

Cada item de `args` pode ser:

| Forma | Vira |
|---|---|
| `12`, `0.02`, `"texto"`, `true` | int, double, BSTR, bool |
| `"@h5"` ou `{"$handle":"h5"}` | objeto COM devolvido antes |
| `{"$missing":true}` | parâmetro `[opt]` omitido |
| `{"$nullDispatch":true}` | IDispatch nulo (um `null` cru dá `DISP_E_TYPEMISMATCH`) |
| `{"$array":"SolidEdgePart.Profile","items":["@h3"]}` | `SAFEARRAY(IDispatch)` **tipado** |
| `{"$dispatch":["@h3",null]}` | `SAFEARRAY(IDispatch)` sem tipo, para objetos de tipos diferentes ou nulos (seções e origens da `BlueSurfs.Add`) |
| `{"$list":[0,{"$doubleArray":[0.01,0]},"@h3"]}` | `SAFEARRAY(VARIANT)`: lista mista, cada item em qualquer forma desta tabela menos `$out` e `$ref` (origens do loft) |
| `{"$doubleArray":[0,0,0]}`, `{"$intArray":[1,2]}` | `SAFEARRAY(double)`, `SAFEARRAY(int)` |
| `{"$out":"double[]","size":3}` | `[out]`/`[in,out]` by-ref; o valor volta em `outArgs` |
| `{"$out":"dispatch"}` · `{"$out":"string[]"}` | saída `IDispatch*` (volta como handle) · saída `SAFEARRAY(BSTR)` (lista de textos). `"object"` é só para `VARIANT*` |
| `{"$int":2}`, `{"$double":1}` | força o tipo |

Se o retorno tiver `.Status`, o resultado diz `igFeatureOK` ou `igFeatureFailed`, porque o SE
não lança erro quando uma feature falha. Em caso de erro, a resposta já inclui a **assinatura
real** do membro, lida do typelib.

### Lote de operações

O `se_batch` recebe a lista `ops`. Cada operação tem `target`, `member`, `kind` e `args`, como no `se_call`; sem `member`, só lê o caminho.
O campo `as` dá nome ao resultado, que serve às operações seguintes no alvo e nos argumentos:

```json
{ "ops": [
  { "as": "perfil", "target": "h4.Profiles", "member": "Add", "args": ["@h5"] },
  { "target": "perfil.Holes2d", "member": "Add", "args": [0, 0] },
  { "target": "perfil", "member": "End", "args": [1] },
  { "as": "furo", "target": "doc.Models.Item(1).Holes", "member": "AddSync",
    "args": [1, {"$array": "SolidEdgePart.Profile", "items": ["@perfil"]}, 1, 13, 0.02, "@h2"] }
] }
```

- **Antes de começar:** nome repetido, nome ou handle que não existe e campo errado recusam o lote inteiro. Sem escrita liberada, o lote que altera nem começa.
- **Parar:** no primeiro erro, recusa ou feature com falha que ele criou; também se o pedido for cancelado ou passar de 60 s, entre uma operação e outra. As seguintes não chegam ao Solid Edge.
- **O que já foi feito fica:** nada é desfeito sozinho. A resposta diz onde parou, o que foi criado e o handle de cada resultado com nome.
- **Uma vez e uma conferência só** para o lote. A conferência mostra a soma das mudanças; para conferir um passo do meio, leia-o dentro do lote.
- Um `"@texto"` que não é handle nem resultado é recusado. Texto que começa com arroba: `{"$string":"@texto"}`.

### Conferência automática

Depois de cada escrita do `se_call`, do `se_new_block` e das ferramentas de montagem, a resposta diz o que mudou **de fato** no documento
ativo (peça, chapa ou montagem), medido antes e depois:

```json
"conferencia": "Peça8: volume igual; faces iguais; caixa igual; features 2 → 3",
"avisos": ["Recorte 2 (ExtrudedCutout_2) entrou com FALHA na árvore. Apague antes de tentar de novo."]
```

`avisos` só aparece quando há o que olhar: feature que falhou (a nova ou uma antiga que quebrou), feature sem efeito, corpo que sumiu,
surgiu ou deixou de ser sólido, superfície que não chegou a ser criada, e histórico de desfazer perdido. Uma chamada que deu erro também traz a conferência, porque o SE às vezes muda o
modelo e lança o erro. Ela só lê e nunca desfaz nada. O que não foi lido sai como `não medido`, nunca como "sem mudança"; desenho e
soldagem ainda são assim. Custa duas leituras por escrita (cerca de 20 ms cada em peça simples, 90 ms com 50 features); se duas seguidas passarem de 1 s, as próximas
daquela peça contam só corpos, faces, features e planos.

Superfícies e corpos de construção também são medidos (faces, área, caixa e se fecharam em sólido):

```json
"conferencia": "Peça7: volume igual; faces iguais; caixa igual; features iguais; construções 1 → 2 (faces 5 → 6; área 5600 → 6600 mm², +1000); itens na árvore 5 → 6"
```

A área é lida até 300 faces somadas; acima disso, como numa malha importada, sai `área não medida`. Uma construção sem corpo (suprimida ou já unida ao sólido) sai como `não respondeu`.

Planos de referência são contados em peça, chapa e montagem (desde a 1.13.0): `planos de referência 6 → 7`. Vale também para a chamada que deu erro e deixou um plano. É só a quantidade, sem aviso: uma
feature síncrona cria planos internos, e a linha lembra disso.

Em montagem, ela diz que peças entraram, saíram, andaram ou mudaram de situação, e quantas relações há:

```json
"conferencia": "Asm4: situação: bloco.par:3 bem definida → SOBREDEFINIDA; relações 4 → 5",
"avisos": ["bloco.par:3 ficou SOBREDEFINIDA: há relações sobrando ou em conflito.",
           "Relação plana entre bloco.par:3 e bloco.par:2: NÃO SATISFEITA."]
```

Avisa também de relação entre peças fixas e, no `se_relate`, `se_place_part` e `se_unground`, de peça que andou sem ser a do pedido; no `se_call`, quem
andou aparece só na linha. Vale o primeiro nível: o que muda dentro de uma peça ou
submontagem não é medido, e a linha diz isso quando não vê mudança. Custa cerca de 2 ms por peça e por relação, em cada
leitura; acima de 500, somadas, ela conta só as quantidades e diz `conferência resumida`.

As ferramentas do AutoEDM que escrevem são conferidas do mesmo jeito (desde a 1.8.0), sem mudar nada no add-in: quem mede é este servidor, no Solid Edge que hospeda
a ponte. O texto do add-in vai intacto e a conferência sai num bloco de texto à parte, `Conferência: …` e um `Aviso: …` por linha. Ela aparece também quando o
add-in recusa ou a conexão cai no meio, para se saber se algo mudou.

## Arrays tipados e o `Interop.SolidEdge.dll`

Para montar `Face[]`, `Profile[]` e `Body[]` (exigidos pelos `SAFEARRAY(IDispatch)`), o
conector carrega o `Interop.SolidEdge.dll`. Ele procura nesta ordem:

1. `SE_MCP_INTEROP` (arquivo ou pasta);
2. a pasta do exe;
3. o cache NuGet `%USERPROFILE%\.nuget\packages\interop.solidedge\...`, que os seus projetos
   (AutoEDM etc.) já baixaram.

Sem o DLL, o conector usa `DispatchWrapper[]`, rota **não validada** em campo. O `se_status`
mostra qual rota está ativa.

### Montagem: as quatro armadilhas que as ferramentas já tratam

Confirmadas ao vivo no SE 2026 (2026-10-01):

1. `Occurrences.AddByFilename` **fixa** cada ocorrência. Com tudo fixo, as relações nascem "OK", mas com
   `DetailedStatus = 4` (entre peças fixas) e não governam nada.
2. `AddPlanar(..., NormalsAligned, ...)`: **encosto = `true`, nivelamento = `false`**, o contrário da leitura
   intuitiva. Com o valor trocado, a peça vira 180°.
3. `ConstrainingPoint1/2` precisam estar **sobre** as faces, em coordenadas da montagem. (0,0,0) fora da face
   deixa a ocorrência **sobredefinida** (status 32776).
4. `AddPlanar` com plano de referência devolve `E_INVALIDARG`, mas **cria** uma relação oculta. Apague-a.

Fluxo recomendado: `se_place_part` → `se_unground` (deixar só a peça-base fixa) → `se_occurrence_faces` →
`se_relate` → `se_relations`.

## Variáveis

| Variável | Valores | Efeito |
|---|---|---|
| `SE_MCP_MODE` | `read` (padrão) / `write` | libera as ferramentas que alteram documentos |
| `SE_MCP_SE_PID` | PID (ou `--se-pid N`) | atende só aquele Solid Edge |
| `SE_MCP_INTEROP` | caminho | local do `Interop.SolidEdge.dll` |
| `SE_MCP_AUTOEDM_PIPE` | nome de pipe | só para teste: outra ponte no lugar da do AutoEDM |
| `SE_MCP_TOOLS` | `tudo` (padrão) / `essencial` | `essencial` mostra só as 26 nativas na lista: cerca de 10 mil tokens por conversa, em vez de 38 mil com as do AutoEDM, que continuam ao alcance por `autoedm_chamar`. É a caixa "Lista curta de ferramentas" da janela Configurar IA. O Claude Code não precisa: ele já carrega cada ferramenta só quando usa |
| `SE_MCP_DATA` | pasta | troca `%LOCALAPPDATA%\SolidEdgeMcp` (logs, capturas e arquivo da API) |

## Problemas comuns

- **"Não encontrei um Solid Edge aberto" com o SE aberto.** Os dois processos estão em níveis de
  privilégio diferentes: um como administrador e o outro não. Nesse caso a ROT não os enxerga
  entre si. Rode os dois do mesmo jeito.
- **Chamadas lentas ou recusadas.** Há um diálogo modal aberto no SE. O filtro OLE insiste por
  60 s e depois desiste.
- **Ferramentas não aparecem.** Veja `%APPDATA%\Claude\logs\mcp-server-solid-edge.log` e o log do
  conector em `%LOCALAPPDATA%\SolidEdgeMcp\logs`. A primeira linha do log mostra o caminho e a
  data do exe que de fato rodou.
- **Claude da Microsoft Store.** O arquivo de configuração pode estar em outra pasta. Abra-o pelo
  próprio Claude (Configurações → Desenvolvedor → Editar configuração).

## Estendendo

Cada ferramenta é um `ToolDef` em `src/Tools/*.cs` (nome, descrição, schema e handler). O caminho
recomendado:

1. Descubra a chamada com `se_api_search` + `se_inspect`.
2. Prove a chamada com `se_call` numa peça descartável (`se_new_block`).
3. Só então transforme a receita numa ferramenta dedicada, retornando mm e medindo o resultado.
4. Registre o que aprendeu na skill `solid-edge-com`, no repositório dela, e traga a revisão nova com
   `tools\atualizar-skills.ps1` (ela vai embutida no exe, para a `se_guia`).

## Estado da validação

Em 20/12/2026, no SE 2026 (226.00.11.04), só leitura: `se_status`, `se_get`, `se_feature_tree`, `se_part_geometry` e
a lista do AutoEDM com a ponte ligada; com ela desligada, as leituras nativas e a recusa de escrita. Com o
add-in desativado, `se_new_block` em modo escrita. Só nos testes automáticos: ponte ocupada e AutoEDM não instalado.
Com a 1.3.0, no mesmo dia: as leituras acima e a lista do AutoEDM, nas duas eras do protocolo. Com a ponte ligada e
liberada: `se_new_block`, `se_save_copy_as`, `se_call`, `se_place_part`, `se_occurrence_faces`, `se_relate` (contact,
flush, axial, com offset), `se_relations` e `se_unground`, conferidos pela posição das peças. `ping` em 1 ms com uma
ferramenta de 23 s rodando, aviso a cada 5 s, cancelamento na fila (nada chegou ao SE) e em andamento (terminou, sem
resposta). Não testado: montagem com peças giradas e submontagens.
Em 21/12/2026, com a guia MCP: escrita liberada, somente leitura, desligado e sem guia, em peça. Na 1.4.1, os botões não se
repetem em Suplementos (peça, montagem, Motion, Studio e Tubing). Não testado: dois Solid Edge abertos ao mesmo tempo e
instalação numa conta do Windows que nunca teve o projeto.
Em 24/12/2026, com a 1.5.0, em peça vazia e só leitura: dois servidores se revezando no mesmo Solid Edge, `ocupadoPor`,
`--se-pid` certo e errado, recusa de método no `se_get` com a escrita liberada e `se_guia`.
Em 25/12/2026, com a 1.5.0 instalada: a guia MCP carregou sem erro e os testes acima se repetiram. Dois servidores com a escrita liberada
pediram `se_new_block` ao mesmo tempo: o segundo esperou a vez, e os dois blocos saíram em peças novas com medidas, volume e faces
certos, sem mudar a peça que já estava aberta. No mesmo dia, com dois Solid Edge abertos e só leitura: `--se-pid` do
primeiro certo, `outrosSolidEdgeAbertos` certo e **o segundo não alcançado**, porque os dois tinham uma "Peça1"; o servidor recusou, sem
usar o errado. Corrigido em seguida com o registro do PID pela guia MCP e repetido com uma "Peça1" em cada um: cada servidor chegou ao seu, e
com um ocupado por 17 s o outro respondeu na hora. Não testado: escrever com dois Solid Edge abertos, as dicas novas dos botões da guia MCP
vistas na tela e dois clientes alterando o mesmo documento.
"Configurar IA", em 25/12/2026: ligar, atualizar e desligar provados com o comando real do Claude Code numa pasta temporária; "Testar" provado
com o Solid Edge aberto. Codex, Gemini CLI, Antigravity, Cursor e Copilot seguem a documentação de cada um e foram testados **só pelo formato
do arquivo**: nenhum está instalado aqui. No SE 2026, em peça: o botão aparece com ícone e dica no mesmo grupo, abre a janela à frente, o segundo
clique a traz de volta, "Testar" responde e cancelar a confirmação não grava nada. Em montagem e desenho, o botão aparece; a janela não foi aberta por eles.
"Conversar", em 25/12/2026, com o Claude Code 2.1.330 e o SE 2026, abrindo a janela direto pelo programa: criar um bloco numa peça nova e conferir as
medidas, negar outro (nada foi criado), parar com uma operação de 19 s em andamento, retomar depois de o motor cair, ler a tela e a seleção. A janela fecha com o processo
do Solid Edge (provado com um processo substituto). Com a versão instalada, no mesmo dia, em peça: o botão aparece com ícone e dica no mesmo grupo, abre a janela à frente e o
segundo clique a traz de volta. Com a guia em somente leitura, a pergunta diz onde liberar, e "Permitir" mesmo assim é recusado pelo servidor, sem criar nada.
Depois da revisão do código, com a versão nova instalada, no mesmo dia e com o modelo real:
- **Troca de documento com a pergunta na tela:** o cartão passou ao outro nome em 1,5 s; "Permitir" logo após a troca não fez nada e perguntou de novo.
- **Continuar nele:** conversa começada numa peça sem salvar, continuada no arquivo salvo e reaberta em outra janela; a IA lembrou do que foi dito.
- **Montagem:** duas cópias de uma peça inseridas e encostadas pelo chat, uma confirmação por operação, conferidas pela posição e por `se_relations`; "Usar a seleção" e "Ver a tela".
- **Desenho:** leitura da folha e uma vista frontal 2:1. A vista saiu certa, mas a IA deu no texto o tamanho da moldura da vista (`DrawingView.Range`) como se fosse o da peça.
  A skill embutida passou a avisar disso. Com a 1.6.0 instalada, o mesmo pedido em dois desenhos novos deu a medida certa (20 × 5 mm) nos dois;
  a IA ainda errou o formato da folha num e disse ter conferido mais linhas do que leu no outro.
- O botão abre a janela no documento certo em montagem e em desenho.

Conferência automática, em 26/12/2026, com o exe compilado (e, no furo certo e no corte com falha, também pelo conector instalado), em peças descartáveis: furo certo (ordenado e síncrono), corte no ar com falha,
ressalto suprimido que quebrou o furo dele, escala 1:1 sem efeito, erro com o modelo já alterado, histórico de desfazer zerado, base apagada e chapa. Não testado: peça grande o bastante
para a conferência resumida, corpo separado e edição dentro da montagem (os dois primeiros, só nos testes automáticos).

Conferência de superfícies, na mesma data, com o exe compilado, em blocos descartáveis de 6 faces: copiar faces (1, 5 e as 6, que fecham em sólido), offset, mudar a distância, suprimir e apagar no ordenado;
copiar e apagar no síncrono, e o offset síncrono que devolve OK sem criar superfície. De 17 a 45 ms por leitura. Não testado: superfície de queima real com muitas faces, malha importada, costura, e superfícies
unidas ao sólido (só nos testes automáticos).

Conferência em montagem, na mesma data, com o exe compilado (e, no encosto e na peça sobredefinida, também pela 1.7.0 instalada), em montagens descartáveis de um bloco repetido: mover e girar por `se_call`,
encosto que arrasta a peça ligada, conflito, peça sobredefinida, relação entre fixas, inserir, soltar, apagar a base e erro sem mudança. Com 250 peças e 250
fixações, cerca de 1 s por leitura, e depois a resumida. Em cópias de dois moldes reais: um com 19 peças e 45 relações (avançar a extração, conflito, suprimir e apagar
relação, apagar placa; 125 ms por leitura) e um com 63 peças fixas (soltar todas; 260 ms). Um deles também como submontagem de outra montagem, e uma peça trocada por
outra. Não testado: montagem síncrona e molde com centenas de relações.

Conferência do AutoEDM, na mesma data, com o exe compilado (e, no `Undo` e no eletrodo, também pela 1.8.0 instalada) e o add-in de 26/12/2026, em documentos descartáveis: peça nova, soma, `Undo`, erro e recusa sem mudança, troca de
ambiente, contração (plano e aplicada), alojamento de O'ring cortado, histórico de desfazer zerado, peça inserida em montagem e desenho (`não medido`); porta-molde criado e trocado, com o produto de um molde real; eletrodo criado a partir de uma peça de ensaio. Só nos testes
automáticos: feature com falha, conexão perdida no meio e Solid Edge da ponte fora de alcance. Não testado: eletrodo de cavidade real, GAP, refrigeração, malha e a ponte
num segundo Solid Edge.

Lote de operações (`se_batch`), em 27/12/2026, com o exe compilado, em peças descartáveis: furos M8 no síncrono e no ordenado, iguais aos das chamadas soltas no volume, nas faces e no desfazer;
parada com `E_FAIL`, com feature falhada, com item errado em `$array`, com nome errado e com o clique do usuário em "Somente leitura" no meio do lote. Quatro furos feitos por um agente gastaram 69% menos tokens novos na conversa (uma rodada de cada jeito). Só nos
testes automáticos: limite de tempo e cancelamento. Não testado: montagem e desenho.

Não testado: liberar a escrita com a pergunta na tela (só nos testes automáticos) e login vencido na janela.

## Licença

MIT (`LICENSE`). O pacote inclui duas bibliotecas da Solid Edge Community, também MIT (`THIRD-PARTY-NOTICES.txt`).
Solid Edge é marca da Siemens; este projeto não tem ligação com a Siemens nem com a Anthropic.

## Histórico

- **1.13.2** (31/12/2026) — o `flipAxial` do `se_relate` funciona: antes ele trocava um argumento que o Solid Edge ignora; agora inverte o sentido da peça no eixo e confere.
  Os avisos dizem quanto a peça girou e andou. A `se_guia` traz o sentido certo de `NormalsAligned` no encosto, no nivelamento e no eixo.
- **1.13.1** (30/12/2026) — a `se_guia` e as notas do `se_api_search` trazem o que foi medido em 29 e 30/12: roscas de tubo (NPT, R, G) com o tamanho certo e a rosca
  visível, ponta de broca, grupos na árvore, peça com dois corpos, peça dentro de submontagem e o histórico de desfazer. Nenhuma ferramenta mudou.
- **1.13.0** (28/12/2026) — a `se_guia` traz a skill `solid-edge-mcp`: qual ferramenta usar em cada tarefa, a ordem de trabalho, quando pedir a escrita, como ler a conferência e o que fazer em cada
  erro. As instruções que toda IA recebe ao conectar caíram de 4110 para cerca de 1560 caracteres, com o essencial primeiro: o Claude Code cortava o fim delas.
  A conferência conta também os planos de referência criados ou apagados.
- **1.12.0** (27/12/2026) — três ferramentas novas: `se_batch` (várias operações numa chamada só, o resultado de uma servindo à seguinte, parando no primeiro erro ou feature com falha),
  `se_clearance` (peças que invadem, encostam ou quase encostam) e `se_screenshot` (imagem da vista, sem o AutoEDM). A janela Conversar carrega cada ferramenta só quando usa, e os
  outros programas têm a "Lista curta de ferramentas". O `se_call` recebe objetos COM e listas de textos de saída (`{"$out":"dispatch"}`, `{"$out":"string[]"}`). O `se_inspect` ganhou `members: false`, que traz só os valores.
  O `se_guia` traz as medidas novas: rosca que saía errada, desenho 2D, BlueSurf e costura em peça real, folga e captura.
- **1.11.0** (26/12/2026) — o `se_call` monta listas com objetos de tipos diferentes e nulos (`$dispatch`) e listas mistas (`$list`), que as superfícies por loft e BlueSurf exigem.
  Um item errado é recusado com explicação, antes de chegar ao Solid Edge. O `se_guia` traz as receitas medidas de superfície regrada, varrida, loft e BlueSurf.
- **1.10.0** (26/12/2026) — a conferência mede também superfícies e corpos de construção (faces, área, caixa e se fecharam em sólido), avisa quando uma superfície não chegou a
  ser criada e não acusa mais de "sem efeito" a cópia de superfície em peça síncrona. `se_api_search` funciona com o Solid Edge fechado. Um erro COM não aparece mais com a mensagem de outro anterior.
- **1.9.0** (26/12/2026) — `se_api_search` procura em toda a API do Solid Edge instalado, e não só no que o documento aberto alcança; cada resultado traz a
  descrição oficial e as notas medidas das skills. A conferência espera até 5 s pelo documento ativo (eram 2 s).
- **1.8.0** (26/12/2026) — a conferência automática cobre também as ferramentas do AutoEDM que escrevem (eletrodos, porta-molde, O'ring e as demais), num bloco
  à parte e sem mudar o add-in. Ela espera até 2 s pelo documento ativo, então criar eletrodo e fechar documento também são medidos. Skills de 26/12/2026.
- **1.7.0** (26/12/2026) — conferência automática: depois de cada escrita em peça, chapa ou montagem, a resposta diz o que mudou de fato e avisa o que saiu
  errado (feature com falha, corpo que sumiu, peça sobredefinida, relação que não governa). As ferramentas do AutoEDM ainda não são conferidas.
- **1.6.0** (25/12/2026) — botão **Conversar** na guia MCP: janela de conversa que usa o Claude Code instalado, só com as ferramentas do Solid Edge
  e com confirmação por operação. Uma conversa por documento salvo.
- **1.5.0** (25/12/2026) — `se_call` passa a se anunciar como escrita destrutiva (um cliente que aprova leituras sozinho a deixava
  passar), e as de leitura não escrevem nem com a escrita liberada. Vez entre programas de IA no mesmo Solid Edge. `--se-pid`.
  `se_guia` leva as skills a quem não as carrega. Textos não falam mais só do Claude. Botão **Configurar IA** na guia MCP.
- **1.4.1** (21/12/2026) — os botões da guia MCP deixam de aparecer repetidos na guia Suplementos.
- **1.4.0** (21/12/2026) — guia MCP própria no Solid Edge, dona da trava. **Sem o add-in da guia instalado, a
  escrita passa a ser recusada**; antes bastava `SE_MCP_MODE=write`. Instalador único, com desinstalador.
- **1.3.1** (20/12/2026) — corrige a descrição do sinal de `offset_mm` no `se_relate`.
- **1.3.0** (20/12/2026) — protocolo 2026-07-28, cancelamento, progresso periódico e leitura do stdin durante uma
  ferramenta. Substitui o `AutoEDM.Mcp`. `install.ps1 -ClaudeCode`.
- **1.2.0** (20/12/2026) — projeto próprio. Conecta à ponte do AutoEDM e oferece as
  ferramentas dele; a trava da ribbon vale para as nativas. Corrige um furo na somente-leitura: `se_get` com um
  método no caminho (`doc.Save()`) o executava.
- **1.1.2** (04/10/2026) — corrige o conector que caía com *"Connection closed"* desde a 1.1.1:
  o processo subia mas nunca recebia o `initialize` do Claude Desktop. Agora o stdin/stdout é
  aberto pelo handle Win32 detectando pipe **overlapped**, a leitura roda numa thread própria
  (o COM continua na thread STA), e o log registra tipo/modo do stdin, cada mensagem recebida,
  JSON inválido, exceções não tratadas e um aviso se nada chegar em 10 s.
