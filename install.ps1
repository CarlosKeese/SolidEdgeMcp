<#
  Instala o conector Solid Edge no Claude Desktop (Windows) ou, com -ClaudeCode, no Claude Code (terminal e VS Code).
  Uso (PowerShell, na pasta do pacote):
    powershell -ExecutionPolicy Bypass -File .\install.ps1            # somente-leitura (recomendado no início)
    powershell -ExecutionPolicy Bypass -File .\install.ps1 -Write     # libera ferramentas que alteram documentos
    powershell -ExecutionPolicy Bypass -File .\install.ps1 -ClaudeCode [-Write]   # registra só no Claude Code
    ... -InteropPath "C:\caminho\Interop.SolidEdge.dll"               # opcional
#>
param([switch]$Write, [switch]$ClaudeCode, [string]$InteropPath)
$ErrorActionPreference = 'Stop'

$src = Join-Path $PSScriptRoot 'bin\SolidEdgeMcp.exe'
if (-not (Test-Path $src)) { throw "Não achei $src. Rode build.cmd primeiro." }

if (-not $ClaudeCode -and (Get-Process -Name 'Claude' -ErrorAction SilentlyContinue)) {
  Write-Warning 'O Claude Desktop está aberto. Feche-o totalmente (inclusive na bandeja) para ele carregar o conector ao reabrir.'
}

$envVars = [ordered]@{ SE_MCP_MODE = $(if ($Write) { 'write' } else { 'read' }) }
if ($InteropPath) { $envVars['SE_MCP_INTEROP'] = $InteropPath }

$dest = Join-Path $env:LOCALAPPDATA 'SolidEdgeMcp\bin'
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item $src $dest -Force
$exe = Join-Path $dest 'SolidEdgeMcp.exe'
Unblock-File $exe -ErrorAction SilentlyContinue
Write-Host "Copiado para $exe"

if ($ClaudeCode) {
  # Escopo do usuário: vale em qualquer pasta. Sem 'claude' no PATH, usa o que vem na extensão do VS Code.
  $cli = (Get-Command claude -ErrorAction SilentlyContinue | Select-Object -First 1).Source
  if (-not $cli) {
    $cli = Get-ChildItem "$env:USERPROFILE\.vscode\extensions" -Directory -Filter 'anthropic.claude-code-*' -ErrorAction SilentlyContinue |
      Sort-Object { [version]($_.Name -replace '^anthropic\.claude-code-([\d.]+).*$', '$1') } -Descending |
      ForEach-Object { Join-Path $_.FullName 'resources\native-binary\claude.exe' } |
      Where-Object { Test-Path $_ } | Select-Object -First 1
  }
  if (-not $cli) { throw "Não achei o 'claude' (nem no PATH nem na extensão do VS Code)." }
  $envArgs = @($envVars.Keys | ForEach-Object { '-e'; "$_=$($envVars[$_])" })
  $ErrorActionPreference = 'Continue'   # no PowerShell 5.1 o stderr do 'remove' sem registro viraria erro fatal
  & $cli mcp remove solid-edge --scope user 2>$null | Out-Null
  & $cli mcp add --scope user solid-edge @envArgs -- $exe
  if ($LASTEXITCODE -ne 0) { throw 'O registro no Claude Code falhou.' }
  Write-Host ("Registrado no Claude Code (todas as pastas) como 'solid-edge'. Modo: " + $envVars['SE_MCP_MODE'])
  return
}

# Config do Claude Desktop (instalação padrão). Na versão da Microsoft Store o caminho pode ser outro:
# nesse caso use Configurações > Desenvolvedor > Editar configuração no próprio Claude.
$cfgDir  = Join-Path $env:APPDATA 'Claude'
$cfgPath = Join-Path $cfgDir 'claude_desktop_config.json'
New-Item -ItemType Directory -Force $cfgDir | Out-Null

if (Test-Path $cfgPath) {
  Copy-Item $cfgPath "$cfgPath.bak" -Force
  $raw = Get-Content $cfgPath -Raw
  if ([string]::IsNullOrWhiteSpace($raw)) { $cfg = [pscustomobject]@{} } else { $cfg = $raw | ConvertFrom-Json }
} else {
  $cfg = [pscustomobject]@{}
}
if (-not $cfg.PSObject.Properties['mcpServers']) {
  $cfg | Add-Member -NotePropertyName 'mcpServers' -NotePropertyValue ([pscustomobject]@{})
}

$entry = [pscustomobject]@{ command = $exe; args = @(); env = [pscustomobject]$envVars }
$cfg.mcpServers | Add-Member -NotePropertyName 'solid-edge' -NotePropertyValue $entry -Force

$json = $cfg | ConvertTo-Json -Depth 32
[System.IO.File]::WriteAllText($cfgPath, $json, (New-Object System.Text.UTF8Encoding $false))   # sem BOM
Write-Host "Configuração gravada em $cfgPath (backup: .bak)"
Write-Host ("Modo: " + $envVars['SE_MCP_MODE'])
Write-Host 'Reabra o Claude Desktop. Teste pedindo: "chame se_status".'
