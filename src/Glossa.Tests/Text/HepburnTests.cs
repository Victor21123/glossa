using Glossa.Core.Lookup;
using Glossa.Core.Text;

namespace Glossa.Tests.Text;

/// <summary>Japanese names by Hepburn, decided 2026-10-11: Тешима, not Тэсима.</summary>
public class HepburnTests
{
    private const string DicDir = @"D:\GlossaData\dict\unidic-lite";

    [Theory]
    [InlineData("てしま", "Тешима", "Teshima")]
    [InlineData("かすみ", "Касуми", "Kasumi")]
    [InlineData("ちひろ", "Чихиро", "Chihiro")]
    [InlineData("つばさ", "Цубаса", "Tsubasa")]
    [InlineData("ふじ", "Фуджи", "Fuji")]
    [InlineData("じゅん", "Джун", "Jun")]
    [InlineData("しゅういち", "Шуичи", "Shuichi")]
    [InlineData("きょうこ", "Кёко", "Kyoko")]
    [InlineData("こうざき", "Козаки", "Kozaki")]
    [InlineData("おおの", "Оно", "Ono")]
    [InlineData("ゆうき", "Юки", "Yuki")]
    [InlineData("けいこ", "Кейко", "Keiko")]
    [InlineData("まえだ", "Маэда", "Maeda")]
    [InlineData("いのうえ", "Иноуэ", "Inoue")]
    [InlineData("いいだ", "Иида", "Iida")]
    [InlineData("けんいち", "Кенъичи", "Ken'ichi")]
    [InlineData("はっとり", "Хаттори", "Hattori")]
    [InlineData("はっちゃん", "Хатчан", "Hatchan")]
    public void Spells_a_name_from_its_reading(string kana, string cyrillic, string romaji)
    {
        Assert.Equal(cyrillic, Hepburn.Cyrillic(kana));
        Assert.Equal(romaji, Hepburn.Romaji(kana));
    }

    [Fact]
    public void A_sign_it_cannot_spell_gives_nothing()
    {
        Assert.Null(Hepburn.Cyrillic("まゆしぃ"));
        Assert.Null(Hepburn.Cyrillic("手島"));
        Assert.Null(Hepburn.Cyrillic(""));
    }

    [Fact]
    public void Names_in_a_line_get_a_spelling_and_places_a_reading()
    {
        if (!Directory.Exists(DicDir)) return; // dictionary is installed per machine
        using var ja = new JapaneseAnalyzer(DicDir);
        string? Names(string text, string target = "ru") => NameRules.Spellings(text, ja.Tokenize(text), target);

        Assert.Equal("手島 = Тешима", Names("では、次は手島さん。"));
        Assert.Equal("手島 = Teshima", Names("では、次は手島さん。", "en"));
        Assert.Equal("田中 = Танака, 太郎 = Таро", Names("田中太郎です。"));
        Assert.Equal("香住 (place) = かすみ", Names("現在も香住町方面に北進中です"));
        // 考崎 is cut into 考 and 崎 "さき": a wrong name is worse than none.
        Assert.Null(Names("今考崎さんが"));
        Assert.Null(Names("久慈川りせ"));
        Assert.Null(Names("誠に申し訳ございません"));
        Assert.Null(Names("お客様、神様"));
    }

    [Theory]
    [InlineData("では、次は手島さん。", true)]
    [InlineData("はい、白様", true)]
    [InlineData("ナイトの中のナイトといわれた、このガーランドの剣", true)]
    [InlineData("建物を壊しつつ現在も香住町方面に北進中です", true)]
    [InlineData("先輩、待ってください！", true)]
    // ちゃんと is an adverb, not ちゃん; おみゃあ is "you" (both lines went wrong with the rule, corpus 2026-10-12).
    [InlineData("私、ちゃんと隠し…てか読むな！よ・む・な", false)]
    [InlineData("わしにはな、身内がおらんのじゃ。譜代もおらん、一族もおらん。信じて背中を任せられおみゃあだけよ", false)]
    public void The_names_rule_is_said_only_for_a_text_with_a_name_or_an_honorific(string text, bool hasNames)
    {
        if (!Directory.Exists(DicDir)) return;
        using var ja = new JapaneseAnalyzer(DicDir);

        Assert.Equal(hasNames, NameRules.Note(text, ja.Tokenize(text), "ru").HasNames);
    }
}
