<#
.SYNOPSIS
    Importe un profil exporté depuis L-Connect 3 vers data/profiles/.

.DESCRIPTION
    L-Connect exporte un profil en deux archives :

      <nom> - L-Connect_LightingFanSpeed_<date>.zip   éclairage, ventilation, écran
      <nom> - L-Connect_LCDAssets_<date>.zip          médias affichés par l'écran

    La première contient une entrée « backup » : du JSON dont chaque
    Datas[].Data est une chaîne base64 contenant elle-même du JSON. Ce script décode
    ces charges utiles pour produire un fichier lisible et exploitable par l'agent,
    au même format que les profils déjà présents.

    La seconde est dépliée dans le dossier des médias de L-Connect : un thème d'écran
    de type Image y pointe par une URL file://, et sans le fichier l'écran reste vide.

.PARAMETER LightingZip
    Archive L-Connect_LightingFanSpeed_*.zip. Obligatoire.

.PARAMETER AssetsZip
    Archive L-Connect_LCDAssets_*.zip. Facultative mais nécessaire si le profil
    affiche une image ou une vidéo.

.PARAMETER Name
    Nom du profil, tel qu'il sera référencé dans rules.json. Par défaut, déduit du
    nom de l'archive.

.EXAMPLE
    .\Scripts\import-profile.ps1 `
        -LightingZip 'E:\…\matrix - L-Connect_LightingFanSpeed_20260816.zip' `
        -AssetsZip   'E:\…\matrix - L-Connect_LCDAssets_20260816.zip' `
        -Name profile-matrix
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $LightingZip,
    [string] $AssetsZip,
    [string] $Name,
    [string] $ProfilesDir = (Join-Path (Split-Path -Parent $PSScriptRoot) 'data\profiles'),
    [string] $MediaDir    = 'C:\ProgramData\Lian-Li\L-Connect 3\uploaded'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

if (-not (Test-Path $LightingZip)) { throw "Archive introuvable : $LightingZip" }

if (-not $Name) {
    # « matrix - L-Connect_LightingFanSpeed_20260816.zip » → « profile-matrix »
    $base = [IO.Path]::GetFileNameWithoutExtension($LightingZip)
    $Name = 'profile-' + ($base -split ' - ')[0].Trim().ToLowerInvariant()
}

Write-Host "Profil      : $Name"
Write-Host "Éclairage   : $LightingZip"
if ($AssetsZip) { Write-Host "Médias      : $AssetsZip" }

# ── 1. Décodage du backup ─────────────────────────────────────────────────────
Write-Host "`n[1/3] Décodage de l'archive…"

$archive = [IO.Compression.ZipFile]::OpenRead($LightingZip)
try {
    $entry = $archive.Entries | Where-Object { $_.FullName -eq 'backup' }
    if (-not $entry) { throw "L'archive ne contient pas d'entrée « backup »." }

    $reader = New-Object IO.StreamReader($entry.Open())
    $backupJson = $reader.ReadToEnd()
    $reader.Dispose()
} finally {
    $archive.Dispose()
}

$root = [System.Text.Json.Nodes.JsonNode]::Parse($backupJson)
$datas = $root['Datas'].AsArray()

Write-Host "  Version $($root['Version']) — $($datas.Count) bloc(s)"

for ($i = 0; $i -lt $datas.Count; $i++) {
    $block = $datas[$i]
    $encoded = $block['Data']
    if (-not $encoded) { continue }

    # Data est une chaîne base64 ; son contenu décodé est du JSON, pas un binaire.
    $decoded = [Text.Encoding]::UTF8.GetString(
        [Convert]::FromBase64String($encoded.GetValue[string]()))

    $block['Data'] = [System.Text.Json.Nodes.JsonNode]::Parse($decoded)

    Write-Host ("    MainType={0} SubType={1} → {2:N0} caractères" -f `
        $block['MainType'], $block['SubType'], $decoded.Length)
}

# ── 2. Écriture du profil ─────────────────────────────────────────────────────
$target = Join-Path $ProfilesDir "$Name.json"
Write-Host "`n[2/3] Écriture de $target…"

$options = [System.Text.Json.JsonSerializerOptions]::new()
$options.WriteIndented = $true
# Sans cet encodeur, « °C » ressortirait en \u00B0C : lisible par la machine,
# beaucoup moins à la relecture.
$options.Encoder = [System.Text.Encodings.Web.JavaScriptEncoder]::UnsafeRelaxedJsonEscaping

New-Item -ItemType Directory -Force -Path $ProfilesDir | Out-Null
$text = $root.ToJsonString($options)
[IO.File]::WriteAllText($target, $text, (New-Object Text.UTF8Encoding($false)))

Write-Host "  $([math]::Round((Get-Item $target).Length / 1KB)) Ko"

# ── 3. Médias de l'écran ──────────────────────────────────────────────────────
if ($AssetsZip) {
    if (-not (Test-Path $AssetsZip)) { throw "Archive introuvable : $AssetsZip" }

    Write-Host "`n[3/3] Dépliage des médias vers $MediaDir…"
    $archive = [IO.Compression.ZipFile]::OpenRead($AssetsZip)
    try {
        $copied = 0
        $failed = @()

        foreach ($e in $archive.Entries) {
            # L'entrée « backup » de cette archive décrit les médias ; seuls les
            # fichiers eux-mêmes nous intéressent.
            if (-not $e.Name -or $e.FullName -eq 'backup') { continue }

            $destination = Join-Path $MediaDir $e.FullName.Replace('/', '\')
            New-Item -ItemType Directory -Force -Path (Split-Path $destination) | Out-Null

            # Le service L-Connect lit ces fichiers pendant qu'il affiche l'écran, et
            # l'antivirus les ouvre juste après écriture : le refus est le plus souvent
            # passager. Un média manquant ne doit pas faire échouer tout l'import.
            $done = $false
            foreach ($attempt in 1..3) {
                try {
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $destination, $true)
                    $done = $true
                    break
                } catch {
                    Start-Sleep -Milliseconds (300 * $attempt)
                }
            }

            if ($done) { $copied++ }
            else {
                # Un fichier déjà présent à la bonne taille est acceptable en l'état.
                $existing = Get-Item $destination -ErrorAction SilentlyContinue
                if ($existing -and $existing.Length -eq $e.Length) { $copied++ }
                else { $failed += $e.FullName }
            }
        }

        Write-Host "  $copied fichier(s)"
        if ($failed.Count -gt 0) {
            Write-Warning "$($failed.Count) média(s) non écrit(s) : $($failed -join ', ')"
            Write-Host "  Ferme L-Connect 3 et relance l'import si l'écran reste vide."
        }
    } finally {
        $archive.Dispose()
    }
} else {
    Write-Host "`n[3/3] Aucune archive de médias fournie — ignoré."
}

Write-Host @"

Terminé. Pour activer le profil, ajouter dans data/rules/rules.json :

    "<nom_du_processus>": "$Name"

puis réinstaller l'agent (.\Scripts\install-autostart.ps1) pour propager
data/ vers le dossier d'installation.
"@
