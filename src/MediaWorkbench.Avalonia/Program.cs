using Avalonia;
using MediaWorkbench.Core;

namespace MediaWorkbench.Avalonia;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First of all, so even a failure while starting leaves a trail in crash.log.
        CrashLog.DataDirectory = App.DataDirectoryFrom(args);
        CrashLog.Install();
        return BuildAvaloniaApp(args).StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp([]);

    /// <summary>
    /// With "Draw the window with the graphics card" off (Advanced), the window is drawn by the processor: slower, but untouched when
    /// AI tools fill the graphics card's memory or its driver is reset.
    /// </summary>
    private static AppBuilder BuildAvaloniaApp(string[] args)
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
        if (!DrawsWithGraphicsCard(args))
            builder = builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        return builder;
    }

    private static bool DrawsWithGraphicsCard(string[] args)
    {
        if (args.Contains("--software-drawing")) return false;
        try { return new SettingsStore(Path.Combine(App.DataDirectoryFrom(args), "settings.json")).Load().GpuDrawing; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { return true; }
    }
}
