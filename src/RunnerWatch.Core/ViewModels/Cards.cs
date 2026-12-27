using System.Text.RegularExpressions;

namespace RunnerWatch.Core.ViewModels;

/// <summary>A friendly placeholder shown instead of an empty list.</summary>
public sealed record EmptyState(string Title, string Detail, string Icon);

/// <summary>Text with an optional link; a null link is plain text.</summary>
public sealed record LinkItem(string Text, string? Url);

/// <summary>Builds GitHub links only from validated parts, and decides which links the app may ever open or copy.</summary>
public static partial class ActionsLinks
{
    const string Seg = "[A-Za-z0-9._-]+";

    [GeneratedRegex("^https://github\\.com/(?:" + Seg + "/" + Seg + "/(?:actions(?:/runs/[0-9]+(?:/job/[0-9]+)?)?|settings/actions/runners/[0-9]+)|organizations/" + Seg + "/settings/actions/runners/[0-9]+)\\z")]
    private static partial Regex Allowed();

    [GeneratedRegex("^" + Seg + "\\z")]
    private static partial Regex Part();

    static string? Repo(string? repo)
    {
        var parts = (repo ?? "").Split('/');
        if (parts.Length != 2 || !parts.All(p => Part().IsMatch(p) && p is not "." and not "..")) return null;
        return $"https://github.com/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}";
    }

    /// <summary>The repository's Actions page. Built from validated components, never from API-supplied URLs.</summary>
    public static string? For(string? repo) => Repo(repo) is { } r ? r + "/actions" : null;

    /// <summary>The page of one workflow run, or null if the parts are not valid.</summary>
    public static string? ForRun(string? repo, long runId) => runId > 0 && Repo(repo) is { } r ? $"{r}/actions/runs/{runId}" : null;

    /// <summary>The page of one job within a run, or null if the parts are not valid.</summary>
    public static string? ForJob(string? repo, long runId, long jobId) =>
        jobId > 0 && ForRun(repo, runId) is { } r ? $"{r}/job/{jobId}" : null;

    /// <summary>The job's own page when its run is known, otherwise the repository's Actions page.</summary>
    public static string? ForJobOrRepo(Job job) =>
        (job.RunId is { } run ? ForJob(job.Repo, run, job.Id) : null) ?? For(job.Repo);

    /// <summary>The runner's settings page (repository or organization).</summary>
    public static string? ForRunner(Runner runner)
    {
        if (runner.Id <= 0) return null;
        if (runner.Scope == RunnerScope.Organization)
            return runner.Organization is { } org && Part().IsMatch(org) && org is not "." and not ".."
                ? $"https://github.com/organizations/{Uri.EscapeDataString(org)}/settings/actions/runners/{runner.Id}" : null;
        return Repo(runner.Repo) is { } r ? $"{r}/settings/actions/runners/{runner.Id}" : null;
    }

    /// <summary>Only known github.com Actions and runner pages may be launched or copied.</summary>
    public static bool IsLaunchable(string? url) => url is not null && Allowed().IsMatch(url);
}

/// <summary>One entry of a card's context menu.</summary>
public sealed record CardAction(string Label, string Url);

/// <summary>A titled group of jobs (an empty title means "no header").</summary>
public sealed record JobGroup(string Header, IReadOnlyList<JobCard> Jobs);

/// <summary>Compact "how long" wording for queue and run times.</summary>
public static class JobAge
{
    /// <summary>"<1 min", "7 min", "1h 5m" or "2d 3h".</summary>
    public static string Format(TimeSpan span)
    {
        if (span < TimeSpan.FromMinutes(1)) return "<1 min";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours}h {span.Minutes}m";
        return $"{(int)span.TotalDays}d {span.Hours}h";
    }
}

/// <summary>What the view shows for one runner. Immutable: a change builds a new card.</summary>
public sealed class RunnerCard
{
    public required string Name { get; init; }
    /// <summary>The runner's settings page, or null when it cannot be built safely.</summary>
    public string? Url { get; init; }
    public required string Subtitle { get; init; }
    public required string Badge { get; init; }
    public required RunnerState State { get; init; }
    public required IReadOnlyList<string> Labels { get; init; }
    public required string StatusText { get; init; }
    /// <summary>State flags for styling; the badge text carries the same meaning for screen readers.</summary>
    public bool IsAvailable => State == RunnerState.Available;
    public bool IsBusy => State == RunnerState.Busy;
    public bool IsOffline => State == RunnerState.Offline;
    /// <summary>The spoken summary for screen readers.</summary>
    public string AutomationName => $"{Name}, {Badge}, {Subtitle}. {StatusText}";
    /// <summary>Jobs this runner is running, and the queued jobs that could run on it.</summary>
    public required IReadOnlyList<LinkItem> ActiveJobs { get; init; }
    public string? WaitingSummary { get; init; }
    public required IReadOnlyList<LinkItem> WaitingJobs { get; init; }

