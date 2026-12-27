using System.Text.Json;
using System.Text.RegularExpressions;

namespace RunnerWatch.Core.ViewModels;

/// <summary>Polling: one refresh at a time, showing results or errors, pausing, and the timer between polls.</summary>
public sealed partial class MonitorViewModel
{
    [GeneratedRegex("rate limit", RegexOptions.IgnoreCase)]
    private static partial Regex RateLimit();

    /// <summary>How a poll ended.</summary>
    enum Outcome { Live, Partial, RateLimited, Failed }

    /// <summary>The outcome, how long to wait before the next poll (before cost pacing), and whether request time counts towards that wait.</summary>
    readonly record struct RefreshResult(Outcome Outcome, TimeSpan Delay, bool FollowCadence);

    /// <summary>
    /// One poll: collect, show the result (or the error, keeping stale data visible), then schedule the next.
    /// Never overlaps another poll, and ignores the result if the session ended meanwhile.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (!IsConnected || _refreshing || _source is null) return;
        CancelTimer();
        _refreshing = true;
        Raise(nameof(CanRefresh));
        RefreshLabel = "Refreshing…";
        var (generation, source, started) = (_generation, _source, _time.GetTimestamp());
        using var request = new CancellationTokenSource(RefreshTimeout);
        _request = request;

