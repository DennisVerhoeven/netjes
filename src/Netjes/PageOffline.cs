using Netjes.Routing;

namespace Microsoft.AspNetCore.Builder
{
    public static partial class NetjesEndpointRouteBuilderExtensions
    {
        /// <summary>
        /// Lets a service worker keep the page for offline use (<c>netjes/service-worker</c>). Its successful page
        /// responses, documents and client payloads, carry <see cref="Netjes.NetjesHeaders.Offline"/>; a draft, a form
        /// post's response, a page rendered in the browser because no sidecar was ready, an error or not-found page and a
        /// redirect do not. Its payloads are always complete: the segments header (<see cref="Netjes.NetjesHeaders.Segments"/>)
        /// is ignored, so a stored payload works after any page, and with <c>CachePage</c> one entry is kept for any value
        /// of that header. While any endpoint carries it, every page response carries
        /// <see cref="Netjes.NetjesHeaders.OfflineScope"/>, whose visitor the worker keeps stored pages for. Cache-Control is
        /// unchanged: HTTP caches still must not keep the page. Works on <c>MapPageLoader</c>, <c>MapPages()</c>, a route
        /// group, a page package's mount and an endpoint that returns <c>Page.Render</c>. Each endpoint it is put on
        /// carries an <see cref="OfflinePageMetadata"/>.
        /// </summary>
        /// <param name="builder">The endpoint or group the convention is put on.</param>
        public static TBuilder AvailableOffline<TBuilder>(this TBuilder builder)
            where TBuilder : IEndpointConventionBuilder =>
            builder.WithMetadata(OfflinePageMetadata.Instance);
    }
}

namespace Netjes.Routing
{
    /// <summary>
    /// On every endpoint <c>AvailableOffline()</c> is put on: a service worker may keep its pages for offline use. Read
    /// it from the endpoint's metadata (<c>endpoint.Metadata.GetMetadata&lt;OfflinePageMetadata&gt;()</c>).
    /// </summary>
    public sealed class OfflinePageMetadata
    {
        internal static readonly OfflinePageMetadata Instance = new();

        private OfflinePageMetadata()
        {
        }
    }
}
