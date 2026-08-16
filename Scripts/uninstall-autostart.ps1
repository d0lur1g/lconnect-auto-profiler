<#
.SYNOPSIS
    Retire le démarrage automatique de LConnect AutoProfiler.

.PARAMETER KeepFiles
    Conserve le dossier d'installation (données, journal) et ne supprime que la tâche.

.EXAMPLE
    .\Scripts\uninstall-autostart.ps1
    .\Scripts\uninstall-autostart.ps1 -KeepFiles
#>
[CmdletBinding()]
param(
    # Doit rester aligné sur le défaut d'install-autostart.ps1, sinon la désinstallation
    # retire la tâche et laisse binaires, données et journal sur le disque — sans le dire,
    # puisque le Test-Path échoue silencieusement.
    [string] $InstallDir = (Join-Path $env:ProgramData 'LConnectAutoProfiler'),
    [string] $TaskName   = 'LConnectAutoProfiler',
    [switch] $KeepFiles
)

$ErrorActionPreference = 'Stop'

if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask       -TaskName $TaskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
    Write-Host "Tâche « $TaskName » supprimée."
} else {
    Write-Host "Aucune tâche « $TaskName » enregistrée."
}

Get-Process -Name 'LConnect.AutoProfiler.Host' -ErrorAction SilentlyContinue |
    ForEach-Object {
        Stop-Process -Id $_.Id -Force
        Write-Host "Processus arrêté (PID $($_.Id))."
    }

if ($KeepFiles) {
    Write-Host "Fichiers conservés dans $InstallDir."
} elseif (Test-Path $InstallDir) {
    Remove-Item $InstallDir -Recurse -Force
    Write-Host "Dossier $InstallDir supprimé."
}

Write-Host @"

Le matériel garde le dernier profil appliqué : le service L-Connect le repersiste
et le rejoue au démarrage. Pour revenir à un autre réglage, rouvre L-Connect 3.
"@
