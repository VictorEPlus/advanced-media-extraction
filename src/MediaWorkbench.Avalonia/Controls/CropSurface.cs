using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MediaWorkbench.Core;

namespace MediaWorkbench.Avalonia;

/// <summary>
/// The still picture in the preview. Two ways to mark an area, never both at once:
/// dragging a rectangle for the clipboard (<see cref="IsCropping"/>), and adjusting four edges for the video crop
/// (<see cref="IsEdgeEditing"/>). In edge editing every edge has a grabber to drag, one edge can be selected and nudged with
/// the arrow keys, and the picture is shown turned by <see cref="Rotation"/> so it looks like the export will.
/// The mouse wheel zooms at the pointer and glides there; a different file fades in. Ported from the WPF app.
/// </summary>
public sealed class CropSurface : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<CropSurface, Bitmap?>(nameof(Source));
    /// <summary>The playing video's latest picture. While set it is drawn instead of <see cref="Source"/>, in the same place and zoom.</summary>
    public static readonly StyledProperty<Bitmap?> LiveSourceProperty = AvaloniaProperty.Register<CropSurface, Bitmap?>(nameof(LiveSource));
    /// <summary>Goes up when the live picture's pixels change, so the same bitmap is drawn again.</summary>
    public static readonly StyledProperty<int> LiveRevisionProperty = AvaloniaProperty.Register<CropSurface, int>(nameof(LiveRevision));
    /// <summary>Space kept free at the top, for tools laid over the picture (the video crop tools), so they never cover its top edge.</summary>
    public static readonly StyledProperty<double> TopInsetProperty = AvaloniaProperty.Register<CropSurface, double>(nameof(TopInset));
    public static readonly StyledProperty<object?> ViewKeyProperty = AvaloniaProperty.Register<CropSurface, object?>(nameof(ViewKey));
    public static readonly StyledProperty<PixelCrop?> SelectionProperty = AvaloniaProperty.Register<CropSurface, PixelCrop?>(nameof(Selection), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<bool> IsCroppingProperty = AvaloniaProperty.Register<CropSurface, bool>(nameof(IsCropping));
    public static readonly StyledProperty<PixelCrop?> EdgeSelectionProperty = AvaloniaProperty.Register<CropSurface, PixelCrop?>(nameof(EdgeSelection), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<bool> IsEdgeEditingProperty = AvaloniaProperty.Register<CropSurface, bool>(nameof(IsEdgeEditing));
    public static readonly StyledProperty<int> RotationProperty = AvaloniaProperty.Register<CropSurface, int>(nameof(Rotation));
    public static readonly StyledProperty<CropEdge> SelectedEdgeProperty = AvaloniaProperty.Register<CropSurface, CropEdge>(nameof(SelectedEdge), CropEdge.None, defaultBindingMode: BindingMode.TwoWay);

    public Bitmap? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public Bitmap? LiveSource { get => GetValue(LiveSourceProperty); set => SetValue(LiveSourceProperty, value); }
    public int LiveRevision { get => GetValue(LiveRevisionProperty); set => SetValue(LiveRevisionProperty, value); }
    public double TopInset { get => GetValue(TopInsetProperty); set => SetValue(TopInsetProperty, value); }
    /// <summary>Identifies the file being shown. Zoom and position are kept while it stays the same and reset when it changes.</summary>
    public object? ViewKey { get => GetValue(ViewKeyProperty); set => SetValue(ViewKeyProperty, value); }
    public PixelCrop? Selection { get => GetValue(SelectionProperty); set => SetValue(SelectionProperty, value); }
    public bool IsCropping { get => GetValue(IsCroppingProperty); set => SetValue(IsCroppingProperty, value); }
    /// <summary>The video crop in source pixels (before rotation). Null means the whole frame.</summary>
    public PixelCrop? EdgeSelection { get => GetValue(EdgeSelectionProperty); set => SetValue(EdgeSelectionProperty, value); }
    public bool IsEdgeEditing { get => GetValue(IsEdgeEditingProperty); set => SetValue(IsEdgeEditingProperty, value); }
    /// <summary>Clockwise quarter turns in degrees; only used while edge editing.</summary>
    public int Rotation { get => GetValue(RotationProperty); set => SetValue(RotationProperty, value); }
    /// <summary>The edge, as seen on screen, that the arrow keys move.</summary>
    public CropEdge SelectedEdge { get => GetValue(SelectedEdgeProperty); set => SetValue(SelectedEdgeProperty, value); }

    private double ActualWidth => Bounds.Width;
    private double ActualHeight => Bounds.Height;
    /// <summary>The height the picture may use, below <see cref="TopInset"/>.</summary>
    private double ViewHeight => Math.Max(1, ActualHeight - TopInset);
    /// <summary>What sets the picture's place and size: the still when there is one, so switching to and from the live picture never moves anything.</summary>
    private Bitmap? Geometry => Source ?? LiveSource;

    private const double EdgeReach = 9;
    private const double GrabberLength = 46;
    private const double GrabberThickness = 7;
    private static readonly CropEdge[] EdgeOrder = [CropEdge.Left, CropEdge.Top, CropEdge.Right, CropEdge.Bottom];
    private static readonly Cursor CrossCursor = new(StandardCursorType.Cross);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);
    private static readonly Cursor WestEastCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor NorthSouthCursor = new(StandardCursorType.SizeNorthSouth);
    private readonly IBrush accentBrush = Tokens.Brush("AccentBrush", Color.FromRgb(0x5C, 0xAB, 0xFF));
    private readonly IBrush inkBrush = Tokens.Brush("InkBrush", Color.FromRgb(0xF1, 0xF5, 0xFC));
    private readonly IBrush stageBrush = Tokens.Brush("StageBrush", Color.FromRgb(0x05, 0x0A, 0x16));
    private static readonly IBrush ShadeBrush = new ImmutableSolidColorBrush(Color.FromArgb(150, 3, 8, 20));
    private static readonly IBrush GrabberOutline = new ImmutableSolidColorBrush(Color.FromArgb(200, 5, 4, 10));
    private static readonly IBrush ChipBackground = new ImmutableSolidColorBrush(Color.FromArgb(230, 21, 36, 67));
    private Point? dragStart;
    private CropEdge dragEdge;

    /// <summary>Largest magnification relative to "fit": enough to see single pixels of a 4K frame.</summary>
    public const double MaximumZoom = 32;
    private double zoom = 1;
    // The point of the shown picture (0..1 on each axis) that sits at the centre of the view.
    private Point viewCentre = new(0.5, 0.5);
    private Point? panStart;
    private Point panStartCentre;
    // Wheel zoom still to be applied, a little each frame, so zooming glides; and the new file's fade-in.
    private readonly DispatcherTimer glide;
    private double pendingFactor = 1;
    private Point pendingAnchor;
    private double fade = 1;
    private DateTime fadeStarted;

    static CropSurface()
    {
        AffectsRender<CropSurface>(SourceProperty, LiveSourceProperty, LiveRevisionProperty, TopInsetProperty, SelectionProperty, IsCroppingProperty,
            EdgeSelectionProperty, IsEdgeEditingProperty, RotationProperty, SelectedEdgeProperty);
        FocusableProperty.OverrideDefaultValue<CropSurface>(true);
        ClipToBoundsProperty.OverrideDefaultValue<CropSurface>(true);
    }

    public CropSurface()
    {
        glide = new DispatcherTimer(TimeSpan.FromMilliseconds(1000 / 120.0), DispatcherPriority.Render, (_, _) => GlideStep());
    }

    /// <summary>1 means the whole picture fits the view. Kept when the picture changes, so stepping frames stays on the same spot.</summary>
    public double Zoom => zoom;
    public bool IsZoomed => zoom > 1.0001;

    /// <summary>Raised when <see cref="Zoom"/> changes, so the window can show it.</summary>
    public event EventHandler? ZoomChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            // The next frame of the same video keeps the zoom; a picture of another size cannot mean the same place, so it starts fitted.
            if (change.OldValue is Bitmap before && change.NewValue is Bitmap after && before.PixelSize != after.PixelSize)
                ResetView();
        }
        else if (change.Property == ViewKeyProperty)
        {
            pendingFactor = 1;
            ResetView();
            fade = 0;
            fadeStarted = DateTime.UtcNow;
            glide.Start();
        }
        else if (change.Property == IsEdgeEditingProperty)
            SetCurrentValue(SelectedEdgeProperty, CropEdge.None);
    }

    /// <summary>Size of the picture as it is shown: turned while edge editing.</summary>
    private (int Width, int Height) ShownSize(Bitmap image) =>
        IsEdgeEditing && VideoTransform.NormalizeRotation(Rotation) is 90 or 270 ? (image.PixelSize.Height, image.PixelSize.Width) : (image.PixelSize.Width, image.PixelSize.Height);

    /// <summary>
    /// Where the picture is drawn. At zoom 1 it is centred and fits; zoomed in, it is placed so <see cref="viewCentre"/> is in the
    /// middle, without ever showing empty space on a side the picture could fill.
    /// </summary>
    private (Rect Bounds, double Scale) Fit(Bitmap image)
    {
        var (width, height) = ShownSize(image);
        var scale = Math.Min(ActualWidth / width, ViewHeight / height) * zoom;
        var (shownWidth, shownHeight) = (width * scale, height * scale);
        var left = Place(ActualWidth, shownWidth, viewCentre.X);
        var top = TopInset + Place(ViewHeight, shownHeight, viewCentre.Y);
        return (new Rect(left, top, shownWidth, shownHeight), scale);

        static double Place(double view, double shown, double centre) =>
            shown <= view ? (view - shown) / 2 : Math.Clamp(view / 2 - centre * shown, view - shown, 0);
    }

    /// <summary>Multiplies the zoom by <paramref name="factor"/> keeping the picture point under <paramref name="anchor"/> where it is.</summary>
    public void ZoomAt(Point anchor, double factor)
    {
        if (Geometry is not { } image || ActualWidth <= 0 || ActualHeight <= 0)
            return;
        var (before, _) = Fit(image);
        var target = Math.Clamp(zoom * factor, 1, MaximumZoom);
        if (Math.Abs(target - zoom) < 0.0001)
            return;
        var pointX = (anchor.X - before.X) / before.Width;
        var pointY = (anchor.Y - before.Y) / before.Height;
        zoom = target;
        var (width, height) = ShownSize(image);
        var scale = Math.Min(ActualWidth / width, ViewHeight / height) * zoom;
        // Put the same picture point back under the pointer, then let Fit keep the picture inside the view.
        viewCentre = new Point((ActualWidth / 2 - (anchor.X - pointX * width * scale)) / (width * scale), (ViewHeight / 2 - (anchor.Y - TopInset - pointY * height * scale)) / (height * scale));
        NormalizeView(image);
        OnViewChanged();
    }

    public void ResetView()
    {
        pendingFactor = 1;
        if (!IsZoomed && viewCentre == new Point(0.5, 0.5))
            return;
        zoom = 1;
        viewCentre = new Point(0.5, 0.5);
        OnViewChanged();
    }

    /// <summary>The source-independent picture point (0..1, as shown) under a point of the view; for checks.</summary>
    internal Point PicturePointAt(Point point)
    {
        if (Geometry is not { } image) return default;
        var (bounds, _) = Fit(image);
        return new Point((point.X - bounds.X) / bounds.Width, (point.Y - bounds.Y) / bounds.Height);
    }

    /// <summary>Stores the centre that Fit actually used, so panning away from an edge responds at once instead of first using up the overshoot.</summary>
    private void NormalizeView(Bitmap image)
    {
        var (bounds, _) = Fit(image);
        viewCentre = new Point((ActualWidth / 2 - bounds.X) / bounds.Width, (TopInset + ViewHeight / 2 - bounds.Y) / bounds.Height);
    }

    private void OnViewChanged()
    {
        // Past a few screen pixels per picture pixel, smoothing only blurs what you zoomed in to see.
        RenderOptions.SetBitmapInterpolationMode(this, Geometry is { } image && Fit(image).Scale >= 3 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
        InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>One frame of a gliding zoom: a part of what is left, at the same anchor, so the picture point under the pointer stays put.</summary>
    private void GlideStep()
    {
        var settled = true;
        if (Math.Abs(Math.Log(pendingFactor)) > 0.002)
        {
            var step = Math.Pow(pendingFactor, 0.3);
            ZoomAt(pendingAnchor, step);
            pendingFactor /= step;
            settled = false;
        }
        else if (pendingFactor != 1)
        {
            ZoomAt(pendingAnchor, pendingFactor);
            pendingFactor = 1;
        }
        if (fade < 1)
        {
            fade = Math.Min(1, (DateTime.UtcNow - fadeStarted).TotalMilliseconds / 180);
            InvalidateVisual();
            settled = false;
        }
        if (settled) glide.Stop();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs args)
    {
        base.OnPointerWheelChanged(args);
        // Plain wheel over the picture zooms at the pointer. With Ctrl the event is left alone and steps frames instead.
        if (Geometry is null || (args.KeyModifiers & KeyModifiers.Control) != 0)
            return;
        var factor = Math.Pow(1.2, args.Delta.Y);
        // Keep the zoom inside its limits even while it is still gliding there.
        var reachable = Math.Clamp(zoom * pendingFactor * factor, 1, MaximumZoom) / (zoom * pendingFactor);
        pendingFactor *= reachable;
        pendingAnchor = args.GetPosition(this);
        glide.Start();
        args.Handled = true;
    }

    private void BeginPan(PointerPressedEventArgs args)
    {
        panStart = args.GetPosition(this);
        panStartCentre = viewCentre;
        args.Pointer.Capture(this);
        Cursor = MoveCursor;
        args.Handled = true;
    }

    private void EndPan(IPointer? pointer)
    {
        panStart = null;
        pointer?.Capture(null);
    }

    /// <summary>The video crop in the pixels of the picture as shown (turned), always a real rectangle.</summary>
    private PixelCrop ShownCrop(Bitmap image) =>
        VideoTransform.ToRotated(new VideoTransform(EdgeSelection, Rotation).EffectiveCrop(image.PixelSize.Width, image.PixelSize.Height), image.PixelSize.Width, image.PixelSize.Height, Rotation);

    private Rect ShownCropOnScreen(Bitmap image)
    {
        var (bounds, scale) = Fit(image);
        var crop = ShownCrop(image);
        return new Rect(bounds.X + crop.X * scale, bounds.Y + crop.Y * scale, crop.Width * scale, crop.Height * scale);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(stageBrush, new Rect(Bounds.Size));
        if (Geometry is not { } image || ActualWidth <= 0 || ActualHeight <= 0) return;
        var picture = LiveSource ?? image;
        var (bounds, scale) = Fit(image);
        using var faded = context.PushOpacity(fade);
        if (IsEdgeEditing)
        {
            // Draw the unturned picture around the centre of where it belongs, then turn it.
            var centre = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            var turn = Matrix.CreateTranslation(-centre.X, -centre.Y) * Matrix.CreateRotation(Math.PI * VideoTransform.NormalizeRotation(Rotation) / 180) * Matrix.CreateTranslation(centre.X, centre.Y);
            using (context.PushTransform(turn))
                context.DrawImage(picture, new Rect(picture.Size), new Rect(centre.X - image.PixelSize.Width * scale / 2, centre.Y - image.PixelSize.Height * scale / 2, image.PixelSize.Width * scale, image.PixelSize.Height * scale));
            var selected = ShownCropOnScreen(image);
            context.DrawGeometry(ShadeBrush, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(bounds), new RectangleGeometry(selected)));
            context.DrawRectangle(null, new Pen(accentBrush, 1.5), selected);
            foreach (var edge in EdgeOrder)
                DrawGrabber(context, selected, edge);
            DrawZoomChip(context);
            return;
        }
        context.DrawImage(picture, new Rect(picture.Size), bounds);
        if (Selection is { } crop)
        {
            var selected = new Rect(bounds.X + crop.X * scale, bounds.Y + crop.Y * scale, crop.Width * scale, crop.Height * scale);
            context.DrawGeometry(ShadeBrush, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(bounds), new RectangleGeometry(selected)));
            context.DrawRectangle(null, new Pen(accentBrush, 2), selected);
        }
        DrawZoomChip(context);
        if (panStart is null)
            Cursor = IsCropping ? CrossCursor : IsZoomed ? MoveCursor : ArrowCursor;
    }

    /// <summary>While zoomed in, says by how much and how to get back, in the corner where it covers least.</summary>
    private void DrawZoomChip(DrawingContext context)
    {
        if (!IsZoomed) return;
        var text = new FormattedText($"Zoom {zoom:0.#}×   drag to move, double-click to fit", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Tokens.Display, 11, inkBrush);
        var box = new Rect(10, ActualHeight - 30, text.Width + 16, 20);
        context.DrawRectangle(ChipBackground, null, box, 6, 6);
        context.DrawText(text, new Point(box.X + 8, box.Y + 3));
    }

    private void DrawGrabber(DrawingContext context, Rect selected, CropEdge edge)
    {
        var chosen = edge == SelectedEdge;
        var brush = chosen ? inkBrush : accentBrush;
        var (start, end) = EdgeLine(selected, edge);
        if (chosen)
            context.DrawLine(new Pen(inkBrush, 3), start, end);
        var middle = new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2);
        var vertical = edge is CropEdge.Left or CropEdge.Right;
        var length = Math.Min(GrabberLength, Math.Max(14, (vertical ? selected.Height : selected.Width) - 12));
        var grabber = vertical
            ? new Rect(middle.X - GrabberThickness / 2, middle.Y - length / 2, GrabberThickness, length)
            : new Rect(middle.X - length / 2, middle.Y - GrabberThickness / 2, length, GrabberThickness);
        context.DrawRectangle(brush, new Pen(GrabberOutline, 1), grabber, 3.5, 3.5);
    }

    private static (Point Start, Point End) EdgeLine(Rect selected, CropEdge edge) => edge switch
    {
        CropEdge.Left => (selected.TopLeft, selected.BottomLeft),
        CropEdge.Right => (selected.TopRight, selected.BottomRight),
        CropEdge.Top => (selected.TopLeft, selected.TopRight),
        _ => (selected.BottomLeft, selected.BottomRight)
    };

    /// <summary>The edge under a point: within reach of its line and alongside it. The nearest wins where two meet at a corner.</summary>
    private static CropEdge EdgeAt(Point point, Rect selected)
    {
        var best = CropEdge.None;
        var bestDistance = EdgeReach;
        foreach (var edge in EdgeOrder)
        {
            var vertical = edge is CropEdge.Left or CropEdge.Right;
            var along = vertical ? point.Y >= selected.Top - EdgeReach && point.Y <= selected.Bottom + EdgeReach : point.X >= selected.Left - EdgeReach && point.X <= selected.Right + EdgeReach;
            var distance = edge switch
            {
                CropEdge.Left => Math.Abs(point.X - selected.Left),
                CropEdge.Right => Math.Abs(point.X - selected.Right),
                CropEdge.Top => Math.Abs(point.Y - selected.Top),
                _ => Math.Abs(point.Y - selected.Bottom)
            };
            if (along && distance <= bestDistance)
            {
                best = edge;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>Moves the selected edge by whole source pixels; positive is right or down on screen. Returns false when no edge is selected.</summary>
    public bool Nudge(int delta) => SelectedEdge != CropEdge.None && MoveEdge(SelectedEdge, delta, relative: true);

    /// <summary>Selects the next or previous edge, clockwise from the left.</summary>
    public void CycleEdge(int direction)
    {
        var index = Array.IndexOf(EdgeOrder, SelectedEdge);
        SetCurrentValue(SelectedEdgeProperty, EdgeOrder[index < 0 ? (direction > 0 ? 0 : EdgeOrder.Length - 1) : (index + direction + EdgeOrder.Length) % EdgeOrder.Length]);
    }

    /// <summary>Moves an edge by (relative) or to (absolute) a position in shown pixels, and writes the result back in source pixels.</summary>
    private bool MoveEdge(CropEdge edge, int value, bool relative)
    {
        if (!IsEdgeEditing || Source is not { } image || edge == CropEdge.None)
            return false;
        var (width, height) = ShownSize(image);
        var shown = ShownCrop(image);
        var delta = relative ? value : value - edge switch
        {
            CropEdge.Left => shown.X,
            CropEdge.Right => shown.X + shown.Width,
            CropEdge.Top => shown.Y,
            _ => shown.Y + shown.Height
        };
        var moved = VideoTransform.MoveEdge(shown, edge, delta, width, height);
        if (moved != shown)
            SetCurrentValue(EdgeSelectionProperty, VideoTransform.FromRotated(moved, image.PixelSize.Width, image.PixelSize.Height, Rotation));
        return true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs args)
    {
        base.OnPointerPressed(args);
        var point = args.GetCurrentPoint(this);
        if (point.Properties.IsMiddleButtonPressed)
        {
            if (IsZoomed) BeginPan(args);
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        // Clicking the preview gives it keyboard focus so Left/Right step frames instead of changing the filmstrip file.
        Focus();
        if (Geometry is not { } image) return;
        if (args.ClickCount == 2 && !IsCropping && (!IsEdgeEditing || EdgeAt(args.GetPosition(this), ShownCropOnScreen(image)) == CropEdge.None))
        {
            ResetView();
            args.Handled = true;
            return;
        }
        if (IsEdgeEditing)
        {
            dragEdge = EdgeAt(args.GetPosition(this), ShownCropOnScreen(image));
            SetCurrentValue(SelectedEdgeProperty, dragEdge);
            if (dragEdge != CropEdge.None)
                args.Pointer.Capture(this);
            else if (IsZoomed)
                BeginPan(args);
            args.Handled = true;
            return;
        }
        if (!IsCropping)
        {
            // Nothing to mark: dragging moves a zoomed picture around.
            if (IsZoomed)
                BeginPan(args);
            return;
        }
        dragStart = ToPicturePixels(image, args.GetPosition(this));
        args.Pointer.Capture(this);
        args.Handled = true;
    }

    /// <summary>A point of the view in source pixels (fractions allowed), wherever the picture is zoomed and panned to. Not used while the picture is shown turned.</summary>
    private Point ToPicturePixels(Bitmap image, Point point)
    {
        var (bounds, scale) = Fit(image);
        return new Point((point.X - bounds.X) / scale, (point.Y - bounds.Y) / scale);
    }

    protected override void OnPointerMoved(PointerEventArgs args)
    {
        base.OnPointerMoved(args);
        if (Geometry is not { } source) return;
        var position = args.GetPosition(this);
        var buttons = args.GetCurrentPoint(this).Properties;
        if (panStart is { } from)
        {
            if (!buttons.IsLeftButtonPressed && !buttons.IsMiddleButtonPressed)
            {
                EndPan(args.Pointer);
                return;
            }
            var (bounds, _) = Fit(source);
            viewCentre = new Point(panStartCentre.X - (position.X - from.X) / bounds.Width, panStartCentre.Y - (position.Y - from.Y) / bounds.Height);
            var asked = viewCentre;
            NormalizeView(source);
            // At an edge the picture stops; restart the drag from there so reversing direction responds immediately.
            if (asked != viewCentre) { panStart = position; panStartCentre = viewCentre; }
            InvalidateVisual();
            return;
        }
        if (IsEdgeEditing)
        {
            if (dragEdge != CropEdge.None && buttons.IsLeftButtonPressed)
            {
                var (bounds, scale) = Fit(source);
                var vertical = dragEdge is CropEdge.Left or CropEdge.Right;
                MoveEdge(dragEdge, (int)Math.Round((vertical ? position.X - bounds.X : position.Y - bounds.Y) / scale), relative: false);
            }
            Cursor = (dragEdge != CropEdge.None ? dragEdge : EdgeAt(position, ShownCropOnScreen(source))) switch
            {
                CropEdge.Left or CropEdge.Right => WestEastCursor,
                CropEdge.Top or CropEdge.Bottom => NorthSouthCursor,
                _ => IsZoomed ? MoveCursor : ArrowCursor
            };
            return;
        }
        if (dragStart is not { } start || !buttons.IsLeftButtonPressed) return;
        var end = ToPicturePixels(source, position);
        var left = (int)Math.Floor(Math.Clamp(Math.Min(start.X, end.X), 0, source.PixelSize.Width));
        var top = (int)Math.Floor(Math.Clamp(Math.Min(start.Y, end.Y), 0, source.PixelSize.Height));
        var right = (int)Math.Ceiling(Math.Clamp(Math.Max(start.X, end.X), 0, source.PixelSize.Width));
        var bottom = (int)Math.Ceiling(Math.Clamp(Math.Max(start.Y, end.Y), 0, source.PixelSize.Height));
        SetCurrentValue(SelectionProperty, right > left && bottom > top ? new PixelCrop(left, top, right - left, bottom - top) : null);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs args)
    {
        base.OnPointerReleased(args);
        dragStart = null;
        dragEdge = CropEdge.None;
        EndPan(args.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs args)
    {
        base.OnPointerCaptureLost(args);
        dragStart = null;
        dragEdge = CropEdge.None;
        panStart = null;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs args)
    {
        base.OnSizeChanged(args);
        if (Geometry is { } image && IsZoomed)
            NormalizeView(image);
    }
}
