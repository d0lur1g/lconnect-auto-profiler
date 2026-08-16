using System.Net;
using LConnect.AutoProfiler.Core.Models;
using LConnect.AutoProfiler.Infrastructure.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LConnect.AutoProfiler.Tests;

/// <summary>
/// Les attendus proviennent des captures Wireshark du logiciel officiel,
/// dans <c>E:\DEV_HUB\01_PROJETS\L-CONNECT\_HTTP_REQUEST\http_*.txt</c>.
/// Toute divergence ici signifie que l'agent ne parle plus le même protocole que L-Connect 3.
/// </summary>
public class LocalLConnectClientTests
{
    private const string AioPath =
        @"\\?\hid#vid_0416&pid_7395&mi_01#8&30b66ab3&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
    private const string SlInfPath =
        @"\\?\hid#vid_0cf2&pid_a102&mi_01#9&394dce72&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";

    private static (LocalLConnectClient Client, RecordingHandler Handler, StubControllerRegistry Registry)
        BuildClient(HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new RecordingHandler(status);
        var http = new HttpClient(handler);
        var registry = new StubControllerRegistry(new Dictionary<int, string>
        {
            [ControllerTypeIds.Galahad2LcdV2] = AioPath,
            [ControllerTypeIds.SlInfinity]    = SlInfPath
        });

        var client = new LocalLConnectClient(
            http,
            registry,
            Options.Create(new LConnectApiOptions { BaseUrl = "http://127.0.0.1:11021/" }),
            NullLogger<LocalLConnectClient>.Instance);

        return (client, handler, registry);
    }

    [Fact]
    public async Task ScreenConfigJson_est_envoye_comme_chaine_JSON_echappee()
    {
        var (client, handler, _) = BuildClient();
        const string config = """{"Style":"Full","Screens":[{"Theme":{"Type":"Effect","Effect":"Atmosphere"}}]}""";

        await client.ApplyAsync(new DeviceConfig
        {
            ControllerTypeId = ControllerTypeIds.Galahad2LcdV2,
            DeviceType       = "ScreenConfigJson",
            ScreenConfigJson = config
        });

        var request = Assert.Single(handler.Requests);

        // Corps exact observé sur le réseau : une chaîne JSON dont les guillemets
        // internes sont échappés en \u0022 par System.Text.Json.
        Assert.Equal(
            "\"{\\u0022Style\\u0022:\\u0022Full\\u0022,\\u0022Screens\\u0022:[{\\u0022Theme\\u0022:" +
            "{\\u0022Type\\u0022:\\u0022Effect\\u0022,\\u0022Effect\\u0022:\\u0022Atmosphere\\u0022}}]}\"",
            request.Body);
        Assert.EndsWith("&type=ScreenConfigJson", request.Url);
        Assert.Equal("application/json; charset=UTF-8", request.ContentType);
    }

    [Theory]
    [InlineData("ScreenBrightness", 75, "75")]
    [InlineData("ScreenRotation", 0, "0")]
    public async Task Reglages_ecran_numeriques_sont_envoyes_en_entier_nu(
        string type, int value, string expectedBody)
    {
        var (client, handler, _) = BuildClient();

        await client.ApplyAsync(new DeviceConfig
        {
            ControllerTypeId = ControllerTypeIds.Galahad2LcdV2,
            DeviceType       = type,
            ScreenBrightness = type == "ScreenBrightness" ? value : null,
            ScreenRotation   = type == "ScreenRotation" ? value : null
        });

        var request = Assert.Single(handler.Requests);
        Assert.Equal(expectedBody, request.Body);
        Assert.EndsWith($"&type={type}", request.Url);
    }

    [Fact]
    public async Task Le_devicePath_est_celui_resolu_a_chaud_pas_celui_du_profil()
    {
        var (client, handler, _) = BuildClient();

        await client.ApplyAsync(new DeviceConfig
        {
            // Chemin périmé, tel qu'on le trouve dans un profil exporté il y a des mois.
            DevicePath       = @"\\?\hid#vid_0416&pid_7395&mi_01#8&bb0b388&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
            ControllerTypeId = ControllerTypeIds.Galahad2LcdV2,
            DeviceType       = "ScreenRotation",
            ScreenRotation   = 0
        });

        var request = Assert.Single(handler.Requests);
        var expected = Uri.EscapeDataString(
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(AioPath)));

        Assert.Contains($"devicePath={expected}", request.Url);
    }

    [Fact]
    public async Task MergeOrder_part_sur_le_hub_SL_Infinity()
    {
        var (client, handler, _) = BuildClient();

        await client.SendMergeOrderAsync(string.Empty, new MergeOrderConfig
        {
            DeviceOrder = [0, 1, 2, 3]
        });

        var request = Assert.Single(handler.Requests);
        Assert.Equal("[0,1,2,3]", request.Body);   // 9 octets, cf. http_MergeOrder.txt
        Assert.EndsWith("&type=MergeOrder", request.Url);

        var expected = Uri.EscapeDataString(
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(SlInfPath)));
        Assert.Contains($"devicePath={expected}", request.Url);
    }

    [Fact]
    public async Task Un_envoi_en_echec_resynchronise_puis_retente_une_fois()
    {
        var (client, handler, registry) = BuildClient(HttpStatusCode.InternalServerError);

        await client.ApplyAsync(new DeviceConfig
        {
            ControllerTypeId = ControllerTypeIds.Galahad2LcdV2,
            DeviceType       = "ScreenBrightness",
            ScreenBrightness = 100
        });

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(2, registry.InvalidateCount);
    }

    [Fact]
    public async Task Un_controleur_absent_n_envoie_rien()
    {
        var handler = new RecordingHandler();
        var registry = new StubControllerRegistry([]);
        var client = new LocalLConnectClient(
            new HttpClient(handler),
            registry,
            Options.Create(new LConnectApiOptions()),
            NullLogger<LocalLConnectClient>.Instance);

        await client.ApplyAsync(new DeviceConfig
        {
            ControllerTypeId = ControllerTypeIds.Galahad2LcdV2,
            DeviceType       = "ScreenRotation",
            ScreenRotation   = 0
        });

        Assert.Empty(handler.Requests);
    }
}
