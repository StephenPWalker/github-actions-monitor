
namespace RunnerWatch.Core.ViewModels;

/// <summary>Display and accessibility choices (theme, text size, density, bold text) and the settings that remember them. Never the token.</summary>
public sealed partial class MonitorViewModel
{
    // ----- personalisation and accessibility -----
    const double Epsilon = 0.001;
    public static readonly double[] TextScaleSteps = [0.85, 1.0, 1.15, 1.3, 1.5, 1.75, 2.0];

    AppTheme _theme;
    double _textScale;
    Density _density;
    bool _displayOptionsVisible;

    public AppTheme Theme { get => _theme; set { if (Set(ref _theme, value)) Persist(x => x with { Theme = value }); } }
    public Density Density { get => _density; set { if (Set(ref _density, value)) { Persist(x => x with { Density = value }); Raise(nameof(IsCompact)); } } }
    public bool IsCompact => Density == Density.Compact;
    public bool DisplayOptionsVisible { get => _displayOptionsVisible; private set => Set(ref _displayOptionsVisible, value); }
    public void HideDisplayOptions() => DisplayOptionsVisible = false;

    bool _boldText;
    public bool BoldText { get => _boldText; set { if (Set(ref _boldText, value)) Persist(x => x with { BoldText = value }); } }

    /// <summary>Whole-interface text size multiplier, 0.75 to 2.0. Out-of-range values are clamped; non-finite ones ignored.</summary>
    public double TextScale
    {
        get => _textScale;
        set
        {
            if (!double.IsFinite(value)) return;
            var scale = Math.Round(Math.Clamp(value, SettingsPaths.MinTextScale, SettingsPaths.MaxTextScale), 2);
            if (!Set(ref _textScale, scale)) return;
            Persist(x => x with { TextScale = scale });
            Raise(nameof(TextScaleLabel));
            TextLargerCommand.RaiseCanExecuteChanged();
            TextSmallerCommand.RaiseCanExecuteChanged();
        }
    }

    public string TextScaleLabel => $"{Math.Round(TextScale * 100):0}%";

    void StepText(int direction) =>
        TextScale = direction > 0
            ? TextScaleSteps.FirstOrDefault(s => s > TextScale + Epsilon, TextScaleSteps[^1])
            : TextScaleSteps.LastOrDefault(s => s < TextScale - Epsilon, TextScaleSteps[0]);

    // ----- remembered settings (never the token) -----
    public bool HasSavedSettings => _saved.Username.Length > 0 || _saved.Repos.Length > 0;
    public WindowSize? SavedWindowSize =>
        _saved is { WindowWidth: { } w, WindowHeight: { } h } && SettingsPaths.IsSaneSize(w, h) ? new WindowSize(w, h) : null;

    public void SaveWindowSize(double width, double height)
    {
        if (!SettingsPaths.IsSaneSize(width, height)) return; // e.g. a minimized window
        Persist(x => x with { WindowWidth = width, WindowHeight = height });
    }

    public void ForgetSettings()
    {
        try { _settings.Delete(); } catch { /* best effort */ }
        _saved = new AppSettings();
        Raise(nameof(HasSavedSettings));
        if (!IsConnected) { Username = ""; Repos = ""; }
    }

    void Persist(Func<AppSettings, AppSettings> update)
    {
        _saved = update(_saved);
        try { _settings.Save(_saved); } catch { /* a settings failure must never affect monitoring */ }
        Raise(nameof(HasSavedSettings));
    }


    public RelayCommand ToggleDisplayCommand { get; private set; } = null!;
    public RelayCommand TextLargerCommand { get; private set; } = null!;
    public RelayCommand TextSmallerCommand { get; private set; } = null!;
    public RelayCommand TextResetCommand { get; private set; } = null!;
    public RelayCommand ForgetSettingsCommand { get; private set; } = null!;

    /// <summary>Starts from what was remembered last time.</summary>
    void RestorePersonalization()
    {
        _theme = _saved.Theme;
        _textScale = _saved.TextScale;
        _density = _saved.Density;
        _boldText = _saved.BoldText;
    }

    void InitPersonalizationCommands()
    {
        ToggleDisplayCommand = new RelayCommand(_ => DisplayOptionsVisible = !DisplayOptionsVisible);
        TextLargerCommand = new RelayCommand(_ => StepText(+1), _ => TextScale < TextScaleSteps[^1] - Epsilon);
        TextSmallerCommand = new RelayCommand(_ => StepText(-1), _ => TextScale > TextScaleSteps[0] + Epsilon);
        TextResetCommand = new RelayCommand(_ => TextScale = 1.0);
        ForgetSettingsCommand = new RelayCommand(_ => ForgetSettings());
    }
}
