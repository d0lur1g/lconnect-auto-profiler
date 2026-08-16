using System.Runtime.InteropServices;

namespace LConnect.AutoProfiler.Host;

/// <summary>
/// Destination de la sortie de l'agent selon son mode de lancement.
///
/// <para>
/// L'agent doit tourner dans la session interactive de l'utilisateur — un service Windows,
/// isolé en session 0, ne voit jamais la fenêtre au premier plan. Il est donc lancé par une
/// tâche planifiée, et ne doit pour autant afficher aucune fenêtre. C'est le sous-système
/// qui le garantit : le projet compile en <c>WinExe</c>, si bien que Windows ne crée aucune
/// console pour le processus. Masquer la console après coup ne suffisait pas — elle
/// apparaissait le temps d'une image, puis subsistait en arrière-plan.
/// </para>
///
/// <para>
/// En contrepartie, une exécution depuis un terminal n'écrit plus nulle part : l'agent s'y
/// raccroche donc explicitement. Lancé par la tâche planifiée, où il n'y a aucune console à
/// rejoindre, <c>--background</c> redirige la sortie vers un fichier. Ces deux besoins sont
/// traités ici plutôt que par un script lanceur : enrober l'appel dans powershell.exe se
/// heurte à l'analyse des guillemets du Planificateur de tâches, qui échoue sans message
/// exploitable.
/// </para>
/// </summary>
internal static class BackgroundMode
{
    private const string Flag = "--background";
    private const string LogFileOption = "--log-file=";

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int processId);

    /// <summary>Console du processus parent, c'est-à-dire celui qui a lancé l'agent.</summary>
    private const int AttachParentProcess = -1;

    /// <summary>
    /// Oriente la sortie selon la présence de <c>--background</c>, puis renvoie les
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

        if (enabled)
            RedirectOutput(string.IsNullOrWhiteSpace(logFile) ? DefaultLogFile() : logFile);
        else
            AttachToParentConsole();

        return remaining;
    }

    /// <summary>
    /// Raccroche la sortie au terminal appelant, faute de console propre.
    ///
    /// <para>
    /// Sans console parente — lancement depuis l'Explorateur, par exemple — l'appel échoue
    /// et l'on n'y touche pas : les écritures partent alors dans le vide, ce qui est
    /// exactement le comportement attendu d'une application sans fenêtre.
    /// </para>
    /// </summary>
    private static void AttachToParentConsole()
    {
        try
        {
            if (!AttachConsole(AttachParentProcess)) return;

            // Les flux standard ont pu être résolus vers Stream.Null avant l'attachement,
            // le processus n'ayant alors aucune console : on les rouvre sur celle qu'il
            // vient d'acquérir.
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
        }
        catch
        {
            // Aucune sortie disponible : l'agent journalise malgré tout dans l'EventLog.
        }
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
