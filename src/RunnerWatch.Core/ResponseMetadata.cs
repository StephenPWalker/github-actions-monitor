using System.Globalization;
using System.Net.Http.Headers;

namespace RunnerWatch.Core;

/// <summary>
/// Everything worth remembering from GitHub's response headers, apart from the body: the hourly quota,
/// the token's OAuth scopes, and how many requests were sent (and billed) since last asked. Thread-safe.
/// </summary>
internal sealed class ResponseMetadata
{
    const long MaxUnixSeconds = 253_402_300_799; // year 9999: the last time DateTimeOffset can hold

    readonly object _quotaLock = new();
    QuotaInfo? _quota;
    volatile IReadOnlyCollection<string>? _scopes;
    int _requests, _billed;

    /// <summary>The latest quota reported: the newest window, and within it the lowest remaining figure.</summary>
    public QuotaInfo? Quota { get { lock (_quotaLock) return _quota; } }

    /// <summary>OAuth scopes as last reported; null if GitHub never said (fine-grained tokens send none).</summary>
    public IReadOnlyCollection<string>? Scopes => _scopes;

    /// <summary>Counts a request as billed until GitHub answers 304 (<see cref="RefundNotModified"/>).</summary>
    public void CountRequest()
    {
        Interlocked.Increment(ref _requests);
        Interlocked.Increment(ref _billed);
    }

    /// <summary>A 304 "not modified" reply does not count against the hourly quota.</summary>
    public void RefundNotModified() => Interlocked.Decrement(ref _billed);

    /// <summary>Returns the counts since the last call and starts again from zero.</summary>
    public RequestUsage TakeUsage() => new(Interlocked.Exchange(ref _requests, 0), Interlocked.Exchange(ref _billed, 0));

    /// <summary>Reads the quota and scope headers of any response, successful or not.</summary>
    public void Observe(HttpResponseHeaders headers)
    {
        ObserveQuota(headers);
        ObserveScopes(headers);
    }

    void ObserveScopes(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("X-OAuth-Scopes", out var values)) return;
        _scopes = values
            .SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.Ordinal);
    }

    void ObserveQuota(HttpResponseHeaders headers)
    {
        if (!TryNumber(headers, "X-RateLimit-Remaining", out var remaining)
            || !TryNumber(headers, "X-RateLimit-Limit", out var limit)
            || !TryNumber(headers, "X-RateLimit-Reset", out var reset)) return;
        // Nonsense figures (a zero limit, more left than the limit, an impossible date) are ignored.
        if (limit <= 0 || limit > int.MaxValue || remaining > limit || reset > MaxUnixSeconds) return;

        var seen = new QuotaInfo((int)remaining, (int)limit, DateTimeOffset.FromUnixTimeSeconds(reset));
        lock (_quotaLock)
        {
            // Replies can arrive out of order: a newer window always wins, and within one window the lowest figure does.
            var newer = _quota is null || seen.ResetsAt > _quota.ResetsAt;
            var lower = _quota is not null && seen.ResetsAt == _quota.ResetsAt && seen.Remaining < _quota.Remaining;
            if (newer || lower) _quota = seen;
        }
    }

    static bool TryNumber(HttpResponseHeaders headers, string name, out long value)
    {
        value = 0;
        return headers.TryGetValues(name, out var v)
            && long.TryParse(v.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
