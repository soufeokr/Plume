# Régénère les icônes à partir de logo/plume-logo.svg et logo/plume-mark.svg (nécessite Microsoft Edge).
# Produit Windows/Plume.ico, Windows/logo-mark.png, logo/plume-logo-512.png et les images de
# Windows/Package/Assets (via make-package-assets.ps1).
# Usage : powershell -File logo\make-icons.ps1
param([string]$Repo = (Split-Path $PSScriptRoot -Parent))

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
$work = Join-Path $env:TEMP 'plume-icons'
New-Item -ItemType Directory -Force $work | Out-Null

# Rendu d'un SVG en PNG 512x512 à fond transparent
function Render-Svg([string]$svg, [string]$png) {
    $html = Join-Path $work ([IO.Path]::GetFileNameWithoutExtension($png) + '.html')
    $uri = 'file:///' + ($svg -replace '\\', '/')
    Set-Content -Encoding utf8 $html "<!doctype html><style>html,body{margin:0;background:transparent}</style><img src='$uri' width='512' height='512'>"
    if (Test-Path $png) { Remove-Item $png }
    # Edge écrit des messages sans gravité sur sa sortie d'erreur : on les ignore
    $ErrorActionPreference = 'Continue'
    & $edge --headless=new --disable-gpu --allow-file-access-from-files --hide-scrollbars `
        --default-background-color=00000000 --window-size=512,512 --screenshot="$png" ('file:///' + ($html -replace '\\', '/')) 2>&1 | Out-Null
    $ErrorActionPreference = 'Stop'
    $tries = 0
    while (-not (Test-Path $png) -and $tries -lt 20) { Start-Sleep -Milliseconds 250; $tries++ }
    if (-not (Test-Path $png)) { throw "Rendu impossible : $svg" }
}

# Redimensionnement de haute qualité, transparence conservée
function Resize-Png([string]$src, [int]$size) {
    $img = [Drawing.Image]::FromFile($src)
    $bmp = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.DrawImage($img, 0, 0, $size, $size)
    $g.Dispose(); $img.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

# Fichier .ico : un en-tête, une entrée par taille, puis les images PNG
function Write-Ico([string]$path, [object[]]$images, [int[]]$sizes) {
    $fs = [IO.File]::Create($path)
    $w = New-Object IO.BinaryWriter $fs
    $w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$images.Count)
    $offset = 6 + 16 * $images.Count
    for ($i = 0; $i -lt $images.Count; $i++) {
        $s = $sizes[$i]; $len = $images[$i].Length
        $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
        $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
        $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([UInt16]1); $w.Write([UInt16]32)
        $w.Write([UInt32]$len); $w.Write([UInt32]$offset)
        $offset += $len
    }
    foreach ($img in $images) { $w.Write([byte[]]$img) }
    $w.Close()
}

$logo512 = Join-Path $work 'logo-512.png'
$mark512 = Join-Path $work 'mark-512.png'
Render-Svg (Join-Path $Repo 'logo\plume-logo.svg') $logo512
Render-Svg (Join-Path $Repo 'logo\plume-mark.svg') $mark512

$sizes = 256, 128, 64, 48, 32, 24, 16
$images = foreach ($s in $sizes) { , (Resize-Png $logo512 $s) }
Write-Ico (Join-Path $Repo 'Windows\Plume.ico') $images $sizes

[IO.File]::WriteAllBytes((Join-Path $Repo 'Windows\logo-mark.png'), (Resize-Png $mark512 96))
[IO.File]::WriteAllBytes((Join-Path $Repo 'logo\plume-logo-512.png'), [IO.File]::ReadAllBytes($logo512))

# Contrôle : coin transparent, centre opaque
$check = [Drawing.Bitmap]::FromFile($logo512)
"Coin (doit être transparent) : alpha=" + $check.GetPixel(2, 2).A
"Centre (doit être opaque)    : alpha=" + $check.GetPixel(256, 256).A
$check.Dispose()
Get-Item (Join-Path $Repo 'Windows\Plume.ico'), (Join-Path $Repo 'Windows\logo-mark.png'), (Join-Path $Repo 'logo\plume-logo-512.png') |
    ForEach-Object { "{0,-22} {1,8:N0} octets" -f $_.Name, $_.Length }

# Images du paquet d'identité (barre des tâches et Gestionnaire des tâches)
& (Join-Path $PSScriptRoot 'make-package-assets.ps1') -Repo $Repo
