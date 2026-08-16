namespace LConnect.AutoProfiler.Core.Models;

/// <summary>
/// Identifiants de type de contrôleur L-Connect.
///
/// Ces valeurs sont celles renvoyées par l'API du service
/// (<c>POST /?action=SyncControllerList</c> → <c>{ devicePath: controllerTypeId }</c>)
/// et sont **identiques** au champ <c>SubType</c> des blocs <c>Datas[]</c> des profils
/// exportés par L-Connect 3. C'est ce qui permet d'associer un bloc de profil au
/// chemin HID réellement connecté, sans jamais coder ce dernier en dur.
/// </summary>
public static class ControllerTypeIds
{
    /// <summary>Hub de ventilateurs SL-Infinity (VID 0x0CF2 / PID 0xA102).</summary>
    public const int SlInfinity = 16789504;

    /// <summary>AIO Galahad II LCD V2 — « GA II LCD » (VID 0x0416 / PID 0x7395).</summary>
    public const int Galahad2LcdV2 = 16846849;

    /// <summary>Nom lisible d'un type de contrôleur, pour les logs.</summary>
    public static string ToName(int controllerTypeId) => controllerTypeId switch
    {
        SlInfinity    => "SLInfinity",
        Galahad2LcdV2 => "Galahad2LCDV2",
        _             => $"Unknown({controllerTypeId})"
    };
}
