# SolidEdgeMcp

Servidor MCP (stdio) para o Solid Edge: ferramentas nativas por COM, de fora do processo, mais as do add-in
AutoEDM quando a ponte dele está ligada. Uso e ferramentas: `README.md`. Plano e fases:
`docs/PLANO_MCP_SEPARADO.md` do repositório AutoEDM. Guia própria na ribbon, em andamento: `docs/PLANO_GUIA_MCP.md`.

## Compilar e testar
- `build.cmd` (csc do Windows, gera `bin\SolidEdgeMcp.exe`) ou `dotnet build SolidEdgeMcp.csproj -c Release`.
- `dotnet test tests\SolidEdgeMcp.Tests.csproj -c Release`: ponte falsa num pipe real, não precisa do SE.
- Add-in da guia MCP (`addin\`, net48, fora do `build.cmd`): `dotnet build addin\SolidEdgeMcp.AddIn.csproj -c Release` e
  `instalar.ps1` com o SE **fechado**, num terminal do usuário (ele recusa sessão do Claude). Log: `%LOCALAPPDATA%\SolidEdgeMcp\logs\Guia_*.log`.
- Pacote: `tools\empacotar.ps1` (ZIP e `.mcpb` em `dist\`) e depois `tools\testar-instalador.ps1` (não toca na instalação real).
- .NET Framework 4.8, **C# 5** em `src\` (limite do `build.cmd`), nenhum pacote NuGet.

- `.github/workflows/ci.yml` roda os dois a cada PR.

## Regras
- Assinatura COM não se inventa: skill `solid-edge-com` antes de mexer em chamada.
- stdout é só do protocolo. Toda chamada COM roda na thread STA do `Main` (`Dispatcher.Run`);
  a thread que lê o stdin responde o resto na hora (`Dispatcher.Post`).
- **Trava de escrita:** nativa que altera tem `Writes = true`; caminho ou membro livre passa por `ReadGuard` /
  `WriteGate.Demand`. Quem libera é a guia MCP; estado desconhecido nunca libera.
  Ferramenta com `readOnlyHint` nunca escreve: a que pode, conforme os argumentos, tem `MayWrite = true`.
  Ferramenta que funciona com a guia desligada tem `Ungated = true` (só `se_status` e `se_reconnect`).
- **A guia só informa.** O pipe de estado não lê pedido nenhum: só o clique do usuário muda o modo. O AutoEDM lê o mesmo
  pipe (`McpGuide.cs`, no Core dele): mudou `GuideProtocol`, conferir lá. Nada em `AddIn.Object`: outro programa o troca.
- Mudou `addin\Ribbon.xml`: subir `GuiVersion` em `McpAddIn.cs`. Manter um grupo só (dois viraram duas guias no SE 2026). Não
  definir `AddInInstance.Description`: repete os botões em "Suplementos" (`docs/PLANO_GUIA_MCP.md`).
- **Instância:** `InstanceRot` (compilado no servidor e no add-in) registra cada Solid Edge na ROT com o PID. Só localiza, não libera nada; o servidor
  confere o PID da janela do que recebeu.
- **Ponte:** atende um cliente por vez. Cada pedido abre e fecha a conexão; não guardar conexão aberta.
- **Vez entre processos:** `SeQueue` (mutex por PID do SE) envolve toda ferramenta; `NoQueue = true` só para a que não usa o SE ou só pergunta estado.
- **Lote** (`src\Tools\BatchTool.cs`, plano em `docs/PLANO_LOTE.md`): cada operação passa por `ExploreTools.Invoke`, o mesmo miolo e a mesma trava do `se_call`; não criar outro caminho.
  `Handles.Names` e `ArgBuilder.Strict` só valem durante o lote. Não desfaz nada sozinho. Erro que dá para ver na lista é recusado antes de executar.
- **Conferência** (`src\Tools\ChangeCheck.cs`; montagem em `AssemblyCheck.cs`): ferramenta com `Checked = true` é fotografada antes (na escrita aceita) e depois, dentro da mesma vez. Só lê, nunca lança nem vira
  `isError`, e o que não leu é "não medido", nunca "sem mudança". A comparação não usa COM.
  Ferramenta de montagem diz em `ChangeCheck.Movers` que peças pode mover, antes de alterar. As do AutoEDM são medidas em `AutoEdmTools.Call`, no Solid Edge do PID
  que hospeda a ponte (`ChangeCheck(pid)`), e saem num bloco próprio: o texto do add-in não se altera. Plano e fases: `docs/PLANO_CONFERENCIA.md`.
- **Folga** (`src\Tools\ClearanceTool.cs`, plano em `docs/PLANO_FOLGA.md`): só lê e não ativa peça nenhuma, mas o Solid Edge marca a montagem como alterada e não deixa desfazer: a resposta traz `aviso`. `MinimumDistance` e `CheckInterference` sempre juntos: cada um sozinho engana.
  Peça de submontagem vai pela `SubOccurrence.Reference`; `ThisAsOccurrence` perde a posição. A classificação (`ClearanceScan`) não usa COM. O que não se mediu sai em `naoMedido`.
- **Captura** (`src\Tools\ScreenshotTool.cs`, plano em `docs/PLANO_CAPTURA.md`): só lê. A câmera, o zoom e a origem do usuário voltam sempre, em `finally`; nunca `Fit` (suja o documento) nem `Activate`.
  `UsableWidth`/`UsableHeight` vêm em pontos, não em pixels. As contas (`Framing`) não usam COM. Quem grava o arquivo é o Solid Edge: conferir se ele existe.
- **Configurar IA** (`src\Setup`): janela do próprio exe (`--configurar`), em processo à parte; só o clique do usuário a abre e nenhuma ferramenta chega nela.
  Muda só a entrada `solid-edge` e recusa o arquivo que não entende. O `~/.claude.json` só se altera pelo comando `claude mcp`. Teste nunca usa arquivo real.
- **Conversar** (`chat\`, WPF/MVVM em net48, C# atual, sem NuGet, fora do `build.cmd`): processo à parte aberto pela guia com `--se-pid`, cliente do servidor instalado ao lado. O motor
  (`IChatEngine`) recebe só o servidor `solid-edge`; toda ferramenta passa pela confirmação da janela, e falha no caminho é recusa. Só `readOnlyHint` passa sem perguntar.
  Nada na janela libera escrita. Não oferecer login nem guardar credencial, e não usar "Claude Code" nem "Anthropic" no nome do botão (termos da Anthropic).
- **Lista curta** (`SE_MCP_TOOLS=essencial`, `Config.ShortList`, plano em `docs/PLANO_PERFIS.md`): muda só o `tools/list`, nunca o alcance nem a trava. Não manter aqui lista de nomes do AutoEDM. Valor desconhecido mostra tudo.
  A janela Conversar usa `--tools ToolSearch`: a busca é a única ferramenta própria do motor, e sem ela a lista inteira vai em toda conversa.
- **API** (`src\Com\ApiLibrary.cs`): lê os type libraries da pasta Program do Solid Edge (`REGKIND_NONE`, nada é registrado), nunca só o que o documento aberto alcança.
  Uma linha por membro, `Tipo.Membro(...) -> tipo (method|get|put)`, tabulação e a descrição oficial. Mudou o formato: subir o número em `ApiLibrary.Format`, que faz o arquivo antigo ser refeito.
  As notas da busca saem das skills embutidas (`SkillGuide.Notes`); não depender do SDK gerado em `~/.solid-edge-com`.
- **Instruções e skill `solid-edge-mcp`:** `src\Instructions.cs` é escrito à mão e curto (2000 caracteres; regras 1 e 2 nos primeiros 512), porque cada programa corta num ponto. O detalhe vai na skill.
  Mudou nome de ferramenta, argumento, campo ou mensagem de erro: `OperatingSkillTests` acusa se a skill o citava, e a correção é no `solid-edge-skills`. Ela fica fora das notas do `se_api_search`. Plano: `docs/PLANO_SKILL_MCP.md`.
- **Skills:** `recursos\skills.zip` é gerado por `tools\atualizar-skills.ps1`; correção só no repositório `solid-edge-skills`.
- O mod `ponte-autoedm` (0.4.0) lê só o `se_status`: campos do JSON, frases de `Explain` e as de Solid Edge fechado. Protegem isso `Campos_do_se_status_que_o_mod_le` e `Frases_que_o_mod_procura`.
  O `OffState` e o `NoQueue` do `autoedm_se_status` ficam: o mod até a 0.3.0 depende deles.
- O contrato do pipe é do AutoEDM (`BridgeProtocol.cs`, `BridgeCatalog.cs`). Nenhuma ferramenta dele é compilada aqui.
