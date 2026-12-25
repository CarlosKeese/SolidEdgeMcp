<#
  Traz as skills do Solid Edge para recursos\skills.zip, que o build embute no servidor (ferramenta se_guia).
  A fonte é o repositório solid-edge-skills: correção se faz lá, nunca aqui.
    powershell -ExecutionPolicy Bypass -File tools\atualizar-skills.ps1 [-Commit <hash>]    (padrão: a ponta da main)
#>
param([string]$Commit)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$repo = 'CarlosKeese/solid-edge-skills'
$raiz = Split-Path $PSScriptRoot -Parent
$ref = $(if ($Commit) { $Commit } else { 'main' })
$info = Invoke-RestMethod "https://api.github.com/repos/$repo/commits/$ref" -Headers @{ 'User-Agent' = 'SolidEdgeMcp-build' }
$sha = $info.sha
$data = ([datetime]$info.commit.committer.date).ToUniversalTime().ToString('yyyy-MM-dd')

$baixado = [IO.Path]::GetTempFileName()
$destino = Join-Path $raiz 'recursos\skills.zip'
New-Item -ItemType Directory -Force (Split-Path $destino) | Out-Null
try {
  Invoke-WebRequest "https://codeload.github.com/$repo/zip/$sha" -OutFile $baixado -UseBasicParsing
  $de = [IO.Compression.ZipFile]::OpenRead($baixado)
  $arquivos = [ordered]@{}
  foreach ($e in $de.Entries | Sort-Object FullName) {
    # Só o texto que o agente lê: SKILL.md e references. Índices, scripts e testes ficam fora.
    if ($e.FullName -match '^[^/]+/plugins/[^/]+/skills/([^/]+/(SKILL|references/[^/]+)\.md)$') { $nome = $Matches[1] }
    elseif ($e.FullName -match '^[^/]+/LICENSE$') { $nome = 'LICENSE' }
    else { continue }
    $r = New-Object IO.StreamReader($e.Open(), [Text.Encoding]::UTF8)
    try { $arquivos[$nome] = $r.ReadToEnd().Replace("`r`n", "`n") } finally { $r.Dispose() }
  }
  $de.Dispose()
  if (@($arquivos.Keys | Where-Object { $_ -like '*/SKILL.md' }).Count -lt 1) { throw 'Nenhuma skill encontrada: a estrutura do repositório mudou?' }
  $json = "{`n  `"repositorio`": `"$repo`",`n  `"commit`": `"$sha`",`n  `"data`": `"$data`"`n}`n"
  $arquivos['skills.json'] = $json

  if (Test-Path $destino) { Remove-Item $destino }
  $para = [IO.Compression.ZipFile]::Open($destino, 'Create')
  try {
    foreach ($a in $arquivos.GetEnumerator()) {
      $n = $para.CreateEntry($a.Key, 'Optimal'); $n.LastWriteTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
      $w = New-Object IO.StreamWriter($n.Open(), (New-Object Text.UTF8Encoding $false))
      try { $w.Write($a.Value) } finally { $w.Dispose() }
    }
  } finally { $para.Dispose() }
  # Fora do zip também, para a revisão aparecer no diff do Git.
  [IO.File]::WriteAllText((Join-Path $raiz 'recursos\skills.json'), $json, (New-Object Text.UTF8Encoding $false))
} finally { Remove-Item $baixado -ErrorAction SilentlyContinue }
Write-Host "PRONTO: $($arquivos.Count - 2) arquivos de $repo @ $($sha.Substring(0, 7)) ($data), $((Get-Item $destino).Length) bytes"
