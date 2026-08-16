using System;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using LConnect.AutoProfiler.Application.Exceptions;
using LConnect.AutoProfiler.Core.Interfaces;
using LConnect.AutoProfiler.Core.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LConnect.AutoProfiler.Application.Services;

/// <summary>
/// BackgroundService central.
/// Réagit aux changements de fenêtre active et applique le bon profil RGB/ventilation/écran.
///
/// <para>
/// Les changements de focus arrivent sur le thread du moniteur de fenêtres ; ils sont
/// déposés dans un canal et consommés séquentiellement ici. Un seul profil est donc
/// appliqué à la fois, et un enchaînement rapide de changements de focus ne produit que
/// la dernière application utile.
/// </para>
/// </summary>
public sealed class ProfileOrchestrator : BackgroundService
{
    private readonly IWindowMonitor _windowMonitor;
    private readonly IProfileRuleEngine _ruleEngine;
    private readonly IProfileParser _parser;
    private readonly ILConnectApiClient _apiClient;
    private readonly IControllerRegistry _controllers;
    private readonly ILogger<ProfileOrchestrator> _logger;

    /// <summary>
    /// Canal à capacité 1 en mode « la dernière écriture gagne » : si trois fenêtres
    /// défilent pendant l'application d'un profil, seule la dernière sera traitée.
    /// </summary>
    private readonly Channel<string> _focusChanges =
        Channel.CreateBounded<string>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

    private string _lastProfileName = string.Empty;

    public ProfileOrchestrator(
        IWindowMonitor windowMonitor,
        IProfileRuleEngine ruleEngine,
        IProfileParser parser,
        ILConnectApiClient apiClient,
        IControllerRegistry controllers,
        ILogger<ProfileOrchestrator> logger)
    {
        _windowMonitor = windowMonitor;
        _ruleEngine    = ruleEngine;
        _parser        = parser;
        _apiClient     = apiClient;
        _controllers   = controllers;
        _logger        = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await _controllers.PingAsync(stoppingToken))
            _logger.LogWarning(
                "Le service L-Connect ne répond pas au démarrage. L'agent continue et " +
                "retentera à chaque changement de profil.");

        ValidateReferencedProfiles();

        _windowMonitor.OnForegroundProcessChanged += OnForegroundProcessChanged;
        _windowMonitor.StartMonitoring();

        _logger.LogInformation("ProfileOrchestrator started — watching foreground window…");

        try
        {
            await ApplyProfileForProcessAsync(
                _windowMonitor.GetCurrentForegroundProcessName(), stoppingToken);

            await foreach (var processName in _focusChanges.Reader.ReadAllAsync(stoppingToken))
                await ApplyProfileForProcessAsync(processName, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Arrêt demandé — rien à signaler.
        }
        finally
        {
            _windowMonitor.OnForegroundProcessChanged -= OnForegroundProcessChanged;
            _windowMonitor.StopMonitoring();
            _logger.LogInformation("ProfileOrchestrator stopped.");
        }
    }

    private void OnForegroundProcessChanged(object? sender, string processName)
        => _focusChanges.Writer.TryWrite(processName);

