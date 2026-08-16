using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LConnect.AutoProfiler.Core.Models;

public class DeviceConfig
{
    /// <summary>
    /// Chemin HID tel qu'il figurait dans le profil exporté.
    /// Sert de repli et de trace ; le chemin réellement utilisé à l'envoi est résolu
    /// à chaud via <see cref="Interfaces.IControllerRegistry"/>.
    /// </summary>
    public string DevicePath { get; set; } = string.Empty;

    /// <summary>
    /// Type de contrôleur visé (voir <see cref="ControllerTypeIds"/>).
    /// Correspond au <c>SubType</c> du bloc de profil et à la valeur renvoyée par
    /// <c>action=SyncControllerList</c>.
    /// </summary>
    public int ControllerTypeId { get; set; }

    public string DeviceType { get; set; } = string.Empty;

    // Éclairage GA II : liste de ports
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LightingSetting>? Settings { get; set; }

    /// <summary>
    /// Vrai si les zones Inner et Outer sont configurées indépendamment.
    /// Lorsque false, LightingMode s'applique à toutes les zones.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsIndividualMode { get; set; }

    /// <summary>
    /// Mode d'éclairage global (utilisé quand IsIndividualMode = false).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LightingMode { get; set; }

    /// <summary>
    /// Mode d'éclairage de la zone Inner (utilisé quand IsIndividualMode = true).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LightingModeInner { get; set; }

    /// <summary>
    /// Mode d'éclairage de la zone Outer (utilisé quand IsIndividualMode = true).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LightingModeOuter { get; set; }

    // Éclairage AIO écran
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AioLightingConfig? AioLighting { get; set; }

    // Ventilateurs GA II (SetFanSpeed) : liste de groupes
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FanGroupConfig>? FanGroups { get; set; }

    // Pompe AIO (PumpSpeed) ou ventilateurs AIO (FanSpeed)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FanCurveConfig? FanCurve { get; set; }

    /// <summary>
    /// Contenu affiché par l'écran GA II LCD (type HTTP <c>ScreenConfigJson</c>).
    /// C'est une **chaîne** contenant du JSON compact, envoyée telle quelle :
    /// le service la passe à <c>setConfigs()</c> du navigateur CEF hors écran qui
    /// rend l'image, puis l'encode en H.264 vers l'écran.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenConfigJson { get; set; }

    /// <summary>Luminosité de l'écran GA II, 0–100 (type HTTP <c>ScreenBrightness</c>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ScreenBrightness { get; set; }

    /// <summary>Rotation de l'écran GA II, 0–3 (type HTTP <c>ScreenRotation</c>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ScreenRotation { get; set; }

    /// <summary>
    /// Corps de requête déjà sérialisé, envoyé tel quel sans repasser par le sérialiseur.
    ///
    /// <para>
    /// Utilisé par les profils au format « device store », où chaque fichier contient
    /// exactement la charge utile que le service persiste pour ce type. La transmettre
    /// verbatim garantit une fidélité parfaite : aucune valeur n'est réinterprétée en
    /// chemin, donc aucune ne peut être déformée.
    /// </para>
    /// </summary>
    [JsonIgnore]
    public string? RawPayload { get; set; }
}
