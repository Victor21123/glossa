using Glossa.Core.Ocr;

namespace Glossa.Core.Library;

/// <summary>
/// How a saved frame lies in the place it is shown in («Главная», «Словарь», «Цитаты», «Учёба»): the whole width of the
/// screen while the word can be read that way, closer to the word when it cannot (the user, 2026-12-31: a 2560 px frame
/// of small text left the word ringed and unreadable). Large game text keeps its whole scene.
/// </summary>
public static class FrameView
{
    /// <summary>
    /// The least height of a line's box on screen, in points. A recognized box is ~1.4 of the letters' size, so this is text of
    /// ~16 points, a little over the interface's own.
    /// </summary>
    public const double Readable = 22;

    /// <summary>The most points a pixel of the frame may take: closer than this the picture is only a blur.</summary>
    public const double Closest = 1.6;

    /// <summary>Kept free around the box when the frame comes closer: a long line is never cut for its size.</summary>
    private const double Margin = 24;

    /// <summary>Where the frame lies: points for a pixel, and the place of its top left corner.</summary>
    public readonly record struct Place(double Scale, double Left, double Top)
    {
        /// <summary>The box in points of the place.</summary>
        public PixelRect Of(PixelRect box) => new(Left + box.Left * Scale, Top + box.Top * Scale, Left + box.Right * Scale, Top + box.Bottom * Scale);
    }

    /// <summary>
    /// The frame covers the place; the box sits in the middle of what <paramref name="below"/> (chips along the bottom edge)
    /// leaves in view, as far as the frame's edges allow.
    /// </summary>
    /// <param name="width">The place, in points.</param>
    /// <param name="height">The place, in points.</param>
    /// <param name="frameWidth">The frame, in the pixels of its file.</param>
    /// <param name="frameHeight">The frame, in the pixels of its file.</param>
    /// <param name="box">The word or the quote in those pixels.</param>
    /// <param name="line">The height of one line of the box (<see cref="LineOf"/>); 0 - the box is one line.</param>
    /// <param name="zoom">How much closer than the whole frame it is anyway.</param>
    /// <param name="below">Points along the bottom edge that something lies over.</param>
    /// <param name="readable">The height the line should have, 0 - the frame does not come closer for it (a thumbnail).</param>
    public static Place Fit(double width, double height, double frameWidth, double frameHeight, PixelRect? box, double line = 0,
        double zoom = 1, double below = 0, double readable = Readable)
    {
        var cover = Math.Max(width / frameWidth, height / frameHeight);
        var scale = cover * zoom;
        if (box is { Width: > 0, Height: > 0 } b && readable > 0)
        {
            var fits = Math.Min((width - 2 * Margin) / b.Width, (height - below - 2 * Margin) / b.Height);
            scale = Math.Max(scale, Math.Min(Math.Min(readable / (line > 0 ? line : b.Height), fits), Closest));
        }
        var (x, y) = box is { } c ? (c.CenterX, c.CenterY) : (frameWidth / 2, frameHeight / 2);
        return new Place(scale,
            Math.Clamp(width / 2 - x * scale, Math.Min(0, width - frameWidth * scale), 0),
            Math.Clamp((height - below) / 2 - y * scale, Math.Min(0, height - frameHeight * scale), 0));
    }

    /// <summary>
    /// The height of one line in a box: of a word the box itself, or its width when the word is written downwards; of a quote
    /// of several lines what its letters leave room for (a letter is about half as wide as a hieroglyph).
    /// </summary>
    public static double LineOf(PixelRect box, string? text)
    {
        if (box.Width <= 0 || box.Height <= 0) return 0;
        var letters = text?.Trim() ?? "";
        if (letters.Length == 0) return box.Height;
        // The width of the text set in one line, in heights of its line: 1 for a hieroglyph, about 0.4 for a letter of an alphabet.
        var length = letters.Sum(c => c >= '\u2E80' ? 0.75 : 0.38);
        // n lines of height l hold the text: l * length = box.Width * n, l * n = box.Height.
        var line = Math.Sqrt(box.Width * box.Height / length);
        // One line, or one column: the box says it better than the count of letters.
        if (line > box.Height * 0.67) return box.Height;
        return line > box.Width * 0.67 ? box.Width : line;
    }
}
