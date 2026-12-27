using System.Collections.ObjectModel;

namespace RunnerWatch.Core.ViewModels;

/// <summary>
/// The whole application behaviour, free of any UI toolkit: connect, poll, back off, show stale
/// data on errors, and never overlap requests. Views only bind to it.
/// It is split by concern across files: Refresh (polling), Pacing (cadence and quota), Filtering,
/// Personalization (display options and remembered settings), RepoPicker and Cli (first-run help).
/// </summary>
public sealed partial class MonitorViewModel : ObservableObject
{
    static readonly EmptyState NoRunnersYet = new("A home for your runners", "Connect your account to see your self-hosted runners and their current workload.", "⌘");
    static readonly EmptyState NoJobsYet = new("Nothing to show yet", "Your running and queued self-hosted jobs will appear here.", "≡");

    // Collaborators (all replaceable in tests).
    readonly Func<ConnectionRequest, ISnapshotSource> _sourceFactory;
    readonly TimeProvider _time;
    readonly IDelayer _delayer;
    readonly IUrlLauncher _launcher;
    readonly IClipboardService _clipboard;
    readonly IGhProbe? _gh;
    readonly ISettingsStore _settings;

    // Session state.
    AppSettings _saved;
    readonly List<JobCard> _allJobs = [];
    bool _hasData;
    ISnapshotSource? _source;
    int _generation;       // bumped whenever a session starts or ends, so stale results are ignored
    bool _refreshing;
    bool _hasSucceeded;
    string? _fingerprint;  // identifies the last snapshot shown, to skip rebuilding an unchanged view
    CancellationTokenSource? _timer, _request;

    public MonitorViewModel(Func<ConnectionRequest, ISnapshotSource> sourceFactory, TimeProvider? time = null, IDelayer? delayer = null,
        IUrlLauncher? launcher = null, IClipboardService? clipboard = null, ISettingsStore? settings = null, IGhProbe? gh = null)
    {
        _sourceFactory = sourceFactory;
        _time = time ?? TimeProvider.System;
        _delayer = delayer ?? new TaskDelayer();
        _launcher = launcher ?? new BrowserLauncher();
        _clipboard = clipboard ?? new NullClipboard();
        _settings = settings ?? new NullSettingsStore();
        _gh = gh;

        _saved = LoadSaved();
        _username = _saved.Username;
        _repos = _saved.Repos;
        RestorePersonalization();
        RestoreFilters();

        InitCoreCommands();
        InitPersonalizationCommands();
        InitFilterCommands();
        InitCliCommands();
        InitRepoPickerCommands();
        ResetDashboard();
    }

    /// <summary>How long one snapshot may take before it is abandoned.</summary>
    public TimeSpan RefreshTimeout { get; set; } = TimeSpan.FromSeconds(120);

    /// <summary>Jobs queued longer than this are highlighted as stale.</summary>
    public TimeSpan StaleQueueThreshold { get; set; } = TimeSpan.FromMinutes(10);

    // Choices offered by the drop-downs.
    public static JobStatusFilter[] StatusFilters { get; } = Enum.GetValues<JobStatusFilter>();
    public static AppTheme[] Themes { get; } = Enum.GetValues<AppTheme>();
    public static Density[] Densities { get; } = Enum.GetValues<Density>();
    public static JobGrouping[] Groupings { get; } = Enum.GetValues<JobGrouping>();

    // Commands the view binds to (buttons and keyboard shortcuts).
    public RelayCommand OpenCommand { get; private set; } = null!;
    public RelayCommand CopyCommand { get; private set; } = null!;
    public RelayCommand ConnectCommand { get; private set; } = null!;
    public RelayCommand DisconnectCommand { get; private set; } = null!;
    public RelayCommand RefreshCommand { get; private set; } = null!;
    public RelayCommand ToggleHelpCommand { get; private set; } = null!;
    public RelayCommand TogglePauseCommand { get; private set; } = null!;

    void InitCoreCommands()
    {
        // Only validated github.com Actions links are ever opened or copied.
        OpenCommand = new RelayCommand(p => { if (p is string url && ActionsLinks.IsLaunchable(url)) _launcher.Open(url); });
        CopyCommand = new RelayCommand(p => { if (p is string url && ActionsLinks.IsLaunchable(url)) _clipboard.SetText(url); });
        ConnectCommand = new RelayCommand(_ => _ = ConnectAsync(), _ => !IsConnected);
        DisconnectCommand = new RelayCommand(_ => Disconnect());
        RefreshCommand = new RelayCommand(_ => _ = RefreshAsync(), _ => CanRefresh);
        ToggleHelpCommand = new RelayCommand(_ => ToggleHelp());
        TogglePauseCommand = new RelayCommand(_ => SetPaused(!IsPaused));
    }

    /// <summary>Remembered settings, or defaults: a broken store must never block startup.</summary>
    AppSettings LoadSaved()
    {
        try { return _settings.Load(); } catch { return new AppSettings(); }
    }

    // ----- inputs -----
    string _username, _token = "", _repos;
    /// <summary>The GitHub login to monitor.</summary>
    public string Username { get => _username; set => Set(ref _username, value); }
    /// <summary>A personal access token (optional with a signed-in GitHub CLI). Cleared once connected; never saved.</summary>
    public string Token { get => _token; set { if (Set(ref _token, value)) RaiseGhHint(); } }
    /// <summary>Optional comma-separated repository filter; empty means everything accessible.</summary>
    public string Repos { get => _repos; set => Set(ref _repos, value); }

