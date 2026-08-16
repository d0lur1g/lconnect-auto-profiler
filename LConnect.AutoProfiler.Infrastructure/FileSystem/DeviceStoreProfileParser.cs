using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using LConnect.AutoProfiler.Application.Exceptions;
using LConnect.AutoProfiler.Core.Interfaces;
using LConnect.AutoProfiler.Core.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LConnect.AutoProfiler.Infrastructure.FileSystem;

/// <summary>
/// Lit un profil au format « device store », c'est-à-dire une copie de
/// <c>%ProgramData%\Lian-Li\L-Connect 3\device\</c> :
///
/// <code>
/// data/profiles/&lt;profil&gt;/device/&lt;md5(devicePath)&gt;/&lt;md5(type)&gt;.0
/// </code>
///
/// <para>
/// Chaque fichier est du JSON compressé en gzip de la forme
/// <c>{"DeviceID":…,"Type":…,"Data":…}</c>, où <c>Data</c> est **exactement** le corps
/// attendu par <c>?action=Device&amp;type=&lt;Type&gt;</c>. C'est le format que le service
/// écrit lui-même et rejoue au démarrage : le reprendre tel quel supprime toute
/// réinterprétation, là où le format d'export impose de reconstruire les charges utiles.
/// </para>
/// <para>
/// Le <c>DeviceID</c> stocké est celui du jour de la capture ; il ne sert donc qu'à
/// reconnaître de quel appareil il s'agit. Le chemin réellement utilisé est résolu à
/// chaud, comme pour tout le reste.
/// </para>
/// </summary>
public sealed class DeviceStoreProfileParser : IProfileParser
{
    private readonly ProfileParserOptions _options;
    private readonly IHostEnvironment _env;
    private readonly ILogger<DeviceStoreProfileParser> _logger;

    private readonly Dictionary<string, LightingProfile> _cache
        = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public DeviceStoreProfileParser(
        IOptions<ProfileParserOptions> options,
        IHostEnvironment env,
        ILogger<DeviceStoreProfileParser> logger)
    {
        _options = options.Value;
        _env     = env;
        _logger  = logger;
    }

    public bool ProfileExists(string profileName)
        => Directory.Exists(Path.Combine(ProfileDirectory(profileName), "device"));

