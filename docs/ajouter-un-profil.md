# Ajouter un profil

Procédure complète pour créer une nouvelle ambiance dans L-Connect 3 et la faire appliquer
automatiquement par l'agent sur une application donnée.

Compte cinq minutes, dont l'essentiel passé dans l'interface de L-Connect à régler les
couleurs. Tout le reste est copier-coller.

---

## En 60 secondes

Si tu connais déjà la procédure et que tu cherches juste les commandes :

```powershell
cd E:\DEV_HUB\01_PROJETS\lconnect-auto-profiler

# 1. Exporter les DEUX archives depuis L-Connect 3 (Profile → Export), puis :
.\Scripts\import-profile.ps1 `
    -LightingZip 'E:\SOFTWARE\00_PROFILES_ALL\Lian Li - L-Connect 3\00_PROFILES\matrix - L-Connect_LightingFanSpeed_20260817.zip' `
    -AssetsZip   'E:\SOFTWARE\00_PROFILES_ALL\Lian Li - L-Connect 3\00_PROFILES\matrix - L-Connect_LCDAssets_20260817.zip'

# 2. Trouver la clé du processus (basculer vers l'app pendant le décompte)
.\Scripts\get-foreground-process.ps1

# 3. Ajouter la ligne dans data/rules/rules.json, à sa place alphabétique :
#      "monjeu": "profile-matrix",

# 4. Propager vers l'installation (voie rapide, rechargement à chaud, pas de rebuild)
Copy-Item .\data\profiles\profile-matrix.json 'C:\ProgramData\LConnectAutoProfiler\data\profiles\'
Copy-Item .\data\rules\rules.json             'C:\ProgramData\LConnectAutoProfiler\data\rules\'

# 5. Vérifier
Get-Content 'C:\ProgramData\LConnectAutoProfiler\agent.log' -Wait -Tail 20
```

Puis `git add` + commit. Le détail de chaque étape suit.

---

## Étape 1 — Créer et exporter l'ambiance

Dans L-Connect 3, règle l'éclairage, les courbes de ventilation et le contenu de l'écran
GA II. Puis **exporte les deux archives** via *Profile → Export* :

| Archive | Contenu | Obligatoire ? |
| --- | --- | --- |
| `L-Connect_LightingFanSpeed_<date>.zip` | éclairage, ventilation, réglages d'écran | **oui** |
| `L-Connect_LCDAssets_<date>.zip` | images et vidéos affichées par l'écran | oui si thème `Image` |

Range-les dans la bibliothèque, à côté des autres :

```
E:\SOFTWARE\00_PROFILES_ALL\Lian Li - L-Connect 3\00_PROFILES\
```

**Respecte la convention de nommage** `<nom> - L-Connect_…zip`. `import-profile.ps1` déduit
le nom du profil de ce qui précède le ` - `, donc `matrix - L-Connect_LightingFanSpeed_….zip`
donne `profile-matrix`. Sans ce séparateur, tu devras passer `-Name` à la main.

> [!IMPORTANT]
> **Referme L-Connect 3 avant de continuer.** L'interface graphique réécrit les mêmes
> réglages sur ses propres minuteries et reprend la main sur le flux vidéo de l'écran :
> elle et l'agent se battraient pour le matériel. Seul le service `LConnectService` doit
> tourner — il fonctionne interface fermée.

## Étape 2 — Importer

```powershell
.\Scripts\import-profile.ps1 `
    -LightingZip '…\matrix - L-Connect_LightingFanSpeed_20260817.zip' `
    -AssetsZip   '…\matrix - L-Connect_LCDAssets_20260817.zip'
```

Le script fait deux choses :

1. il décode l'archive vers `data/profiles/profile-matrix.json` — l'entrée `backup` du zip
   contient du JSON dont chaque `Datas[].Data` est une chaîne base64 qui contient
   elle-même du JSON ; c'est cette double couche qui est dépliée ;
2. il déplie les médias dans `C:\ProgramData\Lian-Li\L-Connect 3\uploaded\`.

Attends-toi à quatre blocs (`MainType` 0 ×2, 1, 2) et à quelques dizaines de médias.

Si le script avertit que des médias n'ont pas pu être écrits, c'est que le service les
lisait au même moment : relance simplement l'import.

## Étape 3 — Trouver la clé du processus

C'est l'étape où l'on se trompe. La clé de `rules.json` n'est **ni le titre de la fenêtre,
ni le nom du fichier `.exe`** : c'est `Process.ProcessName` en minuscules. `L-Connect 3.exe`
donne `l-connect 3`, espace compris. Et un lanceur cède souvent le focus à un exécutable
différent de celui qu'on a cliqué.

```powershell
.\Scripts\get-foreground-process.ps1
```

Bascule vers l'application pendant le décompte ; le script affiche la clé à recopier. Pour
un jeu ou un lanceur dont tu ignores quel processus prend réellement le focus :

```powershell
.\Scripts\get-foreground-process.ps1 -Watch
```

## Étape 4 — Déclarer la règle

Dans `data/rules/rules.json`, section `mappings` :

```json
"monjeu": "profile-matrix",
```

Deux conventions du fichier, à tenir :

- **ordre alphabétique** des clés ;
- **aucune ligne vide** entre les entrées.

Si le profil n'est pas encore prêt, mets la ligne dans `_pending` : cette section est
ignorée par l'agent, elle sert de salle d'attente. Une application qui y figure retombe
sur `default`.

> [!WARNING]
> **Un `rules.json` mal formé ne fait pas planter l'agent — il désactive silencieusement
> toutes les règles.** Le parseur échoue, journalise une ligne `Failed to load rules file`,
> et repart sur des règles vides : `default` devient vide et plus aucune application n'est
> reconnue. Les virgules traînantes et les commentaires `//` sont tolérés, mais une
> accolade oubliée passe inaperçue si tu ne lis pas le journal. Vérifie :
>
> ```powershell
> Get-Content .\data\rules\rules.json -Raw | ConvertFrom-Json | Out-Null; 'JSON valide'
> ```

