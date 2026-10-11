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

    [Fact]
    public void A_plate_over_a_short_address_is_judged_by_the_whole_box()
    {
        // ja_octopathzero_01.jpg (Octopath Traveler 0): スティア is 64% of the address ユーシアさん under it, 33% of the box.
        var name = Line("スティア", 834, 204, 124, 38);
        var address = Line("ユーシアさん", 817, 255, 195, 42);
        var speech = Line("ザ・麺作ってくれるかな？", 817, 298, 381, 45);
        var page = Page(name, address, speech);

        Assert.Equal("ユーシアさんザ・麺作ってくれるかな？", TextBlocks.At(page, 900, 320)!.Text);
        Assert.Equal(["スティア", "ユーシアさんザ・麺作ってくれるかな？"], TextBlocks.Of(page).Select(b => b.Text));
    }

    [Fact]
    public void A_plate_that_ends_with_a_colon_may_be_a_longer_name()
    {
        // zh_michangsheng_01.jpg (觅长生): "Ningzhou wandering cultivator Wei Zhufeng:" - 7 characters and a colon, a name.
        var name = Line("宁州散修未逐风：", 589, 880, 254, 42);
        var line = Line("(魏老，你有听说过这个什么仙师集会么？）", 604, 939, 605, 36);

        Assert.Equal("(魏老，你有听说过这个什么仙师集会么？）", TextBlocks.At(Page(name, line), 900, 955)!.Text);
    }

    [Theory]
    [InlineData("Jill: How the hell would I know", "know", "How the hell would I know")]
    [InlineData("【Takeru】What are you doing here?", "doing", "What are you doing here?")]
    [InlineData("Narrator - The door creaks open.", "door", "The door creaks open.")]
    public void A_speaker_printed_at_the_start_of_the_line_is_left_out_of_the_card(string text, string word, string context)
    {
        // en_va11_01, en_muvluv_01, en_dos2_01: the name is in the text itself, before the speech.
        var line = Line(text, 100, 100, text.Length * 14, 40);
        var at = text.IndexOf(word, StringComparison.Ordinal);

        var hit = new HitTester().Hit(Page(line), 100 + (at + 1) * 14, 120)!;

        Assert.Equal(word, hit.Word);
        Assert.Equal(context, hit.Context);
        Assert.Equal(context.IndexOf(word, StringComparison.Ordinal), hit.ContextOffset);
    }

    [Fact]
    public void A_japanese_speaker_before_the_quote_is_left_out_of_the_card()
    {
        // ja_flowers_01: ダリア「...」 - the name printed right before the opening quote.
        var line = Line("ダリア「今考崎さんはお休み？」", 100, 100, 15 * 40, 40);

        var hit = new HitTester().Hit(Page(line), 100 + 5.5 * 40, 120)!; // 考

        Assert.Equal("「今考崎さんはお休み？」", hit.Context);
    }

    [Theory]
    [InlineData("【Takeru][Just follow me, alright?」", "[Just follow me, alright?」")]  // en_muvluv_01: 】 and 「 read as ] and [
    [InlineData("マインド・フレイヤー：隷属者よ。", "隷属者よ。")]                            // ja_bg3_01: a long name before a colon
    [InlineData("【宇宙迷子モード】観察力に優れ、おすすめ", "【宇宙迷子モード】観察力に優れ、おすすめ")] // a mode in brackets, not a speaker
    public void Speaker_labels_as_the_recognizer_reads_them(string text, string speech)
    {
        Assert.Equal(speech, text[HitTester.SpeakerLabel(text)..]);
    }

    [Fact]
    public void A_lookup_on_the_speaker_keeps_the_label()
    {
        var line = Line("Jill: How the hell would I know", 100, 100, 31 * 14, 40);

        var hit = new HitTester().Hit(Page(line), 100 + 2 * 14, 120)!;

        Assert.Equal("Jill", hit.Word);
        Assert.Equal("Jill: How the hell would I know", hit.Context);
    }

    [Theory]
    [InlineData("他说「走吧，天快黑了」", 5)]   // "he said: let's go" - a clause before the quote, not a name
    [InlineData("他问：你要去哪里？", 5)]       // "he asked: where are you going?"
    public void Chinese_narration_before_a_quote_or_colon_is_kept(string text, int charIndex)
    {
        var line = Line(text, 100, 100, text.Length * 40, 40);

        var hit = new HitTester().Hit(Page(line), 100 + (charIndex + 0.5) * 40, 120)!;

        Assert.StartsWith(text[..2], hit.Context);
    }

    [Theory]
    [InlineData("Well- I mean, sure.", "mean")]           // a stutter, not a speaker
    [InlineData("and he said: run for it", "run")]        // lower-case: speech
    [InlineData("18:51 Meet me at the gate", "gate")]     // a time, no letters
    public void Speech_that_only_looks_like_a_label_is_kept_whole(string text, string word)
    {
        var line = Line(text, 100, 100, text.Length * 14, 40);
        var at = text.IndexOf(word, StringComparison.Ordinal);

        var hit = new HitTester().Hit(Page(line), 100 + (at + 1) * 14, 120)!;

        Assert.Equal(text, hit.Context);
    }
}
