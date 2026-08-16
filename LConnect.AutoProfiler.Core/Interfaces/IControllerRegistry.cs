using System.Threading;
using System.Threading.Tasks;

namespace LConnect.AutoProfiler.Core.Interfaces;

/// <summary>
/// Connaît les contrôleurs Lian Li réellement connectés et leur chemin HID *courant*.
///
/// Indispensable : le chemin HID d'un appareil (ex.
/// <c>\\?\hid#vid_0416&amp;pid_7395&amp;mi_01#8&amp;30b66ab3&amp;0&amp;0000#{…}</c>) contient un
/// identifiant d'instance qui change dès que l'appareil est branché sur un autre port USB
/// ou que Windows le ré-énumère. Le chemin figé dans un profil exporté est donc périmé
/// tôt ou tard, et les commandes partent alors dans le vide.
/// </summary>
public interface IControllerRegistry
{
    /// <summary>Vérifie que le service L-Connect répond (<c>action=Ping</c> → <c>"OK"</c>).</summary>
    Task<bool> PingAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Chemin HID courant du contrôleur portant ce <paramref name="controllerTypeId"/>,
    /// ou <c>null</c> si l'appareil n'est pas connecté.
    /// </summary>
    Task<string?> ResolveDevicePathAsync(int controllerTypeId, CancellationToken cancellationToken = default);

    /// <summary>Force la relecture de la liste des contrôleurs au prochain accès.</summary>
    void Invalidate();
}
