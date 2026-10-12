using Glossa.Core.Ocr;

namespace Glossa.Tests.Ocr;

/// <summary>
/// A long line cut at the side of the lookup window is read again in the window moved over it (2026-10-12: the cursor on
/// the first words of a 1400 px line lost its end, and 任せられるのは came out 任せられ, turning the meaning round).
/// </summary>
public class SidewaysRegionTests
{
    private static readonly PixelRect Frame = new(0, 0, 1920, 1080);

    private static OcrLine Row(string text, double left, double top, double right, double bottom) =>
        new(text, new PixelRect(left, top, right, bottom), [new OcrWord(text, new PixelRect(left, top, right, bottom), 0.95f)], 0.95f);

    private static OcrPage Page(PixelRect region, params OcrLine[] lines) => new(lines, region, TimeSpan.Zero);

    /// <summary>The first window as the capture cuts it to the frame.</summary>
    private static PixelRect Read(double x, double y, PixelRect frame)
    {
        var r = LookupRegion.Around(x, y);
        return new PixelRect(Math.Max(r.Left, frame.Left), Math.Max(r.Top, frame.Top), Math.Min(r.Right, frame.Right), Math.Min(r.Bottom, frame.Bottom));
    }

    [Fact]
    public void A_line_cut_at_the_right_side_moves_the_window_over_its_whole_paragraph()
    {
        // ja_p4g_01: name plate, two lines; the cursor on ちゃんと at x 330, the window ends at 1230, the line at 1309.
        var roi = Read(330, 936, Frame);
        var page = Page(roi,
            Row("マリー", 95, 743, 265, 811),
            Row("ななな、何でまた落ちてっ…!？", 113, 832, 930, 903),
            Row("私、ちゃんと隠し…てか読むな！よ・む・な", 113, 899, roi.Right, 972));

        var side = LookupRegion.Sideways(page, roi, Frame, 330, 936);

        Assert.NotNull(side);
        Assert.Equal(1800, side!.Value.Width);
        Assert.Equal(95 - 24, side.Value.Left);
        Assert.True(side.Value.Right > 1309);
        Assert.Equal((roi.Top, roi.Bottom), (side.Value.Top, side.Value.Bottom));
    }

    [Fact]
    public void A_line_ending_a_glyph_short_of_the_side_is_cut_too()
    {
        // The window cut 祖 in half at 1200; the recognizer dropped it and the box ended at 1191.
        var frame = new PixelRect(0, 0, 1518, 119);
        var roi = Read(300, 22, frame); // 0..1200
        var page = Page(roi, Row("【ウルミ】「私は…….私の身体がどうなろうと、ここから脱出し、", 51, 0, 1191, 44));

        Assert.NotNull(LookupRegion.Sideways(page, roi, frame, 300, 22));
    }

    [Fact]
    public void A_line_cut_at_the_left_side_moves_the_window_left()
    {
        var roi = Read(1700, 500, Frame); // 800..1920
        var page = Page(roi, Row("a long line that started well before the window", roi.Left, 480, 1850, 520));

        var side = LookupRegion.Sideways(page, roi, Frame, 1700, 500);

        Assert.NotNull(side);
        Assert.Equal(1850 + 24 - 1800, side!.Value.Left);
    }

    [Fact]
    public void No_second_read_when_nothing_is_cut_the_screen_ends_or_the_line_is_longer_than_a_window()
    {
        var roi = Read(330, 936, Frame);
        Assert.Null(LookupRegion.Sideways(Page(roi, Row("short", 113, 899, 1100, 972)), roi, Frame, 330, 936));

        // The window already reaches the frame's right edge: there is no more screen to read.
        var right = Read(1500, 500, Frame);
        Assert.Null(LookupRegion.Sideways(Page(right, Row("to the edge", 1000, 480, right.Right, 520)), right, Frame, 1500, 500));

        // Cut at both sides of a window inside a wide screen: longer than any window, nothing to gain.
        var wide = new PixelRect(0, 0, 3440, 1440);
        var middle = Read(1700, 700, wide);
        Assert.Null(LookupRegion.Sideways(Page(middle, Row("very long", middle.Left, 680, middle.Right, 720)), middle, wide, 1700, 700));
    }

    [Fact]
    public void A_cut_line_far_from_the_cursor_costs_no_second_read()
    {
        // A menu bar low in the window touching its side, the cursor on a short line well above it.
        var roi = Read(330, 700, Frame); // 0..1230 x 440..920
        var page = Page(roi, Row("short line", 113, 680, 900, 720), Row("Load Save Config Skip Auto", 100, 880, roi.Right, 915));

        Assert.Null(LookupRegion.Sideways(page, roi, Frame, 330, 700));
    }

    [Fact]
    public void The_cursor_stays_inside_the_moved_window()
    {
        // The cursor a little left of the paragraph's first letter.
        var roi = Read(200, 500, Frame);
        var page = Page(roi, Row("cut", 150, 480, roi.Right, 520));

        var side = LookupRegion.Sideways(page, roi, Frame, 140, 500);

        Assert.True(side!.Value.Left <= 140 && side.Value.Right >= 140);
    }

    [Fact]
    public void Merged_page_keeps_the_whole_line_drops_its_cut_copy_and_keeps_what_lies_beyond()
    {
        // ja_mienaihari_01 at 1600x900: the cursor on 身内 (375), the window ends at 1275, the line at 1371.
        var frame = new PixelRect(0, 0, 1600, 900);
        var firstRoi = Read(375, 752, frame);
        var cut = Row("わしにはな、身内がおらんのじゃ。譜代もおらん、一族もおらん。信じて背中を任せられ", 187, 733, firstRoi.Right, 772);
        var first = Page(firstRoi, Row("藤吉郎", 185, 681, 288, 723), cut, Row("おみゃあだけよ", 188, 775, 383, 810), Row("far left", 0, 600, 40, 630));

        var side = LookupRegion.Sideways(first, firstRoi, frame, 375, 752)!.Value;
        var whole = Row("わしにはな、身内がおらんのじゃ。譜代もおらん、一族もおらん。信じて背中を任せられるのは、", 187, 733, 1371, 772);
        var moved = Page(side, Row("藤吉郎", 185, 681, 288, 723), whole, Row("おみゃあだけよ", 188, 775, 383, 810));
        var merged = LookupRegion.MergeRows(first, moved);

        Assert.Contains(merged.Lines, l => l.Text.EndsWith("任せられるのは、", StringComparison.Ordinal));
        Assert.DoesNotContain(merged.Lines, l => l.Text.EndsWith("任せられ", StringComparison.Ordinal));
        Assert.Contains(merged.Lines, l => l.Text == "far left");
        Assert.Equal(4, merged.Lines.Count);
    }
}
