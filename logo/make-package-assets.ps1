# Génère les images du paquet d'identité (Windows/Package/Assets) à partir de logo/plume-logo-512.png.
# Windows choisit lui-même la bonne taille (fichier resources.pri créé à la compilation) :
#   - targetsize-NN_altform-unplated : barre des tâches, Gestionnaire des tâches, menu Démarrer
#     (logo affiché tel quel, sans fond ajouté par Windows) ;
#   - scale-NNN : tuiles et autres affichages, selon la mise à l'échelle de l'écran.
# Appelé par make-icons.ps1. Usage seul : powershell -File logo\make-package-assets.ps1
param([string]$Repo = (Split-Path $PSScriptRoot -Parent))

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$source = Join-Path $Repo 'logo\plume-logo-512.png'
$assets = Join-Path $Repo 'Windows\Package\Assets'
New-Item -ItemType Directory -Force $assets | Out-Null
Get-ChildItem $assets -Filter *.png | Remove-Item

$logo = [Drawing.Image]::FromFile($source)
function Save-Logo([string]$name, [int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.DrawImage($logo, 0, 0, $size, $size)
    $g.Dispose()
    $bmp.Save((Join-Path $assets $name), [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

# Fichiers sans qualificatif : ceux nommés dans AppxManifest.xml (secours si resources.pri manque)
Save-Logo 'Square44x44Logo.png' 44
Save-Logo 'Square150x150Logo.png' 150
Save-Logo 'StoreLogo.png' 50

foreach ($scale in 100, 125, 150, 200, 400) {
    Save-Logo "Square44x44Logo.scale-$scale.png" ([math]::Round(44 * $scale / 100))
    Save-Logo "StoreLogo.scale-$scale.png" ([math]::Round(50 * $scale / 100))
    if ($scale -le 200) { Save-Logo "Square150x150Logo.scale-$scale.png" ([math]::Round(150 * $scale / 100)) }
}

# Le logo a son propre fond sombre : la même image convient aux barres des tâches claires et sombres
foreach ($size in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256) {
    Save-Logo "Square44x44Logo.targetsize-$($size)_altform-unplated.png" $size
    Save-Logo "Square44x44Logo.targetsize-$($size)_altform-lightunplated.png" $size
}
$logo.Dispose()

"{0} images dans {1}" -f (Get-ChildItem $assets -Filter *.png).Count, $assets
