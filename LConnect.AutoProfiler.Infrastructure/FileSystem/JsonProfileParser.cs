using System;
using System.Collections.Generic;
using System.IO;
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
/// Lit un fichier JSON fully_decoded L-Connect et construit le LightingProfile :
/// Datas[MainType=0, SubType=16789504] (GA II) → LightingSetting + SetFanSpeed
/// Datas[MainType=0, SubType=16846849] (AIO)  → ScreenLEDLighting + PumpSpeed + FanSpeed
/// Datas[MainType=2, SubType=0]               → MergeOrder + LightingSetting (type HTTP)
/// </summary>
public sealed class JsonProfileParser : IProfileParser
{
    private const int MainTypeDevice = 0;
    private const int MainTypeMerge  = 2;

    // Le SubType d'un bloc Datas[] est exactement le ControllerTypeID renvoyé par
    // l'API du service (action=SyncControllerList) : c'est ce qui permet de rattacher
    // un bloc de profil au chemin HID réellement connecté.
    private const int SubTypeGaII    = ControllerTypeIds.SlInfinity;    // 16789504
    private const int SubTypeAio     = ControllerTypeIds.Galahad2LcdV2; // 16846849

    private readonly ProfileParserOptions _options;
    private readonly IHostEnvironment     _env;
    private readonly ILogger              _logger;

    private readonly Dictionary<string, LightingProfile> _profileCache
        = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>Le service attend du JSON compact, sans indentation.</summary>
    private static readonly System.Text.Json.JsonSerializerOptions CompactJson
        = new() { WriteIndented = false };

    /// <summary>
    /// GA II : port pair (Inner) → Speed=1, port impair (Outer) → Speed=255.
    /// L’API GA II (LightingSetting) interprète Speed comme un délai inverse :
    /// 1 = animation maximale, 255 = plus lent mais fonctionnel.
    /// </summary>
    private static int GetGaIISpeed(int port) => (port % 2 == 0) ? 1 : 255;

    public JsonProfileParser(
        IOptions<ProfileParserOptions> options,
        IHostEnvironment               env,
        ILogger<JsonProfileParser>     logger)
    {
        _options = options.Value;
        _env     = env;
        _logger  = logger;
    }

    public async Task<LightingProfile> ParseProfileAsync(string profileName)
    {
        lock (_lock)
        {
            if (_profileCache.TryGetValue(profileName, out var cached))
            {
                _logger.LogDebug("JsonProfileParser: profil '{Name}' servi depuis le cache.", profileName);
                return cached;
            }
        }

        var dir      = ResolvePath(_options.ProfilesDirectory);
        var filePath = Path.Combine(dir, $"{profileName}.json");

        if (!File.Exists(filePath))
            throw new ProfileNotFoundException(profileName);

        var json = await File.ReadAllTextAsync(filePath);
        var root = JsonNode.Parse(json) ?? throw new InvalidDataException("Invalid JSON.");
        var profile = new LightingProfile { ProfileName = profileName };

        var datasNode    = root["Datas"]?.AsArray() ?? new JsonArray();
        string gaIIDevicePath = string.Empty;

        foreach (var dataEntry in datasNode)
        {
            if (dataEntry is null) continue;

            var mainType = dataEntry["MainType"]?.GetValue<int>() ?? -1;
            var subType  = dataEntry["SubType"]?.GetValue<int>()  ?? -1;

            if (mainType == MainTypeDevice && subType == SubTypeGaII)
            {
                var path = dataEntry["Metadata"]?.GetValue<string>() ?? string.Empty;
                if (!string.IsNullOrEmpty(path))
                    gaIIDevicePath = path;
                ParseGaII(dataEntry, profile);
            }
            else if (mainType == MainTypeDevice && subType == SubTypeAio)
                ParseAio(dataEntry, profile);
            else if (mainType == MainTypeMerge)
                ParseMerge(dataEntry, profile, gaIIDevicePath);
        }

        if (profile.MergeOrder is not null && string.IsNullOrEmpty(profile.MergeOrder.DevicePath))
            profile.MergeOrder.DevicePath = gaIIDevicePath;

        _logger.LogInformation(
            "Profile '{Name}' parsed: {DeviceCount} device(s), MergeOrder={HasMerge}.",
            profileName, profile.Devices.Count, profile.MergeOrder is not null);

        lock (_lock)
        {
            _profileCache[profileName] = profile;
        }

        return profile;
    }

