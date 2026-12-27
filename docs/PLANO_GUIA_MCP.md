# Plano: guia MCP própria no Solid Edge

> **Estado (2026-12-21):** fases 1 a 4 prontas; o teste numa conta nova do Windows foi dispensado pelo usuário (não feito). Fase 5: versão 1.4.0 publicada e PR do AutoEDM mesclado. 1.4.1 publicada: corrige os botões repetidos.
> Continua o `PLANO_MCP_SEPARADO.md` do repositório AutoEDM, que separou o servidor (fases 1 a 4, concluídas).

## Objetivo

O `SolidEdgeMcp` vira um produto inteiro: repositório próprio no GitHub que, ao ser instalado, cria a guia **MCP** na
ribbon do Solid Edge. Ele usa o AutoEDM quando existe, e a guia do AutoEDM deixa de ter botões de MCP.

| Instalado | Resultado |
|---|---|
| Só o MCP | Guia MCP e ferramentas nativas |
| Só o AutoEDM | Nada de MCP na ribbon; nenhum agente executa ferramenta dele |
| Os dois | Guia MCP, ferramentas nativas e as do AutoEDM, com uma trava só |

## Ponto de partida

- O servidor (`SolidEdgeMcp.exe`) já é separado e conversa com o AutoEDM pelo pipe `AutoEDM.Bridge.v1`.
- Os cinco botões (Ligar ponte, Status, Liberar escrita, Somente leitura, Desligar) e o modo ficam no add-in do AutoEDM
  (`McpBridgeHost.cs`, `ElectrodeRibbon.cs`, ids 19 a 23).
- Sem o AutoEDM não existe trava na ribbon: só `SE_MCP_MODE` decide.
- `McpAutoStart` e `McpAutoWrite` ficam no `config.json` do AutoEDM. Nesta máquina os dois estão ligados.

## Desenho proposto

```
Claude ──stdio── SolidEdgeMcp.exe ──COM── Solid Edge
                   │                        ├─ add-in MCP (novo): guia, estado e trava
                   ├──pipe "estado"─────────┘        ▲ lê o estado
                   └──pipe "AutoEDM.Bridge.v1"── add-in AutoEDM: ferramentas
```

1. **O add-in MCP é o dono do estado:** desligado, somente leitura ou escrita. Nasce em somente leitura ou desligado,
   e só clique do usuário (ou a configuração dele) muda.
2. **O servidor pergunta o estado ao add-in MCP** por um pipe próprio, que só informa. Não há pedido que libere a escrita.
3. **O AutoEDM pergunta o estado ao add-in MCP, dentro do Solid Edge,** a cada ferramenta. É ele quem recusa, como hoje:
   não basta o servidor dizer que está liberado.
4. **As ferramentas do AutoEDM ficam no AutoEDM,** com o pipe e o contrato v1 atuais. O pipe dele passa a ouvir sempre,
   mas recusa qualquer ferramenta, até de leitura, sem add-in MCP ligado. Assim a ordem de carga dos add-ins não importa.

Foi considerado passar as chamadas do AutoEDM por dentro do add-in MCP e acabar com o segundo pipe. Fica fora por ora:
obrigaria a refazer progresso, catálogo com diálogo aberto e espera pela thread do SE, que já funcionam e têm testes.

### Regras da trava

| Situação | Leitura | Escrita |
|---|---|---|
| Guia em "escrita liberada" | sim | sim, se `SE_MCP_MODE=write` |
| Guia em "somente leitura" | sim | não |
| Guia em "desligado" | não | não |
| Add-in MCP não carregado ou não instalado | nativas sim, AutoEDM não | não |
| Estado sem resposta ou ilegível | nativas sim, AutoEDM não | não |

Muda em relação a hoje: "desligado" passa a barrar também as leituras nativas, e sem o add-in a escrita nativa deixa
de depender só de `SE_MCP_MODE`.

## Fases

### 1. ✅ Provar a conversa entre add-ins (sem mexer nos produtos)

Um add-in mínimo de teste, com uma guia e um botão. Responder no SE:

