<#
.SYNOPSIS
    Rejoue un à un les profils L-Connect 3 au format 2.1.20 pour permettre leur
    réexport manuel au format de la version courante (2.1.23).

.DESCRIPTION
    L-Connect 3 ne sait pas relire une archive exportée par une version antérieure.
    La seule voie de conversion consiste à réinjecter le profil dans son stockage
    natif — les dossiers « profile » et « device » de C:\ProgramData — puis à le
    réexporter depuis l'interface, qui écrit alors au format courant.

    Le script boucle sur chaque dossier « profile-* » du dossier source et déroule
    pour chacun les 13 étapes ci-dessous, journalisées avec leur numéro :

       1. quitter proprement L-Connect 3.exe
       2. forcer l'arrêt de L-Connect 3.exe
       3. stopper le service L-Connect-Service.exe
       4. stopper le service L-Connect-Service-Watcher.exe
       5. supprimer de force « profile » et « device » de l'installation
       6. lire « profile » et « device » du dossier profile-* courant
       7. écrire dans la console le dossier retenu
       8. coller vers l'installation
       9. relancer L-Connect 3.exe
      10. relancer le service L-Connect-Service.exe
      11. relancer le service L-Connect-Service-Watcher.exe
      12. attendre le GO de l'opérateur, le temps de l'export *.zip
      13. déplacer le dossier traité vers OLD_v2.1.20

    puis reprend à l'étape 1 tant qu'il reste un dossier « profile-* ».

.PARAMETER SourceDir
    Dossier contenant les dossiers « profile-* » à convertir.

.PARAMETER InstallDataDir
    Stockage de L-Connect 3 dans ProgramData, où sont recopiés « profile » et
    « device ».

.PARAMETER ArchiveDir
    Destination des profils traités. Par défaut « OLD_v2.1.20 » sous SourceDir.

.PARAMETER AppPath
    Exécutable de l'interface L-Connect 3.

.PARAMETER ProfileName
    Restreint le traitement aux profils nommés. Par défaut, tous les « profile-* ».

.EXAMPLE
    .\Scripts\migrate-profiles.ps1

.EXAMPLE
    .\Scripts\migrate-profiles.ps1 -ProfileName profile-hell, profile-red-white
#>
[CmdletBinding()]
param(
    [string]   $SourceDir      = 'E:\SOFTWARE\00_PROFILES_ALL\Lian Li - L-Connect 3\00_PROFILES',
    [string]   $InstallDataDir = 'C:\ProgramData\Lian-Li\L-Connect 3',
    [string]   $ArchiveDir,
    [string]   $AppPath        = 'C:\Program Files\Lian-Li\L-Connect 3\L-Connect 3.exe',
    # Pas « $Profile » : c'est une variable automatique de PowerShell.
    [string[]] $ProfileName
)

$ErrorActionPreference = 'Stop'

if (-not $ArchiveDir) { $ArchiveDir = Join-Path $SourceDir 'OLD_v2.1.20' }

# Noms Windows des services, distincts des noms d'exécutables.
$ServiceName        = 'LConnectService'          # L-Connect-Service.exe
$WatcherServiceName = 'LConnectServiceWatcher'   # L-Connect-Service-Watcher.exe

# Noms de processus (sans extension) tels que les voit Get-Process.
$AppProcessName     = 'L-Connect 3'
$ServiceProcessName = 'L-Connect-Service'
$WatcherProcessName = 'L-Connect-Service-Watcher'

# Sous-dossiers du stockage natif qui portent le profil.
$PayloadDirs = @('profile', 'device')

# ── Journalisation ────────────────────────────────────────────────────────────

function Write-Step {
    param([string] $Number, [string] $Message)
    Write-Host ''
    Write-Host ("  [{0,2}] {1}" -f $Number, $Message) -ForegroundColor Cyan
}

function Write-Detail {
    param([string] $Message)
    Write-Host "       $Message" -ForegroundColor DarkGray
}

function Write-Ok {
    param([string] $Message)
    Write-Host "       $Message" -ForegroundColor Green
}

function Write-Alert {
    param([string] $Message)
    Write-Host "       $Message" -ForegroundColor Yellow
}

