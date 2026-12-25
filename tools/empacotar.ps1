<#
  Compila, testa e gera dist\SolidEdgeMcp-<versão>.zip (instalador completo) e dist\solid-edge-<versão>.mcpb (extensão).
    powershell -ExecutionPolicy Bypass -File tools\empacotar.ps1 [-SemTestes]
#>
param([switch]$SemTestes)
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$manifest = Join-Path $raiz 'mcpb\manifest.json'
$versao = ([IO.File]::ReadAllText($manifest) | ConvertFrom-Json).version
$achadas = [ordered]@{
  'mcpb\manifest.json' = $versao
  'SolidEdgeMcp.csproj' = ([xml](Get-Content "$raiz\SolidEdgeMcp.csproj")).SelectSingleNode('//Version').InnerText
  'addin\SolidEdgeMcp.AddIn.csproj' = ([xml](Get-Content "$raiz\addin\SolidEdgeMcp.AddIn.csproj")).SelectSingleNode('//Version').InnerText
  'chat\SolidEdgeMcp.Chat.csproj' = ([xml](Get-Content "$raiz\chat\SolidEdgeMcp.Chat.csproj")).SelectSingleNode('//Version').InnerText
  'src\Program.cs' = [regex]::Match([IO.File]::ReadAllText("$raiz\src\Program.cs"), 'ServerVersion = "([^"]+)"').Groups[1].Value
}
if (@($achadas.Values | Select-Object -Unique).Count -ne 1) { throw "Versões diferentes: $(($achadas.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ', ')" }

& "$raiz\build.cmd"; if ($LASTEXITCODE) { throw 'Falhou a compilação do servidor.' }
dotnet build "$raiz\addin\SolidEdgeMcp.AddIn.csproj" -c Release --nologo -v q; if ($LASTEXITCODE) { throw 'Falhou a compilação da guia.' }
dotnet build "$raiz\chat\SolidEdgeMcp.Chat.csproj" -c Release --nologo -v q; if ($LASTEXITCODE) { throw 'Falhou a compilação do chat.' }
if (-not $SemTestes) { dotnet test "$raiz\tests\SolidEdgeMcp.Tests.csproj" -c Release --nologo -v q; if ($LASTEXITCODE) { throw 'Testes falharam.' } }

# Nomes com barra normal: o Compress-Archive do PowerShell 5.1 grava "\", e o Claude recusaria o .mcpb.
function New-Zip([string]$destino, $itens) {
  if (Test-Path $destino) { Remove-Item $destino }
  $z = [IO.Compression.ZipFile]::Open($destino, 'Create')
  try { foreach ($i in $itens.GetEnumerator()) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $i.Value, $i.Key) } } finally { $z.Dispose() }
}
$dist = Join-Path $raiz 'dist'; New-Item -ItemType Directory -Force $dist | Out-Null
$net = "$raiz\addin\bin\Release\net48"
$licencas = [ordered]@{ 'LICENSE.txt' = "$raiz\LICENSE"; 'THIRD-PARTY-NOTICES.txt' = "$raiz\THIRD-PARTY-NOTICES.txt" }
$mcpb = "$dist\solid-edge-$versao.mcpb"
New-Zip $mcpb ($licencas + [ordered]@{ 'manifest.json' = $manifest; 'server/SolidEdgeMcp.exe' = "$raiz\bin\SolidEdgeMcp.exe"; 'server/Interop.SolidEdge.dll' = "$net\Interop.SolidEdge.dll" })
$zip = "$dist\SolidEdgeMcp-$versao.zip"
New-Zip $zip ($licencas + [ordered]@{
  'instalar.cmd' = "$raiz\tools\dist\instalar.cmd"; 'desinstalar.cmd' = "$raiz\tools\dist\desinstalar.cmd"
  'LEIAME.txt' = "$raiz\tools\dist\LEIAME.txt"; 'instalar.ps1' = "$raiz\instalar.ps1"
  'servidor/SolidEdgeMcp.exe' = "$raiz\bin\SolidEdgeMcp.exe"; 'servidor/SolidEdgeMcp.Chat.exe' = "$raiz\chat\bin\Release\net48\SolidEdgeMcp.Chat.exe"
  'addin/SolidEdgeMcp.AddIn.dll' = "$net\SolidEdgeMcp.AddIn.dll"; 'addin/SolidEdge.Community.AddIn.dll' = "$net\SolidEdge.Community.AddIn.dll"
  'addin/Interop.SolidEdge.dll' = "$net\Interop.SolidEdge.dll"; "claude/solid-edge-$versao.mcpb" = $mcpb
})
Write-Host "PRONTO: $zip"
