using System.Globalization;

namespace RunnerWatch.Core.ViewModels;

/// <summary>How often to poll: by what a refresh cost, by the hourly quota GitHub reports, and with escalating back-off after rate limits.</summary>
public sealed partial class MonitorViewModel
{
    // ----- timings -----
    static readonly TimeSpan Cadence = TimeSpan.FromSeconds(5);
    /// <summary>A slow request must never turn into back-to-back polling.</summary>
    static readonly TimeSpan MinGap = TimeSpan.FromSeconds(1);
    static readonly TimeSpan Backoff = TimeSpan.FromSeconds(60);
    static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(10);
    // GitHub's burst limit is about 900 requests a minute; stay well under it however big the account is.
    const double MaxRequestsPerMinute = 500;
    // The hourly quota is 5,000. Past this many billed calls in a rolling hour, slow right down.
    const int QuotaGuardBilled = 3000;
    static readonly TimeSpan GuardWindow = TimeSpan.FromHours(1);
    static readonly TimeSpan GuardDelay = TimeSpan.FromMinutes(5);
    /// <summary>With the quota used up, wait for the reset but never longer than this.</summary>
    static readonly TimeSpan MaxQuotaWait = TimeSpan.FromMinutes(65);
    /// <summary>A few seconds' grace after the reset time, so we do not race GitHub's clock.</summary>
    static readonly TimeSpan QuotaGrace = TimeSpan.FromSeconds(5);

    // ----- pacing -----
    readonly List<(DateTimeOffset At, int Billed)> _usage = [];
    int _limitedStreak;
    string _cadenceLabel = "5s refresh";

    /// <summary>The refresh interval in words, e.g. "5s refresh" or "5m refresh".</summary>
    public string CadenceLabel { get => _cadenceLabel; private set => Set(ref _cadenceLabel, value); }

    /// <summary>1 min, 2, 4, 8, then 10 minutes: repeated rate limits back off further each time.</summary>
    TimeSpan NextBackoff()
    {
        var wait = TimeSpan.FromTicks(Backoff.Ticks << Math.Min(_limitedStreak, 4));
        _limitedStreak++;
        return Min(wait, MaxBackoff);
    }

    /// <summary>Remembers billed calls for a rolling hour and returns how many were billed in it.</summary>
    int RecordUsage(RequestUsage usage)
    {
        var now = _time.GetUtcNow();
        _usage.RemoveAll(u => now - u.At >= GuardWindow);
        if (usage.Billed > 0) _usage.Add((now, usage.Billed));
        return _usage.Sum(u => u.Billed);
    }

    static string Every(TimeSpan t) => t.TotalSeconds >= 120 ? $"{Math.Ceiling(t.TotalMinutes):0}m" : $"{Math.Ceiling(t.TotalSeconds):0}s";


    // ----- quota -----
    QuotaInfo? _quota;
    public bool HasQuota => _quota is not null;
    /// <summary>True under 10% left. The text also carries a ⚠ so colour is never the only signal.</summary>
    public bool QuotaLow => _quota is { } q && q.Remaining * 10 < q.Limit;
    public string QuotaText => _quota is not { } q ? "" :
        $"{(QuotaLow ? "⚠ " : "")}{q.Remaining.ToString("N0", CultureInfo.InvariantCulture)} of {q.Limit.ToString("N0", CultureInfo.InvariantCulture)} API calls left · resets {LocalClock(q.ResetsAt)}";

    string LocalClock(DateTimeOffset when) => TimeZoneInfo.ConvertTime(when, _time.LocalTimeZone).ToString("HH:mm", CultureInfo.InvariantCulture);

    void SetQuota(QuotaInfo? quota)
    {
        _quota = quota;
        Raise(nameof(HasQuota)); Raise(nameof(QuotaLow)); Raise(nameof(QuotaText));
    }


    /// <summary>When to poll next, and whether it is slower than usual because of the quota.</summary>
    readonly record struct Pace(TimeSpan Delay, bool Slowed, bool QuotaExhausted);

    /// <summary>
    /// Pace by what this refresh cost: big accounts poll less often, heavy use of the hourly quota slows
    /// polling further, and GitHub's own figures win (other tools share the same quota). So the app can never run the token dry.
    /// </summary>
    Pace PaceNext(ISnapshotSource source, TimeSpan baseDelay)
    {
        var usage = source.TakeUsage();
        if (source.Quota is { } reported) SetQuota(reported);
        var delay = Max(baseDelay, TimeSpan.FromSeconds(usage.Requests * 60.0 / MaxRequestsPerMinute));
        var slowed = RecordUsage(usage) > QuotaGuardBilled;

        var now = _time.GetUtcNow();
        var exhausted = _quota is { Remaining: 0 } q && q.ResetsAt > now;
        if (exhausted) delay = Max(delay, Min(_quota!.ResetsAt - now + QuotaGrace, MaxQuotaWait));
        else if (QuotaLow) slowed = true;
        if (slowed) delay = Max(delay, GuardDelay);
        return new Pace(delay, slowed, exhausted);
    }

    /// <summary>The status line: what just happened and when it happens again.</summary>
    void ShowStatus(Outcome outcome, Pace pace)
    {
        var every = Every(pace.Delay);
        RefreshLabel = outcome switch
        {
            Outcome.RateLimited => $"Rate limited · retry in {every}",
            Outcome.Failed => $"Refresh failed · retrying in {every}",
            Outcome.Partial => "Partial data · see warnings",
            _ when pace.QuotaExhausted => $"Quota used up · resuming at {LocalClock(_quota!.ResetsAt)}",
            _ => pace.Slowed ? $"Slowed to protect your GitHub quota · every {every}" : $"Live · updating every {every}",
        };
        CadenceLabel = $"{every} refresh";
    }

    static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
