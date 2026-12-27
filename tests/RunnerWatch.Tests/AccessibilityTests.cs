using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using RunnerWatch.App;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

// ---------- pause live updates (WCAG 2.2.2: moving or updating content must be stoppable) ----------
public class PauseUpdatesTests
{
    sealed class Rig
    {
        public ManualTime Time = new();
        public FakeDelayer Delayer = new();
        public MemoryStore Store = new();
        public ScriptedSource Source = new(_ => Task.FromResult(Nav.Snap([Nav.Repo()], [Nav.J(11, "queued")])));
        public MonitorViewModel Vm;
        public Rig() { Vm = new MonitorViewModel(_ => Source, Time, Delayer, settings: Store); Vm.Username = "octocat"; }
    }

    [Fact]
    public void Updates_run_by_default_and_the_button_says_how_to_pause()
    {
        var vm = new Rig().Vm;
        Assert.False(vm.IsPaused);
        Assert.Equal("Pause updates", vm.PauseLabel);
    }

    [Fact]
    public async Task Pausing_stops_the_automatic_timer_and_says_so()
    {
        var r = new Rig();
        await r.Vm.ConnectAsync();
        Assert.Equal(1, r.Delayer.Pending);
        r.Vm.TogglePauseCommand.Execute(null);
        Assert.True(r.Vm.IsPaused);
        Assert.Equal(0, r.Delayer.Pending);
        Assert.Equal("Resume updates", r.Vm.PauseLabel);
        Assert.StartsWith("Paused", r.Vm.RefreshLabel);
        Assert.Equal("paused", r.Vm.CadenceLabel);
        Assert.Equal("amber", r.Vm.LiveDot);
    }

    [Fact]
    public async Task While_paused_the_data_stays_exactly_as_it_was()
    {
        var r = new Rig();
        await r.Vm.ConnectAsync();
        r.Vm.TogglePauseCommand.Execute(null);
        var calls = r.Source.Calls;
        r.Time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(30);
        Assert.Equal(calls, r.Source.Calls);
    }

    [Fact]
    public async Task A_manual_refresh_while_paused_updates_once_and_stays_paused()
    {
        var r = new Rig();
        await r.Vm.ConnectAsync();
        r.Vm.TogglePauseCommand.Execute(null);
        var calls = r.Source.Calls;
        await r.Vm.RefreshAsync();
        Assert.Equal(calls + 1, r.Source.Calls);
        Assert.True(r.Vm.IsPaused);
        Assert.Equal(0, r.Delayer.Pending);
        Assert.StartsWith("Paused", r.Vm.RefreshLabel);
    }

    [Fact]
    public async Task Resuming_refreshes_straight_away_and_restarts_the_timer()
    {
        var r = new Rig();
        await r.Vm.ConnectAsync();
        r.Vm.TogglePauseCommand.Execute(null);
        var calls = r.Source.Calls;
        r.Vm.TogglePauseCommand.Execute(null);
        await Task.Delay(50);
        Assert.False(r.Vm.IsPaused);
        Assert.True(r.Source.Calls > calls);
        Assert.Equal(1, r.Delayer.Pending);
        Assert.StartsWith("Live", r.Vm.RefreshLabel);
        Assert.Equal("Pause updates", r.Vm.PauseLabel);
    }

    [Fact]
    public async Task Pausing_during_a_refresh_prevents_the_next_one_being_scheduled()
    {
        var r = new Rig();
        var gate = new TaskCompletionSource<Snapshot>();
        r.Source = new ScriptedSource(_ => gate.Task);
        r.Vm = new MonitorViewModel(_ => r.Source, r.Time, r.Delayer, settings: r.Store) { Username = "octocat" };
        var connecting = r.Vm.ConnectAsync();
        r.Vm.TogglePauseCommand.Execute(null);
        gate.SetResult(Nav.Snap([Nav.Repo()], []));
        await connecting;
        Assert.Equal(0, r.Delayer.Pending);
        Assert.StartsWith("Paused", r.Vm.RefreshLabel);
    }

    [Fact]
    public async Task Connecting_while_paused_loads_once_without_polling()
    {
        var r = new Rig();
        r.Vm.TogglePauseCommand.Execute(null);
        await r.Vm.ConnectAsync();
        Assert.Equal(1, r.Source.Calls);
        Assert.Equal(0, r.Delayer.Pending);
        Assert.NotEmpty(r.Vm.Runners);
    }

    [Fact]
    public async Task Disconnecting_clears_the_pause_so_the_next_session_starts_live()
    {
        var r = new Rig();
        await r.Vm.ConnectAsync();
        r.Vm.TogglePauseCommand.Execute(null);
        r.Vm.DisconnectCommand.Execute(null);
        Assert.False(r.Vm.IsPaused);
        Assert.Equal("Pause updates", r.Vm.PauseLabel);
    }

    [Fact]
    public async Task A_pause_is_never_saved_so_the_app_cannot_start_silently_frozen()
    {
        var r = new Rig();
        await r.Vm.ConnectAsync();
        r.Vm.TogglePauseCommand.Execute(null);
        Assert.False(new MonitorViewModel(_ => r.Source, r.Time, r.Delayer, settings: r.Store).IsPaused);
    }

