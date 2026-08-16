# lconnect-auto-profiler

> Daemon Windows qui applique automatiquement un profil Lian Li L-Connect — éclairage,
> ventilation **et contenu de l'écran GA II LCD** — en fonction de l'application au
> premier plan.

Le daemon ne parle pas au matériel : il pilote le service Windows `LConnectService`
installé par L-Connect 3, via son API HTTP locale (`http://127.0.0.1:11021/`).
Ce service tourne et répond même quand l'interface graphique L-Connect 3 est fermée.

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
  "LConnectApi": {
    "BaseUrl": "http://127.0.0.1:11021/",
    "ControllerListTtlSeconds": 30
  },
  "ProfileParser": { "ProfilesDirectory": "data/profiles" },
  "ProfileRules":  { "RulesFile": "data/rules/rules.json" }
}
```

Le port doit correspondre à `ServicePort` dans
`C:\ProgramData\Lian-Li\L-Connect 3\settings\common` (fichier JSON compressé en gzip ;
11021 par défaut).

### Règles process → profil

`data/rules/rules.json` :

```json
{
  "default": "profile-cyberpunk-yellow",
  "mappings": {
    "code":     "profile-cyberpunk-yellow",
    "notepad":  "profile-cyberpunk-pink"
  }
}
```

Clés : nom du processus **sans `.exe`, casse ignorée**. Toute application non listée
reçoit `default`. Les profils cités mais absents de `data/profiles/` sont signalés
une seule fois au démarrage, pas à chaque changement de fenêtre.

La section `_pending` du fichier livré conserve les mappings dont le profil n'a pas
encore été exporté ; elle est ignorée par l'agent.

`data/profiles/` et `rules.json` sont rechargés à chaud : inutile de redémarrer
l'agent après une modification.

## Ce qui est appliqué

Dans cet ordre, à chaque changement de profil :

| Ordre | Type HTTP | Appareil | Contenu |
| --- | --- | --- | --- |
| 1 | `LightingSetting` | SL-Infinity | 8 ports (Inner/Outer × 4 groupes) |
| 1 | `ScreenLEDLighting` | GA II LCD | anneau RGB de la pompe |
| 2 | `MergeOrder` | SL-Infinity | ordre de fusion des zones |
| 3 | `SetFanSpeed` | SL-Infinity | 4 groupes de ventilateurs (courbe RPM) |
| 3 | `PumpSpeed` / `FanSpeed` | GA II LCD | pompe (RPM) et ventilateurs radiateur (%) |
| 4 | `ScreenRotation` → `ScreenBrightness` → `ScreenConfigJson` | GA II LCD | contenu affiché |

L'écran passe en dernier : `ScreenConfigJson` déclenche le rechargement de la page rendue.

### Comment l'écran GA II est piloté

Le service ne reçoit **pas** d'image. Il rend `ScreenConfigJson` dans un navigateur
CefSharp hors écran en 480×480, capture le résultat à 24 fps, l'encode en H.264 via
FFmpeg et l'envoie à l'écran par trames HID. Changer de thème revient donc simplement
à poster un nouveau JSON :

```json
{"Style":"Full","Screens":[{"Theme":{"Type":"Effect","Effect":"Atmosphere"}}]}
```

- `Style` : `Full`, `Diagonal`, `Corner`, `Horizontal`, `Bottom`, `Vertical`
- `Theme.Type` : `Effect`, `Image`, `Color`, `None`, `CPU`, `GPU`, `RAM`, `PUMP`
- `Effect` : `Atmosphere`, `Blossom`, `Fireworks`, `FlyInWording`, `Kaleidoscope`,
  `Mandala`, `MeteorShower`, `PlanetCity`, `Radio`, `Rain3D`, `RainbowShoot`, `Robot`,
  `Snow`, `Snow3d`, `SnowWording`, `Steampunk`, `Swirl`, `TimeTunnel`, `TransformSpot`,
  `TwistHole`, `WatchClock`

Un thème `Image` référence un fichier déjà importé dans L-Connect 3
(`C:\ProgramData\Lian-Li\L-Connect 3\uploaded\wmsq\`), via une URL `file:///…`.
L'agent avertit si le fichier a disparu — sinon l'écran resterait noir sans explication.