    public bool ProfileExists(string profileName)
        => File.Exists(Path.Combine(ResolvePath(_options.ProfilesDirectory), $"{profileName}.json"));

    public void InvalidateProfileCache(string? fileName)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                _profileCache.Clear();
                _logger.LogInformation("JsonProfileParser: cache complet des profils vidé.");
                return;
            }

            if (!fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                _profileCache.Clear();
                _logger.LogInformation("JsonProfileParser: changement non-JSON détecté, cache complet vidé.");
                return;
            }

            var profileName = Path.GetFileNameWithoutExtension(fileName);
            if (_profileCache.Remove(profileName))
                _logger.LogInformation("JsonProfileParser: cache invalidé pour le profil '{Name}'.", profileName);
            else
                _logger.LogDebug("JsonProfileParser: aucun cache pour le profil '{Name}' à invalider.", profileName);
        }
    }

    // =========================================================================
    // GA II
    // =========================================================================

    private void ParseGaII(JsonNode dataEntry, LightingProfile profile)
    {
        var devicePath  = dataEntry["Metadata"]?.GetValue<string>() ?? string.Empty;
        var subProfiles = dataEntry["Data"]?["SubProfiles"]?.AsArray();
        if (subProfiles is null || subProfiles.Count == 0) return;

        var lightingConfig = new DeviceConfig
        {
            DevicePath       = devicePath,
            ControllerTypeId = SubTypeGaII,
            DeviceType       = "LightingSetting",
            Settings         = new List<LightingSetting>()
        };

        var fanConfig = new DeviceConfig
        {
            DevicePath       = devicePath,
            ControllerTypeId = SubTypeGaII,
            DeviceType       = "SetFanSpeed",
            FanGroups        = new List<FanGroupConfig>()
        };

        int groupIndex = 0;
        foreach (var groupNode in subProfiles)
        {
            if (groupNode is null) { groupIndex++; continue; }

            var groupName        = groupNode["GroupName"]?.GetValue<string>()  ?? string.Empty;
            var isIndividual     = groupNode["IsIndividualMode"]?.GetValue<bool>() ?? false;
            var lightingMode     = groupNode["LightingMode"]?.GetValue<int>()      ?? 0;
            var lightingModeInner= groupNode["LightingModeInner"]?.GetValue<int>() ?? 0;
            var lightingModeOuter= groupNode["LightingModeOuter"]?.GetValue<int>() ?? 0;

            var activeInner = isIndividual ? lightingModeInner : lightingMode;
            var activeOuter = isIndividual ? lightingModeOuter : lightingMode;

            _logger.LogDebug(
                "GA II Group[{Index}] '{Name}': IsIndividual={Ind} LightingMode={Mode} Inner={Inner} Outer={Outer}",
                groupIndex, groupName, isIndividual, lightingMode, activeInner, activeOuter);

            if (groupIndex == 0)
            {
                lightingConfig.IsIndividualMode  = isIndividual;
                lightingConfig.LightingMode      = lightingMode;
                lightingConfig.LightingModeInner = lightingModeInner;
                lightingConfig.LightingModeOuter = lightingModeOuter;
            }

            var allSettings = groupNode["LightingSettings"]?.AsObject();
            if (allSettings is not null)
            {
                int portInner = groupIndex * 2;
                int portOuter = groupIndex * 2 + 1;

                lightingConfig.Settings!.Add(
                    ExtractActiveLightingSetting(allSettings, activeInner, port: portInner, label: $"{groupName} Inner"));
                lightingConfig.Settings!.Add(
                    ExtractActiveLightingSetting(allSettings, activeOuter, port: portOuter, label: $"{groupName} Outer"));
            }

            var rpmSetting = groupNode["RPMSetting"];
            if (rpmSetting is not null)
            {
                var activeMode = rpmSetting["Mode"]?.GetValue<int>() ?? 1;
                var fanCurve = ExtractActiveFanCurve(
                    rpmSetting["Profiles"]?.AsObject(), activeMode, groupName,
                    defaultMinSpeed: 210, isGaII: true);
                if (fanCurve is not null)
                    fanConfig.FanGroups!.Add(new FanGroupConfig { FanGroupIndex = groupIndex, Config = fanCurve });
            }

            groupIndex++;
        }

        if (lightingConfig.Settings!.Count > 0)
            profile.Devices.Add(lightingConfig);

        if (fanConfig.FanGroups!.Count > 0)
            profile.Devices.Add(fanConfig);
    }

    // =========================================================================
    // AIO
    // =========================================================================

    private void ParseAio(JsonNode dataEntry, LightingProfile profile)
    {
        var devicePath = dataEntry["Metadata"]?.GetValue<string>() ?? string.Empty;
        var data       = dataEntry["Data"];
        if (data is null) return;

        var screenProfiles   = data["ScreenLEDProfiles"]?.AsObject();
        var activeScreenMode = data["ScreenLEDMode"]?.GetValue<int>() ?? 1;
        var aioLighting      = ExtractAioLighting(screenProfiles, activeScreenMode);
        if (aioLighting is not null)
            profile.Devices.Add(new DeviceConfig
            {
                DevicePath       = devicePath,
                ControllerTypeId = SubTypeAio,
                DeviceType       = "ScreenLEDLighting",
                AioLighting      = aioLighting
            });

        var pumpSetting  = data["Pump"];
        var activePumpMode = pumpSetting?["Mode"]?.GetValue<int>() ?? 10;
        var pumpCurve    = ExtractActiveFanCurve(
            pumpSetting?["Profiles"]?.AsObject(), activePumpMode, "Pump",
            defaultMinSpeed: 0, isGaII: false);
        if (pumpCurve is not null)
            profile.Devices.Add(new DeviceConfig
            {
                DevicePath       = devicePath,
                ControllerTypeId = SubTypeAio,
                DeviceType       = "PumpSpeed",
                FanCurve         = pumpCurve
            });

        var fanSetting   = data["Fan"];
        var activeFanMode = fanSetting?["Mode"]?.GetValue<int>() ?? 1;
        var fanCurve     = ExtractActiveFanCurve(
            fanSetting?["Profiles"]?.AsObject(), activeFanMode, "AIO Fan",
            defaultMinSpeed: 0, isGaII: false);
        if (fanCurve is not null)
            profile.Devices.Add(new DeviceConfig
            {
                DevicePath       = devicePath,
                ControllerTypeId = SubTypeAio,
                DeviceType       = "FanSpeed",
                FanCurve         = fanCurve
            });

        ParseScreen(data, devicePath, profile);
    }

    // =========================================================================
    // Écran GA II LCD
    // =========================================================================

    /// <summary>
    /// Extrait le contenu affiché par l'écran GA II.
    ///
    /// <para>
    /// Le service ne reçoit pas d'image : il rend <c>ScreenConfigJson</c> dans un
    /// navigateur CEF hors écran (480×480) puis encode le résultat en H.264 vers
    /// l'écran. Basculer de thème revient donc simplement à poster un nouveau JSON.
    /// </para>
    /// <para>
    /// L'ordre d'émission compte : rotation et luminosité d'abord, configuration
    /// ensuite — c'est elle qui déclenche le rechargement de la page.
    /// </para>
    /// </summary>
    private void ParseScreen(JsonNode data, string devicePath, LightingProfile profile)
    {
        var rotationNode = data["ScreenRotation"];
        if (rotationNode is not null && rotationNode.GetValueKind() != System.Text.Json.JsonValueKind.Null)
            profile.Devices.Add(new DeviceConfig
            {
                DevicePath       = devicePath,
                ControllerTypeId = SubTypeAio,
                DeviceType       = "ScreenRotation",
                ScreenRotation   = rotationNode.GetValue<int>()
            });

        var brightnessNode = data["ScreenBrightness"];
        if (brightnessNode is not null && brightnessNode.GetValueKind() != System.Text.Json.JsonValueKind.Null)
            profile.Devices.Add(new DeviceConfig
            {
                DevicePath       = devicePath,
                ControllerTypeId = SubTypeAio,
                DeviceType       = "ScreenBrightness",
                ScreenBrightness = Math.Clamp(brightnessNode.GetValue<int>(), 0, 100)
            });

        var configNode = data["ScreenConfigJson"];
        if (configNode is null || configNode.GetValueKind() == System.Text.Json.JsonValueKind.Null)
        {
            _logger.LogDebug("[Écran] Aucun ScreenConfigJson dans le profil — écran laissé tel quel.");
            return;
        }

        // L'API attend une chaîne contenant du JSON compact. Selon la version de
        // L-Connect qui a produit l'export, le champ est déjà cette chaîne (2.1.23) ou
        // l'objet correspondant (2.1.20). Confondre les deux produirait un double
        // encodage, que le service accepte sans broncher mais n'affiche pas.
        var configJson = configNode.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? configNode.GetValue<string>()
            : configNode.ToJsonString(CompactJson);

        WarnOnMissingScreenMedia(JsonNode.Parse(configJson));

        profile.Devices.Add(new DeviceConfig
        {
            DevicePath       = devicePath,
            ControllerTypeId = SubTypeAio,
            DeviceType       = "ScreenConfigJson",
            ScreenConfigJson = configJson
        });

        _logger.LogDebug("[Écran] ScreenConfigJson ({Length} caractères) : {Json}",
            configJson.Length, configJson);
    }

    /// <summary>
    /// Un thème de type <c>Image</c> pointe vers un fichier de
    /// <c>%ProgramData%\Lian-Li\L-Connect 3\uploaded\wmsq\</c>. S'il a disparu, l'écran
    /// reste noir sans le moindre message — d'où cet avertissement explicite.
    /// </summary>
    private void WarnOnMissingScreenMedia(JsonNode? configNode)
    {
        var screens = configNode?["Screens"]?.AsArray();
        if (screens is null) return;

        foreach (var screen in screens)
        {
            var path = screen?["Theme"]?["Path"]?.GetValue<string>();
            if (string.IsNullOrEmpty(path)) continue;

            if (!Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsFile)
                continue;

            if (!File.Exists(uri.LocalPath))
                _logger.LogWarning(
                    "[Écran] Média introuvable : {Path}. L'écran restera noir tant que ce " +
                    "fichier n'aura pas été réimporté dans L-Connect 3.", uri.LocalPath);
        }
    }

    // =========================================================================
    // Merge (MainType=2)
    // =========================================================================

    private void ParseMerge(JsonNode dataEntry, LightingProfile profile, string fallbackDevicePath)
    {
        var devicePath = dataEntry["Metadata"]?.GetValue<string>() ?? string.Empty;
        if (string.IsNullOrEmpty(devicePath))
            devicePath = fallbackDevicePath;

        var data = dataEntry["Data"];
        if (data is null) return;

        var deviceListNode = data["DeviceList"]?.AsArray();
        int[] deviceOrder;
        if (deviceListNode is not null && deviceListNode.Count > 0)
        {
            var list = new List<int>();
            foreach (var item in deviceListNode)
                if (item is not null) list.Add(item.GetValue<int>());
            deviceOrder = list.ToArray();
        }
        else
        {
            deviceOrder = [0, 1, 2, 3];
        }

        List<LightingSetting>? lightingSettings = null;
        var mergeNode = data["MergeLightingSetting"];
        if (mergeNode is not null)
        {
            var speedNode = mergeNode["Speed"];
            int? speed = (speedNode is not null && speedNode.GetValueKind() != System.Text.Json.JsonValueKind.Null)
                ? speedNode.GetValue<int>()
                : null;

            var brightnessNode = mergeNode["Brightness"];
            int brightness = (brightnessNode is not null && brightnessNode.GetValueKind() != System.Text.Json.JsonValueKind.Null)
                ? brightnessNode.GetValue<int>()
                : 100;

            lightingSettings = new List<LightingSetting>
            {
                new LightingSetting
                {
                    Port       = 0,
                    Mode       = mergeNode["Mode"]?.GetValue<int>()      ?? 0,
                    Speed      = speed,
                    Brightness = brightness,
                    Direction  = mergeNode["Direction"]?.GetValue<int>() ?? 0,
                    Colors     = ExtractColors(mergeNode["Colors"]?.AsArray())
                }
            };
        }

        profile.MergeOrder = new MergeOrderConfig
        {
            DeviceOrder      = deviceOrder,
            LightingSettings = lightingSettings,
            DevicePath       = devicePath,
            ControllerTypeId = SubTypeGaII
        };

        _logger.LogDebug(
            "Merge parsed: DevicePath='{Path}', DeviceOrder=[{Order}], LightingSettings={HasLighting}",
            devicePath, string.Join(",", deviceOrder), lightingSettings is not null);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private string ResolvePath(string relativePath)
        => DataPathResolver.Resolve(relativePath, _env.ContentRootPath);

    /// <summary>
    /// GA II LightingSetting :
    /// Speed      → pair=1, impair=255 (délai inverse : 1=rapide, 255=plus lent mais fonctionnel)
    /// Brightness → toujours 0 (0=100% couleur côté firmware GA II)
    /// Mode et Colors lus depuis le JSON.
    /// </summary>
    private LightingSetting ExtractActiveLightingSetting(
        JsonObject allSettings, int targetMode, int port, string label)
    {
        foreach (var entry in allSettings)
        {
            var node = entry.Value;
            if (node?["Mode"]?.GetValue<int>() != targetMode) continue;

            int speed      = GetGaIISpeed(port);
            const int brightness = 0;

            int direction = node["Direction"] is not null && node["Direction"]!.GetValueKind() != System.Text.Json.JsonValueKind.Null
                ? node["Direction"]!.GetValue<int>()
                : 0;

            _logger.LogDebug(
                " [{Label}] mode {Mode} -> '{Key}' | Speed={Speed} Brightness={Brightness} Direction={Direction}",
                label, targetMode, entry.Key, speed, brightness, direction);

            return new LightingSetting
            {
                Port       = port,
                Mode       = targetMode,
                Speed      = speed,
                Direction  = direction,
                Brightness = brightness,
                Colors     = ExtractColors(node["Colors"]?.AsArray())
            };
        }

        _logger.LogWarning(" [{Label}] mode {Mode} not found -- using defaults.", label, targetMode);
        return new LightingSetting
        {
            Port       = port,
            Mode       = targetMode,
            Speed      = GetGaIISpeed(port),
            Brightness = 0
        };
    }

    /// <summary>
    /// Compose la clé du dictionnaire <c>PhaseInfos</c> décrivant la courbe active.
    ///
    /// <para>
    /// Un profil L-Connect ne contient pas une courbe mais une matrice de courbes,
    /// indexée par taille de ventilateur, source de température et type de contrôle :
    /// <c>"Size120mm|CPU|Curve"</c>, <c>"Size140mm|GPU|Fixed"</c>… (<c>"None|CPU|Curve"</c>
    /// pour l'AIO, dont <c>SupportedFanSize</c> vaut <c>[0]</c>).
    /// Prendre la première entrée revient à tirer une courbe au hasard.
    /// </para>
    /// </summary>
    private static string BuildPhaseInfoKey(JsonNode profileNode)
    {
        var fanSize = profileNode["FanSize"]?.GetValue<int>() ?? 0;
        var size    = fanSize > 0 ? $"Size{fanSize}mm" : "None";

        var source = (profileNode["RPMReferenceSource"]?.GetValue<int>() ?? 0) switch
        {
            1 => "GPU",
            _ => "CPU"
        };

        var control = (profileNode["ControlType"]?.GetValue<int>() ?? 1) switch
        {
            1 => "Curve",
            _ => "Fixed"
        };

        return $"{size}|{source}|{control}";
    }

    private FanCurveConfig? ExtractActiveFanCurve(
        JsonObject? profiles, int targetMode, string label, int defaultMinSpeed, bool isGaII)
    {
        if (profiles is null) return null;

        JsonNode? activeProfileNode = null;
        string?  activeKey         = null;

        foreach (var entry in profiles)
        {
            if (entry.Value?["Mode"]?.GetValue<int>() == targetMode)
            {
                activeKey         = entry.Key;
                activeProfileNode = entry.Value;
                break;
            }
        }

        if (activeProfileNode is null)
        {
            _logger.LogWarning("[{Label}] Fan/Pump mode {Mode} not found.", label, targetMode);
            return null;
        }

        var phaseInfos = activeProfileNode["PhaseInfos"]?.AsObject();
        if (phaseInfos is null) return null;

        var phaseKey  = BuildPhaseInfoKey(activeProfileNode);
        var phaseInfo = phaseInfos[phaseKey];

        if (phaseInfo is null)
        {
            // Repli : mieux vaut une courbe approximative qu'aucune ventilation pilotée.
            foreach (var pi in phaseInfos) { phaseKey = pi.Key; phaseInfo = pi.Value; break; }

            _logger.LogWarning(
                "[{Label}] Courbe '{Expected}' absente du profil (mode {Mode}) ; repli sur '{Fallback}'.",
                label, BuildPhaseInfoKey(activeProfileNode), targetMode, phaseKey);
        }

        if (phaseInfo is null) return null;

        _logger.LogDebug("[{Label}] profil '{Key}' (mode {Mode}) → courbe '{PhaseKey}'",
            label, activeKey, targetMode, phaseKey);

        var maxSpeed = phaseInfo["MaxSpeed"]?.GetValue<int>() ?? (isGaII ? 2100 : 100);
        var minSpeed = phaseInfo["MinSpeed"]?.GetValue<int>() ?? defaultMinSpeed;

        var phases = new List<FanPhase>();

        // Le service borne lui-même la courbe à 0 °C et 100 °C : on reproduit ces deux
        // points pour le GA II, comme le fait L-Connect (cf. FanGroupSpeed0 persisté).
        if (isGaII)
            phases.Add(new FanPhase { Temperature = 0, Speed = minSpeed });

        foreach (var phaseNode in phaseInfo["Phases"]?.AsArray() ?? new JsonArray())
        {
            if (phaseNode is null) continue;
            phases.Add(new FanPhase
            {
                Temperature = phaseNode["Temperature"]?.GetValue<int>() ?? 0,
                Speed       = phaseNode["Speed"]?.GetValue<int>()        ?? 0
            });
        }

        if (isGaII)
            phases.Add(new FanPhase { Temperature = 100, Speed = maxSpeed });

        return new FanCurveConfig
        {
            MaxSpeed  = maxSpeed,
            Reference = activeProfileNode["RPMReferenceSource"]?.GetValue<int>() ?? 0,
            Phases    = phases
        };
    }

    private AioLightingConfig? ExtractAioLighting(JsonObject? screenProfiles, int targetMode)
    {
        if (screenProfiles is null) return null;

        JsonNode? activeNode = null;
        string?  activeKey  = null;

        foreach (var entry in screenProfiles)
        {
            if (entry.Value?["Mode"]?.GetValue<int>() == targetMode)
            {
                activeKey  = entry.Key;
                activeNode = entry.Value;
                break;
            }
        }

        if (activeNode is null)
        {
            _logger.LogWarning("[AIO] ScreenLED mode {Mode} not found.", targetMode);
            return null;
        }

        _logger.LogDebug("[AIO] active screen profile: '{Key}' (mode {Mode})", activeKey, targetMode);

        var isDynamic  = activeNode["IsDynamicMode"]?.GetValue<bool>() ?? false;
        var sensorType = 1;
        var highValue  = 60;
        var lowValue   = 30;

        if (isDynamic)
        {
            var dynSettings = activeNode["DynamicSettings"]?.AsObject();
            if (dynSettings is not null)
                foreach (var sensorEntry in dynSettings)
                {
                    sensorType = ResolveSensorType(sensorEntry.Key);
                    highValue  = sensorEntry.Value?["HighValue"]?.GetValue<int>() ?? 60;
                    lowValue   = sensorEntry.Value?["LowValue"]?.GetValue<int>()  ?? 30;
                    break;
                }
        }

        AioLightingSection staticSection;
        AioLightingSection dynamicHighSection;
        AioLightingSection dynamicLowSection;

        if (!isDynamic)
        {
            staticSection      = ExtractAioSection(activeNode["Static"]);
            dynamicHighSection = staticSection;
            dynamicLowSection  = staticSection;
        }
        else
        {
            var dynSettings = activeNode["DynamicSettings"]?.AsObject();
            JsonNode? highNode = null;
            JsonNode? lowNode  = null;
            if (dynSettings is not null)
                foreach (var sensorEntry in dynSettings)
                {
                    highNode = sensorEntry.Value?["High"];
                    lowNode  = sensorEntry.Value?["Low"];
                    break;
                }

            staticSection      = ExtractAioSection(activeNode["Static"]);
            dynamicHighSection = ExtractAioSection(highNode);
            dynamicLowSection  = ExtractAioSection(lowNode);

            if (dynamicHighSection.Colors.Count == 0)
                dynamicHighSection = staticSection;
            if (dynamicLowSection.Colors.Count == 0)
                dynamicLowSection = staticSection;
        }

        _logger.LogDebug(
            "[AIO] Static: {SCount} color(s), Speed={SSpeed}, Brightness={SBrightness}, Direction={SDir}",
            staticSection.Colors.Count, staticSection.Speed, staticSection.Brightness, staticSection.Direction);
        _logger.LogDebug(
            "[AIO] DynamicHigh: {HCount} color(s), Speed={HSpeed}, Brightness={HBrightness}, Direction={HDir}",
            dynamicHighSection.Colors.Count, dynamicHighSection.Speed, dynamicHighSection.Brightness, dynamicHighSection.Direction);
        _logger.LogDebug(
            "[AIO] DynamicLow:  {LCount} color(s), Speed={LSpeed}, Brightness={LBrightness}, Direction={LDir}",
            dynamicLowSection.Colors.Count, dynamicLowSection.Speed, dynamicLowSection.Brightness, dynamicLowSection.Direction);

        return new AioLightingConfig
        {
            Mode         = targetMode,
            IsDynamicMode = isDynamic,
            SensorType   = sensorType,
            Range = new SensorRange
            {
                HighValue = highValue,
                LowValue  = lowValue,
                MaxValue  = 100,
                MinValue  = 0
            },
            Static      = staticSection,
            DynamicHigh = dynamicHighSection,
            DynamicLow  = dynamicLowSection
        };
    }

    /// <summary>
    /// AIO / ScreenLEDLighting :
    /// Speed      → lu depuis node["Speed"],      fallback 25 (valeur basse = animation rapide).
    /// Brightness → lu depuis node["Brightness"], fallback 75.
    /// L’API ScreenLEDLighting attend des valeurs brutes 0–100, identiques à celles de l’UI L-Connect.
    /// </summary>
    private static AioLightingSection ExtractAioSection(JsonNode? node)
    {
        if (node is null)
        {
            return new AioLightingSection
            {
                Speed      = 25,
                Brightness = 75
            };
        }

        var speedNode = node["Speed"];
        int speed = (speedNode is not null && speedNode.GetValueKind() != System.Text.Json.JsonValueKind.Null)
            ? speedNode.GetValue<int>()
            : 25;

        var brightnessNode = node["Brightness"];
        int brightness = (brightnessNode is not null && brightnessNode.GetValueKind() != System.Text.Json.JsonValueKind.Null)
            ? brightnessNode.GetValue<int>()
            : 75;

        int direction = node["Direction"] is not null
            ? node["Direction"]!.GetValue<int>()
            : 0;

        return new AioLightingSection
        {
            Speed      = speed,
            Brightness = brightness,
            Direction  = direction,
            Colors     = ExtractColors(node["Colors"]?.AsArray())
        };
    }

    private static int ResolveSensorType(string key) => key switch
    {
        "CPUTemperature" => 1,
        "GPUTemperature" => 2,
        "CPULoad"        => 3,
        "GPULoad"        => 4,
        "PumpRPM"        => 5,
        "CoolantTemp"    => 6,
        _                => 1
    };

    private static List<LightingColor> ExtractColors(JsonArray? colorsArray)
    {
        if (colorsArray is null) return new List<LightingColor>();

        var result = new List<LightingColor>();
        foreach (var colorNode in colorsArray)
        {
            if (colorNode is null) continue;

            var a = colorNode["A"]?.GetValue<int>() ?? 255;
            var r = colorNode["R"]?.GetValue<int>() ?? 0;
            var g = colorNode["G"]?.GetValue<int>() ?? 0;
            var b = colorNode["B"]?.GetValue<int>() ?? 0;

            var colorContextNode = colorNode["ColorContext"];
            var colorContext = (colorContextNode is not null && colorContextNode.GetValueKind() != System.Text.Json.JsonValueKind.Null)
                ? colorContextNode.GetValue<string>()
                : null;

            result.Add(new LightingColor
            {
                ColorContext = colorContext,
                A   = a,
                R   = r,
                G   = g,
                B   = b,
                ScA = 1.0,
                ScR = LightingColor.ToLinear(r),
                ScG = LightingColor.ToLinear(g),
                ScB = LightingColor.ToLinear(b)
            });
        }

        return result;
    }
}
