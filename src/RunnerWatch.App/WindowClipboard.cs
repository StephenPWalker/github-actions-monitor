using Avalonia.Controls;
using Avalonia.Input.Platform;
using RunnerWatch.Core.ViewModels;

namespace RunnerWatch.App;

/// <summary>Copies to the system clipboard of the window that owns the view.</summary>
public sealed class WindowClipboard(TopLevel owner) : IClipboardService
{
    public void SetText(string text) => _ = owner.Clipboard?.SetTextAsync(text);
}
