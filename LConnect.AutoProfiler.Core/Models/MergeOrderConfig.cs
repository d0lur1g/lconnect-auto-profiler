namespace LConnect.AutoProfiler.Core.Models;

public class MergeOrderConfig
{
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
}
