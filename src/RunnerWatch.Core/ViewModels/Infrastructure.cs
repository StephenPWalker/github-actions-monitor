using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace RunnerWatch.Core.ViewModels;

/// <summary>Minimal change notification for bindings.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A command that runs a delegate; the view disables its button when <c>canExecute</c> is false.</summary>
public sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;
    /// <inheritdoc />
    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    /// <inheritdoc />
    public void Execute(object? parameter) { if (CanExecute(parameter)) execute(parameter); }
    /// <summary>Tells the view to re-ask whether the command can run.</summary>
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Timer seam so polling cadence is testable without waiting.</summary>
public interface IDelayer { Task Delay(TimeSpan delay, CancellationToken ct); }

/// <summary>The real clock-based delay.</summary>
public sealed class TaskDelayer : IDelayer
{
    /// <inheritdoc />
    public Task Delay(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, ct);
}

/// <summary>Opens a link in the browser (faked in tests).</summary>
public interface IUrlLauncher { void Open(string url); }

/// <summary>Copies text (faked in tests).</summary>
public interface IClipboardService { void SetText(string text); }

/// <summary>Copies nothing.</summary>
public sealed class NullClipboard : IClipboardService { public void SetText(string text) { } }

/// <summary>Opens the default browser; only ever called with validated github.com Actions links.</summary>
public sealed class BrowserLauncher : IUrlLauncher
{
    /// <inheritdoc />
    public void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}

/// <summary>One monitoring session: owns its connection and credentials, disposed on disconnect.</summary>
public interface ISnapshotSource : IDisposable
{
    Task<Snapshot> CollectAsync(CancellationToken ct);
    /// <summary>Calls made since the last time this was asked (and how many counted against GitHub's hourly quota).</summary>
    RequestUsage TakeUsage() => default;
    /// <summary>GitHub's latest report of the hourly quota, if it has said.</summary>
    QuotaInfo? Quota => null;
    /// <summary>Changes which repositories later collections cover, without reconnecting (the token stays in the session).</summary>
    void SetRepositoryFilter(IReadOnlyList<string> repos) { }
}

/// <summary>The live source: one HTTP/2 connection, listings cached for a minute, nothing persisted.</summary>
public sealed class GitHubSnapshotSource : ISnapshotSource
{
    readonly HttpClient _http;
    readonly IGitHubApi _api;
    readonly HttpGitHubApi _client;
    readonly ConnectionRequest _request;

    public GitHubSnapshotSource(ConnectionRequest request)
    {
        _request = request;
        _http = new HttpClient(new SocketsHttpHandler { EnableMultipleHttp2Connections = true, PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
        {
            DefaultRequestVersion = System.Net.HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            Timeout = Timeout.InfiniteTimeSpan, // per-request timeouts are enforced by HttpGitHubApi
        };
        _client = new HttpGitHubApi(_http, TokenProviders.ForSession(request.Token));
        _api = new CachingApi(_client,
            TimeSpan.FromSeconds(60), ["user/orgs?", "user/repos?"]);
    }

    volatile IReadOnlyList<string>? _filter;

    /// <inheritdoc />
    public Task<Snapshot> CollectAsync(CancellationToken ct) =>
        SnapshotCollector.CollectAsync(_api, _request.Username, _filter ?? _request.Repos, ct);

    /// <inheritdoc />
    public QuotaInfo? Quota => _client.Quota;

    /// <inheritdoc />
    public void SetRepositoryFilter(IReadOnlyList<string> repos) => _filter = repos;

    /// <inheritdoc />
    public RequestUsage TakeUsage() => _client.TakeUsage();

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
