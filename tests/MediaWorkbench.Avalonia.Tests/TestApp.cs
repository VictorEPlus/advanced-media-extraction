using Avalonia;
using Avalonia.Headless;
using MediaWorkbench.Avalonia.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]
// One at a time: every window test shares the one headless UI thread, and a plain test running beside them on another thread
// could be the first to touch something that then belongs to that thread.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MediaWorkbench.Avalonia.Tests;

/// <summary>The real app's styles and theme, on Avalonia's headless platform with Skia, so windows can be drawn into pictures.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
