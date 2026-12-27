using System.Collections.ObjectModel;

namespace RunnerWatch.Core.ViewModels;

/// <summary>Searching, filtering and grouping the job queue.</summary>
public sealed partial class MonitorViewModel
{
    // ----- search, filter and grouping of the job queue -----
    string _searchText = "";
    JobStatusFilter _statusFilter;
    JobGrouping _groupBy;

    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value ?? "")) ApplyFilter(); } }
    public JobStatusFilter StatusFilter { get => _statusFilter; set { if (Set(ref _statusFilter, value)) { Persist(x => x with { StatusFilter = value }); ApplyFilter(); } } }
    public JobGrouping GroupBy { get => _groupBy; set { if (Set(ref _groupBy, value)) { Persist(x => x with { GroupBy = value }); Raise(nameof(ShowGroupHeaders)); ApplyFilter(); } } }
    public bool ShowGroupHeaders => GroupBy != JobGrouping.None;
    public bool HasFilter => _searchText.Trim().Length > 0 || _statusFilter != JobStatusFilter.All;
    public string FilterSummary => HasFilter && _hasData && _allJobs.Count > 0
        ? $"Showing {Jobs.Count} of {_allJobs.Count} {(_allJobs.Count == 1 ? "job" : "jobs")}" : "";
    public ObservableCollection<JobGroup> JobGroups { get; } = [];

    /// <summary>Rebuilds what the queue shows from the full job list: search, status filter, grouping, then the empty state.</summary>
    void ApplyFilter()
    {
        Raise(nameof(HasFilter));
        if (_hasData)
        {
            var groups = GroupJobs(FilteredJobs());
            Replace(JobGroups, groups);
            Replace(Jobs, groups.SelectMany(g => g.Jobs).ToList()); // the flat list follows display order
            JobsEmpty = EmptyJobsState();
        }
        Raise(nameof(FilterSummary));
    }

    /// <summary>Jobs passing the status filter whose text contains every search word (case-insensitive).</summary>
    List<JobCard> FilteredJobs()
    {
        var words = _searchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToArray();
        return _allJobs.Where(j => Matches(j, _statusFilter) && words.All(j.SearchBlob.Contains)).ToList();
    }

    List<JobGroup> GroupJobs(List<JobCard> shown) => GroupBy switch
    {
        JobGrouping.Repository => shown.GroupBy(j => j.Repo, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new JobGroup($"{g.Key} · {g.Count()}", g.ToList())).ToList(),
        JobGrouping.Runner => GroupByRunner(shown),
        _ => shown.Count == 0 ? [] : [new JobGroup("", shown)],
    };

    /// <summary>Says why the queue is empty: nothing active at all, or everything filtered out.</summary>
    EmptyState? EmptyJobsState() =>
        _allJobs.Count == 0
            ? new EmptyState("All clear", "No active self-hosted jobs were returned. Check any access warnings above.", "✓")
            : Jobs.Count == 0 ? new EmptyState("No jobs match your filter", $"Clear the search or filter to see all {_allJobs.Count} {(_allJobs.Count == 1 ? "job" : "jobs")}.", "⌕")
            : null;

    static bool Matches(JobCard j, JobStatusFilter f) => f switch
    {
        JobStatusFilter.Running => j.IsRunning,
        JobStatusFilter.Queued => !j.IsRunning && !j.IsUnmatched,
        JobStatusFilter.Unmatched => j.IsUnmatched,
        _ => true,
    };

    static List<JobGroup> GroupByRunner(List<JobCard> shown)
    {
        // Jobs needing attention first, then each runner's running jobs, then the general wait.
        var groups = new List<JobGroup>();
        void Add(string name, List<JobCard> jobs) { if (jobs.Count > 0) groups.Add(new JobGroup($"{name} · {jobs.Count}", jobs)); }
        Add("No matching runner", shown.Where(j => j.IsUnmatched).ToList());
        foreach (var g in shown.Where(j => j.IsRunning && j.AssignedRunnerName is not null)
                     .GroupBy(j => j.AssignedRunnerName!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            Add(g.Key, g.ToList());
        Add("Running · runner unknown", shown.Where(j => j.IsRunning && j.AssignedRunnerName is null).ToList());
        Add("Waiting for a runner", shown.Where(j => !j.IsRunning && !j.IsUnmatched).ToList());
        return groups;
    }


    public RelayCommand ClearFiltersCommand { get; private set; } = null!;

    /// <summary>Starts from the filter and grouping remembered last time (the search text is never remembered).</summary>
    void RestoreFilters()
    {
        _statusFilter = _saved.StatusFilter;
        _groupBy = _saved.GroupBy;
    }

    void InitFilterCommands() => ClearFiltersCommand = new RelayCommand(_ => ClearFilters());

    void ClearFilters()
    {
        _searchText = "";
        _statusFilter = JobStatusFilter.All;
        Persist(x => x with { StatusFilter = JobStatusFilter.All });
        Raise(nameof(SearchText));
        Raise(nameof(StatusFilter));
        ApplyFilter();
    }
}