    [Fact]
    public void Pause_notifies_the_ui()
    {
        var vm = new Rig().Vm;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.TogglePauseCommand.Execute(null);
        Assert.Contains("IsPaused", changed); Assert.Contains("PauseLabel", changed);
    }
}

// ---------- bold text ----------
public class BoldTextTests
{
    [Fact]
    public void Bold_text_is_off_by_default_and_remembered()
    {
        var store = new MemoryStore();
        var vm = new Nav(Nav.Snap([Nav.Repo()], []), store).Vm;
        Assert.False(vm.BoldText);
        vm.BoldText = true;
        Assert.True(store.Current.BoldText);
        Assert.True(new Nav(Nav.Snap([Nav.Repo()], []), store).Vm.BoldText);
    }

    [Fact]
    public void Bold_text_round_trips_through_the_file_and_only_true_means_true()
    {
        var dir = Directory.CreateTempSubdirectory("rw-bold").FullName;
        try
        {
            var path = Path.Combine(dir, "s.json");
            var store = new FileSettingsStore(path);
            store.Save(new AppSettings(BoldText: true));
            Assert.True(store.Load().BoldText);
            foreach (var bad in new[] { "\"true\"", "1", "\"yes\"", "null", "[]" })
            {
                File.WriteAllText(path, "{\"BoldText\":" + bad + "}");
                Assert.False(store.Load().BoldText, bad);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}

// ---------- the real window ----------
public class AccessibilityUiTests
{
    static async Task<(MainWindow Window, MonitorViewModel Vm)> Open(AppSettings? initial = null)
    {
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Nav.Snap([Nav.Repo(7)], [Nav.J(11, "queued")]))), new ManualTime(), new FakeDelayer(), settings: new MemoryStore(initial));
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    [AvaloniaFact]
    public async Task There_is_a_named_pause_button_that_follows_the_state()
    {
        var (window, vm) = await Open();
        var button = window.FindControl<Button>("PauseButton")!;
        Assert.Equal("Pause updates", button.Content);
        button.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Resume updates", button.Content);
        Assert.True(vm.IsPaused);
    }

    [AvaloniaFact]
    public async Task Ctrl_F_jumps_to_the_search_box()
    {
        var (window, _) = await Open();
        window.FindControl<Button>("DisplayButton")!.Focus();
        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FindControl<TextBox>("SearchBox")!.IsFocused);
    }

    [AvaloniaFact]
    public async Task Ctrl_P_pauses_and_resumes()
    {
        var (window, vm) = await Open();
        window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
        Assert.True(vm.IsPaused);
        window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
        Assert.False(vm.IsPaused);
    }

    [AvaloniaFact]
    public async Task Ctrl_D_opens_the_display_panel_and_Escape_closes_it()
    {
        var (window, vm) = await Open();
        window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        Assert.True(vm.DisplayOptionsVisible);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(vm.DisplayOptionsVisible);
    }

    [AvaloniaFact]
    public async Task Escape_with_nothing_open_does_nothing_harmful()
    {
        var (window, vm) = await Open();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(vm.DisplayOptionsVisible);
        Assert.False(vm.IsPaused);
    }

    [AvaloniaFact]
    public async Task Bold_text_has_a_checkbox_and_changes_the_look_of_ordinary_text()
    {
        var (window, vm) = await Open();
        vm.ToggleDisplayCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var plain = window.GetVisualDescendantsOf<TextBlock>().First(t => t.Text == "online & idle");
        Assert.Equal(FontWeight.Normal, plain.FontWeight);
        Assert.DoesNotContain("bold", window.Classes);

        var box = window.FindControl<CheckBox>("BoldTextBox")!;
        box.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.BoldText);
        Assert.Contains("bold", window.Classes);
        Assert.True(plain.FontWeight >= FontWeight.Medium);
    }

    [AvaloniaFact]
    public async Task A_saved_bold_choice_applies_on_open()
    {
        var (window, _) = await Open(new AppSettings(BoldText: true));
        Assert.Contains("bold", window.Classes);
        Assert.True(window.FindControl<CheckBox>("BoldTextBox")!.IsChecked);
    }

    [AvaloniaTheory]
    [InlineData("DisplayButton")] [InlineData("PauseButton")] [InlineData("TextLargerButton")]
    public async Task Keyboard_focus_draws_a_clear_ring_in_the_theme_focus_colour(string name)
    {
        var (window, _) = await Open();
        var control = window.FindControl<Control>(name)!;
        Assert.NotNull(control.FocusAdorner);
        var adorner = control.FocusAdorner!.Build() as Border;
        Assert.NotNull(adorner);
        Assert.True(adorner!.BorderThickness.Left >= 2);
    }

    [AvaloniaFact]
    public async Task The_shortcut_help_lists_every_keyboard_shortcut()
    {
        var (window, vm) = await Open();
        vm.ToggleDisplayCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var help = string.Join(" ", window.GetVisualDescendantsOf<TextBlock>().Select(t => t.Text));
        foreach (var shortcut in new[] { "Ctrl+R", "Ctrl+F", "Ctrl+P", "Ctrl+D", "Esc", "Ctrl+0" })
            Assert.Contains(shortcut, help);
    }
}