- O AutoEDM consegue ler um objeto publicado por outro add-in? A API tem `AddIn.Object` (leitura e gravação, dispid 6 no
  SE 2026), mas o comportamento **não foi medido**. Se não servir, o AutoEDM lê o mesmo pipe de estado do servidor.
- Vale nas duas ordens de carga, e com um add-in desligado no gerenciador durante a sessão?
- Com que base fazer o add-in: o contrato COM direto ou a biblioteca que o AutoEDM usa? Duas versões da mesma
  biblioteca no processo do SE podem conflitar.

Pronto quando: as três respostas estiverem medidas e anotadas aqui, e o add-in de teste removido.

#### Medido em 2026-12-20 (SE 2026, 226.00.11.04)

Dois add-ins de teste, cada um publicando um estado só de leitura em `AddIn.Object` e lendo o do outro a cada segundo,
com o AutoEDM carregado junto.

- **`AddIn.Object` serve.** Leitura em menos de 1 ms, na thread do SE, nos dois sentidos.
- **Ordem de carga não importa.** Quem carrega primeiro lê `null` e, depois que o outro conecta, lê o valor. Tratar `null`
  como desligado.
- **Guia própria e clique:** as duas guias apareceram, e o clique em cada uma mudou o estado que a outra leu na volta
  seguinte do relógio (até 0,5 s).
- **Desligar com o SE aberto** (`AddIn.Connect = false`): `Connect` e `Object` passam na hora a `false` e `null`. O objeto
  guardado de antes dá erro, porque o domínio do add-in foi descarregado. Ler de novo a cada pedido e nunca guardar.
  Religar volta sozinho.
- **Base do add-in: `SolidEdge.Community.AddIn` 219.0.0,** a mesma do AutoEDM. Ela roda cada add-in num domínio próprio
  (medidos 2 e 3, e cada um com a sua cópia da biblioteca); conviveu com o AutoEDM sem conflito.
- **De fora do processo também se lê,** em 0,5 a 1,6 ms. Gravar `Modo` é recusado (`DISP_E_MEMBERNOTFOUND`).
- **Furo: `AddIn.Object` pode ser trocado por outro programa.** Um processo de fora pôs um objeto falso com "escrita", e o
  outro add-in leu "escrita". O `se_call` não abre esse caminho em somente leitura, porque gravar já exige a trava aberta.
  Um programa do próprio usuário abre, mas ele também poderia comandar o SE direto, sem passar pelo MCP.

### 2. Add-in MCP com a guia, ao lado do que existe

- Projeto novo neste repositório, com guia, ícones, estado, log próprio e configuração própria de início automático.
- Pipe de estado, só de leitura. O servidor passa a seguir a tabela da trava. (O servidor também conseguiria ler o
  `AddIn.Object` por COM, mas essa leitura depende da thread do SE, que fica presa com uma caixa de diálogo aberta.)
- Recusar estado que venha de outro processo. Candidato: `IClientSecurity`, que o objeto de fora do processo tem; falta
  medir que o objeto legítimo, lido dentro do SE, não tem.
- O AutoEDM não muda. Enquanto os dois grupos de botões existirem, vale o **mais restritivo**: ferramenta dele precisa das
  duas liberações.

Pronto quando: testes automáticos cobrirem todas as linhas da tabela, e no SE o MCP sozinho ligar, liberar, voltar a
somente leitura e desligar.

### 3. O AutoEDM passa a obedecer à guia MCP

- O modo do `SeToolRunner` vem do add-in MCP; sem resposta, recusa.
- Saem os cinco botões, o `McpAutoStart` e o `McpAutoWrite`. README, manual, ribbon e grafo do AutoEDM atualizados.

Pronto quando: as três combinações da tabela do objetivo forem testadas no SE, mais estas:

| AutoEDM | MCP | Esperado |
|---|---|---|
| antigo | novo | funciona, exigindo as duas liberações |
| novo | 1.3.1 (sem guia) | AutoEDM recusa e explica que falta atualizar o MCP |

### 4. Instalador

- Um instalador só: servidor, add-in (registro por usuário, sem administrador) e conexão com o Claude. Desinstalador junto.
- Exige o Solid Edge fechado; avisa e para se estiver aberto.
- Resolver a atualização da extensão do Claude, hoje feita trocando o `.exe` à mão.

