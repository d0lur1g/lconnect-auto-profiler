using System.Net;
using LConnect.AutoProfiler.Core.Models;
using LConnect.AutoProfiler.Infrastructure.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LConnect.AutoProfiler.Tests;

public class ControllerRegistryTests
{
    /// <summary>Réponse réelle du service sur cette machine (action=SyncControllerList).</summary>
    private const string RealResponse = """
        {
          "\\\\?\\hid#vid_0cf2&pid_a102&mi_01#9&394dce72&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}": 16789504,
          "\\\\?\\hid#vid_0416&pid_7395&mi_01#8&30b66ab3&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}": 16846849
        }
        """;

    private static ControllerRegistry Build(RecordingHandler handler, int ttlSeconds = 30) => new(
        new HttpClient(handler),
        Options.Create(new LConnectApiOptions
        {
            BaseUrl = "http://127.0.0.1:11021/",
            ControllerListTtlSeconds = ttlSeconds
        }),
        NullLogger<ControllerRegistry>.Instance);

    [Fact]
    public async Task Les_chemins_sont_indexes_par_type_de_controleur()
    {
        var registry = Build(new RecordingHandler(HttpStatusCode.OK, RealResponse));

        var slInf = await registry.ResolveDevicePathAsync(ControllerTypeIds.SlInfinity);
        var aio   = await registry.ResolveDevicePathAsync(ControllerTypeIds.Galahad2LcdV2);

        Assert.Contains("vid_0cf2&pid_a102", slInf);
        Assert.Contains("vid_0416&pid_7395", aio);
        Assert.Contains("8&30b66ab3", aio);
    }

    [Fact]
    public async Task La_liste_est_mise_en_cache_puis_relue_apres_invalidation()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, RealResponse);
        var registry = Build(handler);

        await registry.ResolveDevicePathAsync(ControllerTypeIds.SlInfinity);
        await registry.ResolveDevicePathAsync(ControllerTypeIds.Galahad2LcdV2);
        Assert.Single(handler.Requests);

        registry.Invalidate();
        await registry.ResolveDevicePathAsync(ControllerTypeIds.SlInfinity);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Un_controleur_absent_renvoie_null()
    {
        var registry = Build(new RecordingHandler(HttpStatusCode.OK, "{}"));

        Assert.Null(await registry.ResolveDevicePathAsync(ControllerTypeIds.Galahad2LcdV2));
    }

    [Fact]
    public async Task Ping_reconnait_la_reponse_OK_du_service()
    {
        Assert.True(await Build(new RecordingHandler(HttpStatusCode.OK, "\"OK\"")).PingAsync());
        Assert.False(await Build(new RecordingHandler(HttpStatusCode.OK, "\"\"")).PingAsync());
    }

    [Fact]
    public async Task Le_service_est_appele_en_POST()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, RealResponse);

        await Build(handler).ResolveDevicePathAsync(ControllerTypeIds.SlInfinity);

        Assert.Equal("http://127.0.0.1:11021/?action=SyncControllerList",
            Assert.Single(handler.Requests).Url);
    }
}
