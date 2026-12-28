# Plano: configurar qualquer IA e conversar dentro do Solid Edge

> **Estado (2026-12-25):** provas do motor do chat feitas; correções da API (itens 1, 3, 4, 5 e 12) prontas na 1.5.0, instalada, testada no Solid Edge e publicada em 2026-12-25. Botão **Configurar IA** (fase 2) construído e visto na guia do SE 2026. Botão **Conversar** (fase 3) pronto na 1.6.0, provado em peça, montagem e desenho no SE 2026 e publicado em 2026-12-25. Continua o `PLANO_GUIA_MCP.md`.
> Cada fato abaixo diz de onde veio. O que ninguém mediu ainda está em "Provas antes de construir".

## Objetivo

Dois botões novos na guia MCP:

1. **Configurar IA:** acha os programas de IA do computador, liga cada um a este servidor e entrega a skill junto.
2. **Conversar:** abre uma janela de chat ligada à peça aberta, com a mesma skill, as mesmas ferramentas e a mesma trava.

## Resumo

- O servidor já serve para qualquer cliente MCP por stdio. O que prende o projeto ao Claude é o instalador, os textos e o
  caminho da skill.
- A skill só chega hoje a quem usa Claude Code com o plugin. As outras IAs recebem 11 regras fixas no código e mais nada.
- O chat deve ser **mais um cliente** do `SolidEdgeMcp.exe`, em processo separado. Assim herda ferramentas nativas, AutoEDM,
  trava e correções futuras, e não há como o chat escapar da guia.
- Há uma correção a fazer antes de qualquer chat: `se_call` se anuncia como só leitura e pode apagar uma feature (item 1).

## O que falta na API

Medido em 2026-12-24 com o `bin\SolidEdgeMcp.exe` desta máquina, o Solid Edge aberto e a ponte do AutoEDM no ar.

### Precisa antes do chat

| # | Falta | Como está hoje | O que fazer |
|---|---|---|---|
| 1 | Anotação honesta de escrita | `se_call` sai com `readOnlyHint: true`, mas com a escrita liberada executa `Delete` e grava propriedade. As nativas que escrevem saem com `destructiveHint: false`, até `se_unground`, que apaga relações. Um cliente que aprova sozinho o que é "só leitura" não pergunta nada | `se_call` deixa de se anunciar como leitura; separar em `se_call` (escreve) e leitura pelo `se_get`, ou marcar como escrita. `destructiveHint` por ferramenta |
| 2 | Skill pelo próprio servidor | `resources/list` vazio, `resources/read` e `skills/*` respondem "não suportado" | Extensão oficial `io.modelcontextprotocol/skills`: `skills/list`, `skills/get`, `resources/read` |
| 3 | Skill para quem não tem suporte a skill | Só o texto fixo de `Instructions.cs` | Ferramenta de leitura `se_guia`: lista os assuntos e devolve um capítulo da skill. Funciona em qualquer modelo que chame ferramenta |
| 4 | Fila única entre clientes | A fila "uma operação por vez" é de cada processo. Claude Desktop e chat abertos juntos são dois processos no mesmo SE; a ponte do AutoEDM atende um por vez e responde "ocupada" | Trava nomeada por PID do Solid Edge, com espera e aviso de quem está usando |
| 5 | Escolher o Solid Edge | O servidor liga-se à instância que o Windows entrega; não aceita um PID | Opção `--se-pid`, para o chat aberto num SE falar com aquele SE |
| 6 | Lista de ferramentas menor | 79 ferramentas (22 nativas e 57 do AutoEDM), 85 mil caracteres por conversa; só as nativas, 17 mil. Estimativa: mais de 20 mil tokens | Perfis (leitura, peça, montagem, molde, tudo). Na prova do chat, o Claude Code também enviou a lista inteira |

### Melhora muito o chat

