using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Images;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Images;

public partial class ImageEndpointTests
{
    public class WarmCacheValidation
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task WarmImageCache_DoesNotAnswerAnExplicitlyEmptyAspect(bool remote, bool head)
        {
            var upstream = new FakeUpstream(_ => Image(Png));
            await using var app = await TestApp.StartAsync(
                ["app/page.tsx"],
                prepareRoot: WritePublicFiles,
                configure: o => o.Images.RemoteHosts = ["cdn.example.com"],
                services: s => s.AddOutputCache().AddHttpClient(ImageEndpoint.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => upstream),
                configureApp: a => a.UseOutputCache(),
                developmentOutputCache: true);
            var url = Uri.EscapeDataString(remote ? "https://cdn.example.com/a.png" : "/img/hero.png");
            var address = $"/_netjes/image?url={url}&w=640";
            var method = head ? HttpMethod.Head : HttpMethod.Get;
            using var valid = new HttpRequestMessage(method, address);
            using var warm = await app.Client.SendAsync(valid, Ct);
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

            foreach (var query in new[] { "&ar=", "&%61r", "&AR=", "&ar=&ar=", "&ar=16:9" })
            {
                foreach (var conditional in new[] { false, true })
                {
                    using var invalid = new HttpRequestMessage(method, address + query);
                    if (conditional)
                    {
                        invalid.Headers.IfNoneMatch.Add(warm.Headers.ETag!);
                    }

                    using var refused = await app.Client.SendAsync(invalid, Ct);
                    Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
                }
            }

            Assert.Equal(remote ? 1 : 0, upstream.Requests.Count);
        }
    }
}
