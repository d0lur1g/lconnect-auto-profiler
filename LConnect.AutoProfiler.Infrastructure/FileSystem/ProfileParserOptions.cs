namespace LConnect.AutoProfiler.Infrastructure.FileSystem;

/// <summary>
/// Options de configuration pour le parser JSON.
/// Binding depuis appsettings.json → ProfileParser:ProfilesDirectory
/// </summary>
public sealed class ProfileParserOptions
{
    public const string SectionName = "ProfileParser";

    /// <summary>
    /// Chemin absolu ou relatif vers le dossier contenant les fichiers JSON de profil.
    /// Exemple : "C:\\Profiles" ou "data/profiles".
    ///
    /// <para>
    /// Ce défaut doit rester aligné sur appsettings.json : si le fichier de configuration
    /// n'est pas lu — cas d'un exécutable publié dont le content root ne contient pas
    /// appsettings.json — c'est cette valeur qui s'applique, silencieusement.
    /// </para>
    /// </summary>
    public string ProfilesDirectory { get; set; } = "data/profiles";
}
