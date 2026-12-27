using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace RunnerWatch.Core;

/// <summary>
/// Short-lived cache for slow-changing listings (organizations, repositories). Live data
/// (runners, runs, jobs) is never cached. One instance belongs to one credential, so
/// different accounts never see each other's data; nothing is persisted.
/// </summary>
public sealed class CachingApi(IGitHubApi inner, TimeSpan ttl, IReadOnlyCollection<string> prefixes, TimeProvider? time = null) : IGitHubApi, IScopeReporter
{
    /// <summary>The wrapped client's token scopes (the cache itself learns nothing new).</summary>
    public IReadOnlyCollection<string>? TokenScopes => (inner as IScopeReporter)?.TokenScopes;

    readonly TimeProvider _time = time ?? TimeProvider.System;
    readonly ConcurrentDictionary<string, (long At, JsonNode Value)> _entries = new();

    /// <inheritdoc />
    public async Task<JsonNode> GetAsync(string endpoint, CancellationToken ct = default)
    {
        if (!prefixes.Any(endpoint.StartsWith)) return await inner.GetAsync(endpoint, ct).ConfigureAwait(false);
        if (_entries.TryGetValue(endpoint, out var hit) && _time.GetElapsedTime(hit.At) < ttl)
            return hit.Value.DeepClone();
        var value = await inner.GetAsync(endpoint, ct).ConfigureAwait(false);
        _entries[endpoint] = (_time.GetTimestamp(), value.DeepClone());
        return value;
    }
}
