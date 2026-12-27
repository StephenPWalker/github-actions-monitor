using System.ComponentModel;
using System.Collections.ObjectModel;

namespace RunnerWatch.Core.ViewModels;

/// <summary>Choosing which repositories to monitor, applied to the live session without reconnecting.</summary>
public sealed partial class MonitorViewModel
{
    // ----- repository picker -----
    bool _refreshAgain, _repoPickerVisible;
    string _repoSearch = "";
    public ObservableCollection<RepoChoice> RepoChoices { get; } = [];
    public bool HasRepoChoices => RepoChoices.Count > 0;
    public RelayCommand ToggleRepoPickerCommand { get; private set; } = null!;
    public RelayCommand ApplyReposCommand { get; private set; } = null!;
    public RelayCommand SelectAllReposCommand { get; private set; } = null!;
    public RelayCommand SelectNoReposCommand { get; private set; } = null!;
    public bool RepoPickerVisible { get => _repoPickerVisible; private set => Set(ref _repoPickerVisible, value); }
    public int SelectedRepoCount => RepoChoices.Count(c => c.IsSelected);

    public string RepoSearch
    {
        get => _repoSearch;
        set { if (Set(ref _repoSearch, value ?? "")) foreach (var c in RepoChoices) c.IsVisible = Matches(c.FullName); }
    }

    public string RepoSelectionSummary => (RepoChoices.Count, SelectedRepoCount) switch
    {
        (0, _) => "",
        (var n, 0) when n > 0 => "No repositories selected",
        (var n, var k) when k == n => n == 1 ? "All 1 repository" : $"All {n} repositories",
        (var n, var k) => $"{k} of {n} repositories",
    };

    bool Matches(string name) => _repoSearch.Length == 0 || name.Contains(_repoSearch.Trim(), StringComparison.OrdinalIgnoreCase);

    void SetAllRepos(bool selected) { foreach (var c in RepoChoices) c.IsSelected = selected; }

    void UpdateRepoChoices(IReadOnlyList<string>? available)
    {
        if (available is null or { Count: 0 }) { if (RepoChoices.Count > 0) ClearRepoChoices(); return; }
        if (RepoChoices.Select(c => c.FullName).SequenceEqual(available)) return;

        var previous = RepoChoices.ToDictionary(c => c.FullName, c => c.IsSelected, StringComparer.OrdinalIgnoreCase);
        var filter = CurrentFilter();
        foreach (var c in RepoChoices) c.PropertyChanged -= OnRepoChoiceChanged;
        RepoChoices.Clear();
        foreach (var name in available)
        {
            // Unapplied ticks survive a refresh; new repositories follow the filter that is in force.
            var selected = previous.TryGetValue(name, out var was) ? was : filter.Count == 0 || filter.Contains(name, StringComparer.OrdinalIgnoreCase);
            var choice = new RepoChoice(name) { IsSelected = selected, IsVisible = Matches(name) };
            choice.PropertyChanged += OnRepoChoiceChanged;
            RepoChoices.Add(choice);
        }
        RaiseRepoState();
    }

    IReadOnlyList<string> CurrentFilter()
    {
        try { return ConnectionRequest.Parse(Username, "", Repos).Repos.Select(r => r.Contains('/') ? r : $"{Username.Trim()}/{r}").ToList(); }
        catch (ValidationException) { return []; }
    }

    void OnRepoChoiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RepoChoice.IsSelected)) RaiseRepoState();
    }

    void RaiseRepoState()
    {
        Raise(nameof(HasRepoChoices)); Raise(nameof(SelectedRepoCount)); Raise(nameof(RepoSelectionSummary));
        ApplyReposCommand.RaiseCanExecuteChanged();
    }

    void ClearRepoChoices()
    {
        foreach (var c in RepoChoices) c.PropertyChanged -= OnRepoChoiceChanged;
        RepoChoices.Clear();
        RepoPickerVisible = false;
        _repoSearch = ""; Raise(nameof(RepoSearch));
        RaiseRepoState();
    }

    void ApplyRepos()
    {
        var chosen = RepoChoices.Where(c => c.IsSelected).Select(c => c.FullName).ToList();
        if (chosen.Count == 0 || _source is null) return;
        var text = chosen.Count == RepoChoices.Count ? "" : string.Join(",", chosen);
        ConnectionRequest parsed;
        try { parsed = ConnectionRequest.Parse(Username, "", text); }
        catch (ValidationException e) { ErrorNotice = e.Message; return; }

        Repos = text;
        Persist(x => x with { Repos = text });
        _source.SetRepositoryFilter(parsed.Repos);
        RepoPickerVisible = false;
        if (_refreshing) _refreshAgain = true; // collect again as soon as the running refresh ends
        else _ = RefreshAsync();
    }


    void InitRepoPickerCommands()
    {
        ToggleRepoPickerCommand = new RelayCommand(_ => RepoPickerVisible = !RepoPickerVisible);
        ApplyReposCommand = new RelayCommand(_ => ApplyRepos(), _ => SelectedRepoCount > 0);
        SelectAllReposCommand = new RelayCommand(_ => SetAllRepos(true));
        SelectNoReposCommand = new RelayCommand(_ => SetAllRepos(false));
    }
}
