
namespace LConnect.AutoProfiler.Core.Models;

/// <summary>
/// Localise les fichiers de données (<c>data/profiles</c>, <c>data/rules/rules.json</c>).
///
/// <para>
/// En développement, l'exécutable vit dans <c>&lt;dépôt&gt;/LConnect.AutoProfiler.Host</c> et
/// <c>data/</c> est un cran au-dessus. Une fois publié et lancé par une tâche planifiée,
/// le répertoire de travail n'est pas maîtrisé — il vaut souvent <c>C:\Windows\System32</c> —
/// et une résolution basée sur lui seul enverrait chercher <c>C:\Windows\data</c>.
/// </para>
/// <para>
/// On essaie donc plusieurs bases, de la plus spécifique à la plus sûre, et on retient la
/// première qui existe réellement.
/// </para>
/// </summary>
public static class DataPathResolver
{
    /// <summary>
    /// Résout <paramref name="relativePath"/> en chemin absolu. Un chemin déjà absolu est
    /// renvoyé tel quel. Si aucun candidat n'existe, renvoie celui basé sur
    /// <paramref name="contentRootPath"/> afin que le message d'erreur désigne l'emplacement attendu.
    /// </summary>
    public static string Resolve(string relativePath, string contentRootPath)
    {
        if (Path.IsPathRooted(relativePath))
            return relativePath;

        foreach (var candidate in Candidates(relativePath, contentRootPath))
            if (File.Exists(candidate) || Directory.Exists(candidate))
                return candidate;

        return Combine(Parent(contentRootPath), relativePath);
    }

    private static string[] Candidates(string relativePath, string contentRootPath)
    {
        var baseDir = AppContext.BaseDirectory;

        return
        [
            Combine(Parent(contentRootPath), relativePath),  // dépôt : <racine>/data
            Combine(contentRootPath, relativePath),          // data/ à côté de l'exécutable
            Combine(Parent(baseDir), relativePath),          // publié : <install>/data, exe dans <install>/bin
            Combine(baseDir, relativePath)
        ];
    }

    private static string Parent(string path)
        => Path.GetFullPath(Path.Combine(path, ".."));

    private static string Combine(string root, string relativePath)
        => Path.GetFullPath(Path.Combine(root, relativePath));
}
