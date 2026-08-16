using System.IO.Compression;
using System.Text;
using LConnect.AutoProfiler.Application.Exceptions;
using LConnect.AutoProfiler.Core.Models;
using LConnect.AutoProfiler.Infrastructure.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LConnect.AutoProfiler.Tests;

/// <summary>
/// Format « device store » : copie de %ProgramData%\Lian-Li\L-Connect 3\device\,
/// où chaque fichier est du JSON gzip <c>{DeviceID, Type, Data}</c> et où <c>Data</c>
/// est déjà le corps HTTP attendu pour ce type.
/// </summary>
public class DeviceStoreProfileParserTests : IDisposable
{
    private readonly string _dir;

    private const string AioPath  = @"\\?\hid#vid_0416&pid_7395&mi_01#8&30b66ab3&0&0000#{g}";
    private const string SlInfPath = @"\\?\hid#vid_0cf2&pid_a102&mi_01#9&394dce72&0&0000#{g}";

    public DeviceStoreProfileParserTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "lcap-ds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private DeviceStoreProfileParser BuildParser() => new(
        Options.Create(new ProfileParserOptions { ProfilesDirectory = _dir }),
        new FakeHostEnvironment(),
        NullLogger<DeviceStoreProfileParser>.Instance);

    /// <summary>Écrit un réglage tel que le service le persiste : JSON compressé en gzip.</summary>
    private void WriteSetting(string profile, string deviceFolder, string name,
                              string deviceId, string type, string rawData)
    {
        var dir = Path.Combine(_dir, profile, "device", deviceFolder);
        Directory.CreateDirectory(dir);

        var json = $$"""{"DeviceID":{{System.Text.Json.JsonSerializer.Serialize(deviceId)}},"Type":"{{type}}","Data":{{rawData}}}""";

        using var output = File.Create(Path.Combine(dir, $"{name}.0"));
        using var gzip = new GZipStream(output, CompressionLevel.Optimal);
        gzip.Write(Encoding.UTF8.GetBytes(json));
    }

    [Fact]
    public async Task Chaque_reglage_devient_un_appareil_avec_sa_charge_utile_intacte()
    {
        WriteSetting("p", "aio", "a", "Galahad2LCDV2", "ScreenBrightness", "100");
        WriteSetting("p", "aio", "b", "Galahad2LCDV2", "PumpSpeed",
            """{"MaxSpeed":3000,"Reference":0,"Phases":[{"Temperature":0,"Speed":2000}]}""");

        var profile = await BuildParser().ParseProfileAsync("p");

        Assert.Equal(2, profile.Devices.Count);

        var brightness = Assert.Single(profile.Devices, d => d.DeviceType == "ScreenBrightness");
        Assert.Equal("100", brightness.RawPayload);
        Assert.Equal(ControllerTypeIds.Galahad2LcdV2, brightness.ControllerTypeId);

        var pump = Assert.Single(profile.Devices, d => d.DeviceType == "PumpSpeed");
        Assert.Equal(
            """{"MaxSpeed":3000,"Reference":0,"Phases":[{"Temperature":0,"Speed":2000}]}""",
            pump.RawPayload);
    }

    [Fact]
    public async Task Le_type_de_controleur_se_deduit_du_VID_PID_pas_de_l_instance()
    {
        // Chemins capturés à une autre époque : le suffixe d'instance a changé depuis,
        // seul le couple VID/PID reste fiable.
        WriteSetting("p", "sl", "a", SlInfPath, "LightingPort0", """{"Port":0,"Mode":59}""");
        WriteSetting("p", "aio", "b", AioPath, "FanSpeed", """{"MaxSpeed":100}""");

        var profile = await BuildParser().ParseProfileAsync("p");

        Assert.Equal(ControllerTypeIds.SlInfinity,
            Assert.Single(profile.Devices, d => d.DeviceType == "LightingPort0").ControllerTypeId);
        Assert.Equal(ControllerTypeIds.Galahad2LcdV2,
            Assert.Single(profile.Devices, d => d.DeviceType == "FanSpeed").ControllerTypeId);
    }

    [Fact]
    public async Task Un_appareil_inconnu_est_ignore_sans_faire_echouer_le_profil()
    {
        WriteSetting("p", "aio", "a", "Galahad2LCDV2", "ScreenBrightness", "100");
        WriteSetting("p", "autre", "b", @"\\?\hid#vid_1234&pid_5678#x", "Truc", "1");

        var profile = await BuildParser().ParseProfileAsync("p");

        Assert.Single(profile.Devices);
    }

    [Fact]
    public async Task Un_fichier_corrompu_est_ignore_sans_faire_echouer_le_profil()
    {
        WriteSetting("p", "aio", "a", "Galahad2LCDV2", "ScreenBrightness", "100");
        var dir = Path.Combine(_dir, "p", "device", "aio");
        File.WriteAllText(Path.Combine(dir, "corrompu.0"), "ceci n'est pas du gzip");

        var profile = await BuildParser().ParseProfileAsync("p");

        Assert.Single(profile.Devices);
    }

    [Fact]
    public async Task Un_profil_sans_aucun_reglage_exploitable_est_signale()
    {
        WriteSetting("p", "autre", "a", @"\\?\hid#vid_1234&pid_5678#x", "Truc", "1");

        await Assert.ThrowsAsync<InvalidDataException>(() => BuildParser().ParseProfileAsync("p"));
    }

    [Fact]
    public async Task Un_profil_absent_leve_ProfileNotFound()
    {
        await Assert.ThrowsAsync<ProfileNotFoundException>(
            () => BuildParser().ParseProfileAsync("inexistant"));
    }

    [Fact]
    public void ProfileExists_ne_reconnait_qu_un_dossier_device()
    {
        WriteSetting("avec", "aio", "a", "Galahad2LCDV2", "ScreenBrightness", "100");
        Directory.CreateDirectory(Path.Combine(_dir, "sans"));

        var parser = BuildParser();
        Assert.True(parser.ProfileExists("avec"));
        Assert.False(parser.ProfileExists("sans"));
        Assert.False(parser.ProfileExists("absent"));
    }

    [Fact]
    public async Task Le_routeur_privilegie_le_device_store_sur_l_export()
    {
        WriteSetting("p", "aio", "a", "Galahad2LCDV2", "ScreenBrightness", "42");
        File.WriteAllText(Path.Combine(_dir, "p.json"), """{"Datas":[]}""");

        var router = new ProfileParserRouter(
            BuildParser(),
            new JsonProfileParser(
                Options.Create(new ProfileParserOptions { ProfilesDirectory = _dir }),
                new FakeHostEnvironment(),
                NullLogger<JsonProfileParser>.Instance),
            NullLogger<ProfileParserRouter>.Instance);

        var profile = await router.ParseProfileAsync("p");

        Assert.Equal("42", Assert.Single(profile.Devices).RawPayload);
    }
}
