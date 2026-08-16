using System.Text;
using System.Text.Json;
using LConnect.AutoProfiler.Core.Interfaces;
using LConnect.AutoProfiler.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LConnect.AutoProfiler.Infrastructure.Http;

/// <summary>
/// Interroge le service L-Connect pour connaître les contrôleurs connectés et leur
/// chemin HID courant.
///
/// <para>
/// <c>POST /?action=SyncControllerList</c> renvoie un dictionnaire
/// <c>{ "&lt;devicePath&gt;": &lt;controllerTypeId&gt; }</c>, par exemple :
/// </para>
/// <code>
/// {
///   "\\\\?\\hid#vid_0cf2&amp;pid_a102&amp;mi_01#9&amp;394dce72&amp;0&amp;0000#{4d1e55b2-…}": 16789504,
///   "\\\\?\\hid#vid_0416&amp;pid_7395&amp;mi_01#8&amp;30b66ab3&amp;0&amp;0000#{4d1e55b2-…}": 16846849
/// }
/// </code>
/// <para>
/// La liste est mise en cache et rafraîchie soit à l'expiration du TTL, soit sur
/// invalidation explicite (déclenchée par le client HTTP quand un envoi échoue).
/// </para>
/// </summary>
public sealed class ControllerRegistry : IControllerRegistry
{
    private readonly HttpClient _http;
    private readonly LConnectApiOptions _options;
    private readonly ILogger<ControllerRegistry> _logger;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<int, string>? _byTypeId;
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;

    public ControllerRegistry(
        HttpClient http,
        IOptions<LConnectApiOptions> options,
        ILogger<ControllerRegistry> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var body = await PostAsync("Ping", cancellationToken);
            // Le service répond la chaîne JSON "OK".
            var ok = body is not null && body.Contains("OK", StringComparison.OrdinalIgnoreCase);

            if (!ok)
                _logger.LogWarning("Ping L-Connect : réponse inattendue « {Body} ».", body);

            return ok;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogError(
                "Service L-Connect injoignable sur {Url}. Vérifie que le service Windows " +
                "« LConnectService » est démarré.", _options.BaseUrl);
            return false;
        }
    }

    public async Task<string?> ResolveDevicePathAsync(
        int controllerTypeId, CancellationToken cancellationToken = default)
    {
        var map = await GetOrRefreshAsync(cancellationToken);

        if (map is not null && map.TryGetValue(controllerTypeId, out var path))
            return path;

        _logger.LogWarning(
            "Contrôleur {Name} ({TypeId}) absent de la liste du service — appareil débranché ?",
            ControllerTypeIds.ToName(controllerTypeId), controllerTypeId);
        return null;
    }

    public void Invalidate()
    {
        _lastRefresh = DateTimeOffset.MinValue;
        _logger.LogDebug("ControllerRegistry : cache invalidé, resynchronisation au prochain accès.");
    }

    private async Task<Dictionary<int, string>?> GetOrRefreshAsync(CancellationToken cancellationToken)
    {
        var ttl = TimeSpan.FromSeconds(Math.Max(1, _options.ControllerListTtlSeconds));

        if (_byTypeId is not null && DateTimeOffset.UtcNow - _lastRefresh < ttl)
            return _byTypeId;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Un autre appelant a pu rafraîchir pendant l'attente.
            if (_byTypeId is not null && DateTimeOffset.UtcNow - _lastRefresh < ttl)
                return _byTypeId;

            var body = await PostAsync("SyncControllerList", cancellationToken);
            if (string.IsNullOrWhiteSpace(body))
            {
                _logger.LogWarning("SyncControllerList : réponse vide.");
                return _byTypeId;
            }

            var raw = JsonSerializer.Deserialize<Dictionary<string, int>>(body);
            if (raw is null)
            {
                _logger.LogWarning("SyncControllerList : réponse illisible « {Body} ».", Truncate(body));
                return _byTypeId;
            }

            var map = new Dictionary<int, string>();
            foreach (var (devicePath, typeId) in raw)
            {
                // Deux contrôleurs du même type : on garde le premier et on le signale,
                // le profil n'a pas de quoi les distinguer.
                if (map.TryGetValue(typeId, out var existing))
                {
                    _logger.LogWarning(
                        "Deux contrôleurs {Name} détectés ; « {Kept} » retenu, « {Ignored} » ignoré.",
                        ControllerTypeIds.ToName(typeId), existing, devicePath);
                    continue;
                }

                map[typeId] = devicePath;
            }

            _byTypeId = map;
            _lastRefresh = DateTimeOffset.UtcNow;

            foreach (var (typeId, devicePath) in map)
                _logger.LogInformation("Contrôleur détecté : {Name} → {Path}",
                    ControllerTypeIds.ToName(typeId), devicePath);

            return _byTypeId;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogError(ex, "Échec de la synchronisation de la liste des contrôleurs.");
            return _byTypeId;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> PostAsync(string action, CancellationToken cancellationToken)
    {
        var url = $"{_options.BaseUrl}?action={action}";

        // Le service n'accepte que POST ; le corps est ignoré pour ces actions.
        using var content = new StringContent(string.Empty, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(url, content, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("{Action} : HTTP {Status}.", action, (int)response.StatusCode);
            return null;
        }

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static string Truncate(string value, int max = 200)
        => value.Length <= max ? value : value[..max] + "…";
}
