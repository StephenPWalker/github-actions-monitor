using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using RunnerWatch.Core;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.App;

/// <summary>Application root: registers the palettes, builds the view model and shows the window.</summary>
public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // Colours come from one tested table, so what the contrast tests check is what is drawn.
        foreach (var palette in Palettes.All)
        {
            var dictionary = new ResourceDictionary();
            foreach (var (key, hex) in palette.Colors) dictionary[key] = new SolidColorBrush(Color.Parse(hex));
            Resources.ThemeDictionaries[Themes.VariantOf(palette)] = dictionary;
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var vm = new MonitorViewModel(request => new GitHubSnapshotSource(request), clipboard: new WindowClipboard(window), settings: new FileSettingsStore(SettingsPaths.Default()), gh: new GhCliProbe());
            window.DataContext = vm;
            desktop.MainWindow = window;
            _ = vm.CheckCliAsync(); // a quick local check, so first-time users see what to do before they click Connect
        }
        base.OnFrameworkInitializationCompleted();
    }
}
