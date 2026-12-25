# Gera Resources\Guia.res (RT_BITMAP 1..6 = imageId do Ribbon.xml) sem rc.exe.
Add-Type -AssemblyName System.Drawing

$outRes = $args[0]
if (-not $outRes) { throw "uso: make_icons.ps1 <caminho .res>" }

function Col([int]$r, [int]$gg, [int]$b) { [System.Drawing.Color]::FromArgb($r, $gg, $b) }
function PenOf($c, [float]$w) { New-Object System.Drawing.Pen ($c), $w }
function BrushOf($c) { New-Object System.Drawing.SolidBrush ($c) }
function Pts([int[]]$xy) {
    $a = New-Object 'System.Drawing.Point[]' ($xy.Length / 2)
    for ($i = 0; $i -lt $a.Length; $i++) { $a[$i] = [System.Drawing.Point]::new($xy[2 * $i], $xy[2 * $i + 1]) }
    return ,$a
}
$cu    = Col 200 110 50     # cobre (eletrodo)
$cuDk  = Col 140 70 30
$gray  = Col 130 130 130
$light = Col 215 215 215
$blue  = Col 0 110 200
$green = Col 0 150 60
$red   = Col 200 30 30
$orng  = Col 230 140 0
$black = Col 30 30 30

# Símbolo de liga/desliga sobre um disco
function Draw-Power($g, $c) {
    $g.FillEllipse((BrushOf $c), 1, 1, 14, 14)
    $w = PenOf ([System.Drawing.Color]::White) 2
    $g.DrawArc($w, 4, 4, 8, 8, -50, 280)
    $g.DrawLine($w, 8, 3, 8, 8)
}

function New-IconDib([int]$id) {
    $bmp = New-Object System.Drawing.Bitmap 16,16,([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::White)
    switch ($id) {
        1 { # Ligar: liga/desliga em verde
            Draw-Power $g $green }
        2 { # Status da: "i" branco no disco azul
            $g.FillEllipse((BrushOf $blue), 1, 1, 14, 14)
            $w = BrushOf ([System.Drawing.Color]::White)
            $g.FillRectangle($w, 7, 7, 2, 5); $g.FillRectangle($w, 7, 4, 2, 2) }
        3 { # Liberar escrita: lápis laranja
            $g.DrawLine((PenOf $orng 3), 4, 12, 12, 4)
            $g.FillPolygon((BrushOf $black), (Pts @(2, 14, 3, 10, 6, 13))) }
        4 { # Somente leitura: cadeado cinza
            $g.DrawArc((PenOf $gray 2), 5, 2, 6, 8, 180, 180)
            $g.FillRectangle((BrushOf $gray), 3, 7, 10, 8)
            $g.FillRectangle((BrushOf ([System.Drawing.Color]::White)), 7, 10, 2, 3) }
        5 { # Desligar: liga/desliga em vermelho
            Draw-Power $g $red }
        6 { # Configurar IA: tomada azul com o fio
            $w = PenOf $blue 2
            $g.DrawLine($w, 6, 1, 6, 5); $g.DrawLine($w, 10, 1, 10, 5)
            $g.FillRectangle((BrushOf $blue), 3, 5, 10, 3)
            $g.FillPie((BrushOf $blue), 3, 3, 10, 9, 0, 180)
            $g.DrawLine($w, 8, 11, 8, 16) }
        7 { # Conversar: balão azul com três pontos
            $g.FillEllipse((BrushOf $blue), 1, 1, 14, 11)
            $g.FillPolygon((BrushOf $blue), (Pts @(3, 9, 3, 15, 8, 11)))
            $w = BrushOf ([System.Drawing.Color]::White)
            foreach ($x in 4, 7, 10) { $g.FillRectangle($w, $x, 5, 2, 2) } }
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Bmp)
    $bmp.Dispose()
    $bytes = $ms.ToArray()
    # RT_BITMAP quer o DIB (sem os 14 bytes do BITMAPFILEHEADER).
    $dib = New-Object 'byte[]' ($bytes.Length - 14)
    [Array]::Copy($bytes, 14, $dib, 0, $dib.Length)
    Write-Output (,$dib)
}

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out

function Write-ResHeader([UInt32]$dataSize, [UInt16]$typeOrd, [UInt16]$nameOrd, [UInt16]$memFlags) {
    $bw.Write([UInt32]$dataSize)   # DataSize
    $bw.Write([UInt32]32)          # HeaderSize (type+name ordinais -> 32)
    $bw.Write([UInt16]0xFFFF); $bw.Write([UInt16]$typeOrd)   # Type (ordinal)
    $bw.Write([UInt16]0xFFFF); $bw.Write([UInt16]$nameOrd)   # Name (ordinal)
    $bw.Write([UInt32]0)           # DataVersion
    $bw.Write([UInt16]$memFlags)   # MemoryFlags
    $bw.Write([UInt16]0x0409)      # LanguageId (en-US)
    $bw.Write([UInt32]0)           # Version
    $bw.Write([UInt32]0)           # Characteristics
}

# Cabeçalho nulo obrigatório no início do .res
Write-ResHeader 0 0 0 0

foreach ($id in 1..7) {
    [byte[]]$dib = New-IconDib $id
    Write-Output ("  id {0}: DIB {1} bytes" -f $id, $dib.Length)
    Write-ResHeader ([UInt32]$dib.Length) 2 ([UInt16]$id) 0x1030  # type 2 = RT_BITMAP
    $bw.Write($dib)
    while (($out.Length % 4) -ne 0) { $bw.Write([byte]0) }        # alinha em DWORD
}

$bw.Flush()
[System.IO.File]::WriteAllBytes($outRes, $out.ToArray())
Write-Output ("OK: {0} ({1} bytes)" -f $outRes, $out.Length)
