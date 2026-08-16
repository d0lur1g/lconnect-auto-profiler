# lconnect-auto-profiler

> Daemon Windows qui applique automatiquement un profil Lian Li L-Connect — éclairage,
> ventilation **et contenu de l'écran GA II LCD** — en fonction de l'application au
> premier plan.

Le daemon ne parle pas au matériel : il pilote le service Windows `LConnectService`
installé par L-Connect 3, via son API HTTP locale (`http://127.0.0.1:11021/`).
Ce service tourne et répond même quand l'interface graphique L-Connect 3 est fermée.

Le détail du protocole, du format d'export et du rendu de l'écran est dans
[docs/lconnect-protocol.md](docs/lconnect-protocol.md).

## Architecture

```
LConnect.AutoProfiler.Core/           — Modèles POCO + Interfaces (0 dépendance externe)
LConnect.AutoProfiler.Application/    — Orchestrateur + RuleEngine (logique métier pure)
LConnect.AutoProfiler.Infrastructure/ — Win32, JSON, HTTP (implémentations techniques)
LConnect.AutoProfiler.Host/           — Point d'entrée, DI, configuration
tests/LConnect.AutoProfiler.Tests/    — xUnit
```

## Prérequis

- Windows 10/11
- [.NET 8 SDK](https://dotnet.microsoft.com/download)
- L-Connect 3 installé, service `LConnectService` démarré
- **L-Connect 3 (l'interface graphique) fermée** — voir « Coexistence » plus bas

## Configuration

`LConnect.AutoProfiler.Host/appsettings.json` :

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.Hosting.Lifetime": "Information",
      "LConnect.AutoProfiler": "Debug"
    }
  },
  "LConnectApi": { "BaseUrl": "http://127.0.0.1:11021/" },
  "ProfileParser": { "ProfilesDirectory": "data/profiles" },
  "ProfileRules": { "RulesFile": "data/rules/rules.json" }
}
```

`LConnectApi` accepte aussi `ControllerListTtlSeconds` (30 par défaut) : durée de mise en
cache de la liste des contrôleurs.

Le port doit correspondre à `ServicePort` dans
`C:\ProgramData\Lian-Li\L-Connect 3\settings\common` (fichier JSON compressé en gzip ;
11021 par défaut).

Les chemins `data/…` sont relatifs et résolus à l'exécution : l'agent essaie
successivement le dossier parent de la racine de contenu, puis celle-ci, puis le parent du
dossier de l'exécutable, puis ce dossier. C'est ce qui permet à `bin/` et `data/` de vivre
côte à côte après installation (`DataPathResolver`).

### Règles process → profil

`data/rules/rules.json` :

```json
{
  "default": "profile-cyberpunk-yellow",
  "mappings": {
    "code": "profile-girl-boy",
    "notepad": "profile-cyberpunk-pink"
  }
}
```

Clés : nom du processus **sans `.exe`, casse ignorée**, triées par ordre alphabétique.
Toute application non listée reçoit `default`. Les profils cités mais absents de
`data/profiles/` sont signalés une seule fois au démarrage, pas à chaque changement de
fenêtre.

La section `_pending` conserve les mappings dont le profil n'a pas encore été exporté ;
elle est ignorée par l'agent.

`data/profiles/` et `rules.json` sont rechargés à chaud : inutile de redémarrer l'agent
après une modification.

## Ce qui est appliqué

| Ordre | Type HTTP | Appareil | Contenu |
| --- | --- | --- | --- |
| 1 | `MergeOrder` | SL-Infinity | ordre de fusion des zones |
| 2 | `LightingSetting` | SL-Infinity | 8 ports (Inner/Outer × 4 groupes) |
| 2 | `ScreenLEDLighting` | GA II LCD | anneau RGB de la pompe |
| 3 | `SetFanSpeed` | SL-Infinity | 4 groupes de ventilateurs (courbe RPM) |
| 3 | `PumpSpeed` / `FanSpeed` | GA II LCD | pompe (RPM) et ventilateurs radiateur (%) |
| 4 | `ScreenRotation` → `ScreenBrightness` → `ScreenConfigJson` | GA II LCD | contenu affiché |

L'ordre de fusion passe en premier : il fixe la topologie des ports, donc le nombre de LED
que les commandes suivantes adressent. L'écran passe en dernier : `ScreenConfigJson`
déclenche le rechargement de la page rendue.

Le chemin HID d'un appareil change dès qu'on le rebranche sur un autre port USB. L'agent ne
se fie donc jamais à celui stocké dans un profil : il le résout à chaud auprès du service
(`action=SyncControllerList`) et resynchronise en cas d'échec. Voir
[le protocole, §2](docs/lconnect-protocol.md#2-actions-de-découverte).

## Démarrage en développement

```powershell
cd LConnect.AutoProfiler.Host
dotnet run
```

## Installation en démarrage automatique

```powershell
.\Scripts\install-autostart.ps1
```

Le script publie l'agent dans `C:\ProgramData\LConnectAutoProfiler\bin`, place les données
dans `…\data`, et enregistre une tâche planifiée déclenchée à l'ouverture de session, avec
une répétition de sécurité toutes les dix minutes. Aucun droit administrateur n'est requis.
Pour retirer l'ensemble :

```powershell
.\Scripts\uninstall-autostart.ps1
```

**Aucune fenêtre n'apparaît à l'ouverture de session** : l'agent est compilé en application
Windows (`WinExe`), donc aucune console ne lui est allouée — ni au démarrage, ni en
arrière-plan. La tâche le lance avec `--background`, qui redirige sa sortie vers `agent.log`,
à la racine de l'installation ; `--log-file=<chemin>` permet de l'écrire ailleurs.

Sans `--background`, l'agent se raccroche au terminal appelant : `dotnet run` affiche donc
ses journaux comme avant.

```powershell
Get-Content "C:\ProgramData\LConnectAutoProfiler\agent.log" -Wait -Tail 20
```

> [!NOTE]
> L'installation évite délibérément `%LOCALAPPDATA%`. Sur un poste soumis à une
> politique de sécurité d'entreprise, un exécutable placé dans le profil utilisateur
> peut se voir refuser le démarrage **lorsque l'initiative vient d'un service** : la
> tâche échoue en `0x80070002` (« fichier introuvable ») alors que le même binaire se
> lance sans problème depuis un terminal. Si `C:\ProgramData` posait le même problème,
> installer ailleurs : `.\Scripts\install-autostart.ps1 -InstallDir 'D:\Apps\LConnectAutoProfiler'`.

> [!IMPORTANT]
> **Ne pas installer l'agent comme service Windows** (`sc create`, `New-Service`).
> Un service s'exécute en session 0, isolée du bureau interactif, où
> `GetForegroundWindow()` ne renvoie jamais rien. L'agent appliquerait alors le
> profil par défaut en permanence, sans la moindre erreur dans les journaux.
> La détection de l'application active impose une exécution dans la session de
> l'utilisateur connecté, donc une tâche planifiée « à l'ouverture de session ».

Les règles et profils utilisés après installation sont ceux de
`C:\ProgramData\LConnectAutoProfiler\data`, pas ceux du dépôt. Ils restent rechargés à
chaud, mais le script *remplace* ce dossier : un profil retiré du dépôt disparaît de
l'installation à la réinstallation suivante.

## Tests

```powershell
dotnet test -c Release
```

Les charges utiles attendues sont celles capturées au Wireshark sur le logiciel officiel.
Un test rouge signifie que l'agent ne parle plus le même protocole que L-Connect 3 — voir
[les sources du protocole](docs/lconnect-protocol.md#sources).

## Ajouter un nouveau profil

1. Régler l'ambiance voulue dans L-Connect 3, puis exporter **les deux archives** :
   *Profile → Export* → `Lighting & Fan Speed` et `LCD Assets`.
2. Importer :
   ```powershell
   .\Scripts\import-profile.ps1 `
       -LightingZip 'E:\…\matrix - L-Connect_LightingFanSpeed_20260816.zip' `
       -AssetsZip   'E:\…\matrix - L-Connect_LCDAssets_20260816.zip' `
       -Name profile-matrix
   ```
   Le script décode l'archive vers `data/profiles/profile-matrix.json` et déplie les
   médias dans `C:\ProgramData\Lian-Li\L-Connect 3\uploaded\`. Sans l'archive de médias,
   un thème d'écran de type `Image` n'affichera que sa couleur de fond.
3. Ajouter la règle dans `data/rules/rules.json` :
   ```json
   "monjeu": "profile-matrix"
   ```
4. `rules.json` et les profils sont rechargés à chaud. En revanche, après installation,
   l'agent lit `C:\ProgramData\LConnectAutoProfiler\data` : relancer
   `.\Scripts\install-autostart.ps1` pour y propager le dépôt.

Un profil est un export L-Connect décodé ; le format est décrit dans
[le protocole, §7](docs/lconnect-protocol.md#7-format-dun-profil-exporté).

### Convertir un profil produit par une version antérieure

L-Connect 3 ne sait pas relire une archive exportée par une version antérieure. La seule
voie est de réinjecter le profil dans le stockage natif du logiciel puis de le réexporter
depuis l'interface, qui écrit alors au format courant. `Scripts/migrate-profiles.ps1`
automatise les treize étapes de ce cycle — arrêt de l'interface et des deux services,
remplacement des dossiers `profile` et `device`, redémarrage, puis attente de l'export
manuel avant de passer au profil suivant.

```powershell
.\Scripts\migrate-profiles.ps1 -ProfileName profile-hell
```

> [!CAUTION]
> Le script **supprime** `profile` et `device` de `C:\ProgramData\Lian-Li\L-Connect 3`
> à chaque itération et demande des droits administrateur. Exporte tes profils avant de
> le lancer sur l'ensemble d'un dossier.

## Coexistence avec L-Connect 3

L'interface graphique réécrit les mêmes réglages sur ses propres minuteries et reprend
la main sur le flux vidéo de l'écran. Laisse-la fermée : seul le service
`LConnectService` doit tourner.

## Dépannage

**Le profil par défaut est appliqué quelle que soit l'application.**
L'agent ne voit pas la fenêtre active. Vérifier qu'il tourne bien dans la session
utilisateur (tâche planifiée « à l'ouverture de session ») et non comme service
Windows — voir l'encadré de la section installation.

**Rien ne se passe, aucune erreur.**
Vérifier que le service répond :

```powershell
Invoke-WebRequest "http://127.0.0.1:11021/?action=Ping" -Method POST -UseBasicParsing
```

Attention : le service renvoie **HTTP 200 même pour une charge utile qu'il n'exploite
pas**. Un `✓` dans les logs de l'agent prouve que la requête a été acceptée, pas que le
réglage a été pris en compte. Pour savoir ce qui a réellement été enregistré, relire l'état
persisté par le service — [protocole, §6](docs/lconnect-protocol.md#6-vérifier-ce-qui-a-réellement-été-appliqué).

**Les ventilateurs ne bougent pas.**
Si `IsMotherboardRPMSync` vaut `true` dans
`C:\ProgramData\Lian-Li\L-Connect 3\settings\L-Connect-Service`, le service ignore
toutes les courbes logicielles au profit de la carte mère.

**L'écran reste noir sur un thème `Image`.**
Le média référencé a disparu de `C:\ProgramData\Lian-Li\L-Connect 3\uploaded\wmsq\`.
L'agent l'avertit au parsing ; réimporter le profil avec son archive `LCDAssets`.

**Journaux du service L-Connect** :
`C:\ProgramData\Lian-Li\L-Connect 3\logs\L-Connect-Service-<date>.log`
(le démarrage du flux écran y apparaît sous `[GA II LCD] Screen stream starting`).

## Licence

[MIT](LICENSE).