        RefreshResult? result = null; // stays null if the session ended while we waited
        try { result = await CollectAndShowAsync(source, request.Token, generation); }
        catch (Exception e) { if (generation == _generation) result = ShowFailure(e); }
        finally
        {
            if (generation == _generation) FinishRefresh(source, result ?? new RefreshResult(Outcome.Failed, Cadence, false), started, generation);
        }
    }

    async Task<RefreshResult?> CollectAndShowAsync(ISnapshotSource source, CancellationToken ct, int generation)
    {
        var data = await source.CollectAsync(ct);
        if (generation != _generation) return null;
        Apply(data);
        var limited = data.Warnings.Any(w => RateLimit().IsMatch(w));
        if (!limited) _limitedStreak = 0;
        LiveDot = data.Warnings.Count > 0 ? "amber" : "green";
        ErrorNotice = "";
        var outcome = limited ? Outcome.RateLimited : data.Warnings.Count > 0 ? Outcome.Partial : Outcome.Live;
        return new RefreshResult(outcome, limited ? NextBackoff() : Cadence, FollowCadence: !limited);
    }

    /// <summary>Shows a safe message (never internals) and keeps whatever was last shown on screen.</summary>
    RefreshResult ShowFailure(Exception e)
    {
        var message = e switch
        {
            OperationCanceledException => "Refresh timed out. Select fewer repositories or check your connection.",
            GitHubException or ValidationException => e.Message,
            _ => "Could not refresh from GitHub. Check your connection and try again.",
        };
        var limited = RateLimit().IsMatch(message);
        ErrorNotice = $"{message}{(_hasSucceeded ? " Displaying the last successful snapshot; it may be out of date." : " No live data has been loaded.")}";
        LiveDot = "amber";
        return new RefreshResult(limited ? Outcome.RateLimited : Outcome.Failed, limited ? NextBackoff() : Cadence, FollowCadence: false);
    }

    /// <summary>Re-enables refreshing, updates the status line, and schedules the next poll (unless paused).</summary>
    void FinishRefresh(ISnapshotSource source, RefreshResult result, long started, int generation)
    {
        _refreshing = false;
        _request = null;
        Raise(nameof(CanRefresh));
        RefreshCommand.RaiseCanExecuteChanged();

        var pace = PaceNext(source, result.Delay);
        ShowStatus(result.Outcome, pace);
        if (_paused) { ShowPaused(); RunQueuedRefresh(); }
        else if (IsConnected) Schedule(WaitBeforeNext(result, pace.Delay, started), generation);
    }

    /// <summary>Request time counts towards the cadence, but never closer than <see cref="MinGap"/>; a queued refresh goes at once.</summary>
    TimeSpan WaitBeforeNext(RefreshResult result, TimeSpan delay, long started)
    {
        var wait = result.FollowCadence ? Max(MinGap, delay - _time.GetElapsedTime(started)) : delay;
        if (!_refreshAgain) return wait;
        _refreshAgain = false; // the repository choice changed mid-refresh
        return TimeSpan.Zero;
    }

    /// <summary>A refresh asked for while one was running (repository choice changed) happens now, even when paused.</summary>
    void RunQueuedRefresh()
    {
        if (!_refreshAgain) return;
        _refreshAgain = false;
        _ = RefreshAsync();
    }

    // ----- pause live updates (not remembered: the app must never start silently frozen) -----
    const string PausedLabel = "Paused · refresh manually or resume";
    bool _paused;
    public bool IsPaused => _paused;
    public string PauseLabel => _paused ? "Resume updates" : "Pause updates";

    void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        Raise(nameof(IsPaused)); Raise(nameof(PauseLabel));
        if (paused)
        {
            CancelTimer();
            if (IsConnected) ShowPaused();
        }
        else if (IsConnected) _ = RefreshAsync(); // catch up now; the refresh restarts the timer
    }

    void ShowPaused()
    {
        RefreshLabel = PausedLabel;
        CadenceLabel = "paused";
        LiveDot = "amber";
    }


    /// <summary>Clears the pause (a new session always starts live).</summary>
    void ClearPause()
    {
        if (!_paused) return;
        _paused = false;
        Raise(nameof(IsPaused));
        Raise(nameof(PauseLabel));
    }

    // ----- showing a snapshot -----
    /// <summary>Shows a new snapshot. The view is rebuilt only when something changed, keeping selection, focus and scroll stable.</summary>
    void Apply(Snapshot data)
    {
        _hasSucceeded = true;
        LastUpdated = $"Last updated {_time.GetLocalNow():T}";
        var fingerprint = JsonSerializer.Serialize(data);
        if (fingerprint == _fingerprint) { UpdateAges(); return; } // ages still advance with the clock
        _fingerprint = fingerprint;
        UpdateRepoChoices(data.AvailableRepos);
        ShowSummary(data);
        ShowRunnersAndJobs(data);
        ShowWarnings(data);
    }

    void ShowSummary(Snapshot data)
    {
        Available = data.Summary.Available.ToString();
        Busy = data.Summary.Busy.ToString();
        Offline = data.Summary.Offline.ToString();
        Queued = data.Summary.Queued.ToString();
        RunnerCount = data.Runners.Count.ToString();
        JobCount = data.Jobs.Count.ToString();
        Scope = Presenter.Scope(data);
    }

    void ShowRunnersAndJobs(Snapshot data)
    {
        Replace(Runners, Presenter.Runners(data));
        _allJobs.Clear();
        _allJobs.AddRange(Presenter.Jobs(data));
        UpdateAges();
        _hasData = true;
        RunnersEmpty = Runners.Count == 0 ? new EmptyState("No runners found", "No repository or organization self-hosted runners were returned. Check any access warnings above.", "⌘") : null;
        ApplyFilter();
    }

    void ShowWarnings(Snapshot data)
    {
        SetScopeFix(data.Warnings.Any(w => w.Contains(SnapshotCollector.ScopeFixCommand, StringComparison.Ordinal)));
        WarningNotice = data.Warnings.Count > 0 ? $"Incomplete snapshot — counts cover returned data only.\n{string.Join("\n", data.Warnings)}" : "";
    }

    /// <summary>Job ages (and the stale highlight) advance with the clock even when the data has not changed.</summary>
    void UpdateAges()
    {
        var now = _time.GetUtcNow();
        foreach (var job in _allJobs) job.UpdateAge(now, StaleQueueThreshold);
    }

    // ----- the poll timer -----
    void CancelTimer()
    {
        _timer?.Cancel();
        _timer = null;
    }

    void Schedule(TimeSpan delay, int generation)
    {
        CancelTimer();
        var timer = _timer = new CancellationTokenSource();
        _ = WaitThenRefreshAsync(delay, timer, generation);
    }

    async Task WaitThenRefreshAsync(TimeSpan delay, CancellationTokenSource timer, int generation)
    {
        try { await _delayer.Delay(delay, timer.Token); }
        catch (OperationCanceledException) { return; }
        if (generation != _generation || timer.IsCancellationRequested) return;
        await RefreshAsync();
    }
}
