using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glossa.App.Theme;
using Glossa.Core.Library;
using Glossa.Core.Ocr;

namespace Glossa.App.Views;

/// <summary>A saved game frame ready to draw: the picture, perhaps decoded smaller, and its size in the file (a word's place is in those pixels).</summary>
public sealed record GameFrame(BitmapSource Image, int Width, int Height);

/// <summary>
/// A saved frame with rounded corners, 16:9 at the width it is given or filling its place (<see cref="Fill"/>): the whole
/// frame, and closer to the word when it could not be read that way (<see cref="FrameView"/>); the word may be ringed
/// (<see cref="GameRing"/>).
/// </summary>
public sealed class GameShot : FrameworkElement
{
    /// <summary>What shows before the frame is read and when there is none.</summary>
    public static readonly DependencyProperty BlankProperty = DependencyProperty.Register(nameof(Blank), typeof(Brush), typeof(GameShot),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Pen Edge = Line(GameRing.Edge, 6), Ink = Line(GameRing.Ink, 3);

    private GameFrame? _frame;
    private PixelRect? _box;
    private double _line;
    private bool _ring;

    public GameShot() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    public Brush? Blank { get => (Brush?)GetValue(BlankProperty); set => SetValue(BlankProperty, value); }
    public double Zoom { get; init; } = 1;
    public double Radius { get; init; } = 8;

    /// <summary>A small picture of the scene: it does not come closer for the word to be read.</summary>
    public bool Thumbnail { get; init; }

    /// <summary>Takes the whole place it is given instead of 16:9.</summary>
    public bool Fill { get; init; }

    /// <summary>Points along the bottom edge that chips lie over: the word is kept above them.</summary>
    public double Below { get; init; }

    /// <param name="box">The word (or the line) in the file's pixels: kept in view, ringed when <paramref name="ring"/>.</param>
    /// <param name="text">What stands in the box: several lines in one box are told by it.</param>
    public void Show(GameFrame? frame, PixelRect? box, bool ring, string? text = null)
    {
        (_frame, _box, _ring) = (frame, box, ring);
        _line = box is { } b ? FrameView.LineOf(b, text) : 0;
        InvalidateVisual();
    }

    /// <summary>Where the word or the line stands in this element, null without a frame.</summary>
    public Rect? BoxPlace() => _frame is { } f && _box is { } b && Place(f).Of(b) is var on ? new Rect(on.Left, on.Top, on.Width, on.Height) : null;

    private FrameView.Place Place(GameFrame f) => FrameView.Fit(RenderSize.Width, RenderSize.Height, f.Width, f.Height, _box, _line, Zoom, Below,
        Thumbnail ? 0 : FrameView.Readable);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        if (Fill) return new Size(width, double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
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
