using System.Collections.Concurrent;

namespace RunnerWatch.Core;

/// <summary>A response kept for conditional re-requests: the validator, the body, and the Link header (a 304 may omit it).</summary>
internal readonly record struct SavedResponse(string ETag, byte[] Body, string? Link);

/// <summary>
/// Saved responses keyed by full URL. GitHub answers a repeat request that carries the saved ETag
/// with a body-less 304, which costs nothing against the hourly quota. One cache serves one token,
/// so entries are never shared between accounts. Bounded: when the total passes the cap it starts over.
/// </summary>
internal sealed class EtagCache(long maxBytes = 64L * 1024 * 1024)
{
    readonly ConcurrentDictionary<string, SavedResponse> _entries = new();
    long _bytes;

    public bool TryGet(string url, out SavedResponse saved) => _entries.TryGetValue(url, out saved);

    /// <summary>Saves a reply; a reply without an ETag removes any older copy, since it can no longer be validated.</summary>
    public void Store(string url, string? etag, byte[] body, string? link)
    {
        if (string.IsNullOrEmpty(etag)) { _entries.TryRemove(url, out _); return; }
        if (Interlocked.Add(ref _bytes, body.Length) > maxBytes)
        {
            _entries.Clear();
            Interlocked.Exchange(ref _bytes, body.Length);
        }
        _entries[url] = new SavedResponse(etag, body, link);
    }
}
