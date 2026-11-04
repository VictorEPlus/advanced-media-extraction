using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MediaWorkbench.Avalonia;

// Staying up, and leaving a trail when the app cannot: what crash.log is told the app was doing, what the window says after a
// failure it caught or after the last session ended by itself, and the switches that keep the graphics card out of it (for when
// AI tools are using it heavily).
public sealed partial class MainViewModel
{
    /// <summary>Decode video on the graphics card (VLC). Saved at once; used from the next start.</summary>
    [ObservableProperty] private bool gpuVideoDecoding = true;
    /// <summary>Draw the window with the graphics card. Saved at once; used from the next start.</summary>
    [ObservableProperty] private bool gpuDrawing = true;

    public string CrashLogPath => CrashLog.PathIn(dataDirectory);
    public bool HasCrashLog => File.Exists(CrashLogPath);

    /// <summary>The VLC options for this session: with the graphics card's video decoding switched off, VLC decodes on the processor.</summary>
    internal string[] VlcOptions() => settings.GpuVideoDecoding
        ? ["--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--quiet"]
        : ["--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--quiet", "--avcodec-hw=none"];

    partial void OnGpuVideoDecodingChanged(bool value) => SaveGraphicsChoice(settings with { GpuVideoDecoding = value });
    partial void OnGpuDrawingChanged(bool value) => SaveGraphicsChoice(settings with { GpuDrawing = value });

    private void SaveGraphicsChoice(Core.AppSettings updated)
    {
        if (updated.Equals(settings)) return;
        settings = updated;
        Guard(() => settingsStore.Save(WithBrowsingPreferences(settings)));
        Status = "Saved. It takes effect the next time Media Workbench starts.";
    }

    /// <summary>For crash.log: the exports running and the file that is open, in a line.</summary>
    internal string BusyDescription
    {
        get
        {
            var running = Jobs.Where(job => !job.IsFinished).Select(job => $"{job.Title} ({job.Status})").ToList();
            var parts = new List<string>();
            if (running.Count > 0) parts.Add("exporting " + string.Join("; ", running));
            if (SelectedAsset is { } open) parts.Add((ShowPlayback ? "playing " : "showing ") + open.Asset.FullPath);
            return string.Join(" | ", parts);
        }
    }

    /// <summary>A failure nothing else caught, on the window's thread: it is in crash.log, the window says so, and work goes on.</summary>
    internal void ReportUnexpectedError(Exception exception)
    {
        Status = "Something went wrong: " + exception.Message;
        Notify(NotificationKind.Error, $"Something went wrong ({exception.GetType().Name}: {exception.Message}). The app kept running; the details are in crash.log.",
            "Open crash log", () => RevealPath(CrashLogPath));
        OnPropertyChanged(nameof(HasCrashLog));
    }

    /// <summary>At start, after a session that ended by itself: what is known, and what to try.</summary>
    internal void ReportPreviousCrash(bool logged)
    {
        if (logged)
            Notify(NotificationKind.Error, "Media Workbench closed unexpectedly last time. What failed, what it was doing and the memory left are in crash.log.",
                "Open crash log", () => RevealPath(CrashLogPath), sticky: true);
        else
            Notify(NotificationKind.Error, "Media Workbench closed unexpectedly last time, likely in the graphics driver or video decoding. If AI tools were using the GPU, try the graphics card switches in Advanced.",
                "Open Advanced", () => { ShowInspector = true; InspectorTab = 3; }, sticky: true);
    }

    [RelayCommand]
    private void OpenCrashLog() => Guard(() => RevealPath(CrashLogPath));
}