function Write-Banner {
    param([string] $Message)
    Write-Host ''
    Write-Host ('═' * 80) -ForegroundColor Yellow
    Write-Host "  $Message" -ForegroundColor Yellow
    Write-Host ('═' * 80) -ForegroundColor Yellow
}

# ── Élévation ─────────────────────────────────────────────────────────────────
# Stop-Service et Start-Service exigent les droits administrateur ; on relance le
# script dans une console élevée plutôt que d'échouer au milieu d'un profil, à un
# moment où « profile » et « device » viennent d'être supprimés.

$principal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())

if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Droits administrateur requis — relance dans une console élevée…' -ForegroundColor Yellow

    $forwarded = foreach ($entry in $PSBoundParameters.GetEnumerator()) {
        "-$($entry.Key)"
        foreach ($value in @($entry.Value)) { "`"$value`"" }
    }

    $exe = (Get-Process -Id $PID).Path
    Start-Process -FilePath $exe -Verb RunAs -ArgumentList (@(
        '-NoExit', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`""
    ) + $forwarded)
    return
}

# ── Application ───────────────────────────────────────────────────────────────

# CefSharp.BrowserSubprocess.exe n'appartient pas en propre à L-Connect : d'autres
# applications embarquent le même hôte Chromium, et au sein de L-Connect il est
# lancé aussi bien par l'interface que par le service. Les tuer tous à l'aveugle
# détruirait des processus tiers et démonterait le service avant l'étape 3 ; on ne
# retient donc que les enfants du parent visé. Win32_Process conserve
# ParentProcessId après la mort du parent, l'appel reste valable dans les deux sens.
function Get-CefSharpChildren {
    param([int[]] $ParentIds)

    if (-not $ParentIds -or $ParentIds.Count -eq 0) { return @() }

    @(Get-CimInstance Win32_Process -Filter "Name='CefSharp.BrowserSubprocess.exe'" |
        Where-Object { $ParentIds -contains [int]$_.ParentProcessId })
}

function Stop-CefSharpChildren {
    param([int[]] $ParentIds, [string] $Owner)

    $children = Get-CefSharpChildren -ParentIds $ParentIds
    if ($children.Count -eq 0) { return }

    Write-Detail "$($children.Count) sous-processus CefSharp de « $Owner » à arrêter…"
    foreach ($c in $children) {
        Stop-Process -Id $c.ProcessId -Force -ErrorAction SilentlyContinue
    }
    Write-Ok "Sous-processus CefSharp de « $Owner » arrêtés."
}

# ÉTAPE 1 — demander la fermeture, sans l'imposer.
function Stop-AppGracefully {
    $processes = @(Get-Process -Name $AppProcessName -ErrorAction SilentlyContinue)
    if ($processes.Count -eq 0) {
        Write-Detail 'Application déjà fermée.'
        return
    }

    foreach ($p in $processes) {
        Write-Detail "Demande de fermeture à « $AppProcessName » (PID $($p.Id))…"
        # L'application écrit ses réglages en quittant ; un kill sec laisserait
        # un « profile » incohérent derrière lui.
        $null = $p.CloseMainWindow()
    }

    foreach ($p in $processes) {
        if ($p.WaitForExit(10000)) { Write-Ok "PID $($p.Id) sorti proprement." }
        else                       { Write-Alert "PID $($p.Id) ne répond pas." }
    }
}

# ÉTAPE 2 — imposer la fermeture à ce qui subsiste.
function Stop-AppForcefully {
    $names     = @($AppProcessName, 'L-Connect Editor')
    $remaining = @(Get-Process -Name $names -ErrorAction SilentlyContinue)

    # Les enfants CefSharp de l'interface survivent régulièrement à leur hôte et
    # gardent un verrou sur « uploaded » : tant qu'ils tournent, l'étape 5 échoue.
    # Ceux du service ne sont pas concernés ici, l'étape 3 s'en charge.
    Stop-CefSharpChildren -ParentIds @($remaining | ForEach-Object { $_.Id }) -Owner $AppProcessName

    if ($remaining.Count -eq 0) {
        Write-Detail 'Aucun processus applicatif résiduel.'
        return
    }

    foreach ($p in $remaining) {
        Write-Detail "Arrêt forcé de « $($p.ProcessName) » (PID $($p.Id))…"
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    }

    foreach ($p in $remaining) { $null = $p.WaitForExit(5000) }

    $still = @(Get-Process -Name $names -ErrorAction SilentlyContinue)
    if ($still.Count -gt 0) {
        throw "Processus impossibles à arrêter : $(($still | ForEach-Object { "$($_.ProcessName)#$($_.Id)" }) -join ', ')"
    }
    Write-Ok 'Tous les processus applicatifs sont arrêtés.'
}

