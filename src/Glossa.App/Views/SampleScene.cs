using System.Windows;
using System.Windows.Media;

namespace Glossa.App.Views;

/// <summary>
/// A game-like scene - a field at dusk and a dialogue box - drawn in WPF, no one else's art: the README snapshots' shot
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
            var sky = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(0x1b, 0x24, 0x3f), 0), new(Color.FromRgb(0x5a, 0x3f, 0x6b), 0.42),
                new(Color.FromRgb(0xdc, 0x86, 0x5c), 0.68), new(Color.FromRgb(0xf2, 0xc5, 0x86), 0.8),
            }, 90);
            dc.DrawRectangle(sky, null, new Rect(0, 0, Width, Height));
            dc.DrawEllipse(Fill(0xe6, 0xff, 0xe2, 0xaa), null, new Point(1380, 560), 88, 88);
            dc.DrawGeometry(Fill(0xff, 0x4a, 0x3a, 0x5c), null, Geometry.Parse(
                "M0,640 L180,520 L330,600 L520,450 L700,590 L880,500 L1080,610 L1300,470 L1500,580 L1700,500 L1920,590 L1920,1080 L0,1080 Z"));
            dc.DrawGeometry(Fill(0xff, 0x2c, 0x2a, 0x3e), null, Geometry.Parse(
                "M0,760 C300,690 520,720 760,700 C1000,680 1260,740 1500,700 C1680,672 1820,700 1920,690 L1920,1080 L0,1080 Z"));
            dc.DrawGeometry(Fill(0xff, 0x1f, 0x1d, 0x2c), null, Geometry.Parse(
                "M1560,700 L1560,560 L1545,560 L1575,505 L1605,560 L1590,560 L1590,700 Z"));

            var frame = new Pen(Fill(0xcc, 0xe8, 0xdc, 0xc0), 3);
            dc.DrawRoundedRectangle(Fill(0xe6, 0x0f, 0x13, 0x1f), frame, new Rect(200, 790, 1520, 250), 18, 18);
            dc.DrawRoundedRectangle(Fill(0xff, 0x2a, 0x22, 0x33), frame, new Rect(240, 752, 270, 60), 12, 12);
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
