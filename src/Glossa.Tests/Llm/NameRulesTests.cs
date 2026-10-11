using Glossa.Core.Llm;
using Glossa.Core.Lookup;
using Glossa.Core.Ocr;
using Glossa.Core.Text;

namespace Glossa.Tests.Llm;

/// <summary>Names, honorifics and forms of address (decided 2026-10-11): told to the model for Japanese and Chinese only.</summary>
public class NameRulesTests
{
    private static readonly LlmEndpoint Local = new("local", LlmProviderKind.LlamaServer, "http://127.0.0.1:1/v1", "gemma12b");

    private static string CardPrompt(string language, string text)
    {
        var hit = new WordHit(text[..2], new PixelRect(0, 0, 1, 1), text, text, 0, Scripts.Dominant(text));
        return CardService.SystemPrompt(new CardRequest(hit, language, "ru", null, new WordCard { Word = text[..2], Language = language }));
    }

    [Fact]
    public void A_japanese_card_keeps_honorifics_as_a_suffix_and_names_in_cyrillic()
    {
        var prompt = CardPrompt("ja", "田中さんは来ない。");

        Assert.Contains("\n- Names: write every name in Cyrillic, never in Latin letters", prompt);
        Assert.Contains("さん = -сан", prompt);
        Assert.Contains("never turn them into господин or госпожа", prompt);
        Assert.Contains("Suffixes are only for people: 町, 市, 村", prompt);
        Assert.Contains("a pronoun (dialect ones too", prompt);
        // The sound table of the first wording made names come out in Latin letters (corpus, 2026-10-11).
        Assert.DoesNotContain("Hepburn", prompt);
    }

    [Fact]
    public void A_chinese_card_keeps_names_in_cyrillic_and_the_rank_of_an_address()
    {
        var prompt = CardPrompt("zh", "张大人请进。");

        Assert.Contains("never in Latin letters or pinyin", prompt);
        Assert.Contains("大人 = господин", prompt);
        Assert.Contains("老 after a surname is a form of address", prompt);
        Assert.Contains("姐姐 = сестрица", prompt);
    }

    [Fact]
    public void Names_from_the_dictionary_come_with_their_rule_and_only_then()
    {
        var hit = new WordHit("手島", new PixelRect(0, 0, 1, 1), "次は手島さん。", "次は手島さん。", 2, Script.Han);
        var seed = new WordCard { Word = "手島", Language = "ja" };
        var named = new CardRequest(hit, "ja", "ru", null, seed, Names: new NameNote(true, "手島 = Тешима"));
        var bare = new CardRequest(hit, "ja", "ru", null, seed);

        Assert.Contains("NAMES: 手島 = Тешима", CardService.UserPrompt(named));
        Assert.Contains("\n- NAMES are names in the text", CardService.SystemPrompt(named));
        Assert.Contains("\n- Names: write every name in Cyrillic", CardService.SystemPrompt(named));
        Assert.DoesNotContain("NAMES", CardService.UserPrompt(bare));
        Assert.DoesNotContain("NAMES", CardService.SystemPrompt(bare));

        var line = TranslationService.BuildRequest(Local, "次は手島さん。", "ja", "ru", names: new NameNote(true, "手島 = Тешима")).Messages[0].Content;
        Assert.Contains("NAMES: 手島 = Тешима. NAMES are names in the text", line);
        Assert.DoesNotContain("NAMES", TranslationService.BuildRequest(Local, "次は手島さん。", "ja", "ru").Messages[0].Content);
    }

    [Fact]
    public void A_japanese_text_without_names_gets_no_names_rule()
    {
        // おみゃあ ("you") became a name and てか lost its sense whenever the rule was there (corpus, 2026-10-12).
        var hit = new WordHit("身内", new PixelRect(0, 0, 1, 1), "わしにはな、身内がおらんのじゃ。", "わしにはな、身内がおらんのじゃ。", 5, Script.Han);
        var none = new CardRequest(hit, "ja", "ru", null, new WordCard { Word = "身内", Language = "ja" }, Names: new NameNote(false, null));

        Assert.DoesNotContain("Names:", CardService.SystemPrompt(none));
        Assert.DoesNotContain("Honorifics", CardService.SystemPrompt(none));
        Assert.DoesNotContain("Names:", TranslationService.BuildRequest(Local, hit.Context, "ja", "ru", names: new NameNote(false, null)).Messages[0].Content);
        // Not checked (no dictionary): the rule stays.
        Assert.Contains("Names:", TranslationService.BuildRequest(Local, hit.Context, "ja", "ru").Messages[0].Content);
    }

    [Fact]
    public void An_english_card_has_no_names_rule()
    {
        var hit = new WordHit("nuts", new PixelRect(0, 0, 1, 1), "Deez nuts!", "Deez nuts!", 5, Script.Latin);

        Assert.DoesNotContain("Names:", CardService.SystemPrompt(new CardRequest(hit, "en", "ru", null, new WordCard { Word = "nuts", Language = "en" })));
    }

    [Fact]
    public void The_line_translator_gets_the_same_rule_and_into_english_it_is_romaji()
    {
        var ru = TranslationService.BuildRequest(Local, "田中さん、待って！", "ja", "ru").Messages[0].Content;
        var en = TranslationService.BuildRequest(Local, "田中さん、待って！", "ja", "en").Messages[0].Content;
        var english = TranslationService.BuildRequest(Local, "Wait, Tanaka!", "en", "ru").Messages[0].Content;

        Assert.Contains("さん = -сан", ru);
        Assert.Contains("Hepburn romaji", en);
        Assert.DoesNotContain("-сан", en);
        Assert.DoesNotContain("Names:", english);
    }
}