    /// <summary>Everything searchable about the card, in one string.</summary>
    public string AllText => string.Join("\n", new[] { Name, Subtitle, Badge }.Concat(Labels).Append(StatusText)
        .Concat(ActiveJobs.Select(a => a.Text)).Append(WaitingSummary ?? "").Concat(WaitingJobs.Select(a => a.Text)));
}

/// <summary>What the view shows for one job. The age and stale flag change over time, so it notifies.</summary>
public sealed class JobCard : ObservableObject
{
    /// <summary>The job's own page (or its repository's Actions page when the run is unknown).</summary>
    public required string? Url { get; init; }
    /// <summary>The run's page, if known.</summary>
    public string? RunUrl { get; init; }
    /// <summary>The context-menu entries for this job.</summary>
    public IReadOnlyList<CardAction> Actions { get; init; } = [];
    public required string Name { get; init; }
    public required string StatusLine { get; init; }
    public required string Meta { get; init; }
    public required string MatchText { get; init; }
    public required bool IsRunning { get; init; }
    /// <summary>GitHub's status word (queued, in_progress, ...), used in the spoken summary.</summary>
    public string Status { get; init; } = "";
    /// <summary>The spoken summary for screen readers; says so when the job needs attention.</summary>
    public string AutomationName => $"{Name}, {Status}, {Repo}.{(NeedsAttention ? " Needs attention." : "")} Open on GitHub.";
    /// <summary>Colour is never the only signal: stale or unmatched jobs also get a marker and this flag.</summary>
    public bool NeedsAttention => IsStale || IsUnmatched;
    /// <summary>"owner/name" of the repository.</summary>
    public string Repo { get; init; } = "";
    /// <summary>Queued with no visible runner whose labels match: needs attention.</summary>
    public bool IsUnmatched { get; init; }
    /// <summary>The runner a running job is on, when known.</summary>
    public string? AssignedRunnerName { get; init; }
    /// <summary>Lower-cased text the search box matches against.</summary>
    public string SearchBlob { get; init; } = "";
    /// <summary>When the wait (queued) or run (running) began, if GitHub told us.</summary>
    public DateTimeOffset? Since { get; init; }

    string _ageText = "";
    bool _isStale;
    /// <summary>How long the job has waited (or run), e.g. "7 min".</summary>
    public string AgeText { get => _ageText; private set => Set(ref _ageText, value); }
    /// <summary>True for a job that has waited in the queue longer than the threshold.</summary>
    public bool IsStale
    {
        get => _isStale;
        private set { if (Set(ref _isStale, value)) { Raise(nameof(NeedsAttention)); Raise(nameof(AutomationName)); } }
    }

    /// <summary>Recomputes the age text and whether the job is stale as of <paramref name="now"/>.</summary>
    public void UpdateAge(DateTimeOffset now, TimeSpan staleAfter)
    {
        if (Since is not { } since) { AgeText = ""; IsStale = false; return; }
        var age = now - since;
        AgeText = IsRunning ? $"running for {JobAge.Format(age)}" : $"queued {JobAge.Format(age)} ago";
        IsStale = !IsRunning && age > staleAfter;
    }
}

/// <summary>Pure presentation rules (wording, links, indexes): the single place UI text is decided.</summary>
public static class Presenter
{
    /// <summary>The sentence describing what was scanned.</summary>
    public static string Scope(Snapshot d) =>
        $"{d.Username} / {d.Repositories} {(d.Repositories == 1 ? "repository" : "repositories")} · {d.Organizations} {(d.Organizations == 1 ? "organization" : "organizations")} · {d.Summary.Running} running {(d.Summary.Running == 1 ? "job" : "jobs")}";

    /// <summary>Builds a card per runner, with the jobs it is running and the ones that could run on it.</summary>
    public static List<RunnerCard> Runners(Snapshot d)
    {
        // Index once: O(runners + jobs) instead of scanning every job for every runner.
        var active = d.Jobs.Where(j => j.IsRunning && j.AssignedRunnerKey is not null).ToLookup(j => j.AssignedRunnerKey!);
        var waiting = d.Jobs.Where(j => !j.IsRunning).SelectMany(j => j.MatchingRunnerKeys.Select(k => (k, j))).ToLookup(t => t.k, t => t.j);
        return d.Runners.Select(r => RunnerCardFor(r, active[r.Key].ToList(), waiting[r.Key].ToList())).ToList();
    }