| # | Falta | Como está hoje | O que fazer |
|---|---|---|---|
| 7 | Ver o modelo sem o AutoEDM | Captura de tela só pelo `se_captura` do AutoEDM | Captura nativa por `View.SaveAsImage` / `SheetWindow.SaveAsImage` (existem no índice da API; provar antes) |
| 8 | Desfazer o que o agente fez | Nada. A skill já mediu a receita: diferença de `UndoTransactionCount` e `PartDocument.Undo(n)` | Ferramenta `se_desfazer` e botão no chat. Só em peça: montagem não tem `Undo`, e peça editada dentro da montagem conta zero passos. Nesses casos, oferecer salvar antes |
| 9 | Trabalho básico sem o AutoEDM | Sem ele não há abrir, ativar ou fechar documento, variáveis, desenho, furo nem extrusão dedicados; sobra `se_call` | Começar por documentos e variáveis. Modelagem de molde continua no AutoEDM |
| 10 | Resultado estruturado | Nenhuma das 79 tem `outputSchema`; volta JSON dentro de texto | `structuredContent` nas de leitura, para o chat mostrar tabela de furos e árvore em vez de texto cru |
| 11 | Aviso de lista mudada | `listChanged: false`. Quem conectou com o SE fechado não vê as do AutoEDM | Emitir `notifications/tools/list_changed` quando a ponte sobe ou cai |
| 12 | Textos neutros | Guia, confirmação de escrita, erros e instalador dizem "Claude" | Trocar por "agente" ou pelo nome do cliente. Não mudar as frases que o mod `ponte-autoedm` procura (ver Vínculos) |

Fica de fora de propósito: transporte HTTP. Serviria a clientes na nuvem, como o ChatGPT da web, mas abre porta de rede para um
programa que comanda o CAD.

### Feito na 1.5.0 (2026-12-24)

| # | Como ficou |
|---|---|
| 1 | `se_call` se anuncia como escrita destrutiva. O mesmo furo existia em `se_get` e `se_inspect`: com a escrita liberada, um método no caminho era executado. Agora toda ferramenta de leitura recusa |
| 3 | `se_guia`: assunto, seção ou busca, com 29 arquivos das skills embutidos no exe (o ZIP cresce 0,2 MB). Revisão fixada em `recursos\skills.json` |
| 4 | Vez por PID do Solid Edge, com nome de quem usa, limite de 120 s e trava conferida no fim da espera. Provado em 2026-12-25 com dois servidores criando um bloco cada ao mesmo tempo |
| 5 | `--se-pid`. O Solid Edge registra no Windows também os documentos não salvos, e por eles se chega a cada instância. Falhou com dois abertos em 2026-12-25; corrigido e provado no mesmo dia, só leitura, ver abaixo |
| 12 | Textos do servidor, da guia e do instalador. As frases do mod `ponte-autoedm` têm teste |

Continuam abertos: 2 (extensão oficial de skills) e 6 a 11. A skill `solid-edge-mcp` entrou na 1.13.0 (`PLANO_SKILL_MCP.md`). Antes dela, a `se_guia` só entregava texto escrito para quem
programa em C#, com uma nota de tradução para as ferramentas.

**Item 5, falha e correção.** Com uma "Peça1" em cada Solid Edge, o registro do Windows (ROT) lista as duas, mas entrega sempre a do
primeiro; a `Application` também. O segundo fica inalcançável de fora, e o servidor recusa. Nome repetido é o caso comum, porque todo Solid Edge
novo começa em "Peça1". Pelas janelas do segundo também não se chega: nenhuma expõe um objeto do Solid Edge. Correção (`InstanceRot`): o
add-in da guia, que roda dentro de cada Solid Edge, registra na ROT a própria `Application` com um nome que leva o PID. Só informa, não
recebe pedido. O registro é fraco: não segura o Solid Edge aberto e some com o processo. Provado entre processos com um objeto COM qualquer,
nos testes automáticos e, instalado, com dois Solid Edge, cada um com a sua "Peça1": `--se-pid` certo nos dois, em qualquer ordem, e fila separada.

Vistos no teste de escrita de 2026-12-25, a ajustar:

- **`se_new_block` parece ter falhado quando deu certo:** o log traz `Profile.End(1) = -103 (diagnóstico; 0 = válido)`, e o sólido sai
  correto. Pela skill, −103 indica linhas do esboço sem relações entre si. Falta explicar isso no texto ou ligar as linhas.
