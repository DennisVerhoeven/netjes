using Netjes.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Netjes;

[assembly: HostingStartup(typeof(DepotHosting))]

// The existing tests construct WebApplicationFactory<Program> directly.
public sealed class DepotHosting : IHostingStartup
{
    public void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Netjes:Mode", "Development");
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<ISsrRenderer, PayloadRenderer>();
            services.PostConfigure<NetjesOptions>(options => options.TypesFile = null);
        });
    }

    private sealed class PayloadRenderer : ISsrRenderer
    {
        public Task<string> RenderAsync(string payloadJson, CancellationToken cancellationToken) =>
            Task.FromResult(payloadJson);
    }
}
