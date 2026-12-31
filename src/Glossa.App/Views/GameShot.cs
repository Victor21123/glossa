using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glossa.App.Theme;
using Glossa.Core.Ocr;

namespace Glossa.App.Views;

/// <summary>A saved game frame ready to draw: the picture, perhaps decoded smaller, and its size in the file (a word's place is in those pixels).</summary>
public sealed record GameFrame(BitmapSource Image, int Width, int Height);

/// <summary>
/// A saved frame on «Главная», 16:9 at the width it is given, with rounded corners: the whole frame, or closer to the word
/// (<see cref="Zoom"/>); the word may be ringed as on every other frame (<see cref="GameRing"/>).
/// </summary>
public sealed class GameShot : FrameworkElement
{
    /// <summary>What shows before the frame is read and when there is none.</summary>
    public static readonly DependencyProperty BlankProperty = DependencyProperty.Register(nameof(Blank), typeof(Brush), typeof(GameShot),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Pen Edge = Line(GameRing.Edge, 6), Ink = Line(GameRing.Ink, 3);

    private GameFrame? _frame;
    private PixelRect? _box;
    private bool _ring;

    public GameShot() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    public Brush? Blank { get => (Brush?)GetValue(BlankProperty); set => SetValue(BlankProperty, value); }
    public double Zoom { get; init; } = 1;
    public double Radius { get; init; } = 8;

    /// <param name="box">The word (or the line) in the file's pixels: kept in view, ringed when <paramref name="ring"/>.</param>
    public void Show(GameFrame? frame, PixelRect? box, bool ring)
    {
        (_frame, _box, _ring) = (frame, box, ring);
        InvalidateVisual();
    }

    /// <summary>Where the word or the line stands in this element, null without a frame.</summary>
    public Rect? BoxPlace() => _frame is { } f && _box is { } b && Place(f) is var (scale, left, top)
        ? new Rect(left + b.Left * scale, top + b.Top * scale, b.Width * scale, b.Height * scale) : null;

    /// <summary>The frame covers the element; what does not fit is cut away from the word.</summary>
    private (double Scale, double Left, double Top) Place(GameFrame f)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        var scale = Math.Max(w / f.Width, h / f.Height) * Zoom;
        var (x, y) = _box is { } b ? (b.CenterX, b.CenterY) : (f.Width / 2.0, f.Height / 2.0);
        return (scale, Math.Clamp(w / 2 - x * scale, Math.Min(0, w - f.Width * scale), 0),
            Math.Clamp(h / 2 - y * scale, Math.Min(0, h - f.Height * scale), 0));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        return new Size(width, Math.Round(width * 9 / 16));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var all = new Rect(RenderSize);
        if (_frame is not { } f || all.Width <= 0)
        {
            dc.DrawRoundedRectangle(Blank, null, all, Radius, Radius);
            return;
        }
        var (scale, left, top) = Place(f);
        dc.PushClip(new RectangleGeometry(all, Radius, Radius));
        dc.DrawImage(f.Image, new Rect(left, top, f.Width * scale, f.Height * scale));
        if (_ring && BoxPlace() is { } word)
        {
            var room = Math.Clamp(word.Height / 6, 2, 5); // a small frame has small gaps between the words
            word.Inflate(room, room * 0.6);
            dc.DrawRoundedRectangle(null, Edge, word, 5, 5);
            dc.DrawRoundedRectangle(null, Ink, word, 5, 5);
        }
        dc.Pop();
    }

    private static Pen Line(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
