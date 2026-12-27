using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using RunnerWatch.App;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.Tests;

// ---------- colour palettes: contrast is a tested requirement ----------
public class PaletteTests
{
    public static IEnumerable<object[]> AllPalettes => Palettes.All.Select(p => new object[] { p.Name });
    static ThemePalette Get(string name) => Palettes.All.Single(p => p.Name == name);

    [Fact]
    public void Contrast_maths_matches_the_wcag_definition()
    {
        Assert.Equal(21.0, Contrast.Ratio("#000000", "#FFFFFF"), 1);
        Assert.Equal(1.0, Contrast.Ratio("#336699", "#336699"), 3);
        Assert.Equal(Contrast.Ratio("#123456", "#FEDCBA"), Contrast.Ratio("#FEDCBA", "#123456"), 6); // order does not matter
        Assert.Equal(4.54, Contrast.Ratio("#767676", "#FFFFFF"), 2); // the well-known smallest grey that passes AA on white
    }

    [Theory]
    [InlineData("#FFF")] [InlineData("123456")] [InlineData("#12345G")] [InlineData("")] [InlineData("#1234567")]
    public void Malformed_colours_are_rejected(string hex) => Assert.Throws<FormatException>(() => Contrast.Ratio(hex, "#000000"));

    [Theory, MemberData(nameof(AllPalettes))]
    public void Every_palette_defines_every_colour_with_a_valid_hex_value(string name)
    {
        var palette = Get(name);
        Assert.Equal(Palettes.Keys.OrderBy(k => k), palette.Colors.Keys.OrderBy(k => k));
        foreach (var (key, hex) in palette.Colors) Assert.Matches("^#[0-9A-Fa-f]{6}$", hex);
    }

    [Theory, MemberData(nameof(AllPalettes))]
    public void All_text_meets_its_contrast_target(string name)
    {
        var palette = Get(name);
        foreach (var (fg, bg) in Palettes.TextPairs)
        {
            var ratio = Contrast.Ratio(palette.Colors[fg], palette.Colors[bg]);
            Assert.True(ratio >= palette.TextTarget, $"{name}: {fg} on {bg} is {ratio:0.00}:1, needs {palette.TextTarget}:1");
        }
    }

    [Theory, MemberData(nameof(AllPalettes))]
    public void Status_dots_and_the_focus_ring_are_visible_against_the_page(string name)
    {
        var palette = Get(name);
        foreach (var key in new[] { "DotGreen", "DotAmber", "DotMuted" })
            Assert.True(Contrast.Ratio(palette.Colors[key], palette.Colors["PageBackground"]) >= 3.0, $"{name}: {key}");
        Assert.True(Contrast.Ratio(palette.Colors["Focus"], palette.Colors["PanelBackground"]) >= 3.0, $"{name}: Focus");
    }

    [Fact]
    public void High_contrast_aims_for_the_enhanced_7_to_1_level()
    {
        Assert.Equal(7.0, Get("HighContrast").TextTarget);
        Assert.Equal(4.5, Get("Light").TextTarget);
        Assert.Equal(4.5, Get("Dark").TextTarget);
    }

    [Fact]
    public void The_dark_palette_is_really_dark_and_the_light_one_really_light()
    {
        Assert.True(Contrast.Ratio(Get("Dark").Colors["PageBackground"], "#000000") < 2);
        Assert.True(Contrast.Ratio(Get("Light").Colors["PageBackground"], "#FFFFFF") < 1.2);
    }
}

// ---------- view-model personalisation ----------
public class PersonalizationViewModelTests
{
    static Snapshot Snap() => Nav.Snap([Nav.Repo()], [Nav.J(11, "queued")]);

    [Fact]
    public void Defaults_follow_the_system_at_normal_size_and_comfortable_density()
    {
        var vm = new Nav(Snap()).Vm;
        Assert.Equal(AppTheme.System, vm.Theme);
        Assert.Equal(1.0, vm.TextScale);
        Assert.Equal("100%", vm.TextScaleLabel);
        Assert.Equal(Density.Comfortable, vm.Density);
        Assert.False(vm.IsCompact);
        Assert.False(vm.DisplayOptionsVisible);
    }