# ÉTAPE 9 — relancer l'interface.
function Start-App {
    if (Get-Process -Name $AppProcessName -ErrorAction SilentlyContinue) {
        Write-Detail 'Application déjà lancée.'
        return
    }

    Write-Detail "Lancement de « $AppPath »…"
    Start-Process -FilePath $AppPath -WorkingDirectory (Split-Path -Parent $AppPath)
    Write-Ok 'Application lancée.'
}

# ── Services ──────────────────────────────────────────────────────────────────

function Stop-LConnectService {
    param([string] $Name, [string] $ProcessName)

    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if (-not $service) {
        Write-Warning "Service « $Name » introuvable — ignoré."
        return
    }

    # Relevé avant l'arrêt : une fois le service tombé, seuls ces identifiants
    # permettent de reconnaître ses propres enfants CefSharp.
    $ownedIds = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue |
                  ForEach-Object { $_.Id })

    if ($service.Status -eq 'Stopped') {
        Write-Detail "Service « $Name » déjà arrêté."
    } else {
        Write-Detail "Arrêt du service « $Name » ($($service.DisplayName))…"
        Stop-Service -Name $Name -Force
        try {
            $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
            Write-Ok "Service « $Name » arrêté."
        } catch {
            Write-Alert "Le SCM n'a pas confirmé l'arrêt de « $Name » en 30 s."
        }
    }

    # Le SCM peut rendre la main avant que le processus ait réellement libéré ses
    # handles sur ProgramData ; sans ce contrôle, l'étape 5 échouerait.
    foreach ($attempt in 1..10) {
        $orphans = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
        if ($orphans.Count -eq 0) { break }
        if ($attempt -eq 10) {
            Write-Alert "« $ProcessName » toujours en mémoire — arrêt forcé du processus."
            $orphans | Stop-Process -Force -ErrorAction SilentlyContinue
            break
        }
        Start-Sleep -Milliseconds 300
    }

    Stop-CefSharpChildren -ParentIds $ownedIds -Owner $ProcessName
}

function Start-LConnectService {
    param([string] $Name)

    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if (-not $service) {
        Write-Warning "Service « $Name » introuvable — ignoré."
        return
    }
    if ($service.Status -eq 'Running') {
        Write-Detail "Service « $Name » déjà démarré."
        return
    }

    Write-Detail "Démarrage du service « $Name »…"
    Start-Service -Name $Name
    $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    Write-Ok "Service « $Name » démarré."
}

