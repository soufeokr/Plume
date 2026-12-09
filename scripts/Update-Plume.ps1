# Met à jour Plume (Windows) avec la dernière Release publiée sur GitHub.
# Utile une seule fois : les versions suivantes se mettent à jour depuis Plume (Paramètres → Mises à jour).
# Ce script : trouve Plume.exe, télécharge le zip de la dernière Release, vérifie son empreinte SHA-256,
# ferme Plume proprement, remplace les fichiers (l'ancien Plume.exe est gardé en Plume.exe.old), relance Plume.
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'
$repo = 'soufeokr/Plume'
$log = Join-Path $env:TEMP 'plume-update.txt'
Start-Transcript -Path $log -Force | Out-Null
try {
    # 1) Où est Plume ?
    $proc = Get-Process -Name Plume -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($proc) { $dir = Split-Path $proc.Path }
    else {
        $roots = @("$env:USERPROFILE\Desktop", "$env:USERPROFILE\Documents", "$env:USERPROFILE\Downloads", "$env:USERPROFILE\source", "$env:USERPROFILE\OneDrive")
        $found = foreach ($r in $roots) { if (Test-Path $r) { Get-ChildItem $r -Filter Plume.exe -Recurse -Depth 4 -ErrorAction SilentlyContinue } }
        $exe = $found | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if (-not $exe) { throw "Plume.exe est introuvable. Lance Plume puis relance ce script." }
        $dir = $exe.DirectoryName
    }
    Write-Host "Dossier de Plume : $dir"
    $current = (Get-Item (Join-Path $dir 'Plume.exe')).VersionInfo.ProductVersion
    Write-Host "Version installée : $current"

    # 2) Dernière Release
    $releases = Invoke-RestMethod -UseBasicParsing "https://api.github.com/repos/$repo/releases?per_page=20" -Headers @{ 'User-Agent' = 'Plume-Updater' }
    $best = $null
    foreach ($rel in $releases) {
        if ($rel.draft) { continue }
        $v = $null
        if (-not [version]::TryParse($rel.tag_name.TrimStart('v'), [ref]$v)) { continue }
        $asset = $rel.assets | Where-Object { $_.name -like '*-windows-x64.zip' } | Select-Object -First 1
        if (-not $asset) { continue }
        if (-not $best -or $v -gt $best.v) { $best = [pscustomobject]@{ v = $v; asset = $asset } }
    }
    if (-not $best) { throw "Aucune version publiée trouvée." }
    Write-Host "Dernière version : $($best.v)"

    # 3) Téléchargement et vérification
    $work = Join-Path $env:TEMP 'plume-update'
    if (Test-Path $work) { Remove-Item $work -Recurse -Force }
    New-Item -ItemType Directory $work | Out-Null
    $zip = Join-Path $work 'Plume.zip'
    Invoke-WebRequest -UseBasicParsing $best.asset.browser_download_url -OutFile $zip -Headers @{ 'User-Agent' = 'Plume-Updater' }
    if ($best.asset.digest -like 'sha256:*') {
        $expected = $best.asset.digest.Substring(7)
        $actual = (Get-FileHash $zip -Algorithm SHA256).Hash
        if ($actual -ne $expected) { throw "Empreinte différente : fichier corrompu, mise à jour annulée." }
        Write-Host "Empreinte vérifiée."
    }
    $new = Join-Path $work 'nouveau'
    Expand-Archive $zip -DestinationPath $new
    if (-not (Test-Path (Join-Path $new 'Plume.exe'))) { throw "Plume.exe absent du paquet : mise à jour annulée." }

    # 4) Fermer Plume (proprement : il enregistre ses onglets)
    $running = Get-Process -Name Plume -ErrorAction SilentlyContinue
    if ($running) {
        $running | ForEach-Object { [void]$_.CloseMainWindow() }
        $running | ForEach-Object { [void]$_.WaitForExit(20000) }
        Get-Process -Name Plume -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Seconds 2
    }

    # 5) Remplacement (l'ancien Plume.exe est gardé en .old ; Plume le supprimera au démarrage)
    $old = Join-Path $dir 'Plume.exe.old'
    Move-Item (Join-Path $dir 'Plume.exe') $old -Force
    try { Copy-Item (Join-Path $new '*') $dir -Recurse -Force }
    catch {
        Move-Item $old (Join-Path $dir 'Plume.exe') -Force
        throw
    }
    Write-Host "Mise à jour installée."
    Start-Process (Join-Path $dir 'Plume.exe')
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
catch {
    Write-Host "ERREUR : $($_.Exception.Message)" -ForegroundColor Red
    Start-Sleep -Seconds 8
    exit 1
}
Start-Sleep -Seconds 4
Stop-Transcript | Out-Null
