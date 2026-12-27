
namespace RunnerWatch.Core.ViewModels;

/// <summary>First-run help: is the GitHub CLI installed and signed in, and does its token have the scope org runners need?</summary>
public sealed partial class MonitorViewModel
{
    // ----- missing admin:org scope: offer the one-line fix -----
    bool _hasScopeFix;
    public bool HasScopeFix => _hasScopeFix;
    public RelayCommand CopyScopeFixCommand { get; private set; } = null!;

    void SetScopeFix(bool value)
    {
        if (_hasScopeFix == value) return;
        _hasScopeFix = value;
        Raise(nameof(HasScopeFix));
        CopyScopeFixCommand.RaiseCanExecuteChanged();
    }

    // ----- GitHub CLI check -----
    const string LoginCommand = "gh auth login --hostname github.com --web --scopes repo,read:org,admin:org";
    GhStatus? _ghState;
    public GhStatus? GhState => _ghState;
    public RelayCommand CopyLoginCommand { get; private set; } = null!;
    public RelayCommand RecheckCliCommand { get; private set; } = null!;

    public string GhHint => _ghState is not { } state ? "" :
        Token.Length > 0 ? "✓ Using the token you entered." : state switch
        {
            GhStatus.Ready => "✓ GitHub CLI is signed in. Leave the token blank to use it.",
            GhStatus.NotInstalled => "⚠ GitHub CLI (gh) was not found. Install it from cli.github.com, or paste a personal access token.",
            GhStatus.NotSignedIn => "⚠ GitHub CLI is not signed in. Run: gh auth login --hostname github.com — or paste a personal access token.",
            _ => "⚠ Could not check GitHub CLI. You can still paste a personal access token.",
        };
    public string GhHintKind => _ghState is null ? "" : Token.Length > 0 || _ghState == GhStatus.Ready ? "ok" : "warn";
    public bool ShowGhHint => !IsConnected && GhHint.Length > 0;

    /// <summary>Asks the local GitHub CLI (no network) whether it is installed and signed in.</summary>
    public async Task CheckCliAsync()
    {
        if (_gh is null) return;
        GhStatus status;
        try { status = await _gh.CheckAsync(CancellationToken.None); }
        catch (Exception) { status = GhStatus.Unknown; } // a failing check must never take the app down, or echo internals
        _ghState = status;
        CopyLoginCommand.RaiseCanExecuteChanged();
        Raise(nameof(GhState));
        RaiseGhHint();
    }

    void RaiseGhHint() { Raise(nameof(GhHint)); Raise(nameof(GhHintKind)); Raise(nameof(ShowGhHint)); }


    void InitCliCommands()
    {
        CopyLoginCommand = new RelayCommand(_ => _clipboard.SetText(LoginCommand), _ => GhState == GhStatus.NotSignedIn);
        RecheckCliCommand = new RelayCommand(async _ => await CheckCliAsync());
        CopyScopeFixCommand = new RelayCommand(_ => _clipboard.SetText(SnapshotCollector.ScopeFixCommand), _ => HasScopeFix);
    }
}