- **`se_status` não entra na fila, mas demora enquanto o Solid Edge trabalha:** 2,5 s durante a criação de um bloco, contra cerca de 0,1 s
  com ele livre. O chat não deve ler essa demora como queda da conexão.

## O que falta na skill

**Feito em 2026-12-28** (`PLANO_SKILL_MCP.md`), com uma diferença: `Instructions.cs` continua escrito à mão, mais curto, e um teste o compara com a skill.

A `solid-edge-com` ensina a **programar** o Solid Edge em C#. As de desenho, malha e molde não citam uma única ferramenta MCP. Uma IA que
só tem as ferramentas recebe conselho de `ref`/`out` e `dynamic`, que não usa.

- **Skill nova `solid-edge-mcp`, no repositório `solid-edge-skills`:** curta, para **operar** pelo MCP. Qual ferramenta para cada tarefa,
  ordem de trabalho, quando pedir a escrita, como conferir o resultado. Aponta para as outras nos detalhes.
- `Instructions.cs` passa a ser gerado do começo dessa skill. Hoje é cópia à mão e envelhece sozinha.
- Correção continua entrando só por `solid-edge-skills`. Aqui fica uma cópia com a revisão fixada, trazida por `tools\atualizar-skills.ps1`.

A família toda tem cerca de 3,3 MB em 81 arquivos, dentro do limite da extensão (512 arquivos e 16 MiB por skill).

## Requisitos: Configurar IA

| Cliente | Ligar o servidor | Entregar a skill |
|---|---|---|
| Claude Desktop | extensão `.mcpb` ou `claude_desktop_config.json` (o instalador já faz) | `.skill` enviado pelo usuário; o app não tem suporte confirmado a skill por MCP |
| Claude Code | `claude mcp add` | plugins de `solid-edge-skills` (`claude plugin install`) ou pelo próprio servidor |
| Codex | `$CODEX_HOME` ou `~/.codex`, `config.toml`, `[mcp_servers.*]`; subir os limites: 30 s para iniciar, 600 s por ferramenta (padrão 10 e 60) | `~/.agents/skills` |
| Gemini CLI | `~/.gemini/settings.json`, `mcpServers` | `~/.agents/skills` |
| Google Antigravity | `~/.gemini/config/mcp_config.json`, `mcpServers`, `timeoutSeconds` 600 (padrão 180) | ferramenta `se_guia` |
| Cursor / Grok Build | `~/.cursor/mcp.json`, `mcpServers`, com `"type": "stdio"` | `~/.agents/skills` |
| GitHub Copilot (VS Code e CLI) | `$COPILOT_HOME` ou `~/.copilot`, `mcp-config.json`, `mcpServers`, com `type` e `tools`; o `mcp.json` do VS Code é legado | pasta do agente em uso (`~/.copilot/skills` ou `~/.agents/skills`) |
| LM Studio | `mcp.json`, `mcpServers`; caminho não documentado, só "Copiar configuração" | ferramenta `se_guia` |
| Outro | botão "Copiar configuração" | ferramenta `se_guia` |

Uma pasta só, `~/.agents/skills`, atende Codex, Gemini CLI e Cursor, segundo a documentação de cada um.

- **C1.** Mostrar só o que existe no computador, com estado: não ligado, ligado, ligado a um caminho antigo, skill desatualizada.
- **C2.** Antes de gravar, mostrar o arquivo e o trecho. Guardar cópia `.bak`. Nunca mexer nos outros servidores.
- **C3.** Arquivo inválido ou com comentários: não reescrever; oferecer o trecho para colar.
- **C4.** Rodar de novo não duplica nada. "Desligar" tira só o que este programa pôs.
- **C5.** Botão "Testar": sobe o servidor como o cliente faria e chama `se_status`.
- **C6.** O nome registrado é sempre `solid-edge`. O mod depende dele.
- **C7.** O modo gravado é `write`, como no instalador, porque quem libera é a guia. Opção "esta IA só lê".
- **C8.** O instalador passa a usar o mesmo código, para não haver duas lógicas de configuração.

