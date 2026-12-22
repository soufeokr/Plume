# Pose dans le dossier publié le moteur compilé par nous (H.264, AAC), à la place de celui que CefSharp installe.
# Il est décrit par moteur.json : tant que l'adresse et le SHA-256 y sont vides, ou si CefSharp a changé de version depuis,
# Plume garde le moteur officiel. Un fichier qui n'a pas le bon SHA-256 arrête tout.
param([string]$Out = 'publish')
$ErrorActionPreference = 'Stop'
$Out = (Resolve-Path $Out).Path
$m = Get-Content (Join-Path $PSScriptRoot 'moteur.json') -Raw | ConvertFrom-Json
$official = (Get-Item (Join-Path $Out 'libcef.dll')).VersionInfo.ProductVersion
Write-Output "Moteur officiel : $official"
if (-not $m.url -or -not $m.sha256) { Write-Output "::notice::Moteur officiel gardé : pas de moteur avec codecs dans moteur.json (vidéos H.264 illisibles)"; exit 0 }
if ($official -notlike "$($m.version)+*") { Write-Output "::warning::Moteur officiel gardé : CefSharp installe $official, moteur.json décrit $($m.version)"; exit 0 }

$tmp = Join-Path ([IO.Path]::GetTempPath()) 'plume-moteur'
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $tmp | Out-Null
$archive = Join-Path $tmp 'moteur.tar.bz2'
Invoke-WebRequest $m.url -OutFile $archive
$sha = (Get-FileHash $archive -Algorithm SHA256).Hash
if ($sha -ne $m.sha256) { throw "Moteur refusé : SHA-256 $sha au lieu de $($m.sha256)" }
& "$env:WINDIR\System32\tar.exe" -xf $archive -C $tmp --strip-components=1
if ($LASTEXITCODE -ne 0) { throw 'Archive du moteur illisible' }

# Même version au commit près, sinon CefSharp planterait
$ours = (Get-Item (Join-Path $tmp 'Release/libcef.dll')).VersionInfo.ProductVersion
if ($ours -ne $official) { throw "Moteur refusé : version $ours, attendu $official" }

# Tout le moteur, jamais libcef.dll seul : les fichiers de démarrage de V8 et les ressources vont avec
$done = @()
foreach ($root in 'Release', 'Resources') {
  $base = (Resolve-Path (Join-Path $tmp $root)).Path
  foreach ($f in Get-ChildItem $base -Recurse -File) {
    $rel = $f.FullName.Substring($base.Length + 1)
    if (Test-Path (Join-Path $Out $rel)) { Copy-Item $f.FullName (Join-Path $Out $rel) -Force; $done += $rel }
  }
}
# Chaque fichier du moteur officiel (paquet NuGet) doit avoir été remplacé
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$native = Get-ChildItem (Join-Path $packages "chromiumembeddedframework.runtime*\$($m.version)") -Recurse -Filter libcef.dll | Where-Object { $_.FullName -match 'x64' } | Select-Object -First 1
if (-not $native) { throw 'Paquet du moteur officiel introuvable' }
$base = $native.Directory.FullName
foreach ($f in Get-ChildItem $base -Recurse -File) {
  $rel = $f.FullName.Substring($base.Length + 1)
  if ((Test-Path (Join-Path $Out $rel)) -and $done -notcontains $rel) { throw "Moteur incomplet : $rel n'a pas été remplacé" }
}
if ($done -notcontains 'libcef.dll' -or $done -notcontains 'locales\fr.pak') { throw 'Moteur incomplet' }
Write-Output "Moteur avec codecs posé : $ours, $($done.Count) fichiers"
Remove-Item $tmp -Recurse -Force