# Contrôle de sortie des étapes 3 et 4.
#
# Le Watcher a pour rôle de relever le service : arrêter le service (étape 3)
# avant le Watcher (étape 4) lui laisse une fenêtre pour le relancer. Cette
# vérification constate le fait et le corrige, sans changer l'ordre demandé.
function Assert-ServicesStopped {
    foreach ($pass in 1..3) {
        $running = @(
            Get-Service -Name $ServiceName, $WatcherServiceName -ErrorAction SilentlyContinue |
                Where-Object { $_.Status -ne 'Stopped' }
        )
        if ($running.Count -eq 0) {
            Write-Ok 'Contrôle : les deux services sont bien arrêtés.'
            return
        }

        Write-Alert ("Contrôle : « {0} » est reparti (relevé par le Watcher) — nouvelle passe {1}/3." -f `
            (($running | ForEach-Object { $_.Name }) -join ', '), $pass)

        # Cette fois le Watcher d'abord, sinon la course recommence.
        Stop-LConnectService -Name $WatcherServiceName -ProcessName $WatcherProcessName
        Stop-LConnectService -Name $ServiceName        -ProcessName $ServiceProcessName
    }

    throw 'Impossible de maintenir les services L-Connect à l''arrêt.'
}

# ── Manipulation des dossiers ─────────────────────────────────────────────────

function Remove-DirectoryWithRetry {
    param([string] $Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        Write-Detail "$(Split-Path -Leaf $Path) : absent, rien à supprimer."
        return
    }

    # Les handles se relâchent avec un peu de retard après l'arrêt des services ;
    # quelques tentatives valent mieux qu'un échec immédiat.
    foreach ($attempt in 1..5) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force
            Write-Ok "$(Split-Path -Leaf $Path) : supprimé."
            return
        } catch {
            if ($attempt -eq 5) { throw "Suppression impossible de « $Path » : $_" }
            Write-Detail "Verrouillé, nouvelle tentative ($attempt/5)…"
            Start-Sleep -Milliseconds (400 * $attempt)
        }
    }
}

function Get-PendingProfiles {
    $all = @(Get-ChildItem -LiteralPath $SourceDir -Directory -Filter 'profile-*' |
             Sort-Object Name)

    if ($ProfileName) {
        $all = @($all | Where-Object { $ProfileName -contains $_.Name })
    }
    $all
}

# ── Vérifications préalables ──────────────────────────────────────────────────

Write-Banner 'L-Connect 3 — conversion des profils 2.1.20 → 2.1.23'

foreach ($path in @($SourceDir, $InstallDataDir)) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Dossier introuvable : $path" }
}
if (-not (Test-Path -LiteralPath $AppPath)) { throw "Exécutable introuvable : $AppPath" }

New-Item -ItemType Directory -Force -Path $ArchiveDir | Out-Null

Write-Host "  Source       : $SourceDir"
Write-Host "  Installation : $InstallDataDir"
Write-Host "  Archive      : $ArchiveDir"
Write-Host "  Application  : $AppPath"

$pending = Get-PendingProfiles
if ($pending.Count -eq 0) {
    Write-Host "`nAucun dossier « profile-* » à traiter." -ForegroundColor Yellow
    return
}

Write-Host "`n  $($pending.Count) profil(s) à convertir :" -ForegroundColor White
$pending | ForEach-Object { Write-Host "    · $($_.Name)" }

Write-Host ''
$answer = Read-Host '  Démarrer la conversion ? [O/n]'
if ($answer -and $answer -notmatch '^(o|y)') {
    Write-Host '  Annulé.' -ForegroundColor Yellow
    return
}

# ── Boucle principale — ÉTAPE 14 ──────────────────────────────────────────────

$total     = $pending.Count
$index     = 0
$done      = @()
$skipped   = @()
# Les profils traités quittent SourceDir ; le garde-fou couvre le cas où
# l'archivage échoue, pour ne pas reprendre indéfiniment le même dossier.
$attempted = [System.Collections.Generic.HashSet[string]]::new(
    [StringComparer]::OrdinalIgnoreCase)

while ($true) {

    $current = Get-PendingProfiles |
               Where-Object { -not $attempted.Contains($_.Name) } |
               Select-Object -First 1

    if (-not $current) { break }

    $null = $attempted.Add($current.Name)
    $index++

    Write-Banner "Profil $index/$total — $($current.Name)"

    $missing = @($PayloadDirs | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $current.FullName $_))
    })
    if ($missing.Count -gt 0) {
        Write-Warning "Sous-dossier(s) manquant(s) : $($missing -join ', ') — profil ignoré."
        $skipped += $current.Name
        continue
    }

    Write-Step '1' 'Quitter l''application « L-Connect 3.exe »'
    Stop-AppGracefully

    Write-Step '2' 'Forcer à quitter l''application « L-Connect 3.exe »'
    Stop-AppForcefully

    Write-Step '3' 'Stopper le service « L-Connect-Service.exe »'
    Stop-LConnectService -Name $ServiceName -ProcessName $ServiceProcessName

    Write-Step '4' 'Stopper le service « L-Connect-Service-Watcher.exe »'
    Stop-LConnectService -Name $WatcherServiceName -ProcessName $WatcherProcessName
    Assert-ServicesStopped

    Write-Step '5' "Supprimer de force « profile » et « device » de $InstallDataDir"
    foreach ($dir in $PayloadDirs) {
        Remove-DirectoryWithRetry -Path (Join-Path $InstallDataDir $dir)
    }

    Write-Step '6' 'Lire « profile » et « device » du dossier profile-*'
    foreach ($dir in $PayloadDirs) {
        $from  = Join-Path $current.FullName $dir
        $count = @(Get-ChildItem -LiteralPath $from -Recurse -File).Count
        Write-Detail "$dir : $count fichier(s) — $from"
    }

    Write-Step '7' 'Dossier choisi'
    Write-Host "       $($current.FullName)" -ForegroundColor White

    Write-Step '8' "Coller vers $InstallDataDir"
    foreach ($dir in $PayloadDirs) {
        $from = Join-Path $current.FullName $dir
        Copy-Item -LiteralPath $from -Destination $InstallDataDir -Recurse -Force
        $count = @(Get-ChildItem -LiteralPath (Join-Path $InstallDataDir $dir) -Recurse -File).Count
        Write-Ok "$dir : $count fichier(s) collé(s)."
    }

    Write-Step '9' 'Relancer l''application « L-Connect 3.exe »'
    Start-App

    Write-Step '10' 'Relancer le service « L-Connect-Service.exe »'
    Start-LConnectService -Name $ServiceName

    Write-Step '11' 'Relancer le service « L-Connect-Service-Watcher.exe »'
    Start-LConnectService -Name $WatcherServiceName

    Write-Step '12' 'Attente du GO pour l''extraction *.zip'

    # Cadre à largeur fixe : le nom du profil varie, les lignes sont donc
    # complétées à la main plutôt que par un littéral figé.
    $width = 76
    $lines = @(
        "À toi : exporte « $($current.Name) » au format *.zip"
        'depuis L-Connect 3 (LightingFanSpeed + LCDAssets).'
        ''
        'Entrée = terminé, on archive et on passe au suivant'
        "S      = passer ce profil sans l'archiver"
        'Q      = arrêter ici'
    )

    Write-Host ''
    Write-Host ("  ┌{0}┐" -f ('─' * $width)) -ForegroundColor Magenta
    foreach ($line in $lines) {
        $body = if ($line.Length -gt $width - 4) { $line.Substring(0, $width - 4) } else { $line }
        Write-Host ("  │  {0}  │" -f $body.PadRight($width - 4)) -ForegroundColor Magenta
    }
    Write-Host ("  └{0}┘" -f ('─' * $width)) -ForegroundColor Magenta

    $go = Read-Host '  GO'

    if ($go -match '^q') {
        Write-Host '  Interruption demandée.' -ForegroundColor Yellow
        break
    }
    if ($go -match '^s') {
        Write-Host "  « $($current.Name) » laissé en place." -ForegroundColor Yellow
        $skipped += $current.Name
        continue
    }

    Write-Step '13' "Déplacer le dossier choisi vers $ArchiveDir"
    $destination = Join-Path $ArchiveDir $current.Name
    if (Test-Path -LiteralPath $destination) {
        # Écraser détruirait un archivage antérieur ; on suffixe plutôt.
        $stamp = (Get-Item $current.FullName).LastWriteTime.ToString('yyyyMMdd-HHmmss')
        $destination = "$destination`_$stamp"
        Write-Detail "Destination déjà prise — archivage sous $(Split-Path -Leaf $destination)."
    }

    Move-Item -LiteralPath $current.FullName -Destination $destination
    Write-Ok "Déplacé vers $destination"

    $done += $current.Name
}

# ── Bilan ─────────────────────────────────────────────────────────────────────

Write-Banner 'Bilan'
Write-Host "  Convertis et archivés : $($done.Count)" -ForegroundColor Green
$done | ForEach-Object { Write-Host "    · $_" -ForegroundColor Green }

if ($skipped.Count -gt 0) {
    Write-Host "  Ignorés               : $($skipped.Count)" -ForegroundColor Yellow
    $skipped | ForEach-Object { Write-Host "    · $_" -ForegroundColor Yellow }
}

Write-Host "  Restant dans la source : $(@(Get-PendingProfiles).Count)"
Write-Host ''
