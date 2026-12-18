using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaWorkbench.Core;

namespace MediaWorkbench.App;

/// <summary>A small preview and a lossless snapshot shared by the editor and queued exports.</summary>
public sealed class StitchEntry
{
    private readonly FileStream snapshot;
    private int owners = 1;
    public string Name { get; }
    public string Source { get; }
    public BitmapSource Picture { get; }
    public StitchItem Item { get; }
    public string SizeText => $"{Item.Width:N0} × {Item.Height:N0}";
    public string ToolTipText => $"{Source}\n{SizeText}";

    internal StitchEntry(string name, string source, string directory, BitmapSource? shown, byte[]? png)
    {
        Name = name;
        Source = source;
        Directory.CreateDirectory(directory);
        snapshot = new FileStream(Path.Combine(directory, $"{Guid.NewGuid():N}.stitch"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
        try
        {
            if (png is not null) snapshot.Write(png);
            else
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(shown!));
                encoder.Save(snapshot);
            }
            snapshot.Position = 0;
            var frame = BitmapDecoder.Create(snapshot, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            Item = new StitchItem(frame.PixelWidth, frame.PixelHeight);
            Picture = Decode(768);
        }
        catch { snapshot.Dispose(); throw; }
    }

    internal BitmapSource Decode(int edge)
    {
        snapshot.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (Math.Max(Item.Width, Item.Height) > edge)
        {
            if (Item.Width >= Item.Height) image.DecodePixelWidth = edge;
            else image.DecodePixelHeight = edge;
        }
        image.StreamSource = snapshot;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // Owners change on the dispatcher. The serial export gate allows only one decoder at a time.
    internal void Retain() => owners++;
    internal void Release() { if (--owners == 0) snapshot.Dispose(); }
}

public sealed partial class MainViewModel
{
    /// <summary>Includes pending additions, which reserve slots in request order.</summary>
    public const int StitchLimit = 40;
    private Task stitchTail = Task.CompletedTask;
    private int pendingStitches;
    private int stitchGeneration;

    public ObservableCollection<StitchEntry> StitchItems { get; } = [];
    public string[] StitchArrangements { get; } = ["Side by side", "Stacked", "Grid"];

    [ObservableProperty] private string stitchArrangement = "Side by side";
    [ObservableProperty] private int stitchGap;
    [ObservableProperty] private int stitchColumns = 3;
    [ObservableProperty] private bool stitchMatchSizes = true;
    [ObservableProperty] private bool stitchAsJpeg;
    [ObservableProperty] private string stitchBackdrop = "Dark";
    [ObservableProperty] private StitchEntry? selectedStitchItem;
    [ObservableProperty] private BitmapSource? stitchPreview;

    public string[] StitchBackdrops { get; } = ["Dark", "Black", "White", "Transparent"];
    public bool HasStitchItems => StitchItems.Count > 0;
    public bool ShowStitchEmpty => StitchItems.Count == 0;
    public bool CanStitch => StitchItems.Count > 1;
    public bool IsGridStitch => StitchArrangement == "Grid";
    public string StitchCountLabel => StitchItems.Count switch
    {
        0 => "No pictures added yet",
        1 => "1 picture added — add another to combine them",
        var count => $"{count:N0} pictures"
    };
    public string StitchSizeLabel => StitchPlanNow() is { IsEmpty: false } plan ? $"{plan.Width:N0} × {plan.Height:N0} px" : "";
    public string StitchExportLabel => StitchAsJpeg ? "EXPORT JPEG" : "EXPORT PNG";

    partial void OnStitchArrangementChanged(string value) { OnPropertyChanged(nameof(IsGridStitch)); RefreshStitch(); }
    partial void OnStitchGapChanged(int value) => RefreshStitch();
    partial void OnStitchColumnsChanged(int value) => RefreshStitch();
    partial void OnStitchMatchSizesChanged(bool value) => RefreshStitch();
    partial void OnStitchBackdropChanged(string value) => RefreshStitch();
    partial void OnStitchAsJpegChanged(bool value) { OnPropertyChanged(nameof(StitchExportLabel)); RefreshStitch(); }

    private StitchDirection Direction => StitchArrangement switch
    {
        "Stacked" => StitchDirection.Column,
        "Grid" => StitchDirection.Grid,
        _ => StitchDirection.Row
    };

    /// <summary>Transparent only survives PNG, so a JPEG falls back to the dark backdrop rather than saving black corners by surprise.</summary>
    private Color Backdrop => StitchBackdrop switch
    {
        "Black" => Colors.Black,
        "White" => Colors.White,
        "Transparent" => StitchAsJpeg ? MonitorColor : Colors.Transparent,
        _ => MonitorColor
    };

    private static Color MonitorColor => Tokens.Brush("MonitorBrush", Color.FromRgb(0x0B, 0x0A, 0x14)).Color;

    private StitchPlan StitchPlanNow() =>
        StitchLayout.Compute(StitchItems.Select(entry => entry.Item).ToList(), Direction, StitchGap, StitchColumns, StitchMatchSizes);

    /// <summary>Redraws the combined picture. Small enough to do on every change: the preview is at most a screen wide.</summary>
    private void RefreshStitch()
    {
        var plan = StitchPlanNow();
        StitchPreview = plan.IsEmpty ? null : StitchRenderer.Render(plan, StitchItems.Select(entry => (BitmapSource?)entry.Picture).ToList(), Backdrop, StitchRenderer.PreviewScale(plan));
        foreach (var property in new[] { nameof(HasStitchItems), nameof(ShowStitchEmpty), nameof(CanStitch), nameof(StitchCountLabel), nameof(StitchSizeLabel) })
            OnPropertyChanged(property);
    }

    /// <summary>
    /// Adds a picture to the stitch. The selected file contributes the picture actually on screen, so a chosen video frame
    /// is what gets added; any other file contributes its own first picture, at full size.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task AddToStitchAsync(AssetViewModel? item)
    {
        item ??= SelectedAsset;
        if (item is null)
        {
            Notify(NotificationKind.Info, "Select a photo or a video frame first.");
            return;
        }
        if (item.Asset.Kind == MediaKind.Audio)
        {
            Notify(NotificationKind.Info, $"{item.Name} is sound, so there is nothing to stitch.");
            return;
        }
        if (StitchItems.Count + pendingStitches >= StitchLimit)
        {
            Notify(NotificationKind.Info, $"The stitch already holds {StitchLimit} pictures. Remove one first.");
            return;
        }
        var shown = item == loadedAsset && !ShowPlayback ? PreviewImage as BitmapSource : null;
        var png = shown is null ? null : displayedFrameBytes;
        var name = shown is not null && IsVideo && DisplayedFrame >= 0 ? $"{item.Name} frame {DisplayedFrame:N0}" : item.Name;
        var previous = stitchTail;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stitchTail = done.Task;
        var generation = stitchGeneration;
        pendingStitches++;
        try
        {
            await previous;
            if (generation != stitchGeneration || disposed) return;
            if (shown is null) png = await engine.GetFrameAsync(item.Asset, 0, lifetime.Token);
            var entry = await Task.Run(() => new StitchEntry(name, item.Asset.FullPath,
                Path.Combine(dataDirectory, "cache"), shown, png), lifetime.Token);
            if (generation != stitchGeneration || disposed) { entry.Release(); return; }
            StitchItems.Add(entry);
            SelectedStitchItem = entry;
            RefreshStitch();
            Status = $"Added {name} to the stitch. {StitchCountLabel}.";
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { ReportError(exception); }
        finally
        {
            if (generation == stitchGeneration) pendingStitches--;
            done.SetResult();
        }
    }

    [RelayCommand]
    private void RemoveFromStitch(StitchEntry? entry)
    {
        entry ??= SelectedStitchItem;
        if (entry is null)
            return;
        var at = StitchItems.IndexOf(entry);
        if (at < 0)
            return;
        StitchItems.RemoveAt(at);
        entry.Release();
        SelectedStitchItem = StitchItems.Count == 0 ? null : StitchItems[Math.Min(at, StitchItems.Count - 1)];
        RefreshStitch();
    }

    [RelayCommand]
    private void MoveStitchItem(string? direction)
    {
        if (SelectedStitchItem is not { } entry)
            return;
        var at = StitchItems.IndexOf(entry);
        var to = direction == "back" ? at - 1 : at + 1;
        if (at < 0 || to < 0 || to >= StitchItems.Count)
            return;
        StitchItems.Move(at, to);
        SelectedStitchItem = entry;
        RefreshStitch();
    }

    [RelayCommand]
    private void ClearStitch()
    {
        stitchGeneration++;
        pendingStitches = 0;
        foreach (var entry in StitchItems) entry.Release();
        StitchItems.Clear();
        SelectedStitchItem = null;
        RefreshStitch();
        Status = "Cleared the stitch.";
    }

    [RelayCommand]
    private void ExportStitch() => Guard(() =>
    {
        var plan = StitchPlanNow();
        if (plan.IsEmpty || StitchItems.Count < 2)
            throw new InvalidOperationException("Add at least two pictures before exporting a stitch.");
        var stem = Path.GetFileNameWithoutExtension(StitchItems[0].Name) + $"_stitch_{StitchItems.Count}";
        var extension = StitchAsJpeg ? ".jpg" : ".png";
        var asJpeg = StitchAsJpeg;
        var directory = settings.ExportDirectory;
        var entries = StitchItems.ToArray();
        var background = Backdrop;
        foreach (var entry in entries) entry.Retain();
        void Release() { foreach (var entry in entries) entry.Release(); }
        try
        {
            QueueExport($"Stitch of {entries.Length} pictures", (_, token) =>
                StitchRenderer.ExportAsync(plan, entries, background, asJpeg, directory, stem, extension, token), Release);
        }
        catch { Release(); throw; }
    });
}
