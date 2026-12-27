namespace RunnerWatch.Core;

/// <summary>Whether a runner is online and idle, online and working, or not connected.</summary>
public enum RunnerState { Available, Busy, Offline }

/// <summary>Where a runner is registered: one repository, or a whole organization.</summary>
public enum RunnerScope { Repository, Organization }

/// <summary>A self-hosted runner. <c>Key</c> is unique across scopes (the same numeric id can appear in several).</summary>
public sealed record Runner(
    string Key, long Id, string Name, string? Os, RunnerState State,
    IReadOnlyList<string> Labels, RunnerScope Scope, string? Organization, string? Repo);

/// <summary>An active workflow job. Queued jobs list the runners whose labels <i>would</i> match; GitHub makes the real assignment.</summary>
public sealed record Job(
    long Id, string? Name, string Repo, string? Workflow, string? Branch, long? RunNumber, string? CreatedAt,
    string Status, long? RunnerId, string? RunnerName, IReadOnlyList<string> Labels,
    IReadOnlyList<string> MatchingRunnerKeys, string? AssignedRunnerKey, string ActionsUrl,
    string? JobCreatedAt = null, string? StartedAt = null, long? RunId = null)
{
    /// <summary>True once a runner has picked the job up.</summary>
    public bool IsRunning => Status == "in_progress";
}

/// <summary>Counts shown in the stat tiles.</summary>
public sealed record Summary(int Available, int Busy, int Offline, int Queued, int Running);

/// <summary>Everything one refresh learned. <c>AvailableRepos</c> is what the picker may offer, whatever the current filter.</summary>
public sealed record Snapshot(
    string Username, int Repositories, int Organizations, Summary Summary,
    IReadOnlyList<Runner> Runners, IReadOnlyList<Job> Jobs, IReadOnlyList<string> Warnings,
    IReadOnlyList<string>? AvailableRepos = null);
