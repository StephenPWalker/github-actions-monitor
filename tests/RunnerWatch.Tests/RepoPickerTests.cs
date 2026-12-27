using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using RunnerWatch.App;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

// ---------- the collector reports which repositories can be chosen ----------
public class AvailableReposCollectorTests
{
    [Fact]
    public async Task All_accessible_repositories_are_offered_sorted_regardless_of_the_filter()
    {
        var api = Fixtures.Personal();
        var unfiltered = await SnapshotCollector.CollectAsync(api, "octocat", []);
        var filtered = await SnapshotCollector.CollectAsync(api, "octocat", ["alpha"]);
        Assert.Equal(["octocat/alpha", "octocat/beta"], unfiltered.AvailableRepos);
        Assert.Equal(unfiltered.AvailableRepos, filtered.AvailableRepos);
        Assert.Equal(1, filtered.Repositories);
    }

    [Fact]
    public async Task Archived_disabled_and_foreign_repositories_are_not_offered()
    {
        var api = Fixtures.Personal().Set("user/repos?per_page=100", """
            [{'full_name':'octocat/zed','owner':{'login':'octocat'}},
             {'full_name':'octocat/Alpha','owner':{'login':'octocat'}},
             {'full_name':'octocat/old','owner':{'login':'octocat'},'archived':true},
             {'full_name':'octocat/off','owner':{'login':'octocat'},'disabled':true},
             {'full_name':'other/shared','owner':{'login':'other'}}]
            """)
            .Set("repos/octocat/zed/actions/runners?per_page=100", "[]")
            .Set("repos/octocat/zed/actions/runs?status=queued&per_page=100", "[]")
            .Set("repos/octocat/zed/actions/runs?status=in_progress&per_page=100", "[]")
            .Set("repos/octocat/Alpha/actions/runners?per_page=100", "[]")
            .Set("repos/octocat/Alpha/actions/runs?status=queued&per_page=100", "[]")
            .Set("repos/octocat/Alpha/actions/runs?status=in_progress&per_page=100", "[]");
        var s = await SnapshotCollector.CollectAsync(api, "octocat", []);
        Assert.Equal(["octocat/Alpha", "octocat/zed"], s.AvailableRepos);   // case-insensitive order
    }
}

// ---------- choosing repositories in the app ----------
public class RepoPickerViewModelTests
{
    static readonly string[] All = ["octocat/alpha", "octocat/beta", "Org/gamma"];

    sealed class Rig
    {
        public ManualTime Time = new();
        public FakeDelayer Delayer = new();
        public MemoryStore Store;
        public ScriptedSource Source;
        public MonitorViewModel Vm;
        public Rig(string repos = "", Func<CancellationToken, Task<Snapshot>>? next = null)
        {
            Store = new MemoryStore(new AppSettings("octocat", repos));
            Source = new ScriptedSource(next ?? (_ => Task.FromResult(Nav.Snap([Nav.Repo()], []) with { AvailableRepos = All })));
            Vm = new MonitorViewModel(_ => Source, Time, Delayer, settings: Store);
        }
        public Task Connect() => Vm.ConnectAsync();
    }

    [Fact]
    public async Task Everything_is_selected_when_no_filter_is_set()
    {
        var r = new Rig(); await r.Connect();
        Assert.True(r.Vm.HasRepoChoices);
        Assert.Equal(All, r.Vm.RepoChoices.Select(c => c.FullName));
        Assert.All(r.Vm.RepoChoices, c => Assert.True(c.IsSelected));
        Assert.Equal("All 3 repositories", r.Vm.RepoSelectionSummary);
    }

    [Fact]
    public async Task The_existing_filter_decides_what_starts_selected_including_bare_names_and_case()
    {
        var r = new Rig("alpha, ORG/GAMMA"); await r.Connect();
        Assert.Equal([true, false, true], r.Vm.RepoChoices.Select(c => c.IsSelected));
        Assert.Equal("2 of 3 repositories", r.Vm.RepoSelectionSummary);
    }

