# Protocole L-Connect 3

Référence de l'API HTTP locale exposée par le service `LConnectService`, et du format
d'export dont l'agent tire ses profils. Ce document se consulte pendant qu'on code ; pour
installer ou utiliser l'agent, voir le [README](../README.md).

Tout ce qui suit a été établi sur **L-Connect 3 v2.1.23** (service) et vérifié contre les
[captures Wireshark](captures/) du logiciel officiel, contre la décompilation ILSpy de la
v2.1.20, et contre l'état que le service persiste sur disque après chaque commande.

**Toujours valide en v2.1.28** (vérifié le 2026-08-17) : ni l'API locale ni les charges
utiles n'ont bougé. Les versions 2.1.26 et 2.1.28 ajoutent des produits (SL/CL FLEX, P28 V2)
et corrigent l'affichage — dont trois bogues de persistance de l'éclairage **en mode
filaire** après redémarrage du service, qui touchaient l'effet `Runway`. À surveiller lors
d'une future montée de version : le format d'export, seul point historiquement instable
(la 2.1.26 corrige un échec d'import des profils issus de versions antérieures).

---

## 1. Point d'entrée

Le service écoute en loopback uniquement. Il répond **avec l'interface graphique fermée** :
c'est ce qui rend l'agent possible.

```
POST http://127.0.0.1:11021/?action=<Action>[&devicePath=<chemin>&type=<Type>]
Content-Type: application/json;charset=UTF-8
```

**POST exclusivement.** Un GET est refusé, quelle que soit l'action.

Le port n'est pas figé : il est lu dans `ServicePort` du fichier
`C:\ProgramData\Lian-Li\L-Connect 3\settings\common`, un JSON compressé en gzip.
11021 est la valeur usuelle.

### Encodage de `devicePath`

Le chemin HID subit **deux** transformations, dans cet ordre :

```
\\?\hid#vid_0cf2&pid_a102&mi_01#9&394dce72&0&0000#{4d1e55b2-…}
  → Base64(UTF-8)   XFw/XGhpZCN2aWRfMGNmMiZwaWRfYTEwMiZtaV8wMSM5…
  → UrlEncode       XFw%2FXGhpZCN2aWRfMGNmMiZwaWRfYTEwMiZtaV8wMSM5…
```

Implémentation : `LocalLConnectClient.SendAsync`.

---

## 2. Actions de découverte

| Action | Corps | Réponse |
| --- | --- | --- |
| `Ping` | vide | `OK` |
| `SyncControllerList` | vide | `{ "<devicePath>": <ControllerTypeID>, … }` |
| `GetControllerListTimestamp` | vide | ticks .NET du dernier changement |

`SyncControllerList` est la seule source fiable du chemin d'un appareil. Le chemin HID
contient un identifiant d'instance qui change dès qu'on rebranche l'appareil sur un autre
port USB ; celui figé dans un profil exporté devient alors faux, et les commandes partent
dans le vide **sans erreur** — le service accepte un chemin inconnu.

Sur la machine de référence, `Get-PnpDevice` listait sept instances historiques pour le
`VID_0416&PID_7395`, dont une seule vivante. C'est le mode de panne principal du projet.

L'interface officielle interroge `GetControllerListTimestamp` toutes les 500 ms. L'agent,
lui, met en cache la liste (`ControllerListTtlSeconds`, 30 s par défaut) et la resynchronise
en cas d'échec d'envoi.

### ControllerTypeID

Le `ControllerTypeID` renvoyé par `SyncControllerList` est **exactement** le `SubType` des
blocs `Datas[]` d'un profil exporté. C'est ce qui permet de rattacher un bloc de profil au
matériel réellement connecté sans jamais faire confiance au chemin stocké.

| ControllerTypeID | Appareil | VID / PID |
| --- | --- | --- |
| `16789504` | SL-Infinity (hub ventilateurs) | `0x0CF2` / `0xA102` |
| `16846849` | Galahad II LCD V2 (AIO) | `0x0416` / `0x7395` |

Table : `LConnect.AutoProfiler.Core/Models/ControllerTypeIds.cs`.

---

## 3. Action `Device` — les types de réglage

`?action=Device&devicePath=…&type=<Type>`. Le corps est du JSON, dont la forme dépend
entièrement du type.

| Type | Appareil | Corps |
| --- | --- | --- |
| `LightingSetting` | SL-Infinity | tableau d'objets, un par port |
| `MergeOrder` | SL-Infinity | tableau d'entiers nus, ex. `[0,1,2,3]` |
| `SetFanSpeed` | SL-Infinity | tableau de groupes de ventilateurs |
| `ScreenLEDLighting` | GA II LCD | objet à deux sections |
| `PumpSpeed`, `FanSpeed` | GA II LCD | objet courbe |
| `ScreenRotation`, `ScreenBrightness` | GA II LCD | **entier nu**, ex. `50` |
| `ScreenConfigJson` | GA II LCD | **chaîne** contenant du JSON |

> [!IMPORTANT]
> Le service renvoie **HTTP 200 même pour une charge utile qu'il n'exploite pas**. Un code
> 200 ne prouve donc rien. La seule vérification qui vaille est de relire ce qu'il a
> persisté — voir §6.

### Ordre d'application

L'agent applique dans cet ordre, chaque étape attendue avant la suivante
(`ProfileOrchestrator.ApplyStage`) :

1. `MergeOrder` — hors étapes, en tout premier : il fixe la topologie des ports, donc le
   nombre de LED que les commandes suivantes adressent.
2. `LightingSetting`, `ScreenLEDLighting`
3. `SetFanSpeed`, `PumpSpeed`, `FanSpeed`
4. `ScreenRotation`
5. `ScreenBrightness`
6. `ScreenConfigJson` — en dernier : il relance le rendu de la page, autant qu'il voie
   l'état final.

### `LightingSetting`

Un objet par port. Huit ports sur le SL-Infinity : `groupIndex × 2` pour la zone Inner,
`groupIndex × 2 + 1` pour Outer.

```json
[{ "Port": 0, "Mode": 62, "Speed": 1, "Direction": 0, "Brightness": 100,
   "Colors": [ { "ColorContext": null, "A": 255, "R": 251, "G": 188, "B": 4,
                 "ScA": 1.0, "ScR": 0.955973, "ScG": 0.502886, "ScB": 0.001821 } ] }]
```

**`Speed` sur les ports GA II est une constante, pas un réglage** : port pair → `1`, port
impair → `255`. L'API l'interprète comme un délai inverse — 1 = animation maximale, 255 =
le plus lent encore fonctionnel (`JsonProfileParser.GetGaIISpeed`).

### `ScreenLEDLighting`

Deux sections (anneau et logo). Ici `Speed` est bien un pourcentage, converti en délai :

```
délai = round((100 − clamp(pct, 0, 100)) / 100 × 255)
```

soit 0 % → 255 et 100 % → 0. Une valeur négative — dont la sentinelle des modes
`StaticColor` — signifie « pas de vitesse applicable » et sort en `null`.
Implémentation : `AioLightingSectionPayload.ConvertSpeed`.

### Courbes de ventilation

`PumpSpeed` et `FanSpeed` (AIO) portent une courbe ; `SetFanSpeed` (GA II) en porte une par
groupe. L'unité diffère selon l'appareil : **RPM** pour la pompe et les groupes GA II,
**pourcentage** pour les ventilateurs du radiateur.

Les courbes GA II sont encadrées par deux points synthétiques, `T=0 → MinSpeed` et
`T=100 → MaxSpeed`, exactement comme le service les persiste.

Le profil ne contient pas une courbe mais une **matrice** de courbes, indexée par une clé
composite qu'il faut reconstruire — prendre la première entrée donne silencieusement la
mauvaise courbe :

```
$"Size{FanSize}mm|{RPMReferenceSource}|{ControlType}"   →  "Size120mm|CPU|Curve"
```

avec `RPMReferenceSource` 0 → `CPU`, 1 → `GPU`, et `ControlType` 1 → `Curve`, sinon `Fixed`.
Implémentation : `JsonProfileParser.BuildPhaseInfoKey`.

> [!WARNING]
> Si `IsMotherboardRPMSync` vaut `true` dans
> `C:\ProgramData\Lian-Li\L-Connect 3\settings\L-Connect-Service`, le service **ignore
> toutes les courbes logicielles** au profit de la carte mère. Les commandes réussissent,
> les ventilateurs ne bougent pas.

---

## 4. Couleurs : la conversion sRGB

Chaque couleur porte à la fois ses composantes 8 bits (`R`,`G`,`B`) et leurs équivalents
linéaires (`ScR`,`ScG`,`ScB`). **Ce sont les `Sc*` que le matériel suit**, pas les entiers.

La conversion n'est pas un gamma 2.2 mais la fonction de transfert par morceaux
**IEC 61966-2-1** :

```
c ≤ 0.04045  →  c / 12.92
c >  0.04045  →  ((c + 0.055) / 1.055) ^ 2.4        avec c = canal / 255
```

L'écart n'est pas théorique. Avec un gamma 2.2, `RGB(11, 61, 11)` était appliqué comme
`RGB(3, 58, 3)` — un vert sombre virait au noir. Avec la fonction par morceaux, l'écart
face aux `Sc*` que L-Connect écrit lui-même dans ses exports tombe à 4×10⁻⁸, soit la
précision d'écriture.

Implémentation et valeurs de référence : `LightingColor.ToLinear`, `LightingColorTests`.

---

## 5. Écran GA II LCD

Le service ne reçoit **jamais d'image**. Il rend `ScreenConfigJson` dans un navigateur
CefSharp hors écran en 480×480 (`Assets/ga2v/index.html`, appel JS `setConfigs`), capture le
résultat toutes les 41,67 ms, l'encode en H.264 (CRF 25) via FFmpeg, et l'envoie par trames
HID — paquets de 1024 ou 512 octets selon le firmware. La rotation est appliquée côté hôte
sur le bitmap, pas par le firmware.

Les commandes firmware d'upload d'image (`UploadJpeg`, `UploadAvi`, `UploadH264`) existent
mais **ne sont jamais appelées** par le logiciel officiel : il n'y a rien à réimplémenter de
ce côté. Changer de thème revient à poster un nouveau JSON.

### Schéma de `ScreenConfigJson`

```json
{"Style":"Full","Screens":[{"Theme":{"Type":"Effect","Effect":"Atmosphere"}}]}
```

- `Style` : `Full`, `Diagonal`, `Corner`, `Horizontal`, `Bottom`, `Vertical`
- `Theme.Type` : `Effect`, `Image`, `Color`, `None`, `CPU`, `GPU`, `RAM`, `PUMP`
- `Effect` (21) : `Atmosphere`, `Blossom`, `Fireworks`, `FlyInWording`, `Kaleidoscope`,
  `Mandala`, `MeteorShower`, `PlanetCity`, `Radio`, `Rain3D`, `RainbowShoot`, `Robot`,
  `Snow`, `Snow3d`, `SnowWording`, `Steampunk`, `Swirl`, `TimeTunnel`, `TransformSpot`,
  `TwistHole`, `WatchClock`

Un thème complet accepte en plus `Text` (dont `Type` `Time`, `DuoSensor`…, avec polices,
couleurs et alignements) et `Watermark`. Les gabarits de référence de chaque thème sont
lisibles dans `C:\Program Files\Lian-Li\L-Connect 3\Assets\ga2v\js\app.*.js`.

### Thèmes `Image`

```json
{"Type":"Image",
 "Path":"file://C:/ProgramData/Lian-Li/L-Connect%203/uploaded/wmsq/20260816194321.gif#1786909401",
 "BackgroundColor":[139,0,0]}
```

Attention à la forme exacte : **`file://` avec deux barres**, pas trois ; les espaces sont
échappés (`%20`) ; et le suffixe `#<ticks>` est un anti-cache. Le fichier doit préexister —
`Scripts/import-profile.ps1` le déplie depuis l'archive `LCDAssets`. Sans lui, l'écran
n'affiche que `BackgroundColor`.

### Double encodage

Le corps de `type=ScreenConfigJson` est une **chaîne JSON**, pas un objet. Selon la version
qui a produit l'export, le champ est stocké soit comme objet (2.1.20) soit comme chaîne
(2.1.23) ; l'agent gère les deux. Se tromper produit un double encodage que le service
accepte avec un 200, et que l'écran n'affiche jamais.

---

## 6. Vérifier ce qui a réellement été appliqué

Le service persiste chaque réglage dans un fichier **gzip JSON**, un par type :

```
C:\ProgramData\Lian-Li\L-Connect 3\device\<md5(devicePath)>\<md5(type)>.0
```

C'est la seule preuve exploitable. C'est en relisant ces fichiers qu'on a découvert que
l'agent demandait `RGB(57,255,20)` et que le service enregistrait `RGB(54,255,12)` — la
conversion sRGB fautive du §4.

```powershell
$f = "C:\ProgramData\Lian-Li\L-Connect 3\device\845c76a535968b0299f4cae698d38dd3\292815d7b151092bdf8efad7fc4df73e.0"
$in = [IO.File]::OpenRead($f)
$gz = [IO.Compression.GZipStream]::new($in, [IO.Compression.CompressionMode]::Decompress)
$ms = [IO.MemoryStream]::new(); $gz.CopyTo($ms); $gz.Dispose(); $in.Dispose()
[Text.Encoding]::UTF8.GetString($ms.ToArray())
```

> [!WARNING]
> Ces fichiers sont l'**état interne du service**, pas une source de profil. L'agent ne
> les lit pas, et une copie de l'arborescence `<profil>/device/<md5>/<md5>.0` n'est pas
> un profil importable.

Les journaux du service complètent le tableau — le démarrage du flux écran y apparaît :

```
C:\ProgramData\Lian-Li\L-Connect 3\logs\L-Connect-Service-<date>.log
    [GA II LCD] Screen stream starting
    [GA II LCD] Successfully initialized browser
```

---

## 7. Format d'un profil exporté

L-Connect exporte un profil en **deux archives** :

| Archive | Contenu |
| --- | --- |
| `<nom> - L-Connect_LightingFanSpeed_<date>.zip` | éclairage, ventilation, écran |
| `<nom> - L-Connect_LCDAssets_<date>.zip` | médias affichés par l'écran |

La première contient une entrée nommée `backup` : du JSON dont **chaque `Datas[].Data` est
une chaîne base64 contenant elle-même du JSON**. `Scripts/import-profile.ps1` décode ce
niveau pour produire le fichier que l'agent lit.

```json
{ "Version": "2.1.23.0", "CreatedAt": "…", "Type": …,
  "Datas": [ { "MainType": 0, "SubType": 16789504, "Metadata": "\\\\?\\hid#…", "Data": { … } } ] }
```

| MainType | SubType | Contenu |
| --- | --- | --- |
| 0 | `16789504` | SL-Infinity → `LightingSetting` + `SetFanSpeed` |
| 0 | `16846849` | GA II LCD → `ScreenLEDLighting` + `PumpSpeed` + `FanSpeed` + écran |
| 1 | 0 | réglages globaux de l'application (non utilisés) |
| 2 | 0 | `MergeOrder` |

Le bloc `MainType=2` porte aussi un `MergeLightingSetting`. L'agent l'**ignore
délibérément** : le POST `LightingSetting` qu'il alimentait écrasait l'éclairage GA II
appliqué juste avant et éteignait les LEDs.

`Metadata` porte le chemin HID au moment de l'export. Il n'est jamais utilisé pour émettre —
voir §2.

---

## Sources

- Captures Wireshark du logiciel officiel, **versionnées dans ce dépôt** :
  [`docs/captures/`](captures/) — `http_SetFanSpeed.txt`, `http_ScreenConfigJson.txt`,
  `http_MergeOrder.txt`, `http_PumpSpeed.txt`… Les tests de
  `tests/LConnect.AutoProfiler.Tests/LocalLConnectClientTests.cs` reproduisent ces charges
  utiles octet pour octet : un test rouge signifie que l'agent ne parle plus le même
  protocole que L-Connect 3. La marche à suivre pour refaire une capture est dans
  [`docs/captures/README.md`](captures/README.md).
- Décompilation ILSpy de L-Connect 3 v2.1.20 (.NET Framework 4.8, non obfusquée) — notamment
  `LConnectService/MainService.cs`, `LConnectService.Products.Galahad2Vision/`,
  `LConnectCore.Devices/ControllerTypeID.cs`. **Non versionnée et non redistribuable** : il
  s'agit de code propriétaire Lian Li, et les composants tiers qu'il embarque ont leurs
  propres licences.
- Ressources de l'installation : `C:\Program Files\Lian-Li\L-Connect 3\Assets\ga2v\`.

Seule la décompilation manque donc à l'appel. Sans elle, les captures ci-dessus et les
valeurs attendues des tests font référence.
