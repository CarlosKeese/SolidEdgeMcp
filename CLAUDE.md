# SolidEdgeMcp

Servidor MCP (stdio) para o Solid Edge: ferramentas nativas por COM, de fora do processo, mais as do add-in
AutoEDM quando a ponte dele está ligada. Uso e ferramentas: `README.md`. Plano e fases:
`E:\Code\AutoEDM\docs\PLANO_MCP_SEPARADO.md`. Próximo: guia própria na ribbon, `docs/PLANO_GUIA_MCP.md`.

## Compilar e testar
- `build.cmd` (csc do Windows, gera `bin\SolidEdgeMcp.exe`) ou `dotnet build SolidEdgeMcp.csproj -c Release`.
- `dotnet test tests\SolidEdgeMcp.Tests.csproj -c Release`: ponte falsa num pipe real, não precisa do SE.
- .NET Framework 4.8, **C# 5** em `src\` (limite do `build.cmd`), nenhum pacote NuGet.

## Regras
- Assinatura COM não se inventa: skill `solid-edge-com` antes de mexer em chamada.
- stdout é só do protocolo. Toda chamada COM roda na thread STA do `Main` (`Dispatcher.Run`);
  a thread que lê o stdin responde o resto na hora (`Dispatcher.Post`).
- **Trava de escrita:** nativa que altera tem `Writes = true`; caminho ou membro livre passa por `ReadGuard` /
  `WriteGate.Demand`. Estado da ponte desconhecido nunca libera.
- **Ponte:** atende um cliente por vez. Cada pedido abre e fecha a conexão; não guardar conexão aberta.
- O contrato do pipe é do AutoEDM (`BridgeProtocol.cs`, `BridgeCatalog.cs`). Nenhuma ferramenta dele é compilada aqui.
