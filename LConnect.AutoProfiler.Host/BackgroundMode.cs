using System.Runtime.InteropServices;

namespace LConnect.AutoProfiler.Host;

/// <summary>
/// Mode arrière-plan : masque la fenêtre console et redirige la sortie vers un fichier.
///
/// <para>
/// L'agent doit tourner dans la session interactive de l'utilisateur — un service Windows,
/// isolé en session 0, ne voit jamais la fenêtre au premier plan. Lancé par une tâche
/// planifiée, il afficherait donc une console en permanence, et sans elle il n'aurait plus
/// aucune visibilité. Ces deux besoins sont traités ici plutôt que par un script lanceur :
/// enrober l'appel dans powershell.exe se heurte à l'analyse des guillemets du
/// Planificateur de tâches, qui échoue sans message exploitable.
/// </para>
/// </summary>
internal static class BackgroundMode
{
    private const string Flag = "--background";
    private const string LogFileOption = "--log-file=";

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SW_HIDE = 0;

    /// <summary>
    /// Applique le mode arrière-plan si <c>--background</c> est présent, puis renvoie les
    /// arguments restants. Les options traitées ici sont retirées : le fournisseur de
    /// configuration en ligne de commande rejette un indicateur sans valeur.
    /// </summary>
    public static string[] Apply(string[] args)
    {
        var enabled = args.Any(a => a.Equals(Flag, StringComparison.OrdinalIgnoreCase));

        var logFile = args
            .FirstOrDefault(a => a.StartsWith(LogFileOption, StringComparison.OrdinalIgnoreCase))
            ?[LogFileOption.Length..]
            .Trim('"');

        var remaining = args
            .Where(a => !a.Equals(Flag, StringComparison.OrdinalIgnoreCase)
                     && !a.StartsWith(LogFileOption, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (!enabled)
            return remaining;

        RedirectOutput(string.IsNullOrWhiteSpace(logFile) ? DefaultLogFile() : logFile);

        var console = GetConsoleWindow();
        if (console != IntPtr.Zero)
            ShowWindow(console, SW_HIDE);

        return remaining;
    }

    /// <summary>
    /// <c>agent.log</c> à côté du dossier de l'exécutable, soit la racine de
    /// l'installation (l'exécutable vit dans <c>&lt;install&gt;/bin</c>). Le chemin est
    /// implicite pour que la tâche planifiée n'ait aucun argument entre guillemets à
    /// transmettre : leur analyse par le Planificateur s'avère peu fiable.
    /// </summary>
    private static string DefaultLogFile()
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "agent.log"));

    private static void RedirectOutput(string logFile)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(logFile));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            // Ajout en fin de fichier : un redémarrage ne doit pas effacer le contexte
            // de l'incident qui l'a provoqué. AutoFlush car le processus est tué sans
            // fermeture propre lors d'une mise à jour ou d'un arrêt de session.
            var writer = new StreamWriter(logFile, append: true) { AutoFlush = true };
            Console.SetOut(writer);
            Console.SetError(writer);
        }
        catch (Exception ex)
        {
            // Sans console visible ce message se perd, mais échouer ici ne doit pas
            // empêcher l'agent de rendre son service.
            Console.Error.WriteLine($"Journalisation vers '{logFile}' impossible : {ex.Message}");
        }
    }
}
