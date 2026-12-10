using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netjes.Rendering;

namespace Netjes.Tests.Endpoints;

internal sealed class CacheTagTestApp : WebApplicationFactory<CacheTagTestApp>
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("netjes-cache-test-");
    private readonly Action<IEndpointRouteBuilder> _map;
    private readonly Action<IServiceCollection>? _services;
    private readonly Action<IApplicationBuilder>? _beforeOutputCache;
    private readonly Action<IApplicationBuilder>? _afterOutputCache;
    private readonly string _environment;
    private readonly bool _outputCache;
    private readonly ListLoggerProvider _logs = new();
    private HttpClient? _client;

    public CacheTagTestApp(
        IEnumerable<string> files,
        Action<IEndpointRouteBuilder> map,
        Action<IServiceCollection>? services = null,
        string environment = "Testing",
        bool outputCache = true,
        Action<IApplicationBuilder>? beforeOutputCache = null,
        Action<IApplicationBuilder>? afterOutputCache = null)
    {
        _map = map;
        _services = services;
        _beforeOutputCache = beforeOutputCache;
        _afterOutputCache = afterOutputCache;
        _environment = environment;
        _outputCache = outputCache;
        foreach (var file in files)
        {
            var path = Path.Combine(_root.FullName, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "export default function Page() { return null }");
        }
    }

    public HttpClient Client => _client ??= CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
    public IReadOnlyList<LogEntry> Logs => _logs.Entries;

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseContentRoot(_root.FullName).UseEnvironment(_environment);

    protected override IHostBuilder CreateHostBuilder() => Host.CreateDefaultBuilder()
        .UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        })
        .ConfigureWebHostDefaults(web => web
            .ConfigureServices(services =>
            {
                services.AddNetjes(options => options.Mode = NetjesMode.Development);
                services.AddSingleton<ISsrRenderer>(new FakeSsrRenderer());
                services.AddLogging(logging => logging.AddProvider(_logs));
                if (_outputCache)
                {
                    services.AddOutputCache();
                }

                _services?.Invoke(services);
            })
            .Configure(app =>
            {
                app.UseNetjes();
                app.UseAntiforgery();
                _beforeOutputCache?.Invoke(app);
                if (_outputCache)
                {
                    app.UseOutputCache();
                }

                _afterOutputCache?.Invoke(app);
                app.UseEndpoints(endpoints =>
                {
                    _map(endpoints);
                    endpoints.MapPages();
                });
            }));

    public async Task<JsonNode> GetDataAsync(string url, string? segments = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(NetjesHeaders.Data, "1");
        if (segments is not null)
        {
            request.Headers.Add(NetjesHeaders.Segments, segments);
        }

        var cancellation = TestContext.Current.CancellationToken;
        using var response = await Client.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellation))!;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_root.Exists)
        {
            _root.Delete(recursive: true);
        }
    }
}
