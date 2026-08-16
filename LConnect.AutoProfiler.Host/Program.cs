using LConnect.AutoProfiler.Application.Services;
using LConnect.AutoProfiler.Core.Interfaces;
using LConnect.AutoProfiler.Host;
using LConnect.AutoProfiler.Infrastructure.FileSystem;
using LConnect.AutoProfiler.Infrastructure.Http;
using LConnect.AutoProfiler.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// --background masque la console et --log-file=<chemin> redirige la sortie ;
// les deux options sont retirées avant la lecture de la configuration.
args = BackgroundMode.Apply(args);

// Volontairement pas de .UseWindowsService() : l'agent détecte l'application au premier
// plan via GetForegroundWindow(), qui ne renvoie jamais rien depuis la session 0 où
// tournent les services. Le rendre hébergeable en service n'offrirait qu'un déploiement
// silencieusement inopérant — il s'installe en tâche planifiée (Scripts/install-autostart.ps1).
var host = Host.CreateDefaultBuilder(args)
    .ConfigureServices((context, services) =>
    {
        var config = context.Configuration;

        // ── Options (binding appsettings.json) ──────────────────────────────
        services.Configure<ProfileRuleOptions>(
            config.GetSection(ProfileRuleOptions.SectionName));

        services.Configure<ProfileParserOptions>(
            config.GetSection(ProfileParserOptions.SectionName));

        services.Configure<LConnectApiOptions>(
            config.GetSection(LConnectApiOptions.SectionName));

        // ── Infrastructure ───────────────────────────────────────────────────
        services.AddSingleton<IWindowMonitor, Win32WindowMonitor>();
        services.AddSingleton<IProfileRuleEngine, ProfileRuleEngine>();

        // Un seul format de profil : l'export L-Connect décodé (data/profiles/<nom>.json),
        // produit par Scripts/import-profile.ps1.
        services.AddSingleton<IProfileParser, JsonProfileParser>();

        // Résout à chaud le chemin HID courant de chaque contrôleur : celui gravé
        // dans un profil exporté devient faux dès un changement de port USB.
        services.AddHttpClient<IControllerRegistry, ControllerRegistry>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(5);
        });

        services.AddHttpClient<ILConnectApiClient, LocalLConnectClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(5);
        });

        // Rechargement à chaud de data/profiles et data/rules/rules.json.
        services.AddHostedService<ProfileFileWatcher>();

        // ── Application (Orchestrateur = BackgroundService) ──────────────────
        services.AddHostedService<ProfileOrchestrator>();
    })
    .ConfigureLogging((context, logging) =>
    {
        logging.ClearProviders();
        logging.AddConsole();
        logging.AddEventLog(settings =>
        {
            settings.SourceName = "LConnect AutoProfiler";
        });
    })
    .Build();

await host.RunAsync();
