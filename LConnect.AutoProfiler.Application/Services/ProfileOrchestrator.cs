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
    /// Applique le profil dans l'ordre :
    ///
    ///   ÉTAPE 1 — Éclairage (GA II + AIO en parallèle)
    ///     LightingSetting   (GA II)
    ///     ScreenLEDLighting (AIO)
    ///
    ///   ÉTAPE 2 — MergeOrder (si présent dans le profil)
    ///
    ///   ÉTAPE 3 — Ventilateurs (GA II + AIO en parallèle)
    ///     SetFanSpeed (GA II)
    ///     PumpSpeed   (AIO)
    ///     FanSpeed    (AIO)
    ///
    ///   ÉTAPE 4 — Écran GA II LCD, séquentiel
    ///     ScreenRotation → ScreenBrightness → ScreenConfigJson
    ///     La configuration passe en dernier : c'est elle qui relance le rendu de la page.
    /// </summary>
    private async Task ApplyProfileAsync(LightingProfile profile)
    {
        // Étape 1 : éclairage
        var lightingDevices = profile.Devices
            .Where(d => d.DeviceType is "LightingSetting" or "ScreenLEDLighting")
            .ToList();

        if (lightingDevices.Count > 0)
            await Task.WhenAll(lightingDevices.Select(d => _apiClient.ApplyAsync(d)));

        // Étape 2 : MergeOrder
        if (profile.MergeOrder is not null)
        {
            var devicePath = profile.MergeOrder.DevicePath ?? string.Empty;
            await _apiClient.SendMergeOrderAsync(devicePath, profile.MergeOrder);
        }

        // Étape 3 : ventilateurs
        var fanDevices = profile.Devices
            .Where(d => d.DeviceType is "SetFanSpeed" or "PumpSpeed" or "FanSpeed")
            .ToList();

        if (fanDevices.Count > 0)
            await Task.WhenAll(fanDevices.Select(d => _apiClient.ApplyAsync(d)));

        // Étape 4 : écran
        foreach (var type in ScreenApplyOrder)
        {
            var device = profile.Devices.FirstOrDefault(d => d.DeviceType == type);
            if (device is not null)
                await _apiClient.ApplyAsync(device);
        }
    }

    private static readonly string[] ScreenApplyOrder =
        ["ScreenRotation", "ScreenBrightness", "ScreenConfigJson"];
}
