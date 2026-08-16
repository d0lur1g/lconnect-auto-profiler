using System.Threading.Tasks;
using LConnect.AutoProfiler.Core.Models;

namespace LConnect.AutoProfiler.Core.Interfaces;

/// <summary>
/// Lit un fichier JSON de sauvegarde L-Connect et en extrait
/// uniquement les paramètres actifs (mode, couleurs, vitesse, ventilation).
/// </summary>
public interface IProfileParser
{
    Task<LightingProfile> ParseProfileAsync(string profileName);

    /// <summary>Indique si le fichier de profil correspondant existe, sans le lire.</summary>
    bool ProfileExists(string profileName);

    /// <summary>
    /// Évince du cache le profil correspondant à <paramref name="fileName"/>
    /// (nom de fichier, ex. <c>profile-cyberpunk-yellow.json</c>).
    /// Passer <c>null</c> ou une chaîne vide vide l'intégralité du cache.
    /// </summary>
    void InvalidateProfileCache(string? fileName);
}
