using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LConnect.AutoProfiler.Core.Interfaces;
using LConnect.AutoProfiler.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LConnect.AutoProfiler.Infrastructure.Http;

public sealed class LocalLConnectClient : ILConnectApiClient
{
    private readonly HttpClient _http;
    private readonly IControllerRegistry _controllers;
    private readonly LConnectApiOptions _options;
    private readonly ILogger<LocalLConnectClient> _logger;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = null,
        WriteIndented = false
    };

    /// <summary>
    /// L-Connect envoie exactement <c>application/json;charset=UTF-8</c> (cf. captures
    /// <c>_HTTP_REQUEST/http_*.txt</c>). On reproduit l'en-tête à l'identique.
    /// </summary>
    private static readonly MediaTypeHeaderValue JsonMediaType =
        new("application/json") { CharSet = "UTF-8" };

    public LocalLConnectClient(
        HttpClient http,
        IControllerRegistry controllers,
        IOptions<LConnectApiOptions> options,
        ILogger<LocalLConnectClient> logger)
    {
        _http = http;
        _controllers = controllers;
        _options = options.Value;
        _logger = logger;
    }

    public async Task ApplyAsync(DeviceConfig config)
    {
        // Profils au format « device store » : la charge utile est déjà celle que le
        // service persiste pour ce type, on la transmet sans la retoucher.
        if (config.RawPayload is not null)
        {
            await SendAsync(config.ControllerTypeId, config.DeviceType, config.RawPayload);
            return;
        }

        object payload = config.DeviceType switch
        {
            "LightingSetting" => config.Settings
                ?? throw new InvalidOperationException("Settings requis pour LightingSetting"),

            "ScreenLEDLighting" => AioLightingPayload.From(
                config.AioLighting
                ?? throw new InvalidOperationException("AioLighting requis pour ScreenLEDLighting")),

            "SetFanSpeed" => config.FanGroups
                ?? throw new InvalidOperationException("FanGroups requis pour SetFanSpeed"),

            "PumpSpeed" or "FanSpeed" => config.FanCurve
                ?? throw new InvalidOperationException($"FanCurve requis pour {config.DeviceType}"),

            // Écran GA II LCD — corps = chaîne JSON, sérialisée telle quelle.
            "ScreenConfigJson" => config.ScreenConfigJson
                ?? throw new InvalidOperationException("ScreenConfigJson requis"),

            // Écran GA II LCD — corps = entier nu (ex. « 75 », « 0 »).
            "ScreenBrightness" => config.ScreenBrightness
                ?? throw new InvalidOperationException("ScreenBrightness requis"),

            "ScreenRotation" => config.ScreenRotation
                ?? throw new InvalidOperationException("ScreenRotation requis"),

            _ => throw new NotSupportedException($"DeviceType inconnu : {config.DeviceType}")
        };

        var json = JsonSerializer.Serialize(payload, JsonOpts);
        await SendAsync(config.ControllerTypeId, config.DeviceType, json);
    }

    public async Task SendMergeOrderAsync(string devicePath, MergeOrderConfig mergeOrder)
    {
        var json = JsonSerializer.Serialize(mergeOrder.DeviceOrder, JsonOpts);
        await SendAsync(mergeOrder.ControllerTypeId, "MergeOrder", json);

        // NOTE : le POST LightingSetting du MergeOrder a été supprimé.
        // Il écrasait le LightingSetting GA II appliqué juste avant et éteignait les LEDs.
    }

    /// <summary>
    /// Résout le chemin HID courant du contrôleur, poste la charge utile, et retente
    /// une fois après resynchronisation si l'envoi échoue — c'est le cas typique quand
    /// l'appareil a changé de port USB depuis la dernière résolution.
    /// </summary>
    private async Task SendAsync(int controllerTypeId, string type, string json)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var devicePath = await _controllers.ResolveDevicePathAsync(controllerTypeId);

            if (string.IsNullOrEmpty(devicePath))
            {
                if (attempt == 1)
                {
                    _controllers.Invalidate();
                    continue;
                }

                _logger.LogWarning("✗ [{Type}] {Name} non connecté — commande abandonnée.",
                    type, ControllerTypeIds.ToName(controllerTypeId));
                return;
            }

            var encodedPath = Uri.EscapeDataString(
                Convert.ToBase64String(Encoding.UTF8.GetBytes(devicePath)));
            var url = $"{_options.BaseUrl}?action=Device&devicePath={encodedPath}&type={type}";

            _logger.LogDebug("POST {Url} | Payload: {Payload}", url, json);

            if (await TryPostAsync(url, json, type, devicePath, isLastAttempt: attempt == 2))
                return;

            // Échec : le chemin résolu est peut-être périmé, on resynchronise avant de retenter.
            _controllers.Invalidate();
        }
    }

    private async Task<bool> TryPostAsync(
        string url, string json, string type, string devicePath, bool isLastAttempt)
    {
        try
        {
            using var content = new StringContent(json, Encoding.UTF8);
            content.Headers.ContentType = JsonMediaType;

            using var response = await _http.PostAsync(url, content);

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation("✓ [{Type}] OK — {Path}", type, devicePath);
                return true;
            }

            var body = await response.Content.ReadAsStringAsync();
            Log(isLastAttempt, "✗ [{Type}] HTTP {Status} — {Body}",
                type, (int)response.StatusCode, body);
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log(isLastAttempt, "✗ [{Type}] L-Connect injoignable à {Url}", type, _options.BaseUrl);
            return false;
        }
    }

    /// <summary>Une première tentative ratée n'est qu'un avertissement de debug ; la seconde est une vraie erreur.</summary>
    private void Log(bool isLastAttempt, string message, params object?[] args)
    {
        if (isLastAttempt)
            _logger.LogError(message, args);
        else
            _logger.LogDebug(message, args);
    }
}