    static RunnerCard RunnerCardFor(Runner r, List<Job> running, List<Job> waiting) => new()
    {
        Name = r.Name,
        Url = ActionsLinks.ForRunner(r),
        Subtitle = r.Scope == RunnerScope.Organization ? $"{r.Organization} · Organization" : r.Repo ?? "",
        Badge = r.State switch { RunnerState.Available => "Available", RunnerState.Busy => "Busy", _ => "Offline" },
        State = r.State,
        Labels = r.Labels,
        StatusText = r.State switch
        {
            RunnerState.Offline => "Runner is offline",
            RunnerState.Busy => running.Count > 0 ? "Currently running" : "Busy · job details not available",
            _ => "Ready for a job",
        },
        ActiveJobs = running.Select(j => new LinkItem($"↗ {Or(j.Workflow, "Workflow")} / {Or(j.Name, "Job")}", ActionsLinks.ForJobOrRepo(j))).ToList(),
        WaitingSummary = waiting.Count > 0 ? $"{waiting.Count} queued {(waiting.Count == 1 ? "job matches" : "jobs match")} labels · not assigned" : null,
        WaitingJobs = waiting.Select(j => new LinkItem($"↗ {Or(j.Name, "Job")} · {j.Repo}", ActionsLinks.ForJobOrRepo(j))).ToList(),
    };

    /// <summary>Builds a card per job in queue order.</summary>
    public static List<JobCard> Jobs(Snapshot d)
    {
        var byKey = d.Runners.ToDictionary(r => r.Key);
        return d.Jobs.Select(j => JobCardFor(j, byKey)).ToList();
    }

    static JobCard JobCardFor(Job j, Dictionary<string, Runner> byKey)
    {
        var assigned = AssignedRunnerName(j, byKey);
        return new JobCard
        {
            Url = ActionsLinks.ForJobOrRepo(j),
            RunUrl = j.RunId is { } run ? ActionsLinks.ForRun(j.Repo, run) : null,
            Actions = Actions(j),
            Since = Since(j),
            Repo = j.Repo,
            IsUnmatched = !j.IsRunning && j.MatchingRunnerKeys.Count == 0,
            AssignedRunnerName = assigned,
            SearchBlob = string.Join(' ', new[] { j.Name, j.Repo, j.Workflow, j.Branch, assigned }.Where(t => !string.IsNullOrEmpty(t))).ToLowerInvariant(),
            Name = Or(j.Name, "Job"),
            IsRunning = j.IsRunning,
            StatusLine = j.IsRunning ? "● RUNNING" : $"◷ {j.Status.ToUpperInvariant()}",
            Meta = $"{j.Repo} · {Or(j.Workflow, "Workflow")}{(j.RunNumber is { } n and > 0 ? $" #{n}" : "")}{(string.IsNullOrEmpty(j.Branch) ? "" : $" · {j.Branch}")}",
            MatchText = MatchText(j, assigned, byKey),
            Status = j.Status,
        };
    }

    /// <summary>The runner a running job is on: GitHub's own name for it, else the one we matched by id; null while queued or unknown.</summary>
    static string? AssignedRunnerName(Job j, Dictionary<string, Runner> byKey)
    {
        if (!j.IsRunning) return null;
        var matched = j.AssignedRunnerKey is { } key ? byKey.GetValueOrDefault(key)?.Name : null;
        return Or(j.RunnerName, matched) is { Length: > 0 } name ? name : null;
    }

    /// <summary>The line under a job: who has it, which runners could take it, or why none can.</summary>
    static string MatchText(Job j, string? assigned, Dictionary<string, Runner> byKey)
    {
        if (j.IsRunning) return $"Assigned: {Or(assigned, "runner details unavailable")}";
        var names = j.MatchingRunnerKeys.Select(k => byKey.GetValueOrDefault(k)).OfType<Runner>()
            .Select(r => $"{r.Name} ({r.State.ToString().ToLowerInvariant()})").ToList();
        return names.Count > 0 ? $"Label matches: {string.Join(", ", names)}" : "No matching runner found · check runner labels and access";
    }

    static List<CardAction> Actions(Job j)
    {
        var list = new List<CardAction>();
        if (j.RunId is { } run)
        {
            if (ActionsLinks.ForJob(j.Repo, run, j.Id) is { } job) list.Add(new("Open job", job));
            if (ActionsLinks.ForRun(j.Repo, run) is { } r) list.Add(new("Open run", r));
        }
        if (ActionsLinks.For(j.Repo) is { } repo) list.Add(new("Open repository Actions", repo));
        return list;
    }

    static DateTimeOffset? Since(Job j)
    {
        foreach (var text in j.IsRunning ? new[] { j.StartedAt, j.JobCreatedAt, j.CreatedAt } : new[] { j.JobCreatedAt, j.CreatedAt })
            if (DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)) return t;
        return null;
    }

    static string Or(params string?[] candidates) => candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c)) ?? "";
}

/// <summary>One repository in the picker: ticked means "monitor it".</summary>
public sealed class RepoChoice(string fullName) : ObservableObject
{
    bool _selected = true, _visible = true;
    /// <summary>"owner/name".</summary>
    public string FullName { get; } = fullName;
    /// <summary>Ticked in the picker (not yet applied).</summary>
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    /// <summary>False while the picker's search box filters this repository out.</summary>
    public bool IsVisible { get => _visible; set => Set(ref _visible, value); }
}
