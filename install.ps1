<#
  Instala o conector Solid Edge no Claude Desktop (Windows).
  Uso (PowerShell, na pasta do pacote):
    powershell -ExecutionPolicy Bypass -File .\install.ps1            # somente-leitura (recomendado no início)
    powershell -ExecutionPolicy Bypass -File .\install.ps1 -Write     # libera ferramentas que alteram documentos
    ... -InteropPath "C:\caminho\Interop.SolidEdge.dll"               # opcional
#>
param([switch]$Write, [string]$InteropPath)
$ErrorActionPreference = 'Stop'

$src = Join-Path $PSScriptRoot 'bin\SolidEdgeMcp.exe'
if (-not (Test-Path $src)) { throw "Não achei $src. Rode build.cmd primeiro." }

if (Get-Process -Name 'Claude' -ErrorAction SilentlyContinue) {
  Write-Warning 'O Claude Desktop está aberto. Feche-o totalmente (inclusive na bandeja) para ele carregar o conector ao reabrir.'
}

$dest = Join-Path $env:LOCALAPPDATA 'SolidEdgeMcp\bin'
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item $src $dest -Force
$exe = Join-Path $dest 'SolidEdgeMcp.exe'
Unblock-File $exe -ErrorAction SilentlyContinue
Write-Host "Copiado para $exe"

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

$envVars = [ordered]@{ SE_MCP_MODE = $(if ($Write) { 'write' } else { 'read' }) }
if ($InteropPath) { $envVars['SE_MCP_INTEROP'] = $InteropPath }

$entry = [pscustomobject]@{ command = $exe; args = @(); env = [pscustomobject]$envVars }
$cfg.mcpServers | Add-Member -NotePropertyName 'solid-edge' -NotePropertyValue $entry -Force

$json = $cfg | ConvertTo-Json -Depth 32
[System.IO.File]::WriteAllText($cfgPath, $json, (New-Object System.Text.UTF8Encoding $false))   # sem BOM
Write-Host "Configuração gravada em $cfgPath (backup: .bak)"
Write-Host ("Modo: " + $envVars['SE_MCP_MODE'])
Write-Host 'Reabra o Claude Desktop. Teste pedindo: "chame se_status".'
