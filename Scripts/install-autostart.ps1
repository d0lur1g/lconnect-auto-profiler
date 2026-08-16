<#
.SYNOPSIS
    Installe LConnect AutoProfiler en démarrage automatique à l'ouverture de session.

.DESCRIPTION
    Publie l'agent dans <InstallDir>\bin, place les données dans <InstallDir>\data, et
    enregistre une tâche planifiée déclenchée à l'ouverture de session. Cette séparation
    n'est pas cosmétique : l'agent cherche data/ à côté du dossier de son exécutable.

    Pourquoi une tâche planifiée et pas un service Windows :
    l'agent détecte l'application au premier plan via GetForegroundWindow(). Un service
    tourne en session 0, isolée du bureau interactif, où cette API ne renvoie jamais
    rien — l'agent appliquerait le profil par défaut en boucle, sans erreur visible.
    La tâche doit donc s'exécuter dans la session de l'utilisateur connecté.

    Aucun droit administrateur n'est requis : l'agent se contente d'appels HTTP vers
    127.0.0.1 et de lectures de fichiers.

.PARAMETER InstallDir
    Dossier d'installation. Défaut : C:\ProgramData\LConnectAutoProfiler

    Volontairement hors de %LOCALAPPDATA% : sur un poste soumis à une politique de
    sécurité d'entreprise, un exécutable placé dans le profil utilisateur peut se voir
    refuser le démarrage lorsqu'il est lancé par le Planificateur de tâches — la tâche
    échoue alors en 0x80070002, « fichier introuvable », alors que le même binaire se
    lance sans problème depuis un terminal. Constaté sur ce poste.

.PARAMETER TaskName
    Nom de la tâche planifiée. Défaut : LConnectAutoProfiler

.PARAMETER SkipBuild
    Réutilise une publication existante au lieu de relancer dotnet publish.

.EXAMPLE
    .\Scripts\install-autostart.ps1
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:ProgramData 'LConnectAutoProfiler'),
    [string] $TaskName   = 'LConnectAutoProfiler',
    [switch] $SkipBuild
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$hostProj = Join-Path $repoRoot 'LConnect.AutoProfiler.Host'
$binDir   = Join-Path $InstallDir 'bin'
$dataDir  = Join-Path $InstallDir 'data'
$logFile  = Join-Path $InstallDir 'agent.log'
$exe      = Join-Path $binDir 'LConnect.AutoProfiler.Host.exe'

Write-Host "Dépôt       : $repoRoot"
Write-Host "Installation: $InstallDir"

# ── 1. Arrêt de l'instance en place ───────────────────────────────────────────
Write-Host "`n[1/4] Arrêt de l'instance éventuellement en cours…"

if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
}
Get-Process -Name 'LConnect.AutoProfiler.Host' -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

# ── 2. Publication directement dans le dossier d'installation ─────────────────
# L'agent cherche data/ à côté du dossier de son exécutable : on publie donc dans
# <install>/bin et on place les données dans <install>/data. Publier directement à
# destination évite toute copie intermédiaire — et les pertes de fichiers qui vont avec.
if (-not $SkipBuild) {
    Write-Host "`n[2/4] Publication (self-contained win-x64) vers $binDir…"
    dotnet publish $hostProj -c Release -r win-x64 --self-contained true -o $binDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish a échoué (code $LASTEXITCODE)." }
} else {
    Write-Host "`n[2/4] Publication ignorée (-SkipBuild)."
}

if (-not (Test-Path $exe)) { throw "Exécutable introuvable après publication : $exe" }

# Le projet publie en fichier unique auto-extractible : le runtime .NET est embarqué
# dans l'exécutable, qui pèse donc plusieurs dizaines de Mo. Un exe léger signalerait
# une publication framework-dependent, inexploitable sans .NET installé.
$exeSizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
if ($exeSizeMb -lt 20) {
    throw "Exécutable suspect ($exeSizeMb Mo) : la publication self-contained a échoué."
}
Write-Host "  Exécutable autonome : $exeSizeMb Mo."