## Étape 5 — Propager vers l'installation

Après installation, **l'agent lit `C:\ProgramData\LConnectAutoProfiler\data`, pas le dépôt.**
Modifier le dépôt seul ne change rien. Deux voies :

**Voie rapide** — copier les deux fichiers. `data/profiles/` et `rules.json` sont surveillés
par un `FileSystemWatcher` : le rechargement est à chaud, sans redémarrage ni recompilation.

```powershell
Copy-Item .\data\profiles\profile-matrix.json 'C:\ProgramData\LConnectAutoProfiler\data\profiles\'
Copy-Item .\data\rules\rules.json             'C:\ProgramData\LConnectAutoProfiler\data\rules\'
```

**Voie propre** — resynchroniser tout le dossier depuis le dépôt. `-SkipBuild` évite le
`dotnet publish` complet, inutile ici puisque aucun code n'a changé :

```powershell
.\Scripts\install-autostart.ps1 -SkipBuild
```

À utiliser dès que tu as *supprimé* ou renommé un profil : le script **remplace** le dossier
`data`, là où la voie rapide ne fait qu'ajouter. Elle laisserait donc vivre un profil retiré
du dépôt, que l'agent continuerait de servir.

Le dépôt reste la source de vérité : la prochaine réinstallation écrase l'installation avec
son contenu.

## Étape 6 — Vérifier

```powershell
Get-Content 'C:\ProgramData\LConnectAutoProfiler\agent.log' -Wait -Tail 20
```

Mets l'application au premier plan. Tu dois voir :

```
rules.json modifié — règles rechargées au prochain focus.
[Focus] 'monjeu' → 'profile-matrix'
✓ [MergeOrder] OK — \\?\hid#vid_0cf2&pid_a102…
✓ [LightingSetting] OK — …
✓ [SetFanSpeed] OK — …
✓ [ScreenConfigJson] OK — …
```

> [!CAUTION]
> **Un `✓` ne prouve pas que le réglage a été pris en compte.** Le service renvoie HTTP 200
> même pour une charge utile qu'il n'exploite pas. Le `✓` dit seulement que la requête a été
> acceptée. Contrôle visuellement le boîtier, et en cas de doute relis l'état réellement
> persisté par le service — [protocole, §6](lconnect-protocol.md#6-vérifier-ce-qui-a-réellement-été-appliqué).

## Étape 7 — Versionner

`data/profiles/*.json` est suivi par Git (la règle `.gitignore` qui l'excluait a été retirée :
elle laissait silencieusement les profils hors du dépôt).

```powershell
git add data/profiles/profile-matrix.json data/rules/rules.json
git commit -m "Ajoute le profil matrix pour monjeu"
git push
```

---

## Pièges connus

| Symptôme | Cause | Correctif |
| --- | --- | --- |
| Rien ne change, aucune erreur | fichiers modifiés dans le dépôt, pas dans l'installation | étape 5 |
| Plus aucune règle ne s'applique | `rules.json` invalide → règles vides | `ConvertFrom-Json` pour valider, puis relire le journal |
| Le profil modifié ne se réapplique pas | l'agent ignore un profil **déjà actif** : il ne renvoie rien si le nom n'a pas changé | basculer vers une autre application puis revenir |
| Écran noir sur un thème `Image` | archive `LCDAssets` non fournie ou média absent de `…\uploaded\wmsq\` | réimporter avec `-AssetsZip` |
| `Profil introuvable` au focus | faute de frappe sur le nom dans `rules.json` | le contrôle de cohérence ne tourne **qu'au démarrage** : les fautes ajoutées à chaud n'apparaissent qu'à l'usage |
| Les couleurs sautent toutes seules | L-Connect 3 (l'interface) est ouverte | la fermer ; garder le service |
| Les ventilateurs ignorent la courbe | `IsMotherboardRPMSync = true` dans `settings\L-Connect-Service` | repasser le contrôle au logiciel dans L-Connect |
| `L'archive ne contient pas d'entrée « backup »` | archive `LCDAssets` passée en `-LightingZip` | inverser les deux paramètres |
| Erreur à l'import dans L-Connect 3 | archive exportée par une version antérieure du logiciel | `Scripts/migrate-profiles.ps1` — voir [README](../README.md#convertir-un-profil-produit-par-une-version-antérieure) |

## Pour aller plus loin

- Format d'un profil, encodage des couleurs, schéma de l'écran :
  [docs/lconnect-protocol.md](lconnect-protocol.md)
- Ordre d'application des commandes et raison de cet ordre :
  [README, « Ce qui est appliqué »](../README.md#ce-qui-est-appliqué)
- Modifier les couleurs d'un profil déjà importé sans repasser par L-Connect : les
  composantes `ScR/ScG/ScB` sont la valeur linéaire sRGB (IEC 61966-2-1, **pas** un gamma
  2.2) arrondie au `float` près — [protocole, §4](lconnect-protocol.md#4-couleurs--la-conversion-srgb).
