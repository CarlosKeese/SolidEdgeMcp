<#
  Instala (ou remove, com -Remover) o add-in da guia MCP no Solid Edge, só para o usuário atual, sem administrador.
  Exige o Solid Edge FECHADO: ele trava os DLLs carregados.
    powershell -ExecutionPolicy Bypass -File tools\instalar-addin.ps1 [-Remover]
  Copia addin\bin\Release\net48 para %LOCALAPPDATA%\SolidEdgeMcp\addin (o SE carrega de lá, não da pasta do build).
#>
param([switch]$Remover)
$ErrorActionPreference = 'Stop'
if (Get-Process Edge -ErrorAction SilentlyContinue) { Write-Host 'PARADO: feche o Solid Edge e rode de novo.'; exit 1 }

$guid = '{A3D4C7E1-5B28-4F96-8C0D-2E71B9F64A53}'          # McpAddIn.ClassId
$antigo = '{3B0E5E53-6C0B-4C2B-9D1B-6A7C0E4F2D11}'        # identificador ate 2026-12-20; limpo a cada instalacao
$progId = 'SolidEdgeMcp.AddIn.McpAddIn'
$catAddIn = '{26B1D2D1-2B03-11D2-B589-080036E8B802}'      # CATID_SolidEdgeAddIn
$catEnvs = '{BAD41B8D-18FF-42C9-9611-8A00E6921AE8}'       # todos os ambientes de documento
$dest = Join-Path $env:LOCALAPPDATA 'SolidEdgeMcp\addin'
$hk = [Microsoft.Win32.Registry]::CurrentUser
$cls = "Software\Classes\CLSID\$guid"

$hk.DeleteSubKeyTree($cls, $false); $hk.DeleteSubKeyTree("Software\Classes\$progId", $false)
function Remove-SeKeys([string]$id) {   # o SE anota o add-in na versao e em cada ambiente
  foreach ($ver in Get-ChildItem 'HKCU:\Software\Siemens\Solid Edge' -ErrorAction SilentlyContinue) {
    $base = "Software\Siemens\Solid Edge\$($ver.PSChildName)"
    $hk.DeleteSubKeyTree("$base\AddIns\$id", $false)
    foreach ($amb in $ver.GetSubKeyNames()) { $hk.DeleteSubKeyTree("$base\$amb\AddIns\$id", $false) }
  }
}
$hk.DeleteSubKeyTree("Software\Classes\CLSID\$antigo", $false); Remove-SeKeys $antigo
if ($Remover) {
  Remove-SeKeys $guid
  if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
  Write-Host 'REMOVIDO: add-in da guia MCP (registro e pasta). A configuracao e os logs em %LOCALAPPDATA%\SolidEdgeMcp ficam.'
  exit 0
}

$build = Join-Path $PSScriptRoot '..\addin\bin\Release\net48'
if (-not (Test-Path "$build\SolidEdgeMcp.AddIn.dll")) {
  throw "Nao achei o build. Rode: dotnet build addin\SolidEdgeMcp.AddIn.csproj -c Release"
}
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item "$build\*.dll" $dest -Force
Get-ChildItem $dest -Filter *.dll | Unblock-File -ErrorAction SilentlyContinue

$dll = Join-Path $dest 'SolidEdgeMcp.AddIn.dll'
$asm = [Reflection.AssemblyName]::GetAssemblyName($dll)
$codeBase = 'file:///' + $dll.Replace('\', '/')
$k = $hk.CreateSubKey($cls)
$k.SetValue('', 'MCP'); $k.SetValue('AutoConnect', 1, 'DWord')
$k.SetValue('409', 'MCP: Claude access to Solid Edge'); $k.SetValue('416', 'MCP: acesso do Claude ao Solid Edge')
foreach ($sub in 'InprocServer32', "InprocServer32\$($asm.Version)") {
  $i = $k.CreateSubKey($sub)
  $i.SetValue('Class', $progId); $i.SetValue('Assembly', $asm.FullName); $i.SetValue('RuntimeVersion', 'v4.0.30319'); $i.SetValue('CodeBase', $codeBase)
}
$i = $k.CreateSubKey('InprocServer32'); $i.SetValue('', 'mscoree.dll'); $i.SetValue('ThreadingModel', 'Both')
$k.CreateSubKey('ProgId').SetValue('', $progId)
[void]$k.CreateSubKey("Implemented Categories\$catAddIn"); [void]$k.CreateSubKey("Environment Categories\$catEnvs")
$p = $hk.CreateSubKey("Software\Classes\$progId"); $p.SetValue('', 'MCP'); $p.CreateSubKey('CLSID').SetValue('', $guid)

$v = $asm.Version.ToString(3)
Write-Host "INSTALADO: guia MCP $v em $dest"
Write-Host 'Abra o Solid Edge e um documento: a guia so aparece depois disso. Log: %LOCALAPPDATA%\SolidEdgeMcp\logs\Guia_*.log'