    [Fact]
    public void Choices_are_saved_and_restored_next_launch()
    {
        var store = new MemoryStore();
        var vm = new Nav(Snap(), store).Vm;
        vm.Theme = AppTheme.Dark; vm.TextScale = 1.5; vm.Density = Density.Compact;
        Assert.Equal(new AppSettings(Theme: AppTheme.Dark, TextScale: 1.5, Density: Density.Compact), store.Current);
        var again = new Nav(Snap(), store).Vm;
        Assert.Equal(AppTheme.Dark, again.Theme);
        Assert.Equal(1.5, again.TextScale);
        Assert.True(again.IsCompact);
    }

    [Fact]
    public void Display_choices_do_not_disturb_other_saved_values()
    {
        var store = new MemoryStore(new AppSettings("octocat", "alpha", 900, 700, JobStatusFilter.Queued, JobGrouping.Runner));
        var vm = new Nav(Snap(), store).Vm;
        vm.Theme = AppTheme.HighContrast;
        Assert.Equal(new AppSettings("octocat", "alpha", 900, 700, JobStatusFilter.Queued, JobGrouping.Runner, AppTheme.HighContrast), store.Current);
    }

    [Theory]
    [InlineData(1.0, 1.15)] [InlineData(0.85, 1.0)] [InlineData(1.15, 1.3)] [InlineData(1.75, 2.0)]
    [InlineData(2.0, 2.0)]      // already the largest
    [InlineData(1.2, 1.3)]      // between steps: next one up
    public void Larger_text_moves_to_the_next_step(double from, double expected)
    {
        var vm = new Nav(Snap()).Vm;
        vm.TextScale = from;
        vm.TextLargerCommand.Execute(null);
        Assert.Equal(expected, vm.TextScale);
    }

    [Theory]
    [InlineData(1.0, 0.85)] [InlineData(1.3, 1.15)] [InlineData(2.0, 1.75)]
    [InlineData(0.85, 0.85)]    // already the smallest step
    [InlineData(1.2, 1.15)]
    public void Smaller_text_moves_to_the_previous_step(double from, double expected)
    {
        var vm = new Nav(Snap()).Vm;
        vm.TextScale = from;
        vm.TextSmallerCommand.Execute(null);
        Assert.Equal(expected, vm.TextScale);
    }

    [Fact]
    public void Reset_returns_to_one_hundred_percent_and_the_commands_know_their_limits()
    {
        var vm = new Nav(Snap()).Vm;
        vm.TextScale = 2.0;
        Assert.False(vm.TextLargerCommand.CanExecute(null));
        Assert.True(vm.TextSmallerCommand.CanExecute(null));
        vm.TextResetCommand.Execute(null);
        Assert.Equal(1.0, vm.TextScale);
        vm.TextScale = 0.85;
        Assert.False(vm.TextSmallerCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(5.0, 2.0)] [InlineData(0.1, 0.75)] [InlineData(-3.0, 0.75)] [InlineData(1.2345, 1.23)]
    public void Arbitrary_sizes_are_clamped_and_rounded(double value, double expected)
    {
        var vm = new Nav(Snap()).Vm;
        vm.TextScale = value;
        Assert.Equal(expected, vm.TextScale);
    }

    [Theory]
    [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)] [InlineData(double.NegativeInfinity)]
    public void Non_finite_sizes_are_ignored(double value)
    {
        var vm = new Nav(Snap()).Vm;
        vm.TextScale = 1.5;
        vm.TextScale = value;
        Assert.Equal(1.5, vm.TextScale);
    }

    [Fact]
    public void The_size_label_is_a_whole_percentage_and_changes_are_announced()
    {
        var vm = new Nav(Snap()).Vm;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.TextScale = 1.15;
        Assert.Equal("115%", vm.TextScaleLabel);
        Assert.Contains("TextScaleLabel", changed);
        Assert.Contains("TextScale", changed);
    }

