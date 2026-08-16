<#
.SYNOPSIS
    Installe LConnect AutoProfiler en démarrage automatique à l'ouverture de session.

.DESCRIPTION
    Publie l'agent, le copie dans %LOCALAPPDATA%\LConnectAutoProfiler, et enregistre
    une tâche planifiée déclenchée à l'ouverture de session.

    Pourquoi une tâche planifiée et pas un service Windows :
    l'agent détecte l'application au premier plan via GetForegroundWindow(). Un service
    tourne en session 0, isolée du bureau interactif, où cette API ne renvoie jamais
    rien — l'agent appliquerait le profil par défaut en boucle, sans erreur visible.
    La tâche doit donc s'exécuter dans la session de l'utilisateur connecté.

    Aucun droit administrateur n'est requis : l'agent se contente d'appels HTTP vers
    127.0.0.1 et de lectures de fichiers.

.PARAMETER InstallDir
    Dossier d'installation. Défaut : %LOCALAPPDATA%\LConnectAutoProfiler

.PARAMETER TaskName
    Nom de la tâche planifiée. Défaut : LConnectAutoProfiler

.PARAMETER SkipBuild
    Réutilise une publication existante au lieu de relancer dotnet publish.

.EXAMPLE
    .\Scripts\install-autostart.ps1
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'LConnectAutoProfiler'),
    [string] $TaskName   = 'LConnectAutoProfiler',
    [switch] $SkipBuild
)

$ErrorActionPreference = 'Stop'

$repoRoot  = Split-Path -Parent $PSScriptRoot
$hostProj  = Join-Path $repoRoot 'LConnect.AutoProfiler.Host'
$publishDir = Join-Path $repoRoot 'publish'
$logFile   = Join-Path $InstallDir 'agent.log'

Write-Host "Dépôt      : $repoRoot"
Write-Host "Installation: $InstallDir"

# ── 1. Publication ────────────────────────────────────────────────────────────
if (-not $SkipBuild) {
    Write-Host "`n[1/4] Publication (self-contained win-x64)…"
    dotnet publish $hostProj -c Release -r win-x64 --self-contained true -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish a échoué (code $LASTEXITCODE)." }
} else {
    Write-Host "`n[1/4] Publication ignorée (-SkipBuild)."
}

$exeSource = Join-Path $publishDir 'LConnect.AutoProfiler.Host.exe'
if (-not (Test-Path $exeSource)) { throw "Exécutable introuvable : $exeSource" }

# ── 2. Copie ──────────────────────────────────────────────────────────────────
Write-Host "`n[2/4] Copie vers $InstallDir…"

# La tâche peut déjà tourner : on l'arrête avant d'écraser les fichiers.
if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
}
Get-Process -Name 'LConnect.AutoProfiler.Host' -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item "$publishDir\*" $InstallDir -Recurse -Force

# L'agent résout data/ en remontant d'un cran depuis son dossier : on reproduit
# la même disposition qu'en dépôt (<racine>/data, exécutable dans <racine>/bin).
$binDir = Join-Path $InstallDir 'bin'
New-Item -ItemType Directory -Force -Path $binDir | Out-Null
Move-Item "$InstallDir\*" $binDir -Force -Exclude 'bin', 'data', 'agent.log' -ErrorAction SilentlyContinue
Copy-Item (Join-Path $repoRoot 'data') $InstallDir -Recurse -Force

$exe = Join-Path $binDir 'LConnect.AutoProfiler.Host.exe'
Write-Host "  Exécutable : $exe"
Write-Host "  Données    : $(Join-Path $InstallDir 'data')"

# ── 3. Tâche planifiée ────────────────────────────────────────────────────────
Write-Host "`n[3/4] Enregistrement de la tâche « $TaskName »…"

# PowerShell sert de lanceur pour deux raisons : masquer la fenêtre console de
# l'agent, et rediriger sa sortie vers un fichier — sans console, ce serait la
# seule trace disponible.
$command  = "& '$exe' --Logging:LogLevel:LConnect.AutoProfiler=Information *>> '$logFile'"
$action   = New-ScheduledTaskAction -Execute 'powershell.exe' `
    -Argument "-NoProfile -NonInteractive -WindowStyle Hidden -Command `"$command`"" `
    -WorkingDirectory $binDir
$trigger  = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" `
    -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) `
    -StartWhenAvailable

Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger `
    -Principal $principal -Settings $settings -Force | Out-Null

# ── 4. Démarrage ──────────────────────────────────────────────────────────────
Write-Host "`n[4/4] Démarrage…"
Start-ScheduledTask -TaskName $TaskName
Start-Sleep -Seconds 3

$running = Get-Process -Name 'LConnect.AutoProfiler.Host' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "`nAgent démarré (PID $($running.Id))." -ForegroundColor Green
} else {
    Write-Warning "L'agent ne semble pas avoir démarré. Consulte $logFile"
}

Write-Host @"

Terminé.

  Journal      : $logFile
  Suivi        : Get-Content '$logFile' -Wait -Tail 20
  Désinstaller : .\Scripts\uninstall-autostart.ps1

Les règles et profils utilisés sont ceux de $InstallDir\data — pas ceux du dépôt.
Ils sont rechargés à chaud : inutile de redémarrer l'agent après une modification.
"@
