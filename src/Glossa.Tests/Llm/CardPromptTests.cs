using Glossa.Core.Lookup;
using Glossa.Core.Text;

namespace Glossa.Tests.Llm;

/// <summary>What the model is asked for a card, and what is done with an answer that says nothing.</summary>
public sealed class CardPromptTests
{
    private static CardRequest Request(string word, string text, string language, int? at = null, WordCard? seed = null, bool line = false) =>
        new(new WordHit(word, default, text, text, at ?? text.IndexOf(word, StringComparison.Ordinal), Scripts.Of(word[0])), language, "ru", null,
            seed ?? new WordCard { Word = word, Language = language }, WithContextTranslation: line);

    [Fact]
    public void Only_the_fields_asked_for_have_rules()
    {
        var english = CardService.SystemPrompt(Request("went", "He went home.", "en"));
        Assert.DoesNotContain("kanji", english);
        Assert.Contains("\"dictionary_form\"", english);
        Assert.Contains("\"key_forms\"", english);

        var known = new WordCard { Word = "合体", Language = "ja", DictionaryForm = "合体する", Reading = "がったいする", Level = "N4" };
        var japanese = CardService.SystemPrompt(Request("合体", "スライムが合体していく", "ja", seed: known));
        Assert.Contains("\"components\"", japanese);
        foreach (var key in (string[])["\"dictionary_form\"", "\"level\"", "\"reading\""]) Assert.DoesNotContain(key, japanese);
    }

    [Theory]
    [InlineData("went", "He went home.", "en")]
    [InlineData("房东", "我是房东", "zh")]
    [InlineData("合体", "スライムが合体していく", "ja")]
    public void Every_field_asked_for_has_a_rule(string word, string text, string language)
    {
        var request = Request(word, text, language, line: true);
        var prompt = CardService.SystemPrompt(request);
        foreach (var (key, _) in CardService.Schema(request)["properties"]!.AsObject()) Assert.Contains($"\"{key}\"", prompt);
    }

    [Fact]
    public void A_word_that_stands_twice_is_marked_where_it_was_pointed_at()
    {
        const string text = "I can open a can.";
        var twice = Request("can", text, "en", at: 13);
        Assert.Contains("I can open a [[can]].", CardService.UserPrompt(twice));
        Assert.Contains("[[ ]]", CardService.SystemPrompt(twice));

        var once = Request("open", text, "en");
        Assert.Contains(text, CardService.UserPrompt(once));
        Assert.DoesNotContain("[[", CardService.SystemPrompt(once));
    }

    [Theory]
    [InlineData("существительное")]
    [InlineData("сущ.")]
    [InlineData("Нейтрально")]
    [InlineData("междом")] // still streaming
    public void A_scene_note_that_is_a_word_class_is_not_shown(string note) => Assert.Null(CardService.SceneNote(note));

    [Fact]
    public void A_real_scene_note_stays() =>
        Assert.Equal("Нейтрально сообщает о долге.", CardService.SceneNote("Нейтрально сообщает о долге."));

    [Fact]
    public void Latin_scraps_are_no_synonyms_of_a_japanese_word()
    {
        var request = Request("ちくしょう", "ちくしょう！", "ja");
        var card = new WordCard { Word = "ちくしょう", Language = "ja", Translation = "Чёрт!", Synonyms = ["くそ", "get", "イget"] };
        Assert.Equal(["くそ"], CardService.Clean(card, request).Synonyms);

        var english = Request("horny", "I'm so horny.", "en");
        Assert.Equal(["turned on"], CardService.Clean(new WordCard { Word = "horny", Language = "en", Synonyms = ["turned_on", "возбуждённый"] }, english).Synonyms);
    }

    [Theory]
    [InlineData("Тебя убили", false)]
    [InlineData("Hades II", false)]
    [InlineData("你好，朋友", true)]
    [InlineData("You should reconsider your position", true)]
    public void A_line_left_untranslated_is_asked_again(string answer, bool again) =>
        Assert.Equal(again, TranslationService.OffTarget(answer, "ru", "x"));

    [Fact]
    public void One_gender_is_kept()
    {
        Assert.Equal("Я сегодня так возбужден, иди сюда.", TranslationService.OneGender("Я сегодня так возбужден(а), иди сюда.", "ru", "I'm so horny."));
        Assert.Equal("Ключ(и) в шкафу (наверху)", TranslationService.OneGender("Ключ(и) в шкафу (наверху)", "ru", "The key(s) are in the locker (upstairs)"));
    }

    [Fact]
    public void A_page_of_text_has_room_for_its_whole_translation()
    {
        Assert.Equal(54, TranslationService.Budget("ab"));
        Assert.Equal(448, TranslationService.Budget(new string('a', 400)));
        Assert.True(TranslationService.Budget(new string('a', 1500)) >= 1500);
        Assert.Equal(2000, TranslationService.Budget(new string('字', 1500)));
    }
}