Les gabarits de référence de chaque thème se trouvent dans
`C:\Program Files\Lian-Li\L-Connect 3\Assets\ga2v\js\app.*.js` ; le point d'entrée
JavaScript est `Assets\ga2v\main.html`.

## Résolution des appareils

Le chemin HID d'un appareil contient un identifiant d'instance qui change dès qu'on le
branche sur un autre port USB. Celui figé dans un profil exporté finit donc par être
périmé, et les commandes partent dans le vide sans erreur visible.

L'agent ne s'y fie pas : au démarrage il appelle `action=SyncControllerList`, qui
renvoie les chemins **courants** indexés par type de contrôleur. Ce type est exactement
le `SubType` des blocs `Datas[]` du profil :

| ControllerTypeID | Appareil |
| --- | --- |
| `16789504` | SL-Infinity (VID `0x0CF2` / PID `0xA102`) |
| `16846849` | Galahad II LCD V2 (VID `0x0416` / PID `0x7395`) |

En cas d'échec d'envoi, la liste est resynchronisée et la commande retentée une fois.

## Démarrage en développement

```powershell
cd LConnect.AutoProfiler.Host
dotnet run
```

## Installation en démarrage automatique

```powershell
.\Scripts\install-autostart.ps1
```

Le script publie l'agent dans `C:\ProgramData\LConnectAutoProfiler` et enregistre une
tâche planifiée déclenchée à l'ouverture de session. Aucun droit administrateur n'est
requis. Pour retirer l'ensemble :

```powershell
.\Scripts\uninstall-autostart.ps1
```

La tâche lance l'agent avec `--background` : il masque sa propre fenêtre console et
redirige sa sortie vers `agent.log`, à la racine de l'installation.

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
`C:\ProgramData\LConnectAutoProfiler\data`, pas ceux du dépôt. Ils restent
rechargés à chaud.

## Tests

```powershell
dotnet test -c Release
```

Les charges utiles attendues sont celles capturées au Wireshark sur le logiciel
officiel (`_HTTP_REQUEST/http_*.txt` du dépôt `L-CONNECT`). Un test rouge signifie que
l'agent ne parle plus le même protocole que L-Connect 3.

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

### Format des profils

Un profil est un export L-Connect décodé : la racine porte `Version`, `CreatedAt`,
`Type` et `Datas[]`, chaque bloc étant identifié par `MainType`/`SubType` — ce dernier
valant exactement le `ControllerTypeID` du matériel visé.

Selon la version qui a produit l'export, `ScreenConfigJson` est stocké soit comme objet
(2.1.20) soit comme chaîne (2.1.23) ; les deux sont acceptés.

> [!WARNING]
> Ne pas confondre un export avec une copie du *device store*
> (`<profil>/device/<md5>/<md5>.0`). Ces copies sont l'état interne du service, pas une
> source de profil : l'agent ne les lit pas.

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
réglage a été pris en compte.

**Vérifier ce que le service a réellement enregistré.**
Chaque réglage est persisté dans un fichier gzip JSON sous
`C:\ProgramData\Lian-Li\L-Connect 3\device\<md5(devicePath)>\<md5(type)>.0`.
Pour l'écran :

```powershell
$f = "C:\ProgramData\Lian-Li\L-Connect 3\device\845c76a535968b0299f4cae698d38dd3\292815d7b151092bdf8efad7fc4df73e.0"
$in = [IO.File]::OpenRead($f)
$gz = [IO.Compression.GZipStream]::new($in, [IO.Compression.CompressionMode]::Decompress)
$ms = [IO.MemoryStream]::new(); $gz.CopyTo($ms); $gz.Dispose(); $in.Dispose()
[Text.Encoding]::UTF8.GetString($ms.ToArray())
```

**Les ventilateurs ne bougent pas.**
Si `IsMotherboardRPMSync` vaut `true` dans
`C:\ProgramData\Lian-Li\L-Connect 3\settings\L-Connect-Service`, le service ignore
toutes les courbes logicielles au profit de la carte mère.

**Journaux du service L-Connect** :
`C:\ProgramData\Lian-Li\L-Connect 3\logs\L-Connect-Service-<date>.log`
(le démarrage du flux écran y apparaît sous `[GA II LCD] Screen stream starting`).
