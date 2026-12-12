using Microsoft.AspNetCore.OutputCaching;

namespace Netjes.Rendering;

/// <summary>Orders local cache writes and tag evictions without depending on the app's cache services.</summary>
internal sealed class CacheTagOverlap
{
    private const int EvictionHistoryLimit = 4096;
    private static readonly object RenderVersionKey = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _evictions = new(StringComparer.Ordinal);
    private readonly HashSet<PendingWrite> _pending = [];
    private long _version;
    private long _forgottenThrough;

    internal void BeginRender(OutputCacheContext context) =>
        context.HttpContext.Items[RenderVersionKey] = Volatile.Read(ref _version);

    internal Task BeginEviction(string tag)
    {
        lock (_gate)
        {
            ArgumentNullException.ThrowIfNull(tag);
            // A slow loader can discover its tags long after reading the data. Keep eviction order, not a TTL.
            if (_evictions.Count == EvictionHistoryLimit && !_evictions.ContainsKey(tag))
            {
                _forgottenThrough = _version;
                _evictions.Clear();
            }

            var version = _version + 1;
            _evictions[tag] = version;
            Volatile.Write(ref _version, version);
            return Task.WhenAll(_pending.Where(write => write.Tags.Contains(tag)).Select(write => write.Completed.Task));
        }
    }

    internal bool TryBeginWrite(OutputCacheContext? context, ReadOnlySpan<string> tags, out IDisposable? write)
    {
        write = null;
        if (tags.IsEmpty || context is null
            || !context.HttpContext.Items.TryGetValue(RenderVersionKey, out var value) || value is not long version)
        {
            return true;
        }

        lock (_gate)
        {
            if (version < _forgottenThrough)
            {
                return false;
            }

            HashSet<string> finalTags = new(StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                if (_evictions.GetValueOrDefault(tag) > version)
                {
                    return false;
                }

                finalTags.Add(tag);
            }

            var pending = new PendingWrite(this, finalTags);
            _pending.Add(pending);
            write = pending;
            return true;
        }
    }

    private sealed class PendingWrite(CacheTagOverlap overlap, HashSet<string> tags) : IDisposable
    {
        public HashSet<string> Tags { get; } = tags;
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose()
        {
            lock (overlap._gate)
            {
                overlap._pending.Remove(this);
            }

            Completed.SetResult();
        }
    }
}
