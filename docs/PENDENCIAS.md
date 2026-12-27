# Pendências do SolidEdgeMcp e das skills do Solid Edge

Lista pedida pelo Carlos em 2026-12-27. Uma por vez, nesta ordem.

## Regras para todas

- Provar ao vivo, em documento descartável, fechado sem salvar.
- Mostrar o resultado ao Carlos **antes** de abrir cada PR.
- Fato medido vai para a skill certa, no repositório `E:\Code\solid-edge-skills` (nunca na cópia instalada).
- Ao terminar um item: mudar a situação aqui e anotar o PR.

| # | Item | Onde | Situação |
|---|---|---|---|
| 1 | Furo M8 que vira "Tr 12 x 2" | `solid-edge-skills` | feito; [PR 9](https://github.com/CarlosKeese/solid-edge-skills/pull/9) integrado |
| 2 | Lote de operações | SolidEdgeMcp | feito; [PR 24](https://github.com/CarlosKeese/SolidEdgeMcp/pull/24) integrado; resultados em `PLANO_LOTE.md` |
| 3 | Lacunas do desenho 2D | `solid-edge-skills` | feito; [PR 10](https://github.com/CarlosKeese/solid-edge-skills/pull/10) integrado |
| 4 | Superfícies em peça real de molde | `solid-edge-skills` | feito; [PR 11](https://github.com/CarlosKeese/solid-edge-skills/pull/11) integrado |
| 5 | Folga em montagem, captura de tela, perfis de ferramentas | SolidEdgeMcp | feito; PRs 25, 26 e 27 integrados; medidas na skill, [PR 12](https://github.com/CarlosKeese/solid-edge-skills/pull/12) integrado |
| 6 | Versão 1.12.0 e argumentos de saída do `se_call` | SolidEdgeMcp | feito; [PR 28](https://github.com/CarlosKeese/SolidEdgeMcp/pull/28) integrado e [versão publicada](https://github.com/CarlosKeese/SolidEdgeMcp/releases/tag/v1.12.0) |

## 1. Furo M8

`HoleDataCollection.Add` com `"M8"` devolveu "Tr 12 x 2" sem erro, e o furo saiu com Ø10. Gravar
`ThreadDataByDescription = "M8"` depois corrigiu para Ø6,647.

**Pronto quando:** a causa estiver provada e registrada em `holes-and-threads.md`, da skill `solid-edge-com`.

**Causa, provada ao vivo no SE 2026 em 2026-12-27:** o `Add` não tem os parâmetros de norma, então `Standard`, `SubType` e
`Size` ficam vazios. Em peça síncrona, o `AddSync` procura a rosca de novo, não acha a referência e cai em outra linha. M6, M8 e
M20 viraram a mesma "Tr 12 x 2". No ordenado, o `AddFinite` cortou certo.

**Saída:** `AddEx` com norma, subtipo e tamanho; ou `Add` + `ThreadDataByDescription` + repor o `BottomAngle` (que ele zera).

Casos medidos: `holes-and-threads.md`, última seção (branch `fix/rosca-add-sincrono`, versão 2026.12.30).

**Sobra, no AutoEDM:** o caminho reserva de `NewTappedHoleData` (`BlankModeler.cs`) usa o `Add` incompleto e só confere o
`TreatmentType`, antes do furo. Visto no código, não provado rodando o AutoEDM. O caminho principal (`AddEx`) não tem o problema.

## 2. Lote de operações

Ideia de <https://github.com/bndrwe/bob>: copiar só a ideia, não integrar.

Uma ferramenta que executa várias chamadas do `se_call` de uma vez, usando o resultado de uma na seguinte.

- Usa a vez do Solid Edge (`SeQueue`) uma vez só.
- Para no primeiro erro ou feature com falha.
- Devolve uma conferência única.
- A trava de escrita vale para **cada** operação.
- Medir a economia de tokens.

**Primeiro o plano, mostrado ao Carlos; só depois o código.**

## 3. Desenho 2D

**Situação (2026-12-27):** medido ao vivo e escrito na skill; [PR 10 do solid-edge-skills](https://github.com/CarlosKeese/solid-edge-skills/pull/10) integrado em 2026-12-27.

Medir o que está em "Known gaps" de `drafts.md`, da skill `solid-edge-draft`:

- várias folhas e impressão (`SheetSetup`, `ReplaceBackground`, `DraftPrintUtility`);
- vistas quebrada e auxiliar (`BreakLinePairs`, `AddByAuxiliaryFold`);
- arrumar cotas (`RetrieveDimensions`, `ArrangeDimensionsInSelectSet`);
- tabelas livres e blocos (`Tables`, `Blocks`, `BoltHoleCircles`).

## 4. Superfícies em peça real de molde

**Situação (2026-12-27):** medido em cópia de peça real e escrito na skill, [PR 11 do solid-edge-skills](https://github.com/CarlosKeese/solid-edge-skills/pull/11) integrado em 2026-12-27.

Tangência da BlueSurf com faces vizinhas curvas, e costura. **Pedir o arquivo ao Carlos e trabalhar só numa cópia.**

## 5. Outras ideias do bob

- Aviso de folga e de "quase encosta" em montagem: `se_clearance` feita e provada em 2026-12-27 (`PLANO_FOLGA.md`), [PR 25](https://github.com/CarlosKeese/SolidEdgeMcp/pull/25) integrado. Medidas na skill (PR 12).
- Captura de tela nativa: `se_screenshot` feita e provada em 2026-12-27 (`PLANO_CAPTURA.md`), [PR 26](https://github.com/CarlosKeese/SolidEdgeMcp/pull/26) integrado. Medidas na skill (PR 12).
- Perfis para mostrar menos ferramentas (são 83 com a ponte do AutoEDM): feito e provado em 2026-12-27 (`PLANO_PERFIS.md`), [PR 27](https://github.com/CarlosKeese/SolidEdgeMcp/pull/27) integrado: a janela Conversar busca a ferramenta quando precisa, e os outros programas têm a lista curta.

**Medidas na skill `solid-edge-com` (2026.12.32):** escritas e rodadas em 2026-12-27, [PR 12](https://github.com/CarlosKeese/solid-edge-skills/pull/12) integrado no mesmo dia.

**Corrigido no PR 25:** `CheckInterference` e a leitura da `SubOccurrence.Reference` marcam a montagem como alterada, sem mudar peça nem posição, e o Solid Edge recusou `Dirty = false`.
O plano dizia o contrário. A `se_clearance` agora avisa na resposta, e não marca nada quando só mede folga entre peças do primeiro nível. Os PRs 26 e 27 já levam a correção.

## 6. SolidEdgeMcp 1.12.0

- **Argumentos de saída: feito e provado em 2026-12-27.** `{"$out":"dispatch"}` para `IDispatch*` (vai como `DispatchWrapper(null)`; nulo cru chega como `VT_EMPTY` e é recusado)
  e `{"$out":"string[]"}` para `SAFEARRAY(BSTR)`. Ao vivo: `DimensionTrackerEntry` devolveu a cota alterada como handle, com 40 e 41,23 mm; `GetFilesToUpdate` devolveu a montagem
  desatualizada no desenho dela, e zero no desenho de peça. `GetFilesToSave` também funciona.
- **Versão 1.12.0 preparada** no [PR 28](https://github.com/CarlosKeese/SolidEdgeMcp/pull/28). O manifesto do pacote não listava `se_clearance` nem `se_screenshot`: corrigido, com teste.
- **Skills embutidas:** atualizadas em 2026-12-27 com a `main` do solid-edge-skills (681873b). Pacote refeito; 383 testes e o do instalador passaram.
- **Publicada em 2026-12-27:** PRs 24 a 28 integrados e [v1.12.0](https://github.com/CarlosKeese/SolidEdgeMcp/releases/tag/v1.12.0) no GitHub.
- **Instalada e testada pelo Carlos em 2026-12-27:** a janela Conversar funcionou aberta pela guia. Nada pendente nesta lista.
