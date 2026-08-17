# Captures du protocole L-Connect 3

Dissections Wireshark du dialogue HTTP entre l'interface graphique L-Connect 3 et son
service `LConnectService`, une par action du protocole. Elles constituent la référence
d'où sont tirées les charges utiles décrites dans
[`../lconnect-protocol.md`](../lconnect-protocol.md), et que les tests de
`tests/LConnect.AutoProfiler.Tests/LocalLConnectClientTests.cs` reproduisent octet pour
octet. Un test rouge signifie que l'agent ne parle plus le même protocole que L-Connect 3.

## Conditions de capture

- Interface `\Device\NPF_Loopback` — **tout le trafic est du `127.0.0.1` vers `127.0.0.1`**,
  sur le port du service (11021 par défaut). Rien ne sort de la machine.
- Export texte de la dissection complète Wireshark : trame, IP, TCP, puis HTTP. La requête
  utile se lit en fin de fichier, dans la section HTTP.
- Chaque fichier porte ses propres horodatages, en clair dans l'en-tête de trame.

Ces captures ne contiennent ni identifiant, ni jeton, ni chemin utilisateur, ni numéro de
série : uniquement le protocole lui-même.

## Fichiers

| Fichier | Action observée |
| --- | --- |
| `http_HandShakeInfo.txt` | Poignée de main initiale |
| `http_Ping.txt` | Maintien de session |
| `http_FirmwareVersion.txt` | Version de firmware d'un contrôleur |
| `http_GetControllerListTimestamp.txt` | Horodatage de la liste de contrôleurs |
| `http_FanQuantity.txt` | Nombre de ventilateurs par port |
| `http_MergeOrder.txt` | Ordre de fusion des zones SL-Infinity |
| `http_LightingSetting.txt` | Éclairage des 8 ports SL-Infinity |
| `http_FanLEDLighting.txt` | Éclairage par ventilateur |
| `http_ScreenLEDLighting.txt` | Anneau RGB de la pompe GA II |
| `http_SetFanSpeed.txt` | Consigne de vitesse des ventilateurs |
| `http_FanSpeed.txt` / `http_getFanSpeed.txt` | Lecture des vitesses |
| `http_PumpSpeed.txt` | Vitesse de pompe GA II |
| `http_ScreenRotation.txt` | Rotation de l'écran GA II LCD |
| `http_ScreenBrightness.txt` | Luminosité de l'écran |
| `http_ScreenConfigJson.txt` | Contenu affiché à l'écran |
| `http_SyncScreenImage.txt` | Envoi d'un média vers l'écran |
| `http_SystemRessource.txt` | Remontée CPU/GPU affichée à l'écran |
| `http_GetMotherboardARGBSync.txt` | Synchronisation ARGB carte mère |
| `http_GetMotherboardRPMSync.txt` | Synchronisation RPM carte mère |
| `http_GetHWiNFOPresentMonEnabled.txt` | État de l'intégration HWiNFO |
| `http_GetRFControllerInitializationFailed.txt` | Échec d'initialisation du contrôleur RF |

## Refaire une capture

Nécessaire si une mise à jour de L-Connect 3 fait passer les tests au rouge.

1. Installer Npcap avec la prise en charge du loopback, puis lancer Wireshark sur
   `Adapter for loopback traffic capture`.
2. Filtrer : `tcp.port == 11021 && http`.
3. Ouvrir l'interface graphique L-Connect 3 et déclencher **une seule** action.
4. *File → Export Packet Dissections → As Plain Text*, en cochant les détails de paquet.

Le port doit correspondre à `ServicePort` dans
`C:\ProgramData\Lian-Li\L-Connect 3\settings\common` (JSON compressé en gzip).