**Feito em 2026-12-25** (`src\Setup`): C1 a C7, menos o estado "skill desatualizada". Formatos conferidos na documentação de cada programa ou no código do Codex.
Decisões: a janela fica no próprio `SolidEdgeMcp.exe`, em processo à parte, para uma falha não derrubar o Solid Edge; a cópia se chama
`.solid-edge.bak`, para não apagar um `.bak` do usuário; o desinstalador chama `--desligar-ias`.

**Ficou de fora:** C8 (o instalador ainda tem a lógica dele para o Claude) e instalar skill em `~/.agents/skills`: a skill `solid-edge-mcp` não existia
na época, e a `se_guia` já entrega o conteúdo. O critério da fase, cada cliente chamar `se_status`, só dá para cumprir com o cliente instalado.

## Requisitos: Conversar

### Motores

| Motor | Vantagem | Limite |
|---|---|---|
| **Claude Code já instalado** (`claude -p`, em `stream-json`) | Usa a conta do próprio usuário, sem chave de API. Já traz ciclo de ferramentas, resumo de conversa longa, retomada e skills | Só Claude. Exige o Claude Code instalado |
| **API da Anthropic** | Não depende de outro programa; SDK oficial em C# | Chave e cobrança por uso; o ciclo de ferramentas é nosso |
| **Compatível com OpenAI** (Ollama, LM Studio, OpenAI e outros) | Atende o "qualquer IA", inclusive local e sem internet | Qualidade varia muito com 79 ferramentas; exige perfis (item 6) |

**Recomendação:** começar pelo Claude Code instalado e fazer os outros dois sobre uma interface comum. É o caminho com menos código
próprio e já existe nesta máquina (2.1.330).

**O que a Anthropic permite** (página *Legal and compliance* do Claude Code, lida em 2026-12-24):

- Produto pode rodar o Claude Code sem modificá-lo, com cada usuário entrando na própria conta pelo fluxo da Anthropic, aceitando os
  Commercial Terms e sem limitar as formas de login.
- Não pode oferecer login do claude.ai dentro do nosso programa, nem guardar ou repassar a credencial.
- Não pode usar "Claude Code" nem "Anthropic" no nome do botão ou do produto. Dizer em texto que ele roda o Claude Code pode.

Isto é a leitura do texto, não parecer jurídico. Aceitar os termos é decisão do Carlos.

### Funções

- **H1.** Janela própria, que não trava o Solid Edge e fecha junto com ele. Texto aparecendo aos poucos, histórico por documento, parar.
- **H2.** Cabeçalho com documento ativo, modo da guia e IA em uso.
- **H3.** Cada ferramenta usada aparece na conversa, com argumentos e resultado recolhidos.
- **H4.** Botões de contexto: "usar a seleção" e "ver a tela".
- **H5. Confirmação por operação que escreve,** mesmo com a escrita liberada: permitir, permitir nesta conversa, negar. A guia libera a
  sessão; o chat confirma o passo.
- **H6.** Com a guia em leitura e um pedido que escreve, o chat explica onde clicar. **Não existe botão no chat que libere a escrita.**
- **H7.** "Parar" avisa que a operação já iniciada no SE termina. Isso é limite do Solid Edge.
- **H8.** Desfazer o último passo do agente, quando o item 8 permitir.
- **H9.** Custo ou uso da conversa, quando o motor informar. Limite configurável nos motores por chave.
- **H10.** Escolha de modelo lida do provedor, sem lista fixa no código.

### Segurança

- **S1.** O agente do chat recebe só as ferramentas do Solid Edge e a leitura da skill. Terminal, edição de arquivo e web desligados.
- **S2.** Chave de API no cofre do Windows, nunca em arquivo de texto nem no log.
- **S3.** Nome de arquivo, propriedade e texto de desenho são dados: um desenho de cliente pode trazer instrução escondida. Por isso H5 não
  é opcional por padrão.
- **S4.** Na primeira conversa com um provedor na nuvem, dizer que geometria, nomes e imagens da peça saem do computador. Peça de cliente sob
  sigilo é motivo para o motor local.

