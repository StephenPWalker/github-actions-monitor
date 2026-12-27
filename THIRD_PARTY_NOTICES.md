# Third-party notices

Runner Watch is built on .NET and Avalonia. These packages are restored from NuGet and (except
where noted) are MIT licensed; the license text for each is in its package.

| Package | Version | License |
| --- | --- | --- |
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Skia, Avalonia.X11, Avalonia.Win32, Avalonia.Native, Avalonia.FreeDesktop, Avalonia.Remote.Protocol | 11.2.3 | MIT |
| SkiaSharp and SkiaSharp.NativeAssets.* | 2.88.9 | MIT |
| HarfBuzzSharp and HarfBuzzSharp.NativeAssets.* | 7.3.0.3 | MIT |
| MicroCom.Runtime | 0.11.0 | MIT |
| Tmds.DBus.Protocol | 0.20.0 | MIT |
| System.IO.Pipelines | 8.0.0 | MIT |
| Avalonia.Angle.Windows.Natives (Windows only) | 2.1.22045.20230930 | BSD-3-Clause (ANGLE Project Authors) |
| Avalonia.BuildServices (build time only, not distributed) | 0.0.29 | Not declared in package metadata; review before relying on it |

Test-only packages (xUnit, Microsoft.NET.Test.Sdk, Avalonia.Headless) are not distributed.
No fonts, images, or icon packages are bundled. GitHub CLI is an independently installed runtime
prerequisite for CLI login, not a bundled component.

Re-check this table whenever package versions change (`dotnet list package --include-transitive`).
