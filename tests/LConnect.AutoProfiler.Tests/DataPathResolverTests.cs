using LConnect.AutoProfiler.Core.Models;
using Xunit;

namespace LConnect.AutoProfiler.Tests;

/// <summary>
/// Le répertoire de travail n'est pas maîtrisé quand l'agent est lancé par une tâche
/// planifiée : la résolution de <c>data/</c> ne doit pas en dépendre seule.
/// </summary>
public class DataPathResolverTests : IDisposable
{
    private readonly string _root;

    public DataPathResolverTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lcap-paths-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Un_chemin_absolu_est_rendu_tel_quel()
    {
        var absolute = Path.Combine(_root, "ailleurs", "profiles");

        Assert.Equal(absolute, DataPathResolver.Resolve(absolute, _root));
    }

    [Fact]
    public void La_disposition_du_depot_est_trouvee_depuis_le_dossier_Host()
    {
        // <racine>/data/profiles, exécutable lancé depuis <racine>/LConnect.AutoProfiler.Host
        var expected = Path.Combine(_root, "data", "profiles");
        Directory.CreateDirectory(expected);
        var contentRoot = Path.Combine(_root, "LConnect.AutoProfiler.Host");
        Directory.CreateDirectory(contentRoot);

        Assert.Equal(expected, DataPathResolver.Resolve("data/profiles", contentRoot));
    }

    [Fact]
    public void Un_dossier_data_a_cote_de_la_racine_courante_est_accepte()
    {
        var expected = Path.Combine(_root, "data", "profiles");
        Directory.CreateDirectory(expected);

        // Ici contentRoot EST la racine : le candidat « parent » ne mène nulle part.
        Assert.Equal(expected, DataPathResolver.Resolve("data/profiles", _root));
    }

    [Fact]
    public void Sans_candidat_existant_le_chemin_attendu_est_renvoye_pour_le_message_d_erreur()
    {
        var contentRoot = Path.Combine(_root, "Host");
        Directory.CreateDirectory(contentRoot);

        var resolved = DataPathResolver.Resolve("data/rules/rules.json", contentRoot);

        Assert.Equal(Path.Combine(_root, "data", "rules", "rules.json"), resolved);
        Assert.False(File.Exists(resolved));
    }
}