## Desenho proposto

> **Construído em 2026-12-25 com uma mudança:** o programa do chat (`SolidEdgeMcp.Chat.exe`) é WPF no .NET Framework 4.8, e não .NET 10. O 4.8 já vem no Windows, então nada se
> instala, o ZIP não cresce dezenas de MB e o chat deixa de ser item opcional; e ele reaproveita o código do servidor. O Configurar IA ficou no `SolidEdgeMcp.exe`.
> A skill chega pela `se_guia`, sem ferramenta de leitura de arquivo (S1 mais estreito que o proposto).

```
Edge.exe ── guia MCP (net48) ── clique ──► SolidEdgeMcp.App.exe (novo, .NET 10, WPF/MVVM)
                │                            ├─ Configurar IA ──► arquivos de cada cliente
                │ pipe de estado             └─ Conversar ──► motor (Claude Code | API | local)
                ▼                                                   │ MCP por stdio
          SolidEdgeMcp.exe ◄────────────────────────────────────────┘
                ├─ COM ──► Solid Edge
                └─ pipe ──► AutoEDM
```

- **Processo separado, não painel dentro do SE.** Queda, rede e chave de API ficam fora do `Edge.exe`, e o add-in continua pequeno.
  Um painel acoplado é possível (`OnCreateEdgeBarPage`, na biblioteca já usada) e pode vir depois.
- **.NET 10 só no programa novo,** publicado com o runtime junto, para não exigir instalação. O servidor segue em C# 5 / net48 e sem NuGet.
  Custo: o ZIP cresce dezenas de MB. A janela de chat vira item opcional do instalador.
- **A guia só abre o programa,** passando o PID do Solid Edge. O pipe de estado continua sem ler pedido nenhum.
- **Os dois botões entram no grupo que já existe:** dois grupos viraram duas guias no SE 2026. Subir `GuiVersion`.

## Vínculos a preservar

| Projeto | Do que ele depende | Regra |
|---|---|---|
| **AutoEDM** | linha do pipe `SolidEdgeMcp.Guia.v1`; contrato `AutoEDM.Bridge.v1` | Não mudar nenhum dos dois. Ferramenta nova dele aparece sozinha no chat |
| **solid-edge-skills** | é a única fonte do conhecimento | Skill entra aqui por versão fixada, nunca editada aqui |
| **Mod `ponte-autoedm`** | desde a 0.4.0: nome `solid-edge`, campos do JSON do `se_status`, frases de `AutoEdmBridge.Explain` e `GuideClient.Explain` e as de Solid Edge fechado. Até a 0.3.0: `autoedm_se_status` e linha `estado:` | Testes `Campos_do_se_status_que_o_mod_le` e `Frases_que_o_mod_procura`. Não tirar a linha `estado:`: ainda há quem use o mod antigo |
| **Kenatec.com** | baixa o ZIP da última versão no GitHub | Manter o nome do ZIP e um só ZIP principal |

## Provas antes de construir

1. **Claude Code como motor:** conversa de vários turnos por `stream-json`, com a skill por `--plugin-dir`, só o nosso servidor
   (`--strict-mcp-config`) e ferramentas internas limitadas (`--tools`). A documentação diz que skill servida por MCP **não** funciona em
   `-p`, por isso o `--plugin-dir`.
2. **Confirmação no chat (H5):** `--permission-prompt-tool` pede uma ferramenta MCP que responda. Provar que ela consegue abrir a pergunta na
   janela e esperar o usuário.
3. **Login da conta:** a documentação avisa que `--bare`, que ignora o login da assinatura, será o padrão de `-p` numa versão futura. Saber
   como manter o modo atual.
4. **Dois clientes ao mesmo tempo** no mesmo Solid Edge, com e sem AutoEDM.
5. **Captura nativa** por `View.SaveAsImage`, em peça, montagem e desenho.
6. **Modelo local** com o perfil "leitura": acerta a ferramenta certa? Só depois disso prometer "qualquer IA" no chat.

### Resultado das provas 1 a 3 (2026-12-24)