Pronto quando: instalar, atualizar e desinstalar funcionarem numa conta do Windows que nunca teve o projeto.

### 5. GitHub

- Antes: conferir arquivos **e histórico** atrás de nomes de servidor, caminhos, clientes e códigos de molde.
- Definir se será público ou privado; README de instalação, licença, checagem automática de build e testes, primeira versão.

## Cuidados

- **A trava não pode ser aberta pelo agente.** O objeto publicado para outros add-ins só pode ter leitura do estado: o
  `se_call` alcança objetos COM do SE, e um método "liberar" ali seria um atalho. Vira teste.
- **Carga preguiçosa:** o SE só carrega add-ins quando o primeiro documento abre. Com o SE vazio não há guia, e criar a
  primeira peça pelo agente será recusado. A mensagem precisa dizer para abrir um documento.
- **Dois Solid Edge abertos:** o servidor pode estar ligado a um e o pipe pertencer ao outro. Comparar o processo do pipe
  com o do SE conectado; diferente, recusa a escrita.
- **Pipe falso:** com o add-in fora, outro programa poderia usar o nome do pipe de estado. A mesma conferência de processo
  resolve.
- **`McpAutoWrite`:** a escolha não migra sozinha. Começar com a escrita liberada é decisão a refazer na guia nova.
- **Instalar a partir do app do Claude** pode gravar registro e pastas numa cópia que só o app enxerga. O instalador do
  add-in deve ser rodado pelo usuário num terminal, e conferido lá.
- **Mod `ponte-autoedm`** (repositório `claude_mods`) desde a 0.4.0 lê só o `se_status` nativo; até a 0.3.0 lia o `autoedm_se_status`.

## Decisões em aberto

| Pergunta | Recomendação |
|---|---|
| "Desligar" barra também a leitura nativa? | Sim: o botão passa a significar o que diz |
| Manter `SE_MCP_MODE`, além da guia? | Sim, como trava extra opcional: o instalador grava `write` e quem libera é a guia; `-Leitura` fecha de vez |
| Nome da guia | "MCP" |
| Repositório público ou privado? | Público, com licença MIT (decidido em 2026-12-21, depois da revisão) |

## Andamento da fase 2 (2026-12-20)

Add-in em `addin/` (`GuideHost` é o dono do estado), contrato e cliente em `src/Guide/`, trava em
`src/AutoEdm/WriteGate.cs`, tabela da trava em `tests/GuideTests.cs`, instalador em `tools/instalar-addin.ps1` (hoje `instalar.ps1`). O pipe
leva o PID do SE (`SolidEdgeMcp.Guia.<pid>`), só informa, e o servidor confere quem o hospeda. 93 testes.

Conferido no SE 2026 (226.00.11.04), com o AutoEDM carregado e liberado:
- Uma guia só. Com dois grupos na faixa, o SE criou uma guia "MCP" para cada grupo; ficou um grupo.
- Liberar escrita: `se_new_block` criou uma peça de 30 × 20 × 10 mm, medida. Somente leitura: `se_feature_tree` lê,
  `se_new_block` recusada. Desligar: as duas recusadas, `se_status` responde. O botão do modo atual fica apagado.
- Ligar volta em somente leitura. Nesse modo, com a ponte do AutoEDM liberada, `autoedm_chamar` lê (`se_status`) e a
  escrita (`se_nova_peca`) é recusada pela guia, sem chegar ao AutoEDM.

Não conferido no SE: dois SE abertos ao mesmo tempo, montagem e desenho.

## Andamento da fase 3 (2026-12-20)

- O AutoEDM lê o **pipe de estado**, não o `AddIn.Object` previsto acima: no pipe dá para conferir que o dono é o próprio
  Solid Edge, o que fecha o furo do objeto trocado. `AddIn.Object` saiu do add-in.
