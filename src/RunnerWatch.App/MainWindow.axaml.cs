using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.App;

/// <summary>
/// The single window. Almost all behaviour lives in <see cref="MonitorViewModel"/>; this file only does what
/// needs the view itself: theme and zoom, window size, keyboard focus and per-card context menus.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    MonitorViewModel? Vm => DataContext as MonitorViewModel;

    MonitorViewModel? _observed;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Observe(Vm);
        RestoreWindowSize();
    }

    /// <summary>Follows the view model's display options (and applies them straight away); lets go of the previous one.</summary>
    void Observe(MonitorViewModel? vm)
    {
        if (_observed is not null) _observed.PropertyChanged -= OnViewModelChanged;
        _observed = vm;
        if (vm is null) return;
        vm.PropertyChanged += OnViewModelChanged;
        ApplyPersonalization();
    }

    /// <summary>Restores the last window size (a pair, already validated by the view model).</summary>
    void RestoreWindowSize()
    {
        if (Vm?.SavedWindowSize is not { } size) return;
        Width = Math.Max(MinWidth, size.Width);
        Height = Math.Max(MinHeight, size.Height);
    }

    /// <summary>Keyboard: Ctrl+F jumps to search; Esc closes the display panel and returns focus to its button.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control) e.Handled = FocusControl<TextBox>("SearchBox");
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && Vm is { DisplayOptionsVisible: true } vm)
        {
            vm.HideDisplayOptions();
            e.Handled = FocusControl<Button>("DisplayButton");
        }
    }

    /// <summary>Focuses a named control; true if it exists (so the key counts as handled).</summary>
    bool FocusControl<T>(string name) where T : Control
    {
        var control = this.FindControl<T>(name);
        control?.Focus();
        return control is not null;
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MonitorViewModel.Theme) or nameof(MonitorViewModel.TextScale) or nameof(MonitorViewModel.IsCompact) or nameof(MonitorViewModel.BoldText))
            ApplyPersonalization();
    }

    /// <summary>Applies theme, text size, density and bold text. Styles key off the "compact" and "bold" classes on the window.</summary>
    void ApplyPersonalization()
    {
        if (Vm is not { } vm) return;
        RequestedThemeVariant = Themes.For(vm.Theme);
        // A scale transform with layout: everything (text, spacing, icons) grows together and re-wraps.
        if (this.FindControl<LayoutTransformControl>("ZoomHost") is { } host) host.LayoutTransform = new ScaleTransform(vm.TextScale, vm.TextScale);
        SetClass("compact", vm.IsCompact);
        SetClass("bold", vm.BoldText);
    }

    void SetClass(string name, bool on)
    {
        if (on && !Classes.Contains(name)) Classes.Add(name);
        else if (!on) Classes.Remove(name);
    }

    /// <summary>Remembers the window size (only a normal window: a maximized or minimized one reports misleading sizes).</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (WindowState == WindowState.Normal) Vm?.SaveWindowSize(Width, Height);
        base.OnClosing(e);
    }

    // Context menus are built per card from its own links, so a job without a known run
    // never offers "Open run". Left-click / Enter on a card still opens it directly.
    /// <summary>Builds a job card's right-click menu: its open actions plus "Copy job link".</summary>
    void OnJobCardContext(object? sender, EventArgs e)
    {
        if (sender is not Button button || button.DataContext is not JobCard card) return;
        var items = card.Actions.Select(a => Entry(a.Label, a.Url, copy: false)).ToList();
        if (card.Url is { } url) items.Add(Entry("Copy job link", url, copy: true));
        button.ContextMenu = new ContextMenu { ItemsSource = items };
    }

    /// <summary>Builds a runner card's right-click menu (none if the runner has no settings page to link to).</summary>
    void OnRunnerCardContext(object? sender, EventArgs e)
    {
        if (sender is not Border border || border.DataContext is not RunnerCard card) return;
        border.ContextMenu = card.Url is { } url
            ? new ContextMenu { ItemsSource = new[] { Entry("Open runner settings", url, copy: false), Entry("Copy runner link", url, copy: true) } }
            : null;
    }

    /// <summary>A menu item that opens or copies a link through the view model (which validates it first).</summary>
    MenuItem Entry(string label, string url, bool copy)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) => (copy ? Vm?.CopyCommand : Vm?.OpenCommand)?.Execute(url);
        return item;
    }
}
