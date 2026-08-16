using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LConnect.AutoProfiler.Application.Services;
using LConnect.AutoProfiler.Core.Interfaces;
using LConnect.AutoProfiler.Core.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LConnect.AutoProfiler.Infrastructure.FileSystem;

/// <summary>
/// Surveille <c>data/profiles</c> et <c>data/rules/rules.json</c> et vide les caches
/// concernés dès qu'un fichier change.
///
/// <para>
/// <c>IOptionsMonitor.OnChange</c> ne couvre que <c>appsettings.json</c> : ces deux
/// emplacements ne sont pas des sources de configuration, leurs modifications passaient
/// donc totalement inaperçues et il fallait redémarrer l'agent après chaque retouche.
/// </para>
/// </summary>
public sealed class ProfileFileWatcher : IHostedService, IDisposable
{
    private readonly IProfileParser _parser;
    private readonly IProfileRuleEngine _ruleEngine;
    private readonly IHostEnvironment _env;
    private readonly ProfileParserOptions _parserOptions;
    private readonly ProfileRuleOptions _ruleOptions;
    private readonly ILogger<ProfileFileWatcher> _logger;

    private readonly List<FileSystemWatcher> _watchers = [];

    public ProfileFileWatcher(
        IProfileParser parser,
        IProfileRuleEngine ruleEngine,
        IHostEnvironment env,
        IOptions<ProfileParserOptions> parserOptions,
        IOptions<ProfileRuleOptions> ruleOptions,
        ILogger<ProfileFileWatcher> logger)
    {
        _parser        = parser;
        _ruleEngine    = ruleEngine;
        _env           = env;
        _parserOptions = parserOptions.Value;
        _ruleOptions   = ruleOptions.Value;
        _logger        = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var profilesDir = ResolvePath(_parserOptions.ProfilesDirectory);

        // Exports décodés, à plat.
        Watch(profilesDir, "*.json", name =>
        {
            _parser.InvalidateProfileCache(name);
            _logger.LogInformation("Profil '{Name}' modifié — il sera relu au prochain usage.", name);
        });

        // Copies du device store : arborescence <profil>/device/<md5>/<md5>.0
        Watch(profilesDir, "*.0", name =>
        {
            _parser.InvalidateProfileCache(name);
            _logger.LogInformation("Profil (device store) modifié — relecture au prochain usage.");
        }, includeSubdirectories: true);

        var rulesFile = ResolvePath(_ruleOptions.RulesFile);
        var rulesDir  = Path.GetDirectoryName(rulesFile);
        if (!string.IsNullOrEmpty(rulesDir))
            Watch(rulesDir, Path.GetFileName(rulesFile), _ =>
            {
                _ruleEngine.InvalidateCache();
                _logger.LogInformation("rules.json modifié — règles rechargées au prochain focus.");
            });

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    private void Watch(string directory, string filter, Action<string> onChanged,
                       bool includeSubdirectories = false)
    {
        if (!Directory.Exists(directory))
        {
            _logger.LogWarning("Dossier surveillé absent : '{Dir}' — pas de rechargement à chaud.", directory);
            return;
        }

        var watcher = new FileSystemWatcher(directory, filter)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            IncludeSubdirectories = includeSubdirectories
        };

        // Un enregistrement produit souvent plusieurs événements ; l'invalidation étant
        // idempotente et peu coûteuse, on ne cherche pas à les regrouper.
        void Handler(object _, FileSystemEventArgs e) => Safely(() => onChanged(e.Name ?? string.Empty));

        watcher.Changed += Handler;
        watcher.Created += Handler;
        watcher.Deleted += Handler;
        watcher.Renamed += (_, e) => Safely(() => onChanged(e.Name ?? string.Empty));
        watcher.Error   += (_, e) =>
            _logger.LogError(e.GetException(), "Surveillance de '{Dir}' interrompue.", directory);

        watcher.EnableRaisingEvents = true;
        _watchers.Add(watcher);

        _logger.LogDebug("Surveillance active : {Dir}\\{Filter}", directory, filter);
    }

    private void Safely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            // Une exception dans un handler FileSystemWatcher abat le processus : on la retient ici.
            _logger.LogError(ex, "Échec du traitement d'un changement de fichier.");
        }
    }

    private string ResolvePath(string relativePath)
        => DataPathResolver.Resolve(relativePath, _env.ContentRootPath);

    public void Dispose()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        _watchers.Clear();
    }
}
