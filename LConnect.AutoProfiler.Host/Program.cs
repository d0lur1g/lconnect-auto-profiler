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

var host = Host.CreateDefaultBuilder(args)
    .UseWindowsService(options =>
    {
        options.ServiceName = "LConnect AutoProfiler";
    })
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

        // Deux formats de profil cohabitent : copie du device store (natif du service)
        // et export L-Connect décodé. Le routeur choisit d'après ce qui est sur le disque.
        services.AddSingleton<DeviceStoreProfileParser>();
        services.AddSingleton<JsonProfileParser>();
        services.AddSingleton<IProfileParser, ProfileParserRouter>();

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
