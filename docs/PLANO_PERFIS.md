# Plano: menos ferramentas na lista (perfis)

Item 5 de `PENDENCIAS.md`, terceira parte. Escrito em 2026-12-27. **As duas partes aprovadas, feitas e provadas no mesmo dia** (resultado no fim).

## O que foi medido

Com a ponte do AutoEDM ligada são **83 ferramentas**: 26 nativas e 57 do AutoEDM, que são 74% do tamanho.
Tokens informados pela API (Claude Haiku, pergunta mínima, diferença para a lista vazia; uma rodada de cada):

| Lista carregada inteira | Ferramentas | Tokens por conversa |
|---|---|---|
| Tudo | 83 | **38 mil** |
| Só leitura | 45 | 17 mil |
| Só as nativas | 26 | 10 mil |
| Nativas de leitura | 18 | 6 mil |

**Quem paga isso não é todo mundo:**

| Programa | Como carrega | Custo da lista |
|---|---|---|
| Claude Code | busca a ferramenta quando precisa | 1,5 mil (medido) |
| **Janela de conversa** (guia MCP) | tudo, porque abre o motor com `--tools ""`, que tira também a busca | **38 mil** (medido) |
| Claude (aplicativo) | tem a opção "Load tools when needed"; há relatos de que carrega tudo mesmo assim | não medido |
| Cursor | relatos de limite ou aviso acima de 40 ferramentas | não medido |
| VS Code | até 128 por pedido, segundo um guia de terceiros | não medido |
| Codex, Gemini CLI, Antigravity | não encontrei informação segura | não medido |

**A janela de conversa com a busca religada** (`--tools ToolSearch`): de 38,9 mil para **3,5 mil** tokens na primeira mensagem, com as 83 ao alcance.
Numa pergunta real ("quantos documentos estão abertos?", Claude Sonnet), a resposta saiu certa nos dois jeitos: 6,5 mil tokens novos contra 41 mil, 6 s contra 5 s.

**Um cuidado achado na mesma prova:** pedindo a lista de documentos pelo AutoEDM, a IA com a busca foi por `autoedm_ferramentas` e `autoedm_chamar`, e não direto à `se_documentos`.
A `autoedm_chamar` conta como ferramenta que escreve, então a janela pediria confirmação até para ler.

**O que é usado:** nos registros de 18 dias, 22 das 57 do AutoEDM aparecem ao menos uma vez. Os registros incluem os meus ensaios, então isso não serve para escolher quais cortar.

## Proposta

### Parte 1: a janela de conversa busca sob demanda

- `ClaudeEngine.Arguments`: `--tools ToolSearch` no lugar de `--tools ""`. O motor continua sem arquivo, terminal nem internet.
- O texto da janela diz: as do AutoEDM são ferramentas diretas; procure pelo nome e só use `autoedm_chamar` se a busca não achar.
- A confirmação não muda: a busca só mostra a descrição, e toda ferramenta do Solid Edge continua passando pela janela.
- Se o Claude Code instalado não conhecer a busca, a janela tem de continuar abrindo. A provar.

### Parte 2: lista curta para os outros programas

Dois perfis, por `SE_MCP_TOOLS`:

| Perfil | Mostra | Tokens |
|---|---|---|
| `tudo` (padrão) | como hoje | 38 mil |
| `essencial` | as 26 nativas, entre elas `autoedm_ferramentas` e `autoedm_chamar` | 10 mil |

- **Nada deixa de funcionar:** as do AutoEDM continuam ao alcance por `autoedm_ferramentas` e `autoedm_chamar`, caminho que já existe e já é usado. O preço é uma ou duas chamadas a mais e, no programa que pergunta antes de escrever, uma confirmação a mais.
- O perfil é só a lista. Não é trava: quem libera a escrita continua sendo a guia MCP.
- Valor desconhecido vale `tudo`, com aviso no registro.
- Escolha na janela "Configurar IA": uma caixa "Lista curta de ferramentas", desmarcada. Configuração que já existe não muda sozinha.
- Pacote `.mcpb`: a mesma opção em `user_config`.
- `se_status` diz o perfil em uso, para a IA saber que há mais ferramentas.

Código: `Config`, `McpServer.ListTools`, `src\Setup` (formatos JSON e TOML), `mcpb\manifest.json`, `chat\Engine`. Sem ferramenta nova.

## O que não proponho

- **Perfil por assunto** (molde, eletrodo, desenho): exigiria manter uma lista das 57 do AutoEDM neste repositório, contra a regra de que ele se descreve sozinho.
- **Perfil só leitura:** a guia MCP já impede a escrita. Vale rever se um modelo local, de contexto pequeno, entrar no projeto.
- **Escolher pelo nome do programa:** a lista mudaria sem a pessoa saber por quê.

## A provar na implementação

- Na janela de conversa: ler, alterar com confirmação, recusar, retomar conversa antiga e usar uma do AutoEDM, tudo com a busca ligada.
- Configurador: marcar e desmarcar nos formatos JSON, TOML e pelo comando do Claude Code, sempre em arquivos de teste.
- A mesma tarefa com `tudo` e `essencial`, com os tokens da API.

## Decisões (aprovadas pelo Carlos)

1. **Fazer a parte 1.** Recomendo: é a mudança menor e a que mais economiza, 91% do que a janela gasta antes da primeira resposta.
2. **Fazer a parte 2 com os dois perfis, desligada por padrão.** Recomendo, mas o ganho nos outros programas é estimado: só medi os do Claude Code.

## Resultado (2026-12-27)

380 testes passaram, 12 deles novos.

**Parte 1, janela de conversa.** Provada com os mesmos argumentos do motor e um servidor de confirmação de ensaio (Claude Sonnet, peça descartável):

| Caso | Resultado |
|---|---|
| Ler o volume | certo; a busca nunca pede confirmação |
| Planos de referência pelo AutoEDM | foi direto à `se_planos`, sem passar por `autoedm_chamar` |
| Criar um bloco e permitir | perguntou uma vez e criou |
| Criar um bloco e negar | não criou nem tentou outro caminho |
| Retomar conversa começada antes da mudança | lembrou o que foi dito e leu o Solid Edge; continua com a lista inteira, só a nova economiza |
| Nome de ferramenta que o Claude Code não conhece em `--tools` | abre normalmente, com a lista inteira, como antes |

- Na primeira prova a IA leu o volume por `se_call`, que pergunta ao usuário. O texto da janela passou a indicar `se_get`, e na repetição ela o usou.
- O preço é uma busca a mais por assunto novo: a pergunta do volume levou 9 a 13 s, contra 9 s.

**Parte 2, lista curta.** A mesma tarefa (volume e planos de referência pelo AutoEDM) num programa que carrega tudo:

| | `tudo` | `essencial` |
|---|---|---|
| Entrada somada das rodadas | 126 mil | 66 mil |
| Tempo | 9 s | 11 s |
| Confirmações | nenhuma | uma, por `autoedm_chamar` |

É uma rodada de cada. As duas respostas saíram certas.

- Configurador: entra e sai nos formatos JSON e TOML e pelo comando do Claude Code, sem mexer no resto. Janela aberta e conferida, sem gravar nada.
- O instalador já mantém as variáveis da entrada do Claude (aplicativo). Com `-ClaudeCode`, ele regrava a entrada só com o modo, como antes.

**Não provado:** a janela Conversar de verdade, aberta pela guia; um Claude Code antigo, sem a busca; a opção no pacote `.mcpb` instalado; e os outros programas de IA.