Claude Code 2.1.330, com o `SolidEdgeMcp.exe` e o Solid Edge 2026 reais, servidor em `SE_MCP_MODE=read`. As respostas do modelo foram
**simuladas** por uma API falsa local, porque o login do Claude Code nesta máquina venceu em 22/12. Isto prova o mecanismo, não se a IA
escolhe bem as ferramentas.

| O que | Resultado |
|---|---|
| Início e vários turnos num processo só | Pronto em 0,8 s, com as 79 ferramentas; o histórico segue entre os turnos |
| Isolamento | Com `--restricted --strict-mcp-config --tools "Skill,Read"`, entraram só as nossas ferramentas, `Skill` e `Read`. O `CLAUDE.md` do usuário não foi enviado |
| Skill por `--plugin-dir` | Carrega. Os capítulos em `references` só abrem se a pasta da skill também for passada em `--add-dir`; o resto do disco continua recusado |
| Leitura sem perguntar | No modo padrão até `se_status` pede confirmação. As de leitura precisam ir em `--allowedTools`; as de escrita ficam de fora e perguntam |
| Confirmação por ferramenta MCP (documentada) | Funciona. Esperou 70 s pela resposta. A ferramenta de confirmar não aparece para o modelo |
| Confirmação por `--permission-prompt-tool stdio` | Funciona. Esperou 75 s. Traz nome, argumentos e um pedido que a janela responde; o valor `stdio` não aparece na ajuda da CLI |
| Negar | O modelo recebe o texto da recusa e a conversa segue |
| Permitir com o servidor em leitura | A trava do servidor recusou do mesmo jeito: confirmar no chat não passa por cima dela |
| Parar | Para em menos de 0,1 s, durante o texto ou com a confirmação aberta. A próxima mensagem funciona no mesmo processo |
| Processo morto no meio da resposta | `--resume` recupera o histórico; não ficou nenhum `SolidEdgeMcp.exe` órfão |

**O que muda no projeto:**

- **Login vencido é caso normal.** O `init` chega sem erro e a falha só aparece na primeira resposta. O chat precisa reconhecê-la e
  mandar o usuário entrar de novo no Claude Code.
- **Usar o caminho documentado da confirmação** (ferramenta MCP), servida pelo programa do chat. O `stdio` fica de reserva.
- **A lista de leitura não pode vir do `readOnlyHint`** enquanto o item 1 não for corrigido: `se_call` entraria nela.
- **Pasta de trabalho neutra:** o caminho dela vai para o modelo, e uma pasta do perfil leva o nome do usuário.
- **Texto de sistema próprio:** o padrão é de programação e lista skills internas que não servem aqui (`code-review`, `loop`).
- **O item 6 continua valendo:** as ferramentas foram enviadas inteiras (78 mil caracteres por pedido), sem carga sob demanda. Isso foi com a
  API falsa e foi confirmado depois com o login real.

**Com o modelo real** (Sonnet 5.5, login do plano Pro, texto de sistema próprio). O Solid Edge estava fechado, então só havia 24
ferramentas: 22 nativas, `Skill` e `Read`. A segunda tabela é com ele aberto, numa peça vazia, e o AutoEDM ligado.

| O que | Resultado |
|---|---|
| "Crie um bloco de 100 x 60 x 20" | Escolheu `se_new_block` com as medidas certas e pediu confirmação em 3 s. Negado, disse que não criou nada |
| Pergunta sobre `AddByFilename` | Abriu a skill, leu só o capítulo certo e respondeu em 7 s. Disse o que a skill não explica, em vez de inventar |
| Solid Edge fechado | Explicou o erro em português e o que conferir; não inventou medidas |
| Tamanho do pedido | 13,4 mil tokens no início, com 22 ferramentas do Solid Edge; depois vem quase tudo do cache. Abrir a skill somou 9,9 mil |
| Consumo | O motor informa o uso das janelas de 5 horas e de 7 dias do plano, o que atende o H9 |