# Le dossier de données est remplacé, pas complété : une simple copie par-dessus
# laisserait vivre les profils retirés du dépôt, et l'agent continuerait de les servir.
Remove-Item $dataDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
Copy-Item (Join-Path $repoRoot 'data\*') $dataDir -Recurse -Force

if (-not (Test-Path (Join-Path $dataDir 'rules\rules.json'))) {
    throw "rules.json manquant dans $dataDir"
}

Write-Host "  Exécutable : $exe"
Write-Host "  Données    : $dataDir"

# ── 3. Tâche planifiée ────────────────────────────────────────────────────────
Write-Host "`n[3/4] Enregistrement de la tâche « $TaskName »…"

# La tâche lance l'exécutable directement. Une version antérieure passait par
# powershell.exe pour masquer la console et rediriger la sortie ; le Planificateur
# n'a jamais réussi à en analyser les guillemets — la même ligne fonctionnant
# pourtant depuis un terminal. L'agent n'a de toute façon aucune console à masquer :
# il est compilé en WinExe. --background ne fait plus que rediriger sa sortie.
# Aucun guillemet : le Planificateur les analyse mal et échoue alors en 0x80070002,
# « fichier introuvable », en désignant l'exécutable qui existe pourtant. Le chemin du
# journal est déduit par l'agent (agent.log à la racine de l'installation).
$arguments = "--background --Logging:LogLevel:LConnect.AutoProfiler=Information"

$action = New-ScheduledTaskAction -Execute $exe -Argument $arguments -WorkingDirectory $binDir
# Deux déclencheurs : l'ouverture de session, et une répétition de sécurité toutes les
# dix minutes. Combinée à MultipleInstancesPolicy = IgnoreNew, cette seconde source ne
# crée jamais de doublon — elle se contente de relancer l'agent s'il n'est plus là.
# Sans elle, une terminaison inopinée le laisserait absent jusqu'à la session suivante.
$logonTrigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME

$heartbeat = New-ScheduledTaskTrigger -Once -At (Get-Date).Date `
    -RepetitionInterval (New-TimeSpan -Minutes 10)
$heartbeat.Repetition.Duration = ''   # indéfiniment

$trigger = @($logonTrigger, $heartbeat)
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
Remove-Item $logFile -Force -ErrorAction SilentlyContinue
Start-ScheduledTask -TaskName $TaskName

$running = $null
foreach ($attempt in 1..10) {
    Start-Sleep -Seconds 1
    $running = Get-Process -Name 'LConnect.AutoProfiler.Host' -ErrorAction SilentlyContinue
    if ($running) { break }
}

if ($running) {
    Write-Host "`nAgent démarré (PID $($running.Id))." -ForegroundColor Green
    Start-Sleep -Seconds 3
    if (Test-Path $logFile) {
        Write-Host "`nPremières lignes du journal :"
        Get-Content $logFile -Tail 12 | ForEach-Object { "  $_" }
    }
} else {
    $result = (Get-ScheduledTaskInfo -TaskName $TaskName).LastTaskResult
    Write-Warning "L'agent n'a pas démarré (code de retour de la tâche : 0x$('{0:X8}' -f $result))."

    if ($result -eq 0x80070002) {
        Write-Host @"

  Le Planificateur signale « fichier introuvable » alors que l'exécutable existe :
  c'est le symptôme d'une politique de sécurité interdisant le démarrage depuis
  $InstallDir lorsque l'initiative vient d'un service.

  Réinstalle ailleurs, par exemple :
      .\Scripts\install-autostart.ps1 -InstallDir 'D:\Apps\LConnectAutoProfiler'
"@
    } elseif (Test-Path $logFile) {
        Get-Content $logFile -Tail 20
    } else {
        Write-Host "Aucun journal produit : l'agent n'a pas atteint son point d'entrée."
    }
}

Write-Host @"

Terminé.

  Journal      : $logFile
  Suivi        : Get-Content '$logFile' -Wait -Tail 20
  Désinstaller : .\Scripts\uninstall-autostart.ps1

Les règles et profils utilisés sont ceux de $InstallDir\data — pas ceux du dépôt.
Ils sont rechargés à chaud : inutile de redémarrer l'agent après une modification.
"@
