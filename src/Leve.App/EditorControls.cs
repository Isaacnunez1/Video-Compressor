using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Leve.Core;

namespace Leve.App;

/// <summary>The bar under the picture: kept parts in gold, and where the video is. Click or drag to move.</summary>
public sealed class Timeline : FrameworkElement
{
    public double Duration { get; set; } = 1;
    public double Position { get; set; }
    public IReadOnlyList<Part> Parts { get; set; } = [];
    /// <summary>A part that has been started but not ended.</summary>
    public double? Started { get; set; }

    public event Action<double>? Sought;

    protected override Size MeasureOverride(Size available) => new(double.IsInfinity(available.Width) ? 200 : available.Width, 44);

    protected override void OnRender(DrawingContext dc)
    {
        Brush Colour(string key) => (Brush)FindResource(key);
        double At(double seconds) => Math.Clamp(seconds / Duration, 0, 1) * ActualWidth;
        void Block(double from, double to, Brush fill, Pen? edge = null) =>
            dc.DrawRoundedRectangle(fill, edge, new Rect(At(from), 8, Math.Max(At(to) - At(from), 2), 28), 3, 3);

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the whole height takes clicks
        if (Parts.Count == 0 && Started is null) Block(0, Duration, Colour("Gold")); // nothing chosen: all of it is kept
        else
        {
            Block(0, Duration, Colour("PanelRaised"), new Pen(Colour("Hairline"), 1));
            foreach (var part in Parts) Block(part.From, part.To, Colour("Gold"));
            if (Started is { } s) Block(Math.Min(s, Position), Math.Max(s, Position), Colour("HairlineStrong"));
        }
        var x = At(Position);
        dc.DrawRectangle(Colour("Ink"), null, new Rect(x - 2.5, 2, 5, 40));
        dc.DrawRectangle(Colour("TextBright"), null, new Rect(x - 1.25, 2, 2.5, 40));
        dc.DrawEllipse(Colour("TextBright"), null, new Point(x, 4), 4, 4);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        Seek(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) Seek(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    private void Seek(MouseEventArgs e)
    {
        if (ActualWidth > 0) Sought?.Invoke(Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1) * Duration);
    }
}

/// <summary>The frame drawn over the picture while cropping. Drag it to move it, or a corner to change its size.</summary>
public sealed class CropFrame : FrameworkElement
{
    private const double Grip = 16;
    private Point _last;
    private (bool Right, bool Bottom)? _corner;
    private CropBox? _box;

    public CropBox? Box
    {
        get => _box;
        set
        {
            _box = value;
            IsHitTestVisible = value is not null;
            InvalidateVisual();
        }
    }

    /// <summary>Width over height to keep, in fractions of the picture; null for any.</summary>
    public double? Shape { get; set; }

    public event Action? Changed;

    private Rect Area(CropBox b) => new(b.X * ActualWidth, b.Y * ActualHeight, b.Width * ActualWidth, b.Height * ActualHeight);

    protected override void OnRender(DrawingContext dc)
    {
        if (_box is not { } box) return;
        var area = Area(box);
        var dim = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0));
        var gold = (Brush)FindResource("Gold");
        dc.DrawGeometry(dim, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(RenderSize)), new RectangleGeometry(area)));
        dc.DrawRectangle(Brushes.Transparent, new Pen(gold, 1.5), area);
        foreach (var corner in new[] { area.TopLeft, area.TopRight, area.BottomLeft, area.BottomRight })
            dc.DrawEllipse(gold, new Pen((Brush)FindResource("Ink"), 1.5), corner, 6.5, 6.5);
    }

    private (bool Right, bool Bottom)? CornerAt(Point p)
    {
        var area = Area(_box!);
        foreach (var (corner, at) in new[] { ((true, true), area.BottomRight), ((false, true), area.BottomLeft), ((true, false), area.TopRight), ((false, false), area.TopLeft) })
            if ((at - p).Length <= Grip) return corner;
        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_box is null) return;
        _last = e.GetPosition(this);
        _corner = CornerAt(_last);
        if (_corner is not null || Area(_box).Contains(_last)) CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_box is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        var p = e.GetPosition(this);
        if (!IsMouseCaptured)
        {
            Cursor = CornerAt(p) switch { { } c => c.Right == c.Bottom ? Cursors.SizeNWSE : Cursors.SizeNESW, _ => Area(_box).Contains(p) ? Cursors.SizeAll : Cursors.Arrow };
            return;
        }
        Box = _corner is { } corner
            ? _box.Resized(corner.Right, corner.Bottom, p.X / ActualWidth, p.Y / ActualHeight, Shape)
            : _box.MovedBy((p.X - _last.X) / ActualWidth, (p.Y - _last.Y) / ActualHeight);
        _last = p;
        Changed?.Invoke();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
}