    [Fact]
    public async Task Ticking_boxes_updates_the_summary_live_but_changes_nothing_until_applied()
    {
        var r = new Rig(); await r.Connect();
        r.Vm.RepoChoices[1].IsSelected = false;
        Assert.Equal("2 of 3 repositories", r.Vm.RepoSelectionSummary);
        Assert.Equal("", r.Vm.Repos);
        Assert.Empty(r.Source.Filters);
    }

    [Fact]
    public async Task Applying_sets_the_filter_saves_it_pushes_it_into_the_session_and_refreshes_now()
    {
        var r = new Rig(); await r.Connect();
        var calls = r.Source.Calls;
        r.Vm.RepoChoices[1].IsSelected = false;
        r.Vm.ApplyReposCommand.Execute(null);
        await Task.Delay(50);
        Assert.Equal("octocat/alpha,Org/gamma", r.Vm.Repos);
        Assert.Equal("octocat/alpha,Org/gamma", r.Store.Current.Repos);
        Assert.Equal([["octocat/alpha", "Org/gamma"]], r.Source.Filters);
        Assert.True(r.Source.Calls > calls);
    }

    [Fact]
    public async Task Selecting_everything_means_no_filter()
    {
        var r = new Rig("alpha"); await r.Connect();
        r.Vm.SelectAllReposCommand.Execute(null);
        r.Vm.ApplyReposCommand.Execute(null);
        Assert.Equal("", r.Vm.Repos);
        Assert.Equal([Array.Empty<string>()], r.Source.Filters);
    }

    [Fact]
    public async Task Nothing_selected_cannot_be_applied()
    {
        var r = new Rig(); await r.Connect();
        r.Vm.SelectNoReposCommand.Execute(null);
        Assert.False(r.Vm.ApplyReposCommand.CanExecute(null));
        Assert.Equal("No repositories selected", r.Vm.RepoSelectionSummary);
        r.Vm.RepoChoices[0].IsSelected = true;
        Assert.True(r.Vm.ApplyReposCommand.CanExecute(null));
    }

    [Fact]
    public async Task Search_narrows_the_list_ignoring_case()
    {
        var r = new Rig(); await r.Connect();
        r.Vm.RepoSearch = "GAM";
        Assert.Equal([false, false, true], r.Vm.RepoChoices.Select(c => c.IsVisible));
        r.Vm.RepoSearch = "";
        Assert.All(r.Vm.RepoChoices, c => Assert.True(c.IsVisible));
    }

    [Fact]
    public async Task The_panel_opens_closes_and_closes_after_applying()
    {
        var r = new Rig(); await r.Connect();
        Assert.False(r.Vm.RepoPickerVisible);
        r.Vm.ToggleRepoPickerCommand.Execute(null);
        Assert.True(r.Vm.RepoPickerVisible);
        r.Vm.ApplyReposCommand.Execute(null);
        Assert.False(r.Vm.RepoPickerVisible);
    }

    [Fact]
    public async Task A_refresh_never_wipes_choices_that_have_not_been_applied_yet()
    {
        var r = new Rig(); await r.Connect();
        r.Vm.RepoChoices[0].IsSelected = false;
        await r.Delayer.FireAsync();
        Assert.False(r.Vm.RepoChoices[0].IsSelected);
    }

    [Fact]
    public async Task A_new_repository_appears_and_a_removed_one_disappears_keeping_the_rest()
    {
        var list = All;
        var r = new Rig(next: _ => Task.FromResult(Nav.Snap([Nav.Repo()], []) with { AvailableRepos = list }));
        await r.Connect();
        r.Vm.RepoChoices[0].IsSelected = false;
        list = ["octocat/alpha", "octocat/delta", "Org/gamma"];
        await r.Delayer.FireAsync();
        Assert.Equal(list, r.Vm.RepoChoices.Select(c => c.FullName));
        Assert.Equal([false, true, true], r.Vm.RepoChoices.Select(c => c.IsSelected));
    }

