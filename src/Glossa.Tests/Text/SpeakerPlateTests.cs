using Glossa.Core.Ocr;
using Glossa.Core.Text;

namespace Glossa.Tests.Text;

/// <summary>
/// A speaker's name plate over a dialogue box is not part of the line (2026-10-11, corpus D:\GlossaData\test\corpus:
/// 28 of 98 frames with a speaker had the name glued to the context, and the card took it for an address - "Dunstan, ты
/// легко найдёшь..."). Boxes are the recognizer's own on those frames.
/// </summary>
public class SpeakerPlateTests
{
    /// <summary>A line at its real box; words (Latin) or characters (CJK) spread evenly across it.</summary>
    private static OcrLine Line(string text, double left, double top, double width, double height)
    {
        var parts = Scripts.ContainsCjk(text) ? text.Select(c => c.ToString()).ToArray() : text.Split(' ');
        var total = parts.Sum(p => p.Length) + (Scripts.ContainsCjk(text) ? 0 : parts.Length - 1);
        var pitch = width / Math.Max(1, total);
        var words = new List<OcrWord>();
        var x = left;
        foreach (var p in parts)
        {
            words.Add(new OcrWord(p, new PixelRect(x, top, x + p.Length * pitch, top + height), 0.99f));
            x += (p.Length + (Scripts.ContainsCjk(text) ? 0 : 1)) * pitch;
        }
        return new OcrLine(text, new PixelRect(left, top, left + width, top + height), words, 0.99f);
    }

    private static OcrPage Page(params OcrLine[] lines) => new(lines, new PixelRect(0, 0, 1920, 1080), TimeSpan.Zero);

    // en_dq11_01.jpg (Dragon Quest XI S): the plate sits right above the box, 3 px off, in the same font.
    private static readonly OcrLine Dunstan = Line("Dunstan", 285, 536, 92, 31);
    private static readonly OcrLine DqFirst = Line("You'll find Heliodor easily enough just head north out of the village", 266, 570, 715, 43);
    private static readonly OcrLine DqSecond = Line("and follow your nose.", 267, 607, 232, 35);

    [Fact]
    public void The_card_context_leaves_the_name_plate_out()
    {
        var hit = new HitTester().Hit(Page(Dunstan, DqFirst, DqSecond), 340, 624);

        Assert.NotNull(hit);
        Assert.Equal("follow", hit!.Word);
        Assert.Equal("You'll find Heliodor easily enough just head north out of the village and follow your nose.", hit.Context);
    }

    [Fact]
    public void Translating_the_screen_gives_the_plate_a_block_of_its_own_and_the_dialogue_is_the_line()
    {
        var blocks = TextBlocks.Of(Page(Dunstan, DqFirst, DqSecond));

        Assert.Equal(["Dunstan", "You'll find Heliodor easily enough just head north out of the village and follow your nose."],
            blocks.Select(b => b.Text));
        Assert.StartsWith("You'll find", TextBlocks.Dialogue(blocks)!.Text);
    }

    [Fact]
    public void A_lookup_on_the_name_itself_is_about_the_name()
    {
        var hit = new HitTester().Hit(Page(Dunstan, DqFirst, DqSecond), 320, 550);

        Assert.Equal("Dunstan", hit!.Word);
        Assert.Equal("Dunstan", hit.Context);
    }

    [Fact]
    public void A_japanese_plate_over_a_quoted_line_stays_out()
    {
        // ja_rootdouble_01.jpg (Root Double): 恵那 over 「...」, the plate 7% as wide as the line.
        var name = Line("恵那", 116, 526, 81, 45);
        var line = Line("「放射線はどんどん強くなる！電話も無線通信も使えない」", 81, 593, 1101, 47);

        Assert.Equal("「放射線はどんどん強くなる！電話も無線通信も使えない」", TextBlocks.At(Page(name, line), 600, 615)!.Text);
    }

    [Fact]
    public void A_chinese_plate_that_overlaps_the_box_stays_out()
    {
        // zh_heluo_02.jpg (Heluo Swordsman): 武師 sits on the box's edge, 9 px into the line below.
        var name = Line("武師", 582, 843, 68, 42);
        var line = Line("小夥子，這青樓裡這麼多姑娘，你偏找上我來搭話", 608, 876, 875, 40);

        Assert.Equal("小夥子，這青樓裡這麼多姑娘，你偏找上我來搭話", TextBlocks.At(Page(name, line), 900, 895)!.Text);
    }

    [Theory]
    [InlineData("Hey!")]   // a short first line that ends a sentence is speech
    [InlineData("and so")] // a lowercase one carries a sentence on
    public void A_short_first_line_that_is_speech_stays_in_the_line(string first)
    {
        var top = Line(first, 100, 100, first.Length * 15, 40);
        var below = Line("You came back after all those years away from here", 100, 145, 700, 40);

        Assert.Equal($"{first} You came back after all those years away from here", TextBlocks.At(Page(top, below), 400, 165)!.Text);
    }

    [Fact]
    public void A_short_first_line_of_japanese_speech_in_a_centred_box_stays_in_the_line()
    {
        // ja_juusanki_01.jpg (13 Sentinels): no punctuation and 48% as wide as the line under it, but 7 characters of
        // speech ("while wrecking buildings") - longer than any name plate.
        var first = Line("建物を壊しつつ", 660, 861, 280, 59);
        var second = Line("現在も香住町方面に北進中です", 670, 909, 586, 62);

        Assert.Equal("建物を壊しつつ現在も香住町方面に北進中です", TextBlocks.At(Page(first, second), 960, 940)!.Text);
    }

    [Fact]
    public void A_short_line_inside_a_paragraph_does_not_cut_it()
    {
        var first = Line("I will take the night train and go all the way to", 100, 100, 700, 40);
        var middle = Line("Tokyo", 100, 145, 75, 40);
        var last = Line("and meet him there before the sun comes up again", 100, 190, 690, 40);

        Assert.Equal("I will take the night train and go all the way to Tokyo and meet him there before the sun comes up again",
            TextBlocks.At(Page(first, middle, last), 400, 210)!.Text);
    }
}
