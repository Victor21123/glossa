using Glossa.Core.Ocr;
using Glossa.Core.Text;

namespace Glossa.Tests.Text;

public class JapaneseTextTests
{
    [Fact]
    public void Table_pairs_each_old_form_with_one_modern_form()
    {
        var (old, modern) = JapaneseText.Table;
        Assert.Equal(old.Length, modern.Length);
        Assert.Equal(old.Length, old.Distinct().Count());
        Assert.All(old.Zip(modern), p => Assert.NotEqual(p.First, p.Second));
        Assert.DoesNotContain(old, modern.Contains); // a fixed text is not fixed again
        Assert.All(old + modern, c => Assert.False(char.IsSurrogate(c)));
    }

    [Theory]
    [InlineData("攻擊力", "攻撃力")]      // what PP-OCRv6 medium read on a Japanese menu
    [InlineData("說明書", "説明書")]
    [InlineData("者", "者")]          // a compatibility kanji
    [InlineData("攻撃力", "攻撃力")]
    public void Old_and_traditional_forms_become_modern(string read, string want) =>
        Assert.Equal(want, JapaneseText.Normalize(read));

    [Theory]
    [InlineData("ス一パ一", "スーパー")]      // between katakana and at the end of a katakana word
    [InlineData("パ一ティ", "パーティ")]
    [InlineData("ス一パ一！", "スーパー！")]
    [InlineData("カード一枚", "カード一枚")]  // the number before a counter
    [InlineData("ケーキ一つ", "ケーキ一つ")]
    [InlineData("もう一つ", "もう一つ")]      // after hiragana it is the number
    [InlineData("ただ一つの", "ただ一つの")]
    [InlineData("その一", "その一")]
    [InlineData("一番", "一番")]
    [InlineData("も一、すぐに行くのは", "もー、すぐに行くのは")] // a drawn-out sound before a pause (it read as "И ещё")
    [InlineData("な一？」", "なー？」")]
    [InlineData("あ一っ", "あーっ")]
    [InlineData("もう一人、", "もう一人、")]                // the number takes a counter
    public void Kanji_one_is_the_long_vowel_mark_only_inside_a_katakana_word(string read, string want) =>
        Assert.Equal(want, JapaneseText.Normalize(read));

    [Fact]
    public void Elsewhere_the_mark_is_restored_when_the_dictionary_has_the_word()
    {
        static bool Dictionary(string w) => w is "ユーザー" or "すごー";
        Assert.Equal("ユーザー名", JapaneseText.Normalize("ユ一ザ一名", Dictionary));
        Assert.Equal("すごーい", JapaneseText.Normalize("すご一い", Dictionary));
        Assert.Equal("カード一枚", JapaneseText.Normalize("カード一枚", Dictionary));
        Assert.Equal("もう一つ", JapaneseText.Normalize("もう一つ", Dictionary));
    }

    private static bool Katakana(string w) => w is "ターン" or "ポイント" or "リメイク" or "ユーザー";

    [Theory]
    // HaziOtome 1.5, read by the tester's Glossa (B-50): its pixel katakana タ, ロ, コ came out as 9, 0, 3.
    [InlineData("無事：29ーン目の施術が終えられましたね。", "無事：2ターン目の施術が終えられましたね。")]
    [InlineData("こちらの愛撫、ピンクロー9ー 瞳を獲得しますか？", "こちらの愛撫、ピンクローター 瞳を獲得しますか？")]
    [InlineData("↓ 390ウ ↓", "↓ コタロウ ↓")]
    [InlineData("ビンク0ー9ー", "ビンクローター")]          // the same word on a button
    [InlineData("ピンクロ9一", "ピンクロター")]             // the 一 after a katakana made from a digit is the mark too
    public void Digits_read_for_pixel_katakana_are_put_back(string read, string want) =>
        Assert.Equal(want, JapaneseText.Normalize(read, Katakana));

    [Theory]
    [InlineData("スキルポイントを300ポイント消費します。")] // a number before a katakana word
    [InlineData("施術は5ターンまで行えます。")]
    [InlineData("9ターン目")]
    [InlineData("リンゴを3コください")]                      // a number with its counter
    [InlineData("2ヶ月ぶり")]
    [InlineData("MP3プレーヤー")]                             // part of a Latin name
    [InlineData("3ー5")]                                      // a dash read as ー between numbers
    [InlineData("3一つ")]
    [InlineData("ファイナルファンタジー3リメイク")]
    [InlineData("レベル30まで")]
    public void Numbers_keep_their_digits(string text) =>
        Assert.Equal(text, JapaneseText.Normalize(text, Katakana));

    [Fact]
    public void A_digit_without_a_twin_keeps_the_rest_unless_they_make_a_word()
    {
        static bool NoTurn(string w) => w is "ポイント";
        Assert.Equal("29ーン", JapaneseText.Normalize("29ーン", NoTurn));
        Assert.Equal("2ターン", JapaneseText.Normalize("29ーン", Katakana));
    }

    [Fact]
    public void Digits_stay_without_a_dictionary() =>
        Assert.Equal("390ウ", JapaneseText.Normalize("390ウ"));

    [Fact]
    public void Page_keeps_one_box_per_character()
    {
        var units = "攻擊力".Select((c, i) => new OcrWord(c.ToString(), new PixelRect(i * 20, 0, (i + 1) * 20, 20), 0.9f)).ToList();
        var page = new OcrPage([new OcrLine("攻擊力", new PixelRect(0, 0, 60, 20), units, 0.9f)], new PixelRect(0, 0, 100, 100), TimeSpan.Zero);

        var line = JapaneseText.Normalize(page).Lines[0];

        Assert.Equal("攻撃力", line.Text);
        Assert.Equal(["攻", "撃", "力"], line.Words.Select(w => w.Text));
        Assert.Equal(units.Select(w => w.Box), line.Words.Select(w => w.Box));
    }

    [Fact]
    public void Page_without_anything_to_fix_is_the_same_page()
    {
        var page = new OcrPage([new OcrLine("Hello", new PixelRect(0, 0, 50, 20), [], 0.9f)], new PixelRect(0, 0, 100, 100), TimeSpan.Zero);
        Assert.Same(page, JapaneseText.Normalize(page));
    }
}
