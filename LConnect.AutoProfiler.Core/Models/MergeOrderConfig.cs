namespace LConnect.AutoProfiler.Core.Models;

public class MergeOrderConfig
{
    /// <summary>
    /// Chemin du device GA II portant le MergeOrder (Metadata du nœud MainType=2).
    /// Repli uniquement : le chemin réellement utilisé est résolu à chaud.
    /// </summary>
    public string DevicePath { get; set; } = string.Empty;

    /// <summary>
    /// Type de contrôleur destinataire. Le MergeOrder est porté par le hub de
    /// ventilateurs (SL-Infinity), pas par l'AIO.
    /// </summary>
    public int ControllerTypeId { get; set; } = ControllerTypeIds.SlInfinity;

    /// <summary>
    /// Ordre des devices transmis à l'endpoint MergeOrder (ex: [0,1,2,3]).
    /// Correspond au payload de type=MergeOrder.
    /// </summary>
    public int[] DeviceOrder { get; set; } = [0, 1, 2, 3];

    /// <summary>
    /// Paramètres d'éclairage transmis via type=LightingSetting sur le device Merge.
    /// Même structure que l'appel LightingSetting standard — un objet par port.
    /// </summary>
    public List<LightingSetting>? LightingSettings { get; set; }
}
