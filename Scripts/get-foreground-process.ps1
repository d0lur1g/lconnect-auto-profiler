<#
.SYNOPSIS
    Affiche le nom du processus de la fenêtre active, tel que rules.json l'attend.

.DESCRIPTION
    Les clés de data/rules/rules.json sont comparées au résultat de
    Process.ProcessName.ToLowerInvariant() pour la fenêtre au premier plan
    (cf. Win32WindowMonitor.ResolveProcessName). Ce n'est ni le titre de la fenêtre,
    ni le nom du fichier .exe : « L-Connect 3.exe » donne « l-connect 3 », espace
    compris, et un lanceur peut céder le focus à un autre exécutable que celui qu'on
    a cliqué.

    Le script laisse le temps de basculer vers l'application visée, puis affiche la
    clé à recopier.

.PARAMETER Delay
    Secondes avant la mesure. 5 par défaut — le temps d'un Alt+Tab.

.PARAMETER Watch
    Affiche en continu chaque changement de fenêtre active, jusqu'à Ctrl+C. Pratique
    pour repérer quel processus détient réellement le focus dans un jeu ou un lanceur.

.EXAMPLE
    .\Scripts\get-foreground-process.ps1
    # puis basculer vers l'application dans les 5 secondes

.EXAMPLE
    .\Scripts\get-foreground-process.ps1 -Watch
#>
[CmdletBinding()]
param(
    [int]    $Delay = 5,
    [switch] $Watch
)

$ErrorActionPreference = 'Stop'

if (-not ('LConnectFg.Win32' -as [type])) {
    Add-Type -Namespace LConnectFg -Name Win32 -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern System.IntPtr GetForegroundWindow();

[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern uint GetWindowThreadProcessId(System.IntPtr hWnd, out uint pid);
'@
}

function Get-ForegroundProcessName {
    $hWnd = [LConnectFg.Win32]::GetForegroundWindow()
    if ($hWnd -eq [IntPtr]::Zero) { return '' }

    $pid_ = 0
    [void][LConnectFg.Win32]::GetWindowThreadProcessId($hWnd, [ref] $pid_)

    try { (Get-Process -Id $pid_ -ErrorAction Stop).ProcessName.ToLowerInvariant() }
    catch { '' }
}

if ($Watch) {
    Write-Host 'Changements de fenêtre active — Ctrl+C pour arrêter.' -ForegroundColor Cyan
    $last = ''
    while ($true) {
        $current = Get-ForegroundProcessName
        if ($current -and $current -ne $last) {
            $last = $current
            '{0:HH:mm:ss}  "{1}"' -f (Get-Date), $current
        }
        Start-Sleep -Milliseconds 200
    }
}

Write-Host "Bascule vers l'application dans $Delay secondes…" -ForegroundColor Cyan
Start-Sleep -Seconds $Delay

$name = Get-ForegroundProcessName
if (-not $name) {
    Write-Warning "Aucune fenêtre active détectée. Relancer en basculant bien vers l'application."
    exit 1
}

Write-Host ''
Write-Host "Clé rules.json : " -NoNewline
Write-Host "`"$name`"" -ForegroundColor Green
Write-Host ''
Write-Host "    `"$name`": `"profile-<nom>`"," -ForegroundColor DarkGray
