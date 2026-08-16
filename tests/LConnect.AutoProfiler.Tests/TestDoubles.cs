using System.Net;
using System.Text;
using LConnect.AutoProfiler.Core.Interfaces;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace LConnect.AutoProfiler.Tests;

/// <summary>Capture les requêtes sortantes au lieu de les envoyer.</summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly HttpStatusCode _status;
    private readonly string _responseBody;

    public List<(string Url, string Body, string? ContentType)> Requests { get; } = [];

    public RecordingHandler(HttpStatusCode status = HttpStatusCode.OK, string responseBody = "")
    {
        _status = status;
        _responseBody = responseBody;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);

        Requests.Add((
            request.RequestUri!.ToString(),
            body,
            request.Content?.Headers.ContentType?.ToString()));

        return new HttpResponseMessage(_status)
        {
            Content = new StringContent(_responseBody, Encoding.UTF8, "application/json")
        };
    }
}

/// <summary>Registre à chemin fixe, pour isoler le client HTTP de la découverte.</summary>
internal sealed class StubControllerRegistry : IControllerRegistry
{
    private readonly Dictionary<int, string> _paths;

    public int InvalidateCount { get; private set; }

    public StubControllerRegistry(Dictionary<int, string> paths) => _paths = paths;

    public Task<bool> PingAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public Task<string?> ResolveDevicePathAsync(int controllerTypeId, CancellationToken cancellationToken = default)
        => Task.FromResult(_paths.TryGetValue(controllerTypeId, out var path) ? path : null);

    public void Invalidate() => InvalidateCount++;
}

internal sealed class FakeHostEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Test";
    public string ApplicationName { get; set; } = "Tests";
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
