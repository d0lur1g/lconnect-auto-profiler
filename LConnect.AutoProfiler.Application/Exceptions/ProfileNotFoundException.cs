namespace LConnect.AutoProfiler.Application.Exceptions;

/// <summary>
/// Levée lorsque le fichier JSON d'un profil demandé est introuvable.
/// </summary>
public sealed class ProfileNotFoundException(string profileName)
    : Exception($"Profile '{profileName}' could not be found.");