| Com o Solid Edge aberto | Resultado |
|---|---|
| "O que está aberto?" e "qual o tamanho?" | Usou `se_documentos` e `se_part_geometry`; respondeu em 3 s cada e disse que a peça estava vazia |
| "Capture a tela" | A imagem do `se_captura` chega ao modelo, que a descreveu certo. O item 7 só é preciso sem o AutoEDM |
| Tamanho do pedido com 79 ferramentas | 41,6 mil tokens, contra 13,4 mil só com as nativas: as do AutoEDM custam 28 mil. A lista vai inteira também com o login real, o que confirma o item 6 |
| Parar um `se_api_dump` (18 s) aos 3 s | O chat parou na hora, mas o Solid Edge seguiu até o fim e o resultado foi descartado. A pergunta seguinte esperou 15 s na fila |
| Segundo cliente durante essa operação | Leu o mesmo Solid Edge em 0,1 s, no meio da operação do primeiro. Nada os separa: confirma o item 4. Só leitura foi testada |

- **H7 fica mais exigente:** depois do "Parar", a janela mostra "o Solid Edge ainda está terminando" até a fila liberar.
- **`autoedm_se_status` confunde o chat:** ele informou "escrita liberada", que é o modo da ponte, com o nosso servidor em leitura. O
  cabeçalho (H2) e a skill devem usar `writeAllowed` do `se_status`.

**Conclusão: o Claude Code serve como motor do chat.** Ainda não testado pelo chat: peça com geometria, escrita permitida de ponta a ponta,
e o login quando `--bare` virar padrão. Dois clientes escrevendo juntos já foi provado direto nos servidores, sem o chat.

## Fases

| Fase | Entrega | Pronto quando |
|---|---|---|
| **0** | Provas 1 a 3 (**feita** em 2026-12-24) | Respostas medidas e anotadas aqui |
| **1** | API: itens 1, 3, 4, 5 e 12 (**feitos** na 1.5.0); skill `solid-edge-mcp` **feita** na 1.13.0; falta o 2 | Testes novos passando; mod e AutoEDM conferidos sem mudança neles |
| **2** | Botão **Configurar IA** (**construído** e visto no SE; falta testar nos clientes que não estão nesta máquina) | Cada cliente instalado chama `se_status` e lê a skill |
| **3** | Botão **Conversar** com Claude Code: H1 a H7, S1, S3 e S4 (**construído**; os três critérios provados com o modelo real em 2026-12-25, e depois montagem e desenho; falta o login vencido na janela) | Criar e conferir uma peça pelo chat; negar uma escrita; parar no meio |
| **4** | Itens 6 a 8 e 10: perfis, captura, desfazer, resultado estruturado | Cada um provado no SE |
| **5** | Motores por chave e local, com S2 | Mesmos testes da fase 3 em cada motor |

A fase 2 já entrega valor sozinha, mesmo que o chat demore.

## Projetos parecidos

- **MCP for Unity** (CoplayDev): janela que configura vários clientes, com estado por cliente e "configurar todos". É o modelo do botão 1.
- **blender-llm:** chat com Ollama no painel lateral do Blender. Executa código gerado, com botão de confirmar; execução automática vem desligada.
- **BlenderMCP Pro / Ultra** (pagos): chat com vários provedores e chave nas preferências. Vi só os anúncios.
- **SolidWorks:** há servidores MCP da comunidade, e a Dassault tem os assistentes AURA e LEO.

### Para o Solid Edge (lidos em 2026-12-25)

