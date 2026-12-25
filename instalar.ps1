<#
  Instala, atualiza ou remove (-Remover) o SolidEdgeMcp para o usuário atual, sem administrador:
    servidor em %LOCALAPPDATA%\SolidEdgeMcp\bin, guia MCP no Solid Edge e conexão com o Claude.
  Exige o Solid Edge FECHADO (ele trava os DLLs do add-in). O Claude pode ficar aberto; reinicie-o no fim.

    powershell -ExecutionPolicy Bypass -File instalar.ps1 [-Leitura | -Escrita] [-ClaudeCode] [-Remover]

  -Leitura / -Escrita  SE_MCP_MODE do servidor. Sem nenhum: mantém o que já estava; em instalação nova, escrita, porque
                       quem libera é a guia MCP, que começa em somente leitura.
  -ClaudeCode          registra também no Claude Code (terminal e VS Code), para todas as pastas.
  -Pasta               só para teste: instala dentro desta pasta e em HKCU\Software\SolidEdgeMcp-teste.
#>
param([switch]$Leitura, [switch]$Escrita, [switch]$ClaudeCode, [switch]$Remover, [string]$Pasta)
$ErrorActionPreference = 'Stop'
trap { Write-Host "FALHOU: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }

if ($Leitura -and $Escrita) { throw 'Use -Leitura ou -Escrita, não os dois.' }
$local = $env:LOCALAPPDATA; $roaming = $env:APPDATA; $regBase = ''
if ($Pasta) {
  if ($ClaudeCode) { throw '-ClaudeCode não vale com -Pasta: mexeria no registro real do Claude Code.' }
  $local = Join-Path $Pasta 'Local'; $roaming = Join-Path $Pasta 'Roaming'; $regBase = 'Software\SolidEdgeMcp-teste\'
} else {
  if ($env:CLAUDECODE) { throw 'Rode num terminal seu, não por uma sessão do Claude: o Windows pode gravar numa cópia que só o app enxerga.' }
  if (Get-Process Edge -ErrorAction SilentlyContinue) { throw 'O Solid Edge está aberto. Feche-o e rode de novo.' }
}

$raiz = Join-Path $local 'SolidEdgeMcp'
$bin = Join-Path $raiz 'bin'
$addin = Join-Path $raiz 'addin'
$exe = Join-Path $bin 'SolidEdgeMcp.exe'

$guid = '{A3D4C7E1-5B28-4F96-8C0D-2E71B9F64A53}'          # McpAddIn.ClassId
$antigos = '{3B0E5E53-6C0B-4C2B-9D1B-6A7C0E4F2D11}', '{FB2C6D90-F7F2-4FE6-AF56-5BAA033D8953}'      # usados só em testes
$progId = 'SolidEdgeMcp.AddIn.McpAddIn'
$catAddIn = '{26B1D2D1-2B03-11D2-B589-080036E8B802}'      # CATID_SolidEdgeAddIn
$catEnvs = '{BAD41B8D-18FF-42C9-9611-8A00E6921AE8}'       # todos os ambientes de documento
$hk = [Microsoft.Win32.Registry]::CurrentUser
$cls = "${regBase}Software\Classes"
$desinst = "${regBase}Software\Microsoft\Windows\CurrentVersion\Uninstall\SolidEdgeMcp"

# ---------------------------------------------------------------- funções
function Remove-AddInKeys {
  foreach ($id in @($guid) + $antigos) {
    $hk.DeleteSubKeyTree("$cls\CLSID\$id", $false)
    # O SE anota o add-in na versão e em cada ambiente.
    $se = $hk.OpenSubKey("${regBase}Software\Siemens\Solid Edge")
    if (-not $se) { continue }
    foreach ($ver in $se.GetSubKeyNames()) {
      $base = "${regBase}Software\Siemens\Solid Edge\$ver"
      $hk.DeleteSubKeyTree("$base\AddIns\$id", $false)
      foreach ($amb in $hk.OpenSubKey($base).GetSubKeyNames()) { $hk.DeleteSubKeyTree("$base\$amb\AddIns\$id", $false) }
    }
  }
  $hk.DeleteSubKeyTree("$cls\$progId", $false)
}

# Arquivo em uso pode ser renomeado: o processo aberto segue com o antigo e o próximo já pega o novo.
function Update-File([string]$de, [string]$para) {
  Get-ChildItem "$para.velho-*" -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
  if (Test-Path $para) {
    if ((Get-FileHash $de).Hash -eq (Get-FileHash $para).Hash) { return }
    $velho = "$para.velho-" + (Get-Date -Format 'yyyyMMddHHmmss')
    [IO.File]::Move($para, $velho)
    try { Copy-Item $de $para } catch { [IO.File]::Move($velho, $para); throw }
    Remove-Item $velho -Force -ErrorAction SilentlyContinue
  } else { Copy-Item $de $para }
  Unblock-File $para -ErrorAction SilentlyContinue
}

function Update-Server([string]$dir) {
  Update-File $novoInterop (Join-Path $dir 'Interop.SolidEdge.dll')
  Update-File $novoExe (Join-Path $dir 'SolidEdgeMcp.exe')
}

# Pastas de dados do Claude: a clássica e as da versão da Microsoft Store.
function Get-ClaudeDirs {
  @(Join-Path $roaming 'Claude') + @(Get-ChildItem (Join-Path $local 'Claude-Data') -Directory -ErrorAction SilentlyContinue | ForEach-Object FullName) |
    Where-Object { Test-Path $_ }
}
function Get-ExtensionDir([string]$claude) { Join-Path $claude 'Claude Extensions\local.mcpb.carlos.solid-edge\server' }

function Read-Config([string]$arq) {
  if (-not (Test-Path $arq)) { return [pscustomobject]@{} }
  $txt = [IO.File]::ReadAllText($arq)      # UTF-8 mesmo sem BOM; o Get-Content do 5.1 estragaria os acentos
  if ([string]::IsNullOrWhiteSpace($txt)) { return [pscustomobject]@{} }
  try { $txt | ConvertFrom-Json } catch { throw "$arq não é um JSON válido. Nada foi alterado nele; corrija e rode de novo." }
}
function Save-Config([string]$arq, $cfg) {
  if (Test-Path $arq) { Copy-Item $arq "$arq.bak" -Force }
  [IO.File]::WriteAllText($arq, ($cfg | ConvertTo-Json -Depth 64), (New-Object Text.UTF8Encoding $false))
}
function Get-Entry($cfg) { if ($cfg.PSObject.Properties['mcpServers'] -and $cfg.mcpServers) { $p = $cfg.mcpServers.PSObject.Properties['solid-edge']; if ($p) { $p.Value } } }

function Get-ClaudeCli {
  $cli = (Get-Command claude -ErrorAction SilentlyContinue | Select-Object -First 1).Source
  if ($cli) { return $cli }
  Get-ChildItem "$env:USERPROFILE\.vscode\extensions" -Directory -Filter 'anthropic.claude-code-*' -ErrorAction SilentlyContinue |
    Sort-Object { [version]($_.Name -replace '^anthropic\.claude-code-([\d.]+).*$', '$1') } -Descending |
    ForEach-Object { Join-Path $_.FullName 'resources\native-binary\claude.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
}

# ---------------------------------------------------------------- remover
if ($Remover) {
  Remove-AddInKeys
  $hk.DeleteSubKeyTree($desinst, $false)
  $extensao = $false
  foreach ($d in Get-ClaudeDirs) {
    if (Test-Path (Get-ExtensionDir $d)) { $extensao = $true }
    $arq = Join-Path $d 'claude_desktop_config.json'
    $cfg = Read-Config $arq; $e = Get-Entry $cfg
    if ($e -and "$($e.command)" -eq $exe) {
      $cfg.mcpServers.PSObject.Properties.Remove('solid-edge'); Save-Config $arq $cfg
      Write-Host "Conexão removida de $arq"
    }
  }
  if (-not $Pasta) {
    $cc = Read-Config (Join-Path $env:USERPROFILE '.claude.json'); $e = Get-Entry $cc
    if ($e -and "$($e.command)" -eq $exe) {
      $cli = Get-ClaudeCli
      if ($cli) { $ErrorActionPreference = 'Continue'; & $cli mcp remove solid-edge --scope user 2>$null | Out-Null; $ErrorActionPreference = 'Stop' }
      else { Write-Host 'Remova também do Claude Code: claude mcp remove solid-edge --scope user' }
    }
  }
  if (Test-Path $exe) {      # o que o botão "Configurar IA" ligou; a entrada vazia faz um servidor antigo, sem esta opção, sair sozinho
    $ErrorActionPreference = 'Continue'
    $ondeIas = @('--desligar-ias'); if ($Pasta) { $ondeIas += (Join-Path $Pasta 'Perfil') }
    $null | & $exe $ondeIas 2>$null | Write-Host
    $ErrorActionPreference = 'Stop'
  }
  foreach ($p in $addin, $bin) { if (Test-Path $p) { Remove-Item $p -Recurse -Force -ErrorAction SilentlyContinue } }
  Remove-Item (Join-Path $raiz 'instalar.ps1') -Force -ErrorAction SilentlyContinue
  if (Test-Path $bin) { Write-Host "O servidor ainda está em uso. Feche o Claude e apague a pasta $bin" }
  if ($extensao) { Write-Host 'A extensão "Solid Edge" do Claude continua lá: remova em Configurações > Extensões.' }
  Write-Host 'REMOVIDO. A configuração da guia e os logs ficam em %LOCALAPPDATA%\SolidEdgeMcp.' -ForegroundColor Green
  exit 0
}

# ---------------------------------------------------------------- instalar: confere tudo antes de mexer
$pacote = Join-Path $PSScriptRoot 'servidor'
if (Test-Path $pacote) { $novoExe = Join-Path $pacote 'SolidEdgeMcp.exe'; $novoAddin = Join-Path $PSScriptRoot 'addin' }
else { $novoExe = Join-Path $PSScriptRoot 'bin\SolidEdgeMcp.exe'; $novoAddin = Join-Path $PSScriptRoot 'addin\bin\Release\net48' }
$novoChat = Join-Path $(if (Test-Path $pacote) { $pacote } else { Join-Path $PSScriptRoot 'chat\bin\Release\net48' }) 'SolidEdgeMcp.Chat.exe'
$novoInterop = Join-Path $novoAddin 'Interop.SolidEdge.dll'
$dlls = 'SolidEdgeMcp.AddIn.dll', 'SolidEdge.Community.AddIn.dll', 'Interop.SolidEdge.dll'
foreach ($f in @($novoExe, $novoChat) + @($dlls | ForEach-Object { Join-Path $novoAddin $_ })) {
  if (-not (Test-Path $f)) { throw "Falta $f. Extraia o ZIP inteiro antes de instalar (ou, no projeto, rode tools\empacotar.ps1)." }
}
$claudes = @(Get-ClaudeDirs)
$configs = @{}
foreach ($d in $claudes) { $configs[$d] = Read-Config (Join-Path $d 'claude_desktop_config.json') }

New-Item -ItemType Directory -Force $bin, $addin | Out-Null
Update-Server $bin
Update-File $novoChat (Join-Path $bin 'SolidEdgeMcp.Chat.exe')      # só aqui: quem o abre é a guia, e a extensão do Claude não precisa dele
Write-Host "[1/3] Servidor em $bin"

# --- guia MCP
foreach ($f in $dlls) { Copy-Item (Join-Path $novoAddin $f) $addin -Force; Unblock-File (Join-Path $addin $f) -ErrorAction SilentlyContinue }
Remove-AddInKeys
$dll = Join-Path $addin 'SolidEdgeMcp.AddIn.dll'
$asm = [Reflection.AssemblyName]::GetAssemblyName($dll)
$codeBase = 'file:///' + $dll.Replace('\', '/')
$k = $hk.CreateSubKey("$cls\CLSID\$guid")
$k.SetValue('', 'MCP'); $k.SetValue('AutoConnect', 1, 'DWord')
$k.SetValue('409', 'MCP: AI access to Solid Edge'); $k.SetValue('416', 'MCP: acesso de IA ao Solid Edge')
foreach ($sub in 'InprocServer32', "InprocServer32\$($asm.Version)") {
  $i = $k.CreateSubKey($sub)
  $i.SetValue('Class', $progId); $i.SetValue('Assembly', $asm.FullName); $i.SetValue('RuntimeVersion', 'v4.0.30319'); $i.SetValue('CodeBase', $codeBase)
}
$i = $k.CreateSubKey('InprocServer32'); $i.SetValue('', 'mscoree.dll'); $i.SetValue('ThreadingModel', 'Both')
$k.CreateSubKey('ProgId').SetValue('', $progId)
[void]$k.CreateSubKey("Implemented Categories\$catAddIn"); [void]$k.CreateSubKey("Environment Categories\$catEnvs")
$p = $hk.CreateSubKey("$cls\$progId"); $p.SetValue('', 'MCP'); $p.CreateSubKey('CLSID').SetValue('', $guid)
Write-Host '[2/3] Guia MCP registrada no Solid Edge'

# --- Claude: a extensão, onde existir, recebe o servidor novo; sem extensão, entra no claude_desktop_config.json
$ligado = $false
foreach ($d in $claudes) {
  $ext = Get-ExtensionDir $d
  if (Test-Path $ext) { Update-Server $ext; $ligado = $true; Write-Host "[3/3] Extensão do Claude atualizada em $d" }
}
$modoFinal = $null
foreach ($d in $claudes) {
  $cfg = $configs[$d]; $e = Get-Entry $cfg
  if ($ligado -and -not $e) { continue }      # a extensão já basta: não duplica
  $amb = [ordered]@{}
  if ($e -and $e.PSObject.Properties['env'] -and $e.env) { foreach ($v in $e.env.PSObject.Properties) { $amb[$v.Name] = $v.Value } }
  if ($Leitura) { $amb['SE_MCP_MODE'] = 'read' } elseif ($Escrita -or -not $e) { $amb['SE_MCP_MODE'] = 'write' }
  if (-not $cfg.PSObject.Properties['mcpServers'] -or -not $cfg.mcpServers) { $cfg | Add-Member mcpServers ([pscustomobject]@{}) -Force }
  $cfg.mcpServers | Add-Member 'solid-edge' ([pscustomobject]@{ command = $exe; args = @(); env = [pscustomobject]$amb }) -Force
  $arq = Join-Path $d 'claude_desktop_config.json'
  Save-Config $arq $cfg
  $modoFinal = "$($amb['SE_MCP_MODE'])"
  Write-Host "[3/3] Conexão gravada em $arq (SE_MCP_MODE=$modoFinal)"
}
if (-not $claudes) { Write-Host '[3/3] Não achei o Claude neste usuário. Instale e abra o Claude uma vez, e rode este instalador de novo.' -ForegroundColor Yellow }

if ($ClaudeCode) {
  $cli = Get-ClaudeCli
  if (-not $cli) { throw "Servidor e guia instalados, mas não achei o 'claude' (nem no PATH nem na extensão do VS Code)." }
  $modo = $(if ($Leitura) { 'read' } else { 'write' })
  $ErrorActionPreference = 'Continue'   # no 5.1 o stderr do 'remove' sem registro viraria erro fatal
  & $cli mcp remove solid-edge --scope user 2>$null | Out-Null
  & $cli mcp add --scope user solid-edge -e "SE_MCP_MODE=$modo" -- $exe
  $rc = $LASTEXITCODE; $ErrorActionPreference = 'Stop'
  if ($rc -ne 0) { throw 'Servidor e guia instalados, mas o registro no Claude Code falhou.' }
}

# --- Aplicativos instalados do Windows, com desinstalador próprio (não depende do ZIP)
$copia = Join-Path $raiz 'instalar.ps1'
if ($PSCommandPath -ne $copia) { Copy-Item $PSCommandPath $copia -Force; Unblock-File $copia -ErrorAction SilentlyContinue }
$versao = $asm.Version.ToString(3)      # o DLL não tem FileVersion: o Guia.res ocupa o recurso
$u = $hk.CreateSubKey($desinst)
$u.SetValue('DisplayName', 'SolidEdgeMcp (guia MCP do Solid Edge)'); $u.SetValue('DisplayVersion', $versao)
$u.SetValue('InstallLocation', $raiz); $u.SetValue('DisplayIcon', $exe)
$u.SetValue('NoModify', 1, 'DWord'); $u.SetValue('NoRepair', 1, 'DWord')
$u.SetValue('UninstallString', "cmd.exe /c powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$copia`" -Remover & pause")

Write-Host "INSTALADO: SolidEdgeMcp $versao" -ForegroundColor Green
Write-Host 'Feche o Claude por completo (inclusive perto do relógio) e abra de novo.'
Write-Host 'A guia MCP aparece no Solid Edge com um documento aberto. Ela começa em somente leitura; para a IA alterar peças, clique em "Liberar escrita".'