    [Fact]
    public async Task Applying_during_a_refresh_triggers_another_straight_after()
    {
        var gate = new TaskCompletionSource<Snapshot>();
        var calls = 0;
        var r = new Rig(next: _ => ++calls == 2 ? gate.Task : Task.FromResult(Nav.Snap([Nav.Repo()], []) with { AvailableRepos = All }));
        await r.Connect();
        var inFlight = r.Vm.RefreshAsync();                  // second refresh is now held open
        r.Vm.RepoChoices[2].IsSelected = false;
        r.Vm.ApplyReposCommand.Execute(null);
        gate.SetResult(Nav.Snap([Nav.Repo()], []) with { AvailableRepos = All });
        await inFlight;
        Assert.Equal(1, r.Delayer.Pending);
        Assert.Equal(TimeSpan.Zero, r.Delayer.LastRequested);   // the follow-up refresh is queued for immediately
        Assert.Equal([["octocat/alpha", "octocat/beta"]], r.Source.Filters);
    }

    [Fact]
    public async Task Disconnecting_clears_the_list_and_closes_the_panel()
    {
        var r = new Rig(); await r.Connect();
        r.Vm.ToggleRepoPickerCommand.Execute(null);
        r.Vm.DisconnectCommand.Execute(null);
        Assert.False(r.Vm.HasRepoChoices);
        Assert.Empty(r.Vm.RepoChoices);
        Assert.False(r.Vm.RepoPickerVisible);
    }

    [Fact]
    public async Task No_list_from_GitHub_means_no_picker()
    {
        var r = new Rig(next: _ => Task.FromResult(Nav.Snap([Nav.Repo()], [])));
        await r.Connect();
        Assert.False(r.Vm.HasRepoChoices);
    }
}

public class RepoPickerUiTests
{
    static async Task<(MainWindow Window, MonitorViewModel Vm)> Open()
    {
        var snap = Nav.Snap([Nav.Repo(7)], []) with { AvailableRepos = ["octocat/alpha", "octocat/beta"] };
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(snap)), new ManualTime(), new FakeDelayer(), settings: new MemoryStore());
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    [AvaloniaFact]
    public async Task The_picker_button_opens_a_panel_listing_each_repository_as_a_named_checkbox()
    {
        var (window, vm) = await Open();
        var panel = window.FindControl<Control>("RepoPickerPanel")!;
        Assert.False(panel.IsVisible);
        window.FindControl<Button>("RepoPickerButton")!.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsVisible);
        var boxes = window.GetVisualDescendantsOf<CheckBox>().Where(c => c.Name == "RepoCheckBox").ToList();
        Assert.Equal(["octocat/alpha", "octocat/beta"], boxes.Select(b => Avalonia.Automation.AutomationProperties.GetName(b)));
        Assert.NotNull(window.FindControl<TextBox>("RepoSearchBox"));
        Assert.NotNull(window.FindControl<Button>("ApplyReposButton"));
        boxes[1].IsChecked = false;
        Assert.Equal("1 of 2 repositories", vm.RepoSelectionSummary);
    }

    [AvaloniaFact]
    public void Without_a_connection_the_picker_button_is_hidden()
    {
        var window = new MainWindow { DataContext = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Nav.Snap([], []))), settings: new MemoryStore()) };
        window.Show();
        Assert.False(window.FindControl<Button>("RepoPickerButton")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task The_cli_hint_and_quota_line_are_shown_in_the_window()
    {
        var snap = Nav.Snap([Nav.Repo(7)], []);
        var src = new ScriptedSource(_ => Task.FromResult(snap)) { QuotaNow = new(4870, 5000, new DateTimeOffset(2026, 1, 1, 12, 41, 0, TimeSpan.Zero)) };
        var vm = new MonitorViewModel(_ => src, new ManualTime(), new FakeDelayer(), settings: new MemoryStore(), gh: new StaticProbe(GhStatus.NotSignedIn));
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.CheckCliAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FindControl<Control>("GhHint")!.IsVisible);
        Assert.True(window.FindControl<Button>("CopyLoginButton")!.IsVisible);
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.FindControl<Control>("GhHint")!.IsVisible);
        Assert.Equal("4,870 of 5,000 API calls left · resets 12:41", window.FindControl<TextBlock>("QuotaLine")!.Text);
    }

    sealed class StaticProbe(GhStatus s) : IGhProbe { public Task<GhStatus> CheckAsync(CancellationToken ct) => Task.FromResult(s); }
}
