using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Netjes.Rendering;

/// <summary>Collects request tags without writing to the output cache's non-thread-safe tag set during a render.</summary>
internal sealed class PageCacheTags(ILogger<PageCacheTags> logger) : IPageCacheTags, IDisposable
{
    private const int MaxTagLength = 256;
    private const int MaxTags = 64;
    private const string ReservedPrefix = "netjes-";

    private readonly object _gate = new();
    private OutputCacheContext? _context;
    private PageCacheTags? _parent;
    private List<string>? _tags;
    private bool _warnedOfInvalidTag;
    private bool _warnedOfReservedTag;
    private bool _warnedOfTagCount;

    public void Add(params string[] tags)
    {
        if (_parent is { } parent)
        {
            parent.Add(tags);
            return;
        }

        lock (_gate)
        {
            if (!CanCollect(_context))
            {
                return;
            }

            ArgumentNullException.ThrowIfNull(tags);
            foreach (var tag in tags)
            {
                if (string.IsNullOrWhiteSpace(tag) || tag.Length > MaxTagLength || tag.Any(char.IsControl))
                {
                    if (!_warnedOfInvalidTag)
                    {
                        _warnedOfInvalidTag = true;
                        logger.LogWarning("Skipping an invalid render-time cache tag. Tags must be non-blank, at most {MaxLength} characters, and contain no control characters.", MaxTagLength);
                    }
                }
                else if (tag.StartsWith(ReservedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (!_warnedOfReservedTag)
                    {
                        _warnedOfReservedTag = true;
                        logger.LogWarning("Skipping a render-time cache tag with the reserved {Prefix} prefix.", ReservedPrefix);
                    }
                }
                else if (_tags?.Contains(tag, StringComparer.Ordinal) is not true)
                {
                    if (_tags?.Count == MaxTags)
                    {
                        WarnOfTagCount();
                        break;
                    }

                    (_tags ??= []).Add(tag);
                }
            }
        }
    }

    internal static PageCacheTags? For(HttpContext http) => http.RequestServices.GetService<IPageCacheTags>() as PageCacheTags;

    internal void Begin(OutputCacheContext context)
    {
        lock (_gate)
        {
            _context = context;
        }
    }

    internal string[]? Merge(OutputCacheContext context)
    {
        lock (_gate)
        {
            var tags = _tags;
            _context = null;
            _tags = null;
            if (tags is null || !CanCollect(context))
            {
                return null;
            }

            var originalCount = context.Tags.Count;
            foreach (var tag in tags)
            {
                if (context.Tags.Contains(tag))
                {
                    continue;
                }

                if (context.Tags.Count >= MaxTags)
                {
                    WarnOfTagCount();
                    break;
                }

                context.Tags.Add(tag);
            }

            return context.Tags.Count == originalCount ? null : context.Tags.ToArray();
        }
    }

    private static bool CanCollect(OutputCacheContext? context) =>
        context is { EnableOutputCaching: true, AllowCacheStorage: true }
        && ReferenceEquals(context, context.HttpContext.Features.Get<IOutputCacheFeature>()?.Context)
        && !context.HttpContext.RequestAborted.IsCancellationRequested
        && !CacheBypass.Applied(context, CacheBypass.Draft)
        && !CacheBypass.Applied(context, CacheBypass.Development)
        && !CacheBypass.Applied(context, CacheBypass.FailedFormPost)
        && !CacheBypass.Applied(context, CacheBypass.UnreadQuery);

    private void WarnOfTagCount()
    {
        if (!_warnedOfTagCount)
        {
            _warnedOfTagCount = true;
            logger.LogWarning("Skipping render-time cache tags beyond the limit of {MaxTags} tags per output-cache entry.", MaxTags);
        }
    }

    // Deferred values still need separate DI scopes for other services. Only the tag buffer is shared.
    internal IServiceScopeFactory LinkScopes(IServiceScopeFactory scopes) =>
        CanCollect(_context) ? new LinkedScopes(scopes, this) : scopes;

    private sealed class LinkedScopes(IServiceScopeFactory scopes, PageCacheTags parent) : IServiceScopeFactory
    {
        public IServiceScope CreateScope()
        {
            var scope = scopes.CreateScope();
            if (scope.ServiceProvider.GetService<IPageCacheTags>() is PageCacheTags child)
            {
                child._parent = parent;
            }

            return scope;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _context = null;
            _tags = null;
        }
    }
}
