using System.Threading.Tasks;
using LConnect.AutoProfiler.Application.Exceptions;
using LConnect.AutoProfiler.Core.Interfaces;
using LConnect.AutoProfiler.Core.Models;
using Microsoft.Extensions.Logging;

namespace LConnect.AutoProfiler.Infrastructure.FileSystem;

/// <summary>
/// Aiguille chaque profil vers le lecteur correspondant à sa forme sur le disque :
///
/// <list type="bullet">
///   <item><c>data/profiles/&lt;nom&gt;/device/…</c> → copie du device store (format natif du service)</item>
///   <item><c>data/profiles/&lt;nom&gt;.json</c> → export L-Connect décodé</item>
/// </list>
///
/// <para>
/// Le device store est privilégié : ses charges utiles sont celles que le service écrit
/// lui-même, donc exactes par construction.
/// </para>
/// </summary>
public sealed class ProfileParserRouter : IProfileParser
{
    private readonly DeviceStoreProfileParser _deviceStore;
    private readonly JsonProfileParser _export;
    private readonly ILogger<ProfileParserRouter> _logger;

    public ProfileParserRouter(
        DeviceStoreProfileParser deviceStore,
        JsonProfileParser export,
        ILogger<ProfileParserRouter> logger)
    {
        _deviceStore = deviceStore;
        _export      = export;
        _logger      = logger;
    }

    public bool ProfileExists(string profileName)
        => _deviceStore.ProfileExists(profileName) || _export.ProfileExists(profileName);

    public Task<LightingProfile> ParseProfileAsync(string profileName)
    {
        if (_deviceStore.ProfileExists(profileName))
            return _deviceStore.ParseProfileAsync(profileName);

        if (_export.ProfileExists(profileName))
            return _export.ParseProfileAsync(profileName);

        _logger.LogDebug("Aucun profil '{Name}' dans l'un ou l'autre format.", profileName);
        throw new ProfileNotFoundException(profileName);
    }

    public void InvalidateProfileCache(string? fileName)
    {
        _deviceStore.InvalidateProfileCache(fileName);
        _export.InvalidateProfileCache(fileName);
    }
}
