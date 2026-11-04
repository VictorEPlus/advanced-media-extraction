using Avalonia.Headless.XUnit;
using MediaWorkbench.Core;

namespace MediaWorkbench.Avalonia.Tests;

/// <summary>The trail a crash leaves, the notice after one, and the switches that keep the graphics card out of the app.</summary>
public sealed class CrashTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), "MediaWorkbench.Avalonia.Tests", "crash-" + Guid.NewGuid().ToString("N"));

    public CrashTests() => Directory.CreateDirectory(workspace);

    public void Dispose()
    {
        CrashLog.DataDirectory = null;
        CrashLog.Activity = null;
        try { Directory.Delete(workspace, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void AFailureIsWrittenDownWithWhatTheAppWasDoingAndTheMemoryLeft()
    {
        CrashLog.DataDirectory = workspace;
        CrashLog.Activity = () => "exporting Trim of clip.mp4 (40%)";
        CrashLog.Write("Unhandled error in the window", new InvalidOperationException("the decoder went away"), fatal: false);
        CrashLog.Activity = () => throw new InvalidOperationException("asking what it is doing fails too");
        CrashLog.Write("Unhandled error on a background thread", new OutOfMemoryException(), fatal: true);

        var log = File.ReadAllText(CrashLog.PathIn(workspace));
        Assert.Contains("Unhandled error in the window  (the app kept running)", log);
        Assert.Contains("Busy with: exporting Trim of clip.mp4 (40%)", log);
        Assert.Contains("System.InvalidOperationException: the decoder went away", log);
        Assert.Contains("(the app closed)", log);
        Assert.Contains("System.OutOfMemoryException", log);
        Assert.Matches(@"App memory: [\d,]+ MB private", log);
        Assert.Matches(@"Computer: [\d,]+ of [\d,]+ MB free", log);

        // Nowhere to write: nothing happens, and certainly no second failure.
        CrashLog.DataDirectory = null;
        CrashLog.Write("ignored", new Exception(), fatal: false);
    }

    [Fact]
    public void ASessionThatDidNotCloseIsNoticedAtTheNextStartAndANormalCloseIsNot()
    {
        Assert.Null(CrashLog.BeginSession(workspace));
        CrashLog.EndSession(workspace);
        Assert.Null(CrashLog.BeginSession(workspace));

        // The session above never closed. A marker left by a process that is gone reads as a crash, with its start time.
        File.WriteAllLines(Path.Combine(workspace, "running.txt"), ["999999", DateTimeOffset.Now.AddMinutes(-5).ToString("O", System.Globalization.CultureInfo.InvariantCulture)]);
        var crashed = CrashLog.BeginSession(workspace);
        Assert.NotNull(crashed);
        Assert.InRange(crashed!.Value, DateTimeOffset.Now.AddMinutes(-6), DateTimeOffset.Now.AddMinutes(-4));
        CrashLog.EndSession(workspace);
        Assert.False(File.Exists(Path.Combine(workspace, "running.txt")));
    }

    [AvaloniaFact]
    public void TheGraphicsCardSwitchesAreSavedAndVideoDecodingOffTellsVlcToUseTheProcessor()
    {
        var data = Path.Combine(workspace, "data");
        Directory.CreateDirectory(data);
        new SettingsStore(Path.Combine(data, "settings.json")).Save(new AppSettings { ExportDirectory = Path.Combine(workspace, "exports") });
        using (var model = new MainViewModel(data))
        {
            Assert.True(model.GpuVideoDecoding && model.GpuDrawing);
            Assert.DoesNotContain("--avcodec-hw=none", model.VlcOptions());
            model.GpuVideoDecoding = false;
            model.GpuDrawing = false;
            Assert.Contains("next time", model.Status);
        }
        var saved = new SettingsStore(Path.Combine(data, "settings.json")).Load();
        Assert.False(saved.GpuVideoDecoding);
        Assert.False(saved.GpuDrawing);
        using var again = new MainViewModel(data);
        Assert.False(again.GpuVideoDecoding);
        Assert.Contains("--avcodec-hw=none", again.VlcOptions());
    }

    [AvaloniaFact]
    public void AfterACrashTheWindowSaysSoAndPointsAtTheLogOrTheGraphicsCardSwitches()
    {
        var data = Path.Combine(workspace, "data");
        Directory.CreateDirectory(data);
        new SettingsStore(Path.Combine(data, "settings.json")).Save(new AppSettings { ExportDirectory = Path.Combine(workspace, "exports") });
        using var model = new MainViewModel(data);
        model.ReportPreviousCrash(logged: true);
        Assert.Contains(model.Notifications, notification => notification.Message.Contains("crash.log") && notification.ActionLabel == "Open crash log");
        model.ReportPreviousCrash(logged: false);
        var hint = model.Notifications.First(notification => notification.ActionLabel == "Open Advanced");
        Assert.Contains("graphics", hint.Message);
        hint.Action!();
        Assert.Equal(3, model.InspectorTab);
        model.ReportUnexpectedError(new InvalidOperationException("boom"));
        Assert.Contains(model.Notifications, notification => notification.Message.Contains("kept running") && notification.Message.Contains("boom"));
    }
}