**[SolidEdge-MCP](https://github.com/tylerwagler/SolidEdge-MCP)** (tylerwagler; Python, MIT, 0.1.0rc1). Só servidor MCP, sem chat nem botão.
A página dele no LobeHub está atrasada; vale o repositório.

| | Ele | Nós |
|---|---|---|
| Ferramentas | 119, muitas de modelagem direta (chapa, superfície, desenho, montagem) | 23 próprias (com `se_call` para o resto) e as do AutoEDM |
| Trava de escrita | Só as anotações do MCP; quem decide é o cliente | Botão no Solid Edge, conferido pelo servidor |
| Vários programas de IA ou vários Solid Edge | Nada na conexão: usa o que o Windows entregar | Fila por Solid Edge e `--se-pid` |
| Avisos do Solid Edge | Desliga `DisplayAlerts` ao conectar | Não mexe |
| Conhecimento | 2 guias curtos e 4 prompts | `se_guia` com as skills medidas |
| Instalação | `git clone` e `uv sync` | ZIP com instalador, ou `.mcpb` |

Ideias a aproveitar: toda criação confere faces **e volume** (o volume pega o que a contagem de faces não pega); ferramentas de desfazer e de imagem da vista
(itens 7 e 8 daqui); testes que comparam cada nome de membro COM com o dump do typelib; prompts prontos, como revisão da peça. A lista dele do
que o Solid Edge 2026 recusa ou derruba (`reference/VERIFICATION_STATUS.md`) serve de pista: conferir antes de levar às skills.

**[SphereHarness](https://sphereharness.io/help/solidedge)** (PLM CAD Utilities; pago, 49 EUR por mês para o Solid Edge no preço de lançamento). É o
concorrente direto da fase 3: guia no Solid Edge, chat, e o usuário escolhe a chave de um provedor, o Ollama ou um agente já instalado (Claude Code,
Codex, Gemini CLI). Confirma o caminho do plano. Li só as páginas públicas, sem instalar.

Ideias a aproveitar: cartão "permitir uma vez / sempre nesta sessão / recusar", que recusa sozinho em 5 minutos; seletor que prende a conversa a um Solid Edge;
lista de cada chamada ao CAD com o resultado; Parar também para os subagentes. O canal **Copilot** dele liga o Microsoft Copilot ao PC por um
servidor na internet. Fica fora daqui: exigiria servidor, contas e dados do modelo passando por terceiros.

Há outros servidores no GitHub, ainda não lidos: `1337332551-dot/solidedge-mcp-server` (C#, permissões em camadas e ensaio sem executar),
`fusedmfg/solidedge-mcp` (C#, anuncia 206 ferramentas), `Lipian-Labs/solidedge-mcp-rs` e `mihovil87/SolidEdge-MCP-Extended`.

O nosso diferencial é a trava na ribbon, o AutoEDM e a skill medida no CAD real. Vale preservar os três antes de imitar o chat dos outros.

## Decisões em aberto

| Pergunta | Recomendação |
|---|---|
| Motor do primeiro chat? | Claude Code instalado |
| O programa novo em .NET 10, com ZIP maior? | **Decidido na construção:** .NET Framework 4.8, sem item opcional |
| Chat acoplado ao SE ou em janela? | Janela primeiro |
| Aceitar os Commercial Terms para rodar o Claude Code no produto? | **Aceito** pelo Carlos em 2026-12-25 |

## Fontes

- Claude Code: [Legal and compliance](https://code.claude.com/docs/en/legal-and-compliance), [uso por programa](https://code.claude.com/docs/en/headless), [opções da CLI](https://code.claude.com/docs/en/cli-reference), [MCP e skills](https://code.claude.com/docs/en/mcp)
- MCP: [extensão de skills](https://modelcontextprotocol.io/extensions/skills/overview), [suporte por cliente](https://modelcontextprotocol.io/extensions/client-matrix) (a tabela ainda não marca o Claude Code; a documentação dele diz que aceita desde a 2.1.331)
- Pastas de skill: [Codex](https://learn.chatgpt.com/docs/build-skills), [Gemini CLI](https://geminicli.com/docs/cli/skills/), [Cursor](https://cursor.com/docs/context/skills), [VS Code](https://code.visualstudio.com/docs/agents/reference/agent-skills-reference)
- Configuração: [VS Code](https://code.visualstudio.com/docs/agents/reference/mcp-configuration), [LM Studio](https://lmstudio.ai/docs/app/mcp), [MCP for Unity](https://coplaydev.github.io/unity-mcp/guides/client-configurators).
- Similares: [blender-llm](https://github.com/anders94/blender-llm), [BlenderMCP Pro](https://blenderartists.org/t/released-blendermcp-pro-ai-scene-control-built-into-the-n-panel-claude-cursor-windsurf/1646573), [SolidWorks AI](https://www.solidworks.com/product/solidworks-design/ai-overview)