    /// <summary>
    /// Signale en une fois les profils cités par rules.json dont le fichier manque.
    /// Sans ça, chaque passage sur l'application concernée produit une erreur isolée,
    /// noyée dans le journal.
    /// </summary>
    private void ValidateReferencedProfiles()
    {
        var missing = _ruleEngine.GetReferencedProfileNames()
            .Where(name => !_parser.ProfileExists(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (missing.Count == 0)
        {
            _logger.LogInformation("Tous les profils référencés par rules.json sont présents.");
            return;
        }

        _logger.LogWarning(
            "{Count} profil(s) référencé(s) par rules.json sont introuvables et seront ignorés : {Names}",
            missing.Count, string.Join(", ", missing));
    }

    private async Task ApplyProfileForProcessAsync(string processName, CancellationToken cancellationToken)
    {
        var displayName = string.IsNullOrEmpty(processName) ? "(bureau/système)" : processName;

        try
        {
            var profileName = _ruleEngine.GetProfileNameForProcess(processName);

            if (string.IsNullOrEmpty(profileName))
            {
                _logger.LogWarning("[Focus] '{Process}' → aucun profil défini (default vide).", displayName);
                return;
            }

            if (string.Equals(profileName, _lastProfileName, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogDebug("[Focus] '{Process}' → '{Profile}' (déjà actif, ignoré)",
                    displayName, profileName);
                return;
            }

            _logger.LogInformation("[Focus] '{Process}' → '{Profile}'", displayName, profileName);

            var profile = await _parser.ParseProfileAsync(profileName);
            await ApplyProfileAsync(profile);

            // Marqué actif seulement après une application complète : si le parsing ou
            // l'envoi échoue, le prochain focus retentera au lieu de croire le profil posé.
            _lastProfileName = profileName;
        }
        catch (ProfileNotFoundException ex)
        {
            _logger.LogError("[Focus] Profil introuvable : {Message}", ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Focus] Erreur inattendue pour '{Process}'", displayName);
        }
    }

    /// <summary>
    /// Applique le profil par étapes successives, chacune attendue avant la suivante.
    /// Les deux formats de profil coexistent ici : le format d'export produit des types
    /// groupés (<c>LightingSetting</c>, <c>SetFanSpeed</c>), le device store des types
    /// unitaires (<c>LightingPort0..7</c>, <c>FanGroupSpeed0..3</c>) — le classement les
    /// traite indifféremment.
    /// </summary>
    private async Task ApplyProfileAsync(LightingProfile profile)
    {
        var stages = profile.Devices
            .GroupBy(ApplyStage)
            .OrderBy(group => group.Key);

        foreach (var stage in stages)
        {
            // Les appareils d'une même étape sont indépendants : rien n'impose de les
            // sérialiser entre eux.
            await Task.WhenAll(stage.Select(device => _apiClient.ApplyAsync(device)));

            // Le MergeOrder du format d'export vit hors de la liste des appareils.
            if (stage.Key == StageTopology && profile.MergeOrder is not null)
                await _apiClient.SendMergeOrderAsync(
                    profile.MergeOrder.DevicePath ?? string.Empty, profile.MergeOrder);
        }
    }

    private const int StageTopology         = 0;   // nombre de ventilateurs, ordre de fusion
    private const int StageLighting         = 1;
    private const int StageFans             = 2;
    private const int StageScreenRotation   = 3;
    private const int StageScreenBrightness = 4;
    private const int StageScreenConfig     = 5;
    private const int StageUnknown          = 6;

    /// <summary>
    /// Étape à laquelle appartient un type de réglage. La topologie passe en premier —
    /// elle conditionne le nombre de LED par port — et le contenu de l'écran en dernier :
    /// <c>ScreenConfigJson</c> relance le rendu de la page, autant qu'il voie l'état final.
    /// Les trois réglages d'écran ont chacun leur étape, l'ordre entre eux comptant.
    /// </summary>
    private static int ApplyStage(DeviceConfig device)
    {
        var type = device.DeviceType;

        if (type is "FanQuantity" or "MergeOrder")
            return StageTopology;

        if (type is "LightingSetting" or "ScreenLEDLighting" or "FanLEDLighting"
            || type.StartsWith("LightingPort", StringComparison.Ordinal))
            return StageLighting;

        if (type is "SetFanSpeed" or "PumpSpeed" or "FanSpeed"
            || type.StartsWith("FanGroupSpeed", StringComparison.Ordinal))
            return StageFans;

        return type switch
        {
            "ScreenRotation"   => StageScreenRotation,
            "ScreenBrightness" => StageScreenBrightness,
            "ScreenConfigJson" => StageScreenConfig,
            _                  => StageUnknown
        };
    }
}