- A ponte dele sobe com o add-in e recusa tudo com a guia desligada, ausente ou ilegível (`Mcp/McpGuide.cs` no AutoEDM).
- Saíram os cinco botões, `McpAutoStart` e `McpAutoWrite`.
- O servidor ainda consulta a ponte do AutoEDM antes de uma escrita nativa, por causa das versões antigas dele.
- `autoedm_se_status` recusado termina na linha `estado: {"ponte":"desligada",...}`, que o mod `ponte-autoedm` lê.

Conferido no SE 2026 (226.00.11.04), desligando e religando cada add-in por `AddIn.Connect`:

| Combinação | Resultado |
|---|---|
| Guia + AutoEDM novo, escrita liberada | `se_modelar` do AutoEDM criou uma caixa de 40 × 20 × 10 mm; nativas escrevem |
| Os dois, "Somente leitura" | o próprio AutoEDM lê e recusa escrever |
| Os dois, "Desligar" | o próprio AutoEDM recusa até leitura |
| Só o AutoEDM novo | nenhuma ferramenta dele roda, nem de leitura; nativas leem e não escrevem |
| Só a guia | nativas leem e escrevem; as do AutoEDM não existem |
| AutoEDM antigo + guia | medido na fase 2: exige as duas liberações |
| AutoEDM novo + servidor 1.3.1, sem guia | AutoEDM recusa e manda instalar ou atualizar o SolidEdgeMcp |

Achado: com o AutoEDM desligado no gerenciador, o servidor ainda o dava por carregado (deduz pelo log) e recusava a
escrita nativa. Agora, com a ponte fora do ar, pergunta ao SE (`AddIn.Connect`).

Em 2026-12-21, pelo conector 1.4.0 instalado no Claude: leitura e escrita em peça (nativa e AutoEDM); em montagem e em
desenho, uma guia MCP só, as nativas criam e o AutoEDM lê e fecha documento. Falta conferir dois SE abertos.

### Resolvido na 1.4.1: o grupo MCP repetido em "Suplementos"

Os cinco botões apareciam na guia MCP e, pequenos, também em "Suplementos" (SE 2026, 226.00.11.04). Causa: a linha
`AddInInstance.Description = "..."` no `OnConnection`. Sem ela, com o resto igual, fica só a guia MCP. O AutoEDM não a
define e por isso nunca repetiu. O motivo interno do SE não é conhecido.

Medido em 2026-12-21 em DMPart, Assembly, Motion, Studio e Tubing por `app.Environments.Item('DMPart').CommandCategories`
(uma categoria por guia; dá para conferir sem olhar a tela). Tentado sem efeito, com a `Description` definida: `GuiVersion` novo; GUID antes e depois dos outros
add-ins; `RibbonTabID` igual ao `Cookie`; apagar `DMPart\Toolbars` e `DMPart\AddIns`; outro nome de guia; categoria com
guia e grupo. `SetAddInInfoEx2` tira a repetição, mas põe os botões só em "Suplementos".
## Andamento da fase 4 (2026-12-21)

- `instalar.ps1` (com `instalar.cmd` e `desinstalar.cmd` no ZIP) substitui `install.ps1` e `tools/instalar-addin.ps1`:
  servidor, guia e conexão com o Claude. Entra em "Aplicativos instalados" do Windows.
- Extensão do Claude: o servidor dela é trocado no lugar, mesmo em uso. O número de versão que o Claude mostra na tela
  de extensões é o do pacote arrastado por último e não muda.
- O `Interop.SolidEdge.dll` passa a ir ao lado do servidor. Sem ele, numa máquina sem o cache do NuGet, as ferramentas
  que montam listas tipadas (`se_new_block`, por exemplo) cairiam numa rota não validada.
- Instalar de dentro de uma sessão do Claude é recusado (variável `CLAUDECODE`).
- `tools/testar-instalador.ps1`: 17 conferências em pasta temporária (conta sem Claude, com outro servidor, extensão em
  uso, atualizar, remover, configuração inválida, pacote incompleto).

Conferido nesta máquina, com o `instalar.cmd` do pacote rodado pelo usuário: servidor, extensão, guia e registro iguais aos
do pacote, e `se_new_block` com o Interop instalado ao lado do servidor.

Falta: uma conta do Windows que nunca teve o projeto.
