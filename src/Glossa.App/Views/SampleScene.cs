using System.Windows;
using System.Windows.Media;

namespace Glossa.App.Views;

/// <summary>
/// A game-like scene - a harbour at night, in flat colours, and a dialogue box - drawn in WPF, no one else's art: the README snapshots' shot
/// and the first-run wizard's trial (P5, 2026-10-04), where the user hovers a word and presses the lookup key. Vector,
/// in 1920x1080 units: sharp at any size; the dialogue box holds up to three lines.
/// </summary>
public static class SampleScene
{
    public const double Width = 1920, Height = 1080;
    private const double TextSize = 40, Left = 250, Top = 850, Step = 62;

    /// <summary>The part of the scene the wizard's trial shows: the dialogue box with a margin, the land and the moon above.</summary>
    public static readonly Rect TrialView = new(170, 290, 1580, 790);

    /// <summary>The trial's line for a game language, and the word in it to try.</summary>
    public static (string Line, string Word) Trial(string language) => language switch
    {
        "ja" => ("その申し出、考え直したほうがいいぞ。", "考え直"),
        "zh" => ("你最好重新考虑一下这个提议。", "考虑"),
        _ => ("I'd reconsider the offer if I were you.", "reconsider"),
    };

    // Georgia for the Latin lines; the Japanese and Chinese ones fall back to the Windows fonts of their scripts.
    private static readonly Typeface Face = new(new FontFamily("Georgia, Yu Gothic UI, Microsoft YaHei UI"), FontStyles.Normal,
        FontWeights.Normal, FontStretches.Normal);

    private static readonly Brush Ink = Frozen(new SolidColorBrush(Color.FromRgb(0xf3, 0xec, 0xdc)));

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    private static FormattedText Text(string s, double em, Brush brush) =>
        new(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, em, brush, 1.0);

    private static Brush Fill(byte a, byte r, byte g, byte b) => Frozen(new SolidColorBrush(Color.FromArgb(a, r, g, b)));

    /// <summary>The scene with these lines in its dialogue box (the first three).</summary>
    public static DrawingGroup Draw(IReadOnlyList<string> lines, string speaker = "Old Captain")
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Fill(0xff, 0x26, 0x38, 0x41), null, new Rect(0, 0, Width, Height));
            var moon = Fill(0xff, 0xe6, 0xdc, 0xc2);
            dc.DrawEllipse(moon, null, new Point(1400, 420), 70, 70);
            dc.DrawRectangle(Fill(0xff, 0x35, 0x4d, 0x57), null, new Rect(0, 600, Width, Height - 600)); // the sea
            foreach (var (y, half) in new[] { (624.0, 64.0), (646, 40), (668, 52), (692, 24) })
                dc.DrawRectangle(moon, null, new Rect(1400 - half, y, half * 2, 5));
            var far = Fill(0xff, 0x1d, 0x2c, 0x34);
            dc.DrawGeometry(far, null, Geometry.Parse("M0,600 L0,540 L190,505 L330,520 L470,575 L640,600 Z"));
            dc.DrawGeometry(far, null, Geometry.Parse("M286,520 L294,392 L334,392 L342,520 Z M288,392 L314,360 L340,392 Z")); // the lighthouse
            dc.DrawRectangle(Fill(0xff, 0xe8, 0xb8, 0x64), null, new Rect(302, 400, 24, 20));
            var near = Fill(0xff, 0x14, 0x1e, 0x24);
            dc.DrawGeometry(near, null, Geometry.Parse("M900,652 H1080 L1056,684 H924 Z M984,652 V516 H990 V652 Z M998,528 L1064,636 H998 Z")); // a boat
            dc.DrawGeometry(near, null, Geometry.Parse("M0,742 L240,712 L700,730 L1180,748 L1560,716 L1920,728 L1920,1080 L0,1080 Z"));

            var frame = new Pen(Fill(0xcc, 0xe8, 0xdc, 0xc0), 3);
            dc.DrawRoundedRectangle(Fill(0xf2, 0x0e, 0x15, 0x19), frame, new Rect(200, 790, 1520, 250), 12, 12);
            dc.DrawRoundedRectangle(Fill(0xff, 0x1c, 0x28, 0x2f), frame, new Rect(240, 752, 270, 60), 12, 12);
            dc.DrawText(Text(speaker, 30, Fill(0xff, 0xf2, 0xc5, 0x86)), new Point(268, 763));
            for (var i = 0; i < Math.Min(3, lines.Count); i++)
                dc.DrawText(Text(lines[i], TextSize, Ink), new Point(Left, Top + i * Step));
        }
        drawing.Freeze();
        return drawing;
    }

    /// <summary>Where a word of a line stands on the scene (1920x1080 units), from the same layout that drew it.</summary>
    public static Rect WordBox(IReadOnlyList<string> lines, int line, string word)
    {
        var at = lines[line].IndexOf(word, StringComparison.Ordinal);
        var x = Left + Text(lines[line][..at], TextSize, Ink).WidthIncludingTrailingWhitespace;
        var text = Text(word, TextSize, Ink);
        var y = Top + line * Step;
        return new Rect(x, y + 6, text.Width, text.Height - 12);
    }
}
