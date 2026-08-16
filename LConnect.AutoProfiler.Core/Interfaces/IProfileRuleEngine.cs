using System.Collections.Generic;

namespace LConnect.AutoProfiler.Core.Interfaces;

public interface IProfileRuleEngine
{
    /// <summary>Retourne le nom du profil associé à un processus, ou le profil par défaut.</summary>
    string GetProfileNameForProcess(string processName);

    /// <summary>Retourne le nom du profil par défaut défini dans rules.json.</summary>
    string GetDefaultProfileName();

    /// <summary>
    /// Tous les noms de profil cités par rules.json (mappings + défaut), sans doublon.
    /// Sert à vérifier au démarrage qu'ils existent tous.
    /// </summary>
    IReadOnlyCollection<string> GetReferencedProfileNames();

    /// <summary>Force le rechargement de rules.json au prochain accès.</summary>
    void InvalidateCache();
}