    [Fact]
    public void The_display_options_panel_toggles()
    {
        var vm = new Nav(Snap()).Vm;
        vm.ToggleDisplayCommand.Execute(null);
        Assert.True(vm.DisplayOptionsVisible);
        vm.ToggleDisplayCommand.Execute(null);
        Assert.False(vm.DisplayOptionsVisible);
    }

    [Fact]
    public void The_available_choices_are_listed_for_the_pickers()
    {
        Assert.Equal([AppTheme.System, AppTheme.Light, AppTheme.Dark, AppTheme.HighContrast], MonitorViewModel.Themes);
        Assert.Equal([Density.Comfortable, Density.Compact], MonitorViewModel.Densities);
    }

    [Fact]
    public void Theme_names_are_human_readable()
    {
        Assert.Equal("High contrast", AppTheme.HighContrast.Label());
        Assert.Equal("Use system setting", AppTheme.System.Label());
        Assert.Equal("Dark", AppTheme.Dark.Label());
    }

    // ----- colour is never the only signal -----
    [Fact]
    public async Task Stale_and_unmatched_jobs_are_marked_with_more_than_colour()
    {
        var unmatched = Nav.J(12, "queued", created: "2026-01-01T11:59:00Z");   // fresh, no matching runner
        var stale = Nav.J(11, "queued", created: "2026-01-01T11:30:00Z", match: [Nav.Repo().Key]); // matched but old
        var fine = Nav.J(13, "queued", created: "2026-01-01T11:59:00Z", match: [Nav.Repo().Key]);
        var n = new Nav(Nav.Snap([Nav.Repo()], [stale, unmatched, fine]));
        await n.Connect();
        Assert.Equal([true, true, false], n.Vm.Jobs.Select(j => j.NeedsAttention));
        Assert.Contains("Needs attention", n.Vm.Jobs[0].AutomationName);
        Assert.Contains("Needs attention", n.Vm.Jobs[1].AutomationName);
        Assert.DoesNotContain("Needs attention", n.Vm.Jobs[2].AutomationName);
    }

    [Fact]
    public async Task Attention_follows_the_clock_as_a_job_goes_stale()
    {
        var n = new Nav(Nav.Snap([Nav.Repo()], [Nav.J(11, "queued", created: "2026-01-01T11:55:00Z", match: [Nav.Repo().Key])]));
        await n.Connect();
        var card = n.Vm.Jobs[0];
        Assert.False(card.NeedsAttention);
        var changes = new List<string?>();
        card.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        n.Time.Advance(TimeSpan.FromMinutes(10));
        await n.Delayer.FireAsync();
        Assert.True(card.NeedsAttention);
        Assert.Contains("NeedsAttention", changes);
        Assert.Contains("AutomationName", changes);
    }

    [Fact]
    public async Task Runner_cards_expose_their_state_and_a_spoken_summary()
    {
        var runners = new[] { Nav.Repo(1) with { State = RunnerState.Available, Name = "idle" }, Nav.Repo(2) with { State = RunnerState.Busy, Name = "working" }, Nav.Repo(3) with { State = RunnerState.Offline, Name = "gone" } };
        var n = new Nav(Nav.Snap(runners, []));
        await n.Connect();
        Assert.Equal([true, false, false], n.Vm.Runners.Select(r => r.IsAvailable));
        Assert.Equal([false, true, false], n.Vm.Runners.Select(r => r.IsBusy));
        Assert.Equal([false, false, true], n.Vm.Runners.Select(r => r.IsOffline));
        Assert.Equal("idle, Available, octocat/alpha. Ready for a job", n.Vm.Runners[0].AutomationName);
        Assert.StartsWith("gone, Offline", n.Vm.Runners[2].AutomationName);
    }
}

public class SettingsFilePersonalizationTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("rw-pers").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Display_choices_round_trip_through_the_file()
    {
        var store = new FileSettingsStore(Path.Combine(_dir, "s.json"));
        var saved = new AppSettings("octocat", Theme: AppTheme.HighContrast, TextScale: 1.75, Density: Density.Compact);
        store.Save(saved);
        Assert.Equal(saved, store.Load());
    }

    [Theory]
    [InlineData("{\"TextScale\": 9}")] [InlineData("{\"TextScale\": 0}")] [InlineData("{\"TextScale\": -1}")] [InlineData("{\"TextScale\": \"big\"}")]
    public void An_absurd_text_size_falls_back_to_normal(string json)
    {
        var path = Path.Combine(_dir, "s.json"); File.WriteAllText(path, json);
        Assert.Equal(1.0, new FileSettingsStore(path).Load().TextScale);
    }

    [Theory]
    [InlineData("{\"Theme\":\"Neon\"}")] [InlineData("{\"Theme\":7}")] [InlineData("{\"Theme\":\"7\"}")] [InlineData("{\"Density\":\"Cramped\"}")]
    public void Unknown_theme_or_density_names_fall_back_to_defaults(string json)
    {
        var path = Path.Combine(_dir, "s.json"); File.WriteAllText(path, json);
        var s = new FileSettingsStore(path).Load();
        Assert.Equal(AppTheme.System, s.Theme);
        Assert.Equal(Density.Comfortable, s.Density);
    }
}

// ---------- the real window ----------
public class PersonalizationUiTests
{
    static Snapshot Data() => Nav.Snap([Nav.Repo(7)], [Nav.J(11, "queued", created: "2026-01-01T11:40:00Z")]);

