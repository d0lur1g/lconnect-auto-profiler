using System.Text.Json;
using LConnect.AutoProfiler.Core.Models;
using LConnect.AutoProfiler.Infrastructure.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LConnect.AutoProfiler.Tests;

public class JsonProfileParserTests : IDisposable
{
    private readonly string _dir;

    public JsonProfileParserTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "lcap-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private JsonProfileParser BuildParser() => new(
        Options.Create(new ProfileParserOptions { ProfilesDirectory = _dir }),
        new FakeHostEnvironment(),
        NullLogger<JsonProfileParser>.Instance);

    private string WriteProfile(string name, object content)
    {
        var path = Path.Combine(_dir, $"{name}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(content));
        return path;
    }

    // ── Sélection de la courbe de ventilation ────────────────────────────────

    /// <summary>
    /// Un profil L-Connect contient une matrice de courbes indexée par
    /// « taille|source|type ». La courbe active doit être choisie d'après FanSize,
    /// RPMReferenceSource et ControlType du profil — pas prise au hasard.
    /// </summary>
    [Theory]
    [InlineData(120, 0, 1, "Size120mm|CPU|Curve", 1500)]
    [InlineData(140, 0, 1, "Size140mm|CPU|Curve", 1100)]
    [InlineData(120, 1, 1, "Size120mm|GPU|Curve", 1700)]
    [InlineData(120, 0, 0, "Size120mm|CPU|Fixed", 1050)]
    public async Task La_courbe_GA_II_est_choisie_selon_taille_source_et_type(
        int fanSize, int referenceSource, int controlType, string expectedKey, int expectedSpeed)
    {
        // Chaque clé porte une vitesse distincte : la valeur lue trahit la clé retenue.
        var phaseInfos = new Dictionary<string, object>
        {
            ["Size120mm|CPU|Curve"] = PhaseInfo(1500),
            ["Size120mm|CPU|Fixed"] = PhaseInfo(1050),
            ["Size120mm|GPU|Curve"] = PhaseInfo(1700),
            ["Size140mm|CPU|Curve"] = PhaseInfo(1100)
        };

        WriteProfile("p", new
        {
            Datas = new object[]
            {
                new
                {
                    MainType = 0,
                    SubType  = ControllerTypeIds.SlInfinity,
                    Metadata = @"\\?\hid#vid_0cf2&pid_a102&mi_01#9&old&0&0000#{g}",
                    Data = new
                    {
                        SubProfiles = new object[]
                        {
                            new
                            {
                                GroupName = "GA II",
                                RPMSetting = new
                                {
                                    Mode = 1,
                                    Profiles = new Dictionary<string, object>
                                    {
                                        ["StandardSpeed"] = new
                                        {
                                            Mode = 1,
                                            FanSize = fanSize,
                                            RPMReferenceSource = referenceSource,
                                            ControlType = controlType,
                                            PhaseInfos = phaseInfos
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        });

        var profile = await BuildParser().ParseProfileAsync("p");

        var fanDevice = Assert.Single(profile.Devices, d => d.DeviceType == "SetFanSpeed");
        var curve = Assert.Single(fanDevice.FanGroups!).Config;

        // Points synthétiques 0 °C / 100 °C encadrant la courbe, comme le fait L-Connect.
        Assert.Equal(210, curve.Phases.First().Speed);
        Assert.Equal(0, curve.Phases.First().Temperature);
        Assert.Equal(100, curve.Phases.Last().Temperature);

        var middle = curve.Phases[1];
        Assert.Equal(expectedSpeed, middle.Speed);
        Assert.Equal(referenceSource, curve.Reference);
        Assert.NotEqual(string.Empty, expectedKey); // documente la clé attendue
    }

    [Fact]
    public async Task Une_courbe_absente_retombe_sur_la_premiere_disponible()
    {
        WriteProfile("p", new
        {
            Datas = new object[]
            {
                new
                {
                    MainType = 0,
                    SubType  = ControllerTypeIds.SlInfinity,
                    Metadata = "path",
                    Data = new
                    {
                        SubProfiles = new object[]
                        {
                            new
                            {
                                GroupName = "GA II",
                                RPMSetting = new
                                {
                                    Mode = 1,
                                    Profiles = new Dictionary<string, object>
                                    {
                                        ["StandardSpeed"] = new
                                        {
                                            Mode = 1,
                                            FanSize = 200,          // taille inconnue du profil
                                            RPMReferenceSource = 0,
                                            ControlType = 1,
                                            PhaseInfos = new Dictionary<string, object>
                                            {
                                                ["Size120mm|CPU|Curve"] = PhaseInfo(1234)
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        });

        var profile = await BuildParser().ParseProfileAsync("p");
        var curve = Assert.Single(
            Assert.Single(profile.Devices, d => d.DeviceType == "SetFanSpeed").FanGroups!).Config;

        Assert.Equal(1234, curve.Phases[1].Speed);
    }

    [Fact]
    public async Task Le_ControllerTypeId_reprend_le_SubType_du_bloc()
    {
        WriteProfile("p", MinimalAioProfile());

        var profile = await BuildParser().ParseProfileAsync("p");

        Assert.All(profile.Devices, d =>
            Assert.Equal(ControllerTypeIds.Galahad2LcdV2, d.ControllerTypeId));
    }

    // ── Écran GA II ──────────────────────────────────────────────────────────

    [Fact]
    public async Task L_ecran_produit_rotation_luminosite_et_configuration()
    {
        WriteProfile("p", MinimalAioProfile());

        var profile = await BuildParser().ParseProfileAsync("p");

        var rotation = Assert.Single(profile.Devices, d => d.DeviceType == "ScreenRotation");
        Assert.Equal(0, rotation.ScreenRotation);

        var brightness = Assert.Single(profile.Devices, d => d.DeviceType == "ScreenBrightness");
        Assert.Equal(100, brightness.ScreenBrightness);

        var config = Assert.Single(profile.Devices, d => d.DeviceType == "ScreenConfigJson");
        Assert.Equal(
            """{"Style":"Full","Screens":[{"Theme":{"Type":"Effect","Effect":"Atmosphere"}}]}""",
            config.ScreenConfigJson);
    }

    /// <summary>
    /// Les exports 2.1.23 stockent ScreenConfigJson sous forme de chaîne, les 2.1.20
    /// sous forme d'objet. Les deux doivent produire la même chaîne compacte : la
    /// confusion donnerait un double encodage, accepté par le service mais jamais affiché.
    /// </summary>
    [Fact]
    public async Task Un_ScreenConfigJson_deja_encode_en_chaine_n_est_pas_re_encode()
    {
        const string inner = """{"Style":"Full","Screens":[{"Theme":{"Type":"Effect","Effect":"Rain3D"}}]}""";

        WriteProfile("p", new
        {
            Datas = new object[]
            {
                new
                {
                    MainType = 0,
                    SubType  = ControllerTypeIds.Galahad2LcdV2,
                    Metadata = "path",
                    Data = new { ScreenConfigJson = inner }   // sérialisé comme chaîne JSON
                }
            }
        });

        var profile = await BuildParser().ParseProfileAsync("p");

        Assert.Equal(inner,
            Assert.Single(profile.Devices, d => d.DeviceType == "ScreenConfigJson").ScreenConfigJson);
    }

    [Fact]
    public async Task Une_luminosite_hors_bornes_est_ramenee_dans_0_100()
    {
        WriteProfile("p", MinimalAioProfile(brightness: 250));

        var profile = await BuildParser().ParseProfileAsync("p");

        Assert.Equal(100,
            Assert.Single(profile.Devices, d => d.DeviceType == "ScreenBrightness").ScreenBrightness);
    }

    [Fact]
    public async Task Sans_ScreenConfigJson_l_ecran_n_est_pas_touche()
    {
        WriteProfile("p", new
        {
            Datas = new object[]
            {
                new
                {
                    MainType = 0,
                    SubType  = ControllerTypeIds.Galahad2LcdV2,
                    Metadata = "path",
                    Data = new { ScreenBrightness = 100 }
                }
            }
        });

        var profile = await BuildParser().ParseProfileAsync("p");

        Assert.DoesNotContain(profile.Devices, d => d.DeviceType == "ScreenConfigJson");
        Assert.Contains(profile.Devices, d => d.DeviceType == "ScreenBrightness");
    }

    // ── Cache ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Une_invalidation_force_la_relecture_du_fichier()
    {
        WriteProfile("p", MinimalAioProfile(brightness: 40));
        var parser = BuildParser();

        Assert.Equal(40,
            Assert.Single((await parser.ParseProfileAsync("p")).Devices,
                d => d.DeviceType == "ScreenBrightness").ScreenBrightness);

        WriteProfile("p", MinimalAioProfile(brightness: 90));

        // Sans invalidation, le cache sert encore l'ancienne valeur.
        Assert.Equal(40,
            Assert.Single((await parser.ParseProfileAsync("p")).Devices,
                d => d.DeviceType == "ScreenBrightness").ScreenBrightness);

        parser.InvalidateProfileCache("p.json");

        Assert.Equal(90,
            Assert.Single((await parser.ParseProfileAsync("p")).Devices,
                d => d.DeviceType == "ScreenBrightness").ScreenBrightness);
    }

    [Fact]
    public void ProfileExists_distingue_present_et_absent()
    {
        WriteProfile("present", MinimalAioProfile());
        var parser = BuildParser();

        Assert.True(parser.ProfileExists("present"));
        Assert.False(parser.ProfileExists("absent"));
    }

    // ── Fixtures ─────────────────────────────────────────────────────────────

    private static object PhaseInfo(int speed) => new
    {
        Phases = new object[] { new { Temperature = 50, Speed = speed } },
        MinSpeed = 210,
        MaxSpeed = 2100
    };

    private static object MinimalAioProfile(int brightness = 100) => new
    {
        Datas = new object[]
        {
            new
            {
                MainType = 0,
                SubType  = ControllerTypeIds.Galahad2LcdV2,
                Metadata = @"\\?\hid#vid_0416&pid_7395&mi_01#8&old&0&0000#{g}",
                Data = new
                {
                    ScreenBrightness = brightness,
                    ScreenRotation = 0,
                    ScreenConfigJson = new
                    {
                        Style = "Full",
                        Screens = new object[]
                        {
                            new { Theme = new { Type = "Effect", Effect = "Atmosphere" } }
                        }
                    }
                }
            }
        }
    };
}