    // ----- state -----
    bool _isConnected, _helpVisible;
    /// <summary>True while a session is running.</summary>
    public bool IsConnected { get => _isConnected; private set { if (Set(ref _isConnected, value)) { Raise(nameof(ShowGhHint)); Raise(nameof(CanEditConnection)); Raise(nameof(ShowControls)); Raise(nameof(ConnectLabel)); ConnectCommand.RaiseCanExecuteChanged(); } } }
    // View state derived from the connection.
    public bool CanEditConnection => !IsConnected;
    public bool ShowControls => IsConnected;
    public string ConnectLabel => IsConnected ? "Monitoring account" : "Connect account ↗";
    public bool CanRefresh => !_refreshing;
    /// <summary>Whether the connection guide is expanded.</summary>
    public bool HelpVisible { get => _helpVisible; private set => Set(ref _helpVisible, value); }
    /// <summary>Shows or hides the connection guide.</summary>
    public void ToggleHelp() => HelpVisible = !HelpVisible;

    string _available = "—", _busy = "—", _offline = "—", _queued = "—", _runnerCount = "0", _jobCount = "0";
    string _scope = "", _refreshLabel = "", _lastUpdated = "", _liveDot = "muted", _error = "", _warning = "";
    // Text the view shows: stat tiles, the status line and notices.
    public string Available { get => _available; private set => Set(ref _available, value); }
    public string Busy { get => _busy; private set => Set(ref _busy, value); }
    public string Offline { get => _offline; private set => Set(ref _offline, value); }
    public string Queued { get => _queued; private set => Set(ref _queued, value); }
    public string RunnerCount { get => _runnerCount; private set => Set(ref _runnerCount, value); }
    public string JobCount { get => _jobCount; private set => Set(ref _jobCount, value); }
    public string Scope { get => _scope; private set => Set(ref _scope, value); }
    public string RefreshLabel { get => _refreshLabel; private set => Set(ref _refreshLabel, value); }
    public string LastUpdated { get => _lastUpdated; private set => Set(ref _lastUpdated, value); }
    /// <summary>"muted", "green" or "amber".</summary>
    public string LiveDot { get => _liveDot; private set => Set(ref _liveDot, value); }
    /// <summary>The last refresh error, in safe words; empty when fine.</summary>
    public string ErrorNotice { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    /// <summary>Partial-data warnings; empty when the snapshot was complete.</summary>
    public string WarningNotice { get => _warning; private set { if (Set(ref _warning, value)) Raise(nameof(HasWarning)); } }
    public bool HasError => ErrorNotice.Length > 0;
    public bool HasWarning => WarningNotice.Length > 0;

    EmptyState? _runnersEmpty, _jobsEmpty;
    // What the two lists show: cards, or a friendly empty state when there are none.
    public EmptyState? RunnersEmpty { get => _runnersEmpty; private set => Set(ref _runnersEmpty, value); }
    public EmptyState? JobsEmpty { get => _jobsEmpty; private set => Set(ref _jobsEmpty, value); }
    public ObservableCollection<RunnerCard> Runners { get; } = [];
    public ObservableCollection<JobCard> Jobs { get; } = [];

    // ----- connecting and disconnecting -----
    /// <summary>Validates the form, starts a session (the token lives only inside it) and does the first refresh.</summary>
    public async Task ConnectAsync()
    {
        if (IsConnected) return;
        ConnectionRequest request;
        try { request = ConnectionRequest.Parse(Username, Token, Repos); }
        catch (ValidationException e) { ErrorNotice = e.Message; return; }

        _generation++;
        _hasSucceeded = false;
        _fingerprint = null;
        ErrorNotice = "";
        Persist(x => x with { Username = request.Username, Repos = (Repos ?? "").Trim() });
        Token = "";        // the secret lives only inside the session's source from here on
        _source = _sourceFactory(request);
        IsConnected = true;
        await RefreshAsync();
    }

    /// <summary>Ends the session, clears credentials and returns the form to what is remembered on disk.</summary>
    public void Disconnect()
    {
        EndSession();
        RestoreRememberedInputs();
        IsConnected = false;
        RefreshCommand.RaiseCanExecuteChanged();
        Raise(nameof(CanRefresh));
        ResetDashboard();
    }

    /// <summary>Stops everything belonging to the session: timers, the request in flight, the source and its token.</summary>
    void EndSession()
    {
        _generation++;
        CancelTimer();
        _request?.Cancel();
        _request = null;
        _source?.Dispose();
        _source = null;
        _refreshing = false;
        ClearPause();
        ClearRepoChoices();
        SetQuota(null);
        _hasSucceeded = false;
        _fingerprint = null;
        Token = "";
    }

    /// <summary>Credentials are cleared; the remembered account (only what the store really holds) is not one.</summary>
    void RestoreRememberedInputs()
    {
        var remembered = LoadSaved();
        Username = remembered.Username;
        Repos = remembered.Repos;
        _searchText = "";
        Raise(nameof(SearchText));
    }

    // ----- resetting the display -----
    void ResetDashboard()
    {
        Available = Busy = Offline = Queued = "—";
        RunnerCount = JobCount = "0";
        Scope = "Connect to discover runners across your personal repositories and organizations.";
        RefreshLabel = "Not connected";
        LastUpdated = _generation == 0 ? "No data loaded" : "Disconnected · credentials cleared";
        LiveDot = "muted";
        ErrorNotice = WarningNotice = "";
        SetScopeFix(false);
        Runners.Clear();
        Jobs.Clear();
        JobGroups.Clear();
        _allJobs.Clear();
        _hasData = false;
        Raise(nameof(FilterSummary));
        RunnersEmpty = NoRunnersYet;
        JobsEmpty = NoJobsYet;
    }

    static void Replace<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
    {
        target.Clear();
        foreach (var item in items) target.Add(item);
    }
}
