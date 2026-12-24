# Crée la clé de signature de Plume pour Android, et aide à la ranger dans les secrets du dépôt GitHub.
# À lancer une seule fois : clic droit → Exécuter avec PowerShell. Relancé, il reprend la même clé.
# Rien n'est envoyé nulle part par ce script : la clé reste dans ce dossier, tu colles toi-même les deux valeurs sur GitHub.
param([string]$Dossier = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Plume-cle'), [switch]$SansNavigateur)
$ErrorActionPreference = 'Stop'
$page = 'https://github.com/soufeokr/Plume/settings/secrets/actions/new'
try {
    New-Item -ItemType Directory -Force $Dossier | Out-Null
    $cle = Join-Path $Dossier 'plume-release.p12'
    $fichier = Join-Path $Dossier 'mot-de-passe.txt'
    if (-not ((Test-Path $cle) -and (Test-Path $fichier))) {
        if (Test-Path $cle) { throw "$cle existe déjà, mais sans mot-de-passe.txt. Déplace-le ailleurs, puis relance." }
        $octets = New-Object byte[] 24
        $hasard = [Security.Cryptography.RandomNumberGenerator]::Create(); $hasard.GetBytes($octets); $hasard.Dispose()
        $mdp = -join ($octets | ForEach-Object { $_.ToString('x2') })
        $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=Plume' -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 `
            -KeyExportPolicy Exportable -KeyUsage DigitalSignature -NotAfter (Get-Date).AddYears(40) -CertStoreLocation Cert:\CurrentUser\My
        try { Export-PfxCertificate -Cert $cert -FilePath $cle -Password (ConvertTo-SecureString $mdp -AsPlainText -Force) | Out-Null }
        finally { Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey }
        Set-Content -Path $fichier -Value $mdp -Encoding ASCII
        Write-Host "Clé créée dans $Dossier" -ForegroundColor Green
    } else { Write-Host "Clé déjà présente dans $Dossier : je la reprends." -ForegroundColor Green }
    if ($SansNavigateur) { return }

    $valeurs = @(
        @('ANDROID_KEYSTORE_BASE64', [Convert]::ToBase64String([IO.File]::ReadAllBytes($cle))),
        @('ANDROID_KEYSTORE_PASSWORD', (Get-Content $fichier -Raw).Trim()))
    $n = 0
    foreach ($v in $valeurs) {
        $n++
        Write-Host "`n--- Secret $n sur 2 ---" -ForegroundColor Cyan
        Read-Host "Appuie sur Entrée : le NOM du secret est copié et la page GitHub s'ouvre" | Out-Null
        Set-Clipboard $v[0]; Start-Process $page
        Write-Host "Dans la case Name, fais Ctrl+V  ($($v[0]))"
        Read-Host "Puis reviens ici et appuie sur Entrée pour copier la VALEUR" | Out-Null
        Set-Clipboard $v[1]
        Write-Host 'Dans la case Secret, fais Ctrl+V, puis clique sur « Add secret ».'
        Read-Host "Quand c'est fait, appuie sur Entrée" | Out-Null
    }
    Set-Clipboard ' '
    Write-Host "`nTerminé. Garde une copie du dossier $Dossier, et ne le partage avec personne." -ForegroundColor Green
} catch { Write-Host "Problème : $($_.Exception.Message)" -ForegroundColor Red; if ($SansNavigateur) { exit 1 } }
if (-not $SansNavigateur) { Read-Host 'Entrée pour fermer' | Out-Null }