    public Task<LightingProfile> ParseProfileAsync(string profileName)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(profileName, out var cached))
                return Task.FromResult(cached);
        }

        var deviceRoot = Path.Combine(ProfileDirectory(profileName), "device");
        if (!Directory.Exists(deviceRoot))
            throw new ProfileNotFoundException(profileName);

        var profile = new LightingProfile { ProfileName = profileName };
        var skipped = 0;

        foreach (var deviceDir in Directory.EnumerateDirectories(deviceRoot))
        foreach (var file in Directory.EnumerateFiles(deviceDir, "*.0"))
        {
            var setting = ReadSetting(file);
            if (setting is null) { skipped++; continue; }

            var (deviceId, type, data) = setting.Value;
            var controllerTypeId = ResolveControllerTypeId(deviceId);

            if (controllerTypeId is null)
            {
                // Appareil capturé à l'époque mais absent du matériel géré : on ignore
                // sans bruit inutile, c'est le cas d'une capture faite sur une autre config.
                _logger.LogDebug("[{Profile}] appareil inconnu ignoré ({Type}).", profileName, type);
                skipped++;
                continue;
            }

            profile.Devices.Add(new DeviceConfig
            {
                DevicePath       = deviceId,
                ControllerTypeId = controllerTypeId.Value,
                DeviceType       = type,
                RawPayload       = data
            });
        }

        if (profile.Devices.Count == 0)
            throw new InvalidDataException(
                $"Le profil '{profileName}' ne contient aucun réglage exploitable.");

        WarnOnMissingScreenMedia(profileName, profile);

        _logger.LogInformation(
            "Profil '{Name}' (device store) : {Count} réglage(s){Skipped}.",
            profileName, profile.Devices.Count,
            skipped > 0 ? $", {skipped} ignoré(s)" : string.Empty);

        lock (_lock)
        {
            _cache[profileName] = profile;
        }

        return Task.FromResult(profile);
    }

    public void InvalidateProfileCache(string? fileName)
    {
        lock (_lock)
        {
            // Le nom transmis est celui d'un fichier interne au profil (un .0 quelconque) :
            // il ne permet pas de remonter au profil concerné, on vide donc tout.
            _cache.Clear();
        }
    }

    // =========================================================================

    private string ProfileDirectory(string profileName)
        => Path.Combine(DataPathResolver.Resolve(_options.ProfilesDirectory, _env.ContentRootPath),
                        profileName);

    private (string DeviceId, string Type, string Data)? ReadSetting(string file)
    {
        try
        {
            using var input = File.OpenRead(file);
            using var gzip  = new GZipStream(input, CompressionMode.Decompress);
            using var buffer = new MemoryStream();
            gzip.CopyTo(buffer);

            var json = Encoding.UTF8.GetString(buffer.ToArray());
            var node = JsonNode.Parse(json);

            var deviceId = node?["DeviceID"]?.GetValue<string>();
            var type     = node?["Type"]?.GetValue<string>();
            var data     = node?["Data"];

            if (string.IsNullOrEmpty(deviceId) || string.IsNullOrEmpty(type) || data is null)
            {
                _logger.LogWarning("Réglage illisible ignoré : {File}", file);
                return null;
            }

            return (deviceId, type, data.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Réglage illisible ignoré : {File}", file);
            return null;
        }
    }

    /// <summary>
    /// Le <c>DeviceID</c> vaut soit un nom de produit (<c>Galahad2LCDV2</c>), soit un chemin
    /// HID dont on extrait le couple VID/PID — le suffixe d'instance, lui, change au gré
    /// des ports USB.
    /// </summary>
    private static int? ResolveControllerTypeId(string deviceId)
    {
        if (deviceId.Equals("Galahad2LCDV2", StringComparison.OrdinalIgnoreCase))
            return ControllerTypeIds.Galahad2LcdV2;

        var id = deviceId.ToLowerInvariant();

        if (id.Contains("vid_0416") && id.Contains("pid_7395"))
            return ControllerTypeIds.Galahad2LcdV2;

        if (id.Contains("vid_0cf2") && id.Contains("pid_a102"))
            return ControllerTypeIds.SlInfinity;

        return null;
    }

    /// <summary>
    /// Un thème d'écran de type <c>Image</c> pointe vers un fichier importé dans L-Connect.
    /// S'il a disparu, l'écran n'affiche plus que la couleur de fond, sans le moindre
    /// message — d'où cet avertissement explicite.
    /// </summary>
    private void WarnOnMissingScreenMedia(string profileName, LightingProfile profile)
    {
        foreach (var device in profile.Devices)
        {
            if (device.DeviceType != "ScreenConfigJson" || device.RawPayload is null)
                continue;

            // RawPayload est une chaîne JSON contenant elle-même du JSON.
            var inner = JsonNode.Parse(device.RawPayload)?.GetValue<string>();
            if (inner is null) continue;

            foreach (var screen in JsonNode.Parse(inner)?["Screens"]?.AsArray() ?? [])
            {
                var path = screen?["Theme"]?["Path"]?.GetValue<string>();
                if (string.IsNullOrEmpty(path)) continue;

                if (!Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsFile)
                    continue;

                if (!File.Exists(uri.LocalPath))
                    _logger.LogWarning(
                        "[{Profile}] média d'écran introuvable : {Path}. L'écran se limitera " +
                        "à la couleur de fond tant que ce fichier n'aura pas été redéposé.",
                        profileName, uri.LocalPath);
            }
        }
    }
}
