using System.Globalization;
using System.Net.Mime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Netjes.Routing;

internal readonly record struct LocaleGroup(string Pattern, string Path, string? UnprefixedPath);

internal sealed record LocaleRouteEntry(
    string Path, string Pattern, string? Locale = null, LocaleGroup? Group = null, string? DefaultAlternate = null);

/// <summary>Expands a page's route values and gives each translation the URL used by locale routing.</summary>
internal sealed class LocaleRouteValues(PageRoute page, NetjesLocalizationOptions? options)
{
    private readonly string? _parameter = options is { } localization
        ? page.Parameters.FirstOrDefault(p => p.Kind == RouteParameterKind.Single
            && string.Equals(p.Name, localization.RouteParameter, StringComparison.OrdinalIgnoreCase))?.Name
        : null;

    public static NetjesLocalizationOptions? Options(IServiceProvider services) =>
        services.GetService<LocalizationMarker>() is null ? null : services.GetRequiredService<IOptions<NetjesLocalizationOptions>>().Value;

    public bool HasLocale => _parameter is not null;

    public bool NeedsStaticParams => page.Parameters.Any(p => p.Name != _parameter);

    /// <summary>
    /// Expands a row without a locale into one per culture. An explicit locale limits the row to that culture.
    /// The caller supplies its path builder so export validation still checks every supplied parameter.
    /// </summary>
    public IEnumerable<LocaleRouteEntry> Expand(
        RouteValueDictionary values, Func<RouteValueDictionary, string> pathFor)
    {
        if (_parameter is null || options is null)
        {
            yield return new LocaleRouteEntry(pathFor(values), page.Pattern);
            yield break;
        }

        var cultures = options.SupportedCultures;
        if (values.TryGetValue(_parameter, out var value) && value is not null)
        {
            var explicitCulture = Convert.ToString(value, CultureInfo.InvariantCulture);
            var supported = cultures.FirstOrDefault(culture => string.Equals(culture, explicitCulture, StringComparison.OrdinalIgnoreCase));
            if (supported is null)
            {
                yield return new LocaleRouteEntry(pathFor(values), page.Pattern);
                yield break;
            }

            cultures = [supported];
        }

        var localized = new RouteValueDictionary(values);
        var startsWithLocale = page.Pattern.StartsWith($"/[{_parameter}]", StringComparison.OrdinalIgnoreCase);
        foreach (var culture in cultures)
        {
            localized[_parameter] = culture;
            var prefixed = pathFor(localized);
            string? unprefixed = null;
            string groupPath;
            if (startsWithLocale)
            {
                var prefixLength = 1 + Uri.EscapeDataString(culture).Length;
                groupPath = prefixed.Length == prefixLength ? "/" : prefixed[prefixLength..];
                var first = PathString.FromUriComponent(groupPath).Value!.Split('/')[1];
                if (!string.Equals(first, "_netjes", StringComparison.OrdinalIgnoreCase)
                    && !options.SupportedCultures.Contains(first, StringComparer.OrdinalIgnoreCase))
                {
                    unprefixed = groupPath;
                }
            }
            else
            {
                // Locale routing removes only a leading locale segment. Use the default culture's path to group
                // a route with a locale parameter farther down.
                localized[_parameter] = options.SupportedCultures[0];
                groupPath = pathFor(localized);
            }

            yield return new LocaleRouteEntry(prefixed, page.Pattern, culture, new LocaleGroup(page.Pattern, groupPath, unprefixed));
        }
    }

    /// <summary>Models a document request for sitemap and export planning, which have no page request to reuse.</summary>
    public static HttpContext CreateDocumentProbe(IServiceProvider services, Uri? address)
    {
        var probe = new DefaultHttpContext { RequestServices = services };
        probe.Request.Headers.Accept = MediaTypeNames.Text.Html;
        if (address is not null)
        {
            probe.Request.Scheme = address.Scheme;
            probe.Request.Host = new HostString(address.Authority);
        }

        return probe;
    }

    /// <summary>Keep locale URLs that route to their page, using the bare path where locale routing allows it.</summary>
    public static async Task<List<LocaleRouteEntry>> SelectPathsAsync(
        List<LocaleRouteEntry> entries, HttpContext http, NetjesLocalizationOptions? options, bool export)
    {
        if (options is null || http.RequestServices.GetService<LocalizationMarker>() is not { Routing: { } routing } marker)
        {
            return entries;
        }

        var selected = new List<LocaleRouteEntry>(entries.Count);
        var canUseBarePaths = !options.PrefixDefaultLocale || (!export && options.Alternates && marker.Redirects);
        Dictionary<LocaleGroup, bool> usableBarePaths = [];
        foreach (var entry in entries)
        {
            if (entry.Group.HasValue && !await routing.CanUsePagePathAsync(http, entry.Path, entry.Pattern))
            {
                continue;
            }

            if (!canUseBarePaths || entry.Group is not { UnprefixedPath: { } path } group
                || (options.PrefixDefaultLocale && Path.HasExtension(path)))
            {
                selected.Add(entry);
                continue;
            }

            if (!usableBarePaths.TryGetValue(group, out var usable))
            {
                usable = await routing.CanUsePagePathAsync(http, path, group.Pattern, bare: true);
                usableBarePaths.Add(group, usable);
            }

            selected.Add(usable ? entry with
            {
                Path = !options.PrefixDefaultLocale && entry.Locale == options.SupportedCultures[0] ? path : entry.Path,
                DefaultAlternate = path,
            } : entry);
        }

        return selected;
    }

    public static Dictionary<string, string> Alternates(
        IEnumerable<LocaleRouteEntry> entries, NetjesLocalizationOptions options, bool export)
    {
        var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? defaultAlternate = null;
        foreach (var entry in entries)
        {
            if (entry.Locale is { } culture)
            {
                links.TryAdd(culture, entry.Path);
                defaultAlternate = entry.DefaultAlternate;
            }
        }

        if (defaultAlternate is not null && (!export || links.GetValueOrDefault(options.SupportedCultures[0]) == defaultAlternate))
        {
            links["x-default"] = defaultAlternate;
        }

        return links;
    }

    /// <summary>The page's path for a set of route values; catch-all values are arrays of segments.</summary>
    internal static string PathFor(PageRoute page, RouteValueDictionary values, bool escapeLiterals)
    {
        var parameters = page.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var segments = new List<string>();
        foreach (var segment in page.Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = segment.Trim('[', ']').TrimStart('.');
            if (!segment.StartsWith('[') || !parameters.TryGetValue(name, out var parameter))
            {
                segments.Add(escapeLiterals ? Uri.EscapeDataString(segment) : segment);
                continue;
            }

            values.TryGetValue(parameter.Name, out var value);
            var parts = value switch
            {
                null => [],
                string text when parameter.Kind != RouteParameterKind.Single => text.Split('/', StringSplitOptions.RemoveEmptyEntries),
                string text => [text],
                System.Collections.IEnumerable items => items.Cast<object?>().Select(i => Convert.ToString(i, CultureInfo.InvariantCulture) ?? "").ToArray(),
                _ => [Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""],
            };
            segments.AddRange(parts.Select(Uri.EscapeDataString));
        }

        return "/" + string.Join('/', segments);
    }
}
