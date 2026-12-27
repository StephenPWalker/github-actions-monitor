using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

sealed class MemoryStore(AppSettings? initial = null) : ISettingsStore
{
    public AppSettings Current { get; set; } = initial ?? new AppSettings();
    public int Saves, Deletes;
    public AppSettings Load() => Current;
    public void Save(AppSettings settings) { Saves++; Current = settings; }
    public void Delete() { Deletes++; Current = new AppSettings(); }
}

sealed class ThrowingStore : ISettingsStore
{
    public AppSettings Load() => throw new IOException("disk on fire");
    public void Save(AppSettings settings) => throw new IOException("disk on fire");
    public void Delete() => throw new IOException("disk on fire");
}

public class FileSettingsStoreTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("rw-settings").FullName;
    string PathIn(params string[] parts) => Path.Combine([_dir, .. parts]);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Settings_round_trip_including_enums_and_window_size()
    {
        var store = new FileSettingsStore(PathIn("sub", "settings.json")); // creates the directory
        var saved = new AppSettings("octocat", "alpha, octo-team/one", 1000, 700, JobStatusFilter.Unmatched, JobGrouping.Repository);
        store.Save(saved);
        Assert.Equal(saved, store.Load());
    }

    [Fact]
    public void A_missing_file_gives_defaults() =>
        Assert.Equal(new AppSettings(), new FileSettingsStore(PathIn("none.json")).Load());

    [Theory]
    [InlineData("")] [InlineData("not json")] [InlineData("[1,2,3]")] [InlineData("null")] [InlineData("{\"Username\": 5, \"Repos\": [], \"WindowWidth\": \"wide\"}")]
    public void A_corrupt_or_mistyped_file_never_throws_and_falls_back_per_field(string text)
    {
        File.WriteAllText(PathIn("s.json"), text);
        Assert.Equal(new AppSettings(), new FileSettingsStore(PathIn("s.json")).Load());
    }

    [Fact]
    public void Good_fields_survive_next_to_bad_ones_and_unknown_fields_are_ignored()
    {
        File.WriteAllText(PathIn("s.json"), """{"Username":"octocat","Repos":7,"StatusFilter":"Sideways","GroupBy":"Runner","Future":{"x":1}}""");
        var s = new FileSettingsStore(PathIn("s.json")).Load();
        Assert.Equal("octocat", s.Username);
        Assert.Equal("", s.Repos);
        Assert.Equal(JobStatusFilter.All, s.StatusFilter);
        Assert.Equal(JobGrouping.Runner, s.GroupBy);
    }

    [Theory]
    [InlineData(5, 5)] [InlineData(99999, 99999)] [InlineData(-300, 700)] [InlineData(0, 0)]
    public void Absurd_window_sizes_are_ignored(double w, double h)
    {
        File.WriteAllText(PathIn("s.json"), $"{{\"WindowWidth\":{w},\"WindowHeight\":{h}}}");
        var s = new FileSettingsStore(PathIn("s.json")).Load();
        Assert.Null(s.WindowWidth);
        Assert.Null(s.WindowHeight);
    }

    [Fact]
    public void Oversized_text_fields_are_dropped()
    {
        File.WriteAllText(PathIn("s.json"), $"{{\"Username\":\"{new string('a', 5000)}\"}}");
        Assert.Equal("", new FileSettingsStore(PathIn("s.json")).Load().Username);
    }

    [Fact]
    public void Saving_is_atomic_and_leaves_no_temporary_files()
    {
        var store = new FileSettingsStore(PathIn("settings.json"));
        for (var i = 0; i < 5; i++) store.Save(new AppSettings($"user{i}"));
        Assert.Equal(["settings.json"], Directory.GetFiles(_dir).Select(Path.GetFileName));
        Assert.Equal("user4", store.Load().Username);
    }

    [Fact]
    public void A_failed_save_is_swallowed_so_monitoring_is_never_affected()
    {
        var blocker = PathIn("file"); File.WriteAllText(blocker, "x");
        new FileSettingsStore(Path.Combine(blocker, "settings.json")).Save(new AppSettings("octocat")); // parent is a file
    }

    [Fact]
    public void Delete_removes_the_file_and_tolerates_absence()
    {
        var store = new FileSettingsStore(PathIn("settings.json"));
        store.Save(new AppSettings("octocat"));
        store.Delete();
        store.Delete();
        Assert.False(File.Exists(PathIn("settings.json")));
    }

    [SkippableOnWindows]
    public void The_file_is_private_to_the_user()
    {
        var path = PathIn("settings.json");
        new FileSettingsStore(path).Save(new AppSettings("octocat"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void Settings_have_no_place_to_store_a_token()
    {
        Assert.DoesNotContain(typeof(AppSettings).GetProperties(), p => p.Name.Contains("Token", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("Secret", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Password", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_default_location_is_per_user_application_data() =>
        Assert.EndsWith(Path.Combine("RunnerWatch", "settings.json"), SettingsPaths.Default());
}

public class SettingsViewModelTests
{
    static Snapshot Snap() => Nav.Snap([Nav.Repo()], [Nav.J(11, "queued")]);

    [Fact]
    public void Saved_username_and_repositories_prefill_the_form_but_the_token_stays_empty()
    {
        var n = new Nav(Snap(), new MemoryStore(new AppSettings("octocat", "alpha, beta")));
        Assert.Equal("octocat", n.Vm.Username);
        Assert.Equal("alpha, beta", n.Vm.Repos);
        Assert.Equal("", n.Vm.Token);
    }

    [Fact]
    public async Task Connecting_saves_the_username_and_filter_but_never_the_token()
    {
        var dir = Directory.CreateTempSubdirectory("rw-vm").FullName;
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var n = new Nav(Snap(), new FileSettingsStore(path));
            n.Vm.Username = "octocat"; n.Vm.Token = "ghp_supersecret_token"; n.Vm.Repos = "alpha";
            await n.Vm.ConnectAsync();
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("supersecret", text);
            Assert.DoesNotContain("ghp_", text);
            Assert.Equal(new AppSettings("octocat", "alpha"), new FileSettingsStore(path).Load());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Invalid_input_saves_nothing()
    {
        var store = new MemoryStore();
        var n = new Nav(Snap(), store);
        n.Vm.Username = "../bad";
        await n.Vm.ConnectAsync();
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task Disconnect_clears_the_credentials_but_restores_the_saved_form_values()
    {
        var n = new Nav(Snap(), new MemoryStore(new AppSettings("octocat", "alpha")));
        n.Vm.Token = "tok";
        await n.Vm.ConnectAsync();
        n.Vm.Disconnect();
        Assert.Equal("", n.Vm.Token);
        Assert.Equal("octocat", n.Vm.Username);
        Assert.Equal("alpha", n.Vm.Repos);
    }

    [Fact]
    public async Task Forget_saved_details_deletes_them_and_clears_the_form()
    {
        var store = new MemoryStore(new AppSettings("octocat", "alpha"));
        var n = new Nav(Snap(), store);
        n.Vm.ForgetSettings();
        Assert.Equal(1, store.Deletes);
        Assert.Equal("", n.Vm.Username);
        Assert.Equal("", n.Vm.Repos);
        Assert.False(n.Vm.HasSavedSettings);
        await Task.CompletedTask;
    }

    [Fact]
    public void Has_saved_settings_reflects_what_was_loaded()
    {
        Assert.True(new Nav(Snap(), new MemoryStore(new AppSettings("octocat"))).Vm.HasSavedSettings);
        Assert.False(new Nav(Snap(), new MemoryStore()).Vm.HasSavedSettings);
    }

    [Fact]
    public async Task A_broken_store_never_breaks_connecting_or_forgetting()
    {
        var n = new Nav(Snap(), new ThrowingStore());
        n.Vm.Username = "octocat";
        await n.Vm.ConnectAsync();
        Assert.True(n.Vm.IsConnected);
        Assert.Equal("1", n.Vm.Busy);
        n.Vm.ForgetSettings();
        n.Vm.SaveWindowSize(900, 700);
    }

    [Fact]
    public void Filter_and_grouping_preferences_are_remembered_but_the_search_text_is_not()
    {
        var store = new MemoryStore();
        var n = new Nav(Snap(), store);
        n.Vm.StatusFilter = JobStatusFilter.Queued;
        n.Vm.GroupBy = JobGrouping.Repository;
        n.Vm.SearchText = "build";
        Assert.Equal(JobStatusFilter.Queued, store.Current.StatusFilter);
        Assert.Equal(JobGrouping.Repository, store.Current.GroupBy);
        var again = new Nav(Snap(), store);
        Assert.Equal(JobStatusFilter.Queued, again.Vm.StatusFilter);
        Assert.Equal(JobGrouping.Repository, again.Vm.GroupBy);
        Assert.Equal("", again.Vm.SearchText);
    }

    [Fact]
    public void Saving_preferences_keeps_the_other_saved_values()
    {
        var store = new MemoryStore(new AppSettings("octocat", "alpha", 900, 700));
        var n = new Nav(Snap(), store);
        n.Vm.GroupBy = JobGrouping.Runner;
        Assert.Equal(new AppSettings("octocat", "alpha", 900, 700, JobStatusFilter.All, JobGrouping.Runner), store.Current);
    }

    [Fact]
    public void Window_size_is_saved_and_restored()
    {
        var store = new MemoryStore();
        var n = new Nav(Snap(), store);
        Assert.Null(n.Vm.SavedWindowSize);
        n.Vm.SaveWindowSize(1111, 777);
        Assert.Equal(new WindowSize(1111, 777), new Nav(Snap(), store).Vm.SavedWindowSize);
        n.Vm.SaveWindowSize(double.NaN, 5); // nonsense (e.g. a minimized window) is ignored
        Assert.Equal(1111, store.Current.WindowWidth);
    }
}
