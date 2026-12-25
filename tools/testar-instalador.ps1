<#
  Testa o instalador a partir do ZIP de dist\, numa pasta temporária e em HKCU\Software\SolidEdgeMcp-teste.
  Não toca na instalação real e não precisa do Solid Edge fechado. Rode tools\empacotar.ps1 antes.
#>
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot -Parent
$zip = Get-ChildItem "$raiz\dist\SolidEdgeMcp-*.zip" | Sort-Object LastWriteTime | Select-Object -Last 1
$t = Join-Path ([IO.Path]::GetTempPath()) ('SolidEdgeMcp teste ação ' + [guid]::NewGuid().ToString('N').Substring(0, 6))   # espaço e acento de propósito
Expand-Archive $zip.FullName "$t\pacote"
$script:falhas = 0
function Conferir([string]$o, $ok) { if ($ok) { Write-Host "  ok    $o" } else { $script:falhas++; Write-Host "  FALHA $o" -ForegroundColor Red } }
function Instalar([string]$conta) {
  $ErrorActionPreference = 'Continue'
  $script:saida = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$t\pacote\instalar.ps1" -Pasta "$t\$conta" @args 2>&1 | Out-String
  $script:rc = $LASTEXITCODE
}
function Gravar([string]$arq, [string]$txt) { New-Item -ItemType Directory -Force (Split-Path $arq) | Out-Null; [IO.File]::WriteAllText($arq, $txt) }
function Ler([string]$arq) { [IO.File]::ReadAllText($arq) | ConvertFrom-Json }
$rt = 'HKCU:\Software\SolidEdgeMcp-teste\Software'; $clsid = "$rt\Classes\CLSID\{A3D4C7E1-5B28-4F96-8C0D-2E71B9F64A53}"
$real = 'HKCU:\Software\Classes\CLSID\{A3D4C7E1-5B28-4F96-8C0D-2E71B9F64A53}\InprocServer32'
$antes = "$((Get-ItemProperty $real -ErrorAction SilentlyContinue).CodeBase)"
$proc = $null
try {
  Write-Host 'Conta sem Claude'
  $velho = "$rt\Classes\CLSID\{FB2C6D90-F7F2-4FE6-AF56-5BAA033D8953}"; New-Item "$velho\InprocServer32" -Force | Out-Null
  Instalar a
  Conferir 'tira o registro com identificador antigo' (-not (Test-Path $velho) -and (Test-Path $clsid))
  Conferir 'instala e avisa que falta o Claude' ($rc -eq 0 -and $saida -match 'Não achei o Claude|achei o Claude')
  $exe = "$t\a\Local\SolidEdgeMcp\bin\SolidEdgeMcp.exe"
  $ErrorActionPreference = 'Continue'      # o log do servidor sai no stderr
  $r = '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}' | & $exe 2>$null
  $ErrorActionPreference = 'Stop'
  Conferir 'servidor instalado responde na versão do pacote' ("$r" -match [regex]::Escape(($zip.BaseName -replace '^SolidEdgeMcp-', '')))
  Conferir 'Interop.SolidEdge.dll ao lado do servidor' (Test-Path "$t\a\Local\SolidEdgeMcp\bin\Interop.SolidEdge.dll")
  $chat = "$t\a\Local\SolidEdgeMcp\bin\SolidEdgeMcp.Chat.exe"
  $ErrorActionPreference = 'Continue'
  $r = '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | & $chat --confirmar pipe-que-nao-existe 2>$null | Out-String
  $ErrorActionPreference = 'Stop'
  Conferir 'chat instalado carrega ao lado do servidor' ("$r" -match '"confirmar"')
  $cb = (Get-ItemProperty "$clsid\InprocServer32").CodeBase
  Conferir 'registro da guia aponta para um DLL que existe' (Test-Path -LiteralPath ($cb -replace '^file:///', ''))

  Conferir 'versão em Aplicativos instalados' ((Get-ItemProperty "$rt\Microsoft\Windows\CurrentVersion\Uninstall\SolidEdgeMcp").DisplayVersion -eq ($zip.BaseName -replace '^SolidEdgeMcp-', ''))

  Write-Host 'Claude com outro servidor'
  $cfg = "$t\b\Roaming\Claude\claude_desktop_config.json"
  Gravar $cfg '{"mcpServers":{"outro":{"command":"C:\\José\\ação.exe","args":["um"]}},"preferences":{"lista":[1]}}'
  Instalar b; $j = Ler $cfg
  Conferir 'acrescenta solid-edge com escrita' ($rc -eq 0 -and $j.mcpServers.'solid-edge'.env.SE_MCP_MODE -eq 'write' -and (Test-Path -LiteralPath $j.mcpServers.'solid-edge'.command))
  Conferir 'preserva o outro servidor, acentos e listas' ($j.mcpServers.outro.command -eq 'C:\José\ação.exe' -and $j.mcpServers.outro.args -is [array] -and $j.preferences.lista -is [array])
  Instalar b -Leitura; Instalar b; $j = Ler $cfg
  Conferir 'atualizar mantém a escolha de somente leitura' ($j.mcpServers.'solid-edge'.env.SE_MCP_MODE -eq 'read')
  $exeB = ("$t\b\Local\SolidEdgeMcp\bin\SolidEdgeMcp.exe") -replace '\\', '\\'
  Gravar "$t\b\Perfil\.cursor\mcp.json" "{`"mcpServers`":{`"outro`":{},`"solid-edge`":{`"command`":`"$exeB`"}}}"
  Gravar "$t\b\Perfil\.gemini\settings.json" '{"mcpServers":{"solid-edge":{"command":"D:\\copia\\SolidEdgeMcp.exe"}}}'
  Instalar b -Remover; $j = Ler $cfg
  Conferir 'remover desliga as outras IAs que usavam este programa, e só elas' ([IO.File]::ReadAllText("$t\b\Perfil\.cursor\mcp.json") -eq '{"mcpServers":{"outro":{}}}' -and (Ler "$t\b\Perfil\.gemini\settings.json").mcpServers.'solid-edge')
  Conferir 'remover tira só a nossa entrada' ($rc -eq 0 -and -not $j.mcpServers.PSObject.Properties['solid-edge'] -and $j.mcpServers.outro)
  Conferir 'remover apaga programa e registro' (-not (Test-Path "$t\b\Local\SolidEdgeMcp\bin") -and -not (Test-Path "$t\b\Local\SolidEdgeMcp\addin") -and -not (Test-Path $clsid) -and -not (Test-Path "$rt\Microsoft\Windows\CurrentVersion\Uninstall\SolidEdgeMcp"))

  Write-Host 'Claude da Microsoft Store com a extensão, em uso'
  $ext = "$t\c\Local\Claude-Data\claude_x\Claude Extensions\local.mcpb.carlos.solid-edge\server"
  Gravar "$t\c\Local\Claude-Data\claude_x\claude_desktop_config.json" '{"preferences":{}}'
  New-Item -ItemType Directory -Force $ext | Out-Null
  Copy-Item "$env:WINDIR\System32\PING.EXE" "$ext\SolidEdgeMcp.exe"      # faz o papel do servidor antigo rodando
  $proc = Start-Process "$ext\SolidEdgeMcp.exe" '-n 120 127.0.0.1' -PassThru -WindowStyle Hidden
  Instalar c
  $h = (Get-FileHash "$t\pacote\servidor\SolidEdgeMcp.exe").Hash
  Conferir 'troca o servidor da extensão mesmo em uso' ($rc -eq 0 -and -not $proc.HasExited -and (Get-FileHash "$ext\SolidEdgeMcp.exe").Hash -eq $h)
  Conferir 'não duplica no arquivo de configuração' (-not (Ler "$t\c\Local\Claude-Data\claude_x\claude_desktop_config.json").PSObject.Properties['mcpServers'])
  $proc.Kill(); $proc.WaitForExit(); $proc = $null
  Instalar c
  Conferir 'rodar de novo limpa a versão antiga' ($rc -eq 0 -and -not (Get-ChildItem $ext -Filter '*.velho-*'))
  Instalar c -Remover
  Conferir 'remover avisa que a extensão fica' ($rc -eq 0 -and $saida -match 'Extens')

  Write-Host 'Situações de erro'
  Gravar "$t\d\Roaming\Claude\claude_desktop_config.json" '{ quebrado'
  Instalar d
  Conferir 'configuração inválida: para sem instalar nada' ($rc -ne 0 -and -not (Test-Path "$t\d\Local\SolidEdgeMcp") -and [IO.File]::ReadAllText("$t\d\Roaming\Claude\claude_desktop_config.json") -eq '{ quebrado')
  Rename-Item "$t\pacote\addin" addin_fora
  Instalar e
  Conferir 'pacote incompleto: para sem instalar nada' ($rc -ne 0 -and -not (Test-Path "$t\e\Local"))
  Conferir 'a instalação real não mudou' ("$((Get-ItemProperty $real -ErrorAction SilentlyContinue).CodeBase)" -eq $antes)
} finally {
  if ($proc -and -not $proc.HasExited) { $proc.Kill() }
  [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree('Software\SolidEdgeMcp-teste', $false)
  Remove-Item -LiteralPath $t -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:falhas) { Write-Host "$script:falhas falha(s)" -ForegroundColor Red; exit 1 }
Write-Host 'Instalador: tudo certo.' -ForegroundColor Green
exit 0      # sem isto sairia o código da última instalação, que falha de propósito