    static async Task<(MainWindow Window, MonitorViewModel Vm, MemoryStore Store)> Open(AppSettings? initial = null)
    {
        var store = new MemoryStore(initial);
        var vm = new MonitorViewModel(_ => new ScriptedSource(_ => Task.FromResult(Data())), new ManualTime(), new FakeDelayer(), settings: store);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.Username = "octocat";
        await vm.ConnectAsync();
        Dispatcher.UIThread.RunJobs();
        return (window, vm, store);
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light, "Light")] [InlineData(AppTheme.Dark, "Dark")] [InlineData(AppTheme.HighContrast, "HighContrast")] [InlineData(AppTheme.System, "Default")]
    public async Task The_theme_choice_switches_the_window_theme(AppTheme theme, string expected)
    {
        var (window, vm, _) = await Open();
        vm.Theme = theme;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(expected, window.RequestedThemeVariant?.Key?.ToString());
    }

    [AvaloniaFact]
    public async Task A_saved_theme_is_applied_when_the_window_opens()
    {
        var (window, _, _) = await Open(new AppSettings(Theme: AppTheme.Dark));
        Assert.Equal("Dark", window.RequestedThemeVariant?.Key?.ToString());
    }

    [AvaloniaTheory]
    [InlineData("Light")] [InlineData("Dark")] [InlineData("HighContrast")]
    public void Every_palette_colour_resolves_as_a_brush_in_its_theme(string variantName)
    {
        var variant = variantName switch { "Light" => ThemeVariant.Light, "Dark" => ThemeVariant.Dark, _ => App.Themes.HighContrast };
        foreach (var key in Palettes.Keys)
        {
            Assert.True(Application.Current!.TryGetResource(key, variant, out var value), $"{variantName}/{key}");
            Assert.IsAssignableFrom<IBrush>(value);
        }
    }

    [AvaloniaFact]
    public async Task Different_themes_really_use_different_colours()
    {
        var light = Application.Current!;
        light.TryGetResource("PageBackground", ThemeVariant.Light, out var l);
        light.TryGetResource("PageBackground", ThemeVariant.Dark, out var d);
        Assert.NotEqual(((ISolidColorBrush)l!).Color, ((ISolidColorBrush)d!).Color);
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task Text_size_scales_the_whole_interface_and_follows_the_view_model()
    {
        var (window, vm, _) = await Open();
        var host = window.FindControl<LayoutTransformControl>("ZoomHost")!;
        Assert.Equal(1.0, ((ScaleTransform)host.LayoutTransform!).ScaleX);
        vm.TextScale = 1.5;
        Dispatcher.UIThread.RunJobs();
        var t = (ScaleTransform)host.LayoutTransform!;
        Assert.Equal(1.5, t.ScaleX);
        Assert.Equal(1.5, t.ScaleY);
    }

    [AvaloniaFact]
    public async Task A_saved_text_size_is_applied_on_open()
    {
        var (window, _, _) = await Open(new AppSettings(TextScale: 1.3));
        Assert.Equal(1.3, ((ScaleTransform)window.FindControl<LayoutTransformControl>("ZoomHost")!.LayoutTransform!).ScaleX);
    }

    [AvaloniaFact]
    public async Task Zoom_shortcuts_are_bound_for_plus_minus_and_zero_including_the_numpad()
    {
        var (window, _, _) = await Open();
        var gestures = window.KeyBindings.Select(k => k.Gesture).ToList();
        foreach (var g in new[] {
            new KeyGesture(Key.OemPlus, KeyModifiers.Control), new KeyGesture(Key.Add, KeyModifiers.Control),
            new KeyGesture(Key.OemMinus, KeyModifiers.Control), new KeyGesture(Key.Subtract, KeyModifiers.Control),
            new KeyGesture(Key.D0, KeyModifiers.Control), new KeyGesture(Key.NumPad0, KeyModifiers.Control) })
            Assert.Contains(g, gestures);
    }

    [AvaloniaFact]
    public async Task The_display_panel_opens_and_its_controls_drive_the_view_model()
    {
        var (window, vm, store) = await Open();
        var panel = window.FindControl<Control>("DisplayPanel")!;
        Assert.False(panel.IsVisible);
        vm.ToggleDisplayCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsVisible);
        Assert.NotNull(window.FindControl<ComboBox>("ThemeBox"));
        Assert.NotNull(window.FindControl<ComboBox>("DensityBox"));
        window.FindControl<ComboBox>("ThemeBox")!.SelectedItem = AppTheme.Dark;
        Assert.Equal(AppTheme.Dark, vm.Theme);
        window.FindControl<Button>("TextLargerButton")!.Command!.Execute(null);
        Assert.Equal(1.15, vm.TextScale);
        window.FindControl<Button>("TextResetButton")!.Command!.Execute(null);
        Assert.Equal(1.0, vm.TextScale);
        Assert.Equal(AppTheme.Dark, store.Current.Theme);
    }

    [AvaloniaFact]
    public async Task Compact_density_is_applied_as_a_style_class_on_the_window()
    {
        var (window, vm, _) = await Open();
        Assert.DoesNotContain("compact", window.Classes);
        vm.Density = Density.Compact;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("compact", window.Classes);
        vm.Density = Density.Comfortable;
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain("compact", window.Classes);
    }

    [AvaloniaFact]
    public async Task Every_interactive_control_has_an_accessible_name_for_screen_readers()
    {
        var (window, vm, _) = await Open();
        vm.ToggleDisplayCommand.Execute(null);
        vm.GroupBy = JobGrouping.Repository;
        Dispatcher.UIThread.RunJobs();
        var unnamed = new List<string>();
        foreach (var c in window.GetVisualDescendantsOf<Control>().Where(c => c is TextBox or ComboBox or Button or CheckBox)
                     .Where(c => c.Name?.StartsWith("PART_") != true)) // theme template internals (e.g. scrollbar arrows) are not ours
        {
            var name = AutomationProperties.GetName(c);
            if (string.IsNullOrWhiteSpace(name) && c is ContentControl cc && cc.Content is string text) name = text;
            if (string.IsNullOrWhiteSpace(name)) unnamed.Add($"{c.GetType().Name}#{c.Name}");
        }
        Assert.True(unnamed.Count == 0, "Controls without an accessible name: " + string.Join(", ", unnamed));
    }

    [AvaloniaFact]
    public async Task Status_text_never_relies_on_colour_alone()
    {
        var (window, _, _) = await Open();
        var texts = window.GetVisualDescendantsOf<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("⚠", texts);                       // the attention marker on the 20-minute-old job
        Assert.Contains(window.GetVisualDescendantsOf<TextBlock>(), t => t.Text == "Busy" || t.Text == "Available" || t.Text == "Offline");
    }

    [AvaloniaFact]
    public async Task The_status_dot_has_a_text_companion_for_screen_readers()
    {
        var (window, _, _) = await Open();
        var status = window.GetVisualDescendantsOf<TextBlock>().First(t => t.Text == "Live · updating every 5s");
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
    }
}
