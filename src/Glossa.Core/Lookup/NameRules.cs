using Glossa.Core.Text;

namespace Glossa.Core.Lookup;

/// <summary>
/// How the model writes names, honorifics and forms of address (decided 2026-10-11): Japanese honorifics kept as a suffix
/// (-сан, -чан, -сама), never "господин"; Chinese forms of address by what they mean, without raising the rank. Before,
/// 12B made every さん and 様 "господин" (schoolgirls included) and raised 大人 to "Ваше сиятельство", 魏老 to
/// "Старейшина". A first wording also asked for Hepburn spelling with a sound table and romaji examples: the model never
/// followed it and began to write names in Latin letters, katakana names by their kana sounds (ダリア = "Дария") and a
/// town's 町 as "-тё" (corpus measurement 2026-10-11) - so the spelling of names is not asked of the model here. Katakana
/// examples are names whose kana sounds differ from the Russian form: with ジョン = Джон the model still wrote ガーランド
/// as "Галанд"; a dialect "you" (おみゃあ) was taken for a name, hence the pronouns. Examples are not from the measured
/// frames, so the measurement is not a copy of them; only the common address words 大人 and 姐姐 are in both.
/// </summary>
public static class NameRules
{
    /// <summary>The rule's sentences for a text in <paramref name="source"/> translated into <paramref name="target"/>; none for other languages.</summary>
    public static IReadOnlyList<string> For(string source, string target) => (source, target) switch
    {
        ("ja", "ru") =>
        [
            "Names: write every name in Cyrillic, never in Latin letters; never translate a name as a word, never swap or"
                + " \"fix\" it, and never take ordinary words, a phrase or a pronoun (dialect ones too: おめえ, おぬし, わい) for a"
                + " name. A name in katakana is usually foreign: think of the original name and write its usual Russian form,"
                + " not its kana sounds (ローランド = Роланд, アルバート = Альберт).",
            "Honorifics after a person's name stay a hyphenated suffix: さん = -сан, くん or 君 = -кун, ちゃん = -чан,"
                + " 様 = -сама, 先輩 = -семпай, 先生 = -сенсей, 殿 = -доно (田中さん = Танака-сан); never turn them into"
                + " господин or госпожа. Suffixes are only for people: 町, 市, 村 after a place name are translated (город, деревня).",
        ],
        ("ja", _) =>
        [
            "Names: write names in Hepburn romaji; never translate a name as a word, never swap or \"fix\" it, and never"
                + " take ordinary words or a phrase for a name. A name in katakana gets the usual spelling of the original.",
            "Honorifics after a person's name stay a hyphenated suffix: -san, -kun, -chan, -sama, -senpai, -sensei, -dono"
                + " (田中さん = Tanaka-san). Suffixes are only for people: 町, 市, 村 after a place name are translated (town, city, village).",
        ],
        ("zh", "ru") =>
        [
            "Names: write every name in Cyrillic, never in Latin letters or pinyin; never translate a name as a word, never"
                + " swap or \"fix\" it, and never take ordinary words or a phrase for a name.",
            "Forms of address and titles mean what they say, without raising the rank: 大人 = господин (said to someone:"
                + " Господин, входите - with вы-forms); 老 after a surname is a form of address, not part of the name"
                + " (王老 = старина Ван); 老夫 is \"я, старик\" - keep the old man in it; 哥哥 = братец, 姐姐 = сестрица."
                + " Never Ваше сиятельство or старейшина unless the text has that rank.",
        ],
        ("zh", _) =>
        [
            "Names: write names in pinyin without tone marks; never translate a name as a word, never swap or \"fix\" it, and"
                + " never take ordinary words or a phrase for a name.",
            "Forms of address and titles mean what they say, without raising the rank: 大人 = sir; 老 after a surname is a"
                + " form of address (王老 = old Wang); 老夫 = this old man.",
        ],
        _ => [],
    };

    /// <summary>Honorifics UniDic gives as a suffix after a name (ちゃんと is an adverb, not ちゃん).</summary>
    private static readonly HashSet<string> Honorifics = ["さん", "くん", "君", "ちゃん", "様", "さま", "殿", "氏"];

    /// <summary>Forms of address that are nouns, said with a name or alone ("先輩！" = "Семпай!").</summary>
    private static readonly HashSet<string> Titles = ["先輩", "先生"];

    /// <summary>
    /// What the dictionary finds about names in a Japanese text. The rule goes to the model only when the text has a
    /// name, a place or an honorific: in a line without them it was noise that 12B acted on - a dialect "you" (おみゃあ)
    /// became a name, 譜代 was left as "фудай", てか lost its sense (repeated in every run with the rule, corpus
    /// 2026-10-12), while the same lines without it were right.
    /// </summary>
    public static NameNote Note(string text, IReadOnlyList<JaToken> tokens, string target) => new(
        tokens.Any(t => t.Subclass is "人名" or "地名" || t.PartOfSpeech == "接尾辞" && Honorifics.Contains(t.Surface) || Titles.Contains(t.Surface)),
        Spellings(text, tokens, target));

    /// <summary>How the model uses <see cref="NameNote.Spellings"/>; said only beside them, as an unused rule is noise a small model may act on.</summary>
    public static string SpellingRule(string target) =>
        "NAMES are names in the text, checked in a dictionary: write a person's name exactly as given there; a place comes"
        + $" with its reading only - give it its usual {Languages.EnglishName(target)} name.";

    /// <summary>Signs after a name that keep it a name: a place's 町 or 駅, a person's 様.</summary>
    private static readonly HashSet<string> NameSuffixes = ["町", "市", "村", "県", "区", "駅", "城", "家", "様", "殿", "君", "氏", "先生", "先輩"];

    /// <summary>
    /// The names UniDic knows in a Japanese text, so the model need not guess them: a person's name spelled by Hepburn
    /// (手島 = Тешима, which 12B wrote "Тесима"), a place by its reading only (香住 (place) = かすみ, which 12B read
    /// "Кадзуми"), as a known place keeps its usual name (東京 is Токио, not Hepburn's "Токё"). A name glued to a kanji
    /// that is no name is skipped: the dictionary cut a name it does not know (考崎 gives 考 and 崎 "саки"). Null when
    /// there is none.
    /// </summary>
    internal static string? Spellings(string text, IReadOnlyList<JaToken> tokens, string target)
    {
        static bool IsName(JaToken t) => t.PartOfSpeech == "名詞" && t.Subclass is "人名" or "地名" && t.Surface.Any(c => Scripts.Of(c) == Script.Han);
        bool Glued(int at, JaToken? neighbour) =>
            at >= 0 && at < text.Length && Scripts.Of(text[at]) == Script.Han
            && !(neighbour is { } n && n.Start <= at && at < n.End && (IsName(n) || NameSuffixes.Contains(n.Surface)));

        var names = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (!IsName(t) || Glued(t.Start - 1, i > 0 ? tokens[i - 1] : null) || Glued(t.End, i + 1 < tokens.Count ? tokens[i + 1] : null))
                continue;
            var name = t.Subclass == "地名" ? $"{t.Surface} (place) = {t.Reading}"
                : (target == "ru" ? Hepburn.Cyrillic(t.Reading) : Hepburn.Romaji(t.Reading)) is { } spelt ? $"{t.Surface} = {spelt}"
                : null;
            if (name is not null && t.Reading.Length > 0 && !names.Contains(name)) names.Add(name);
        }
        return names.Count > 0 ? string.Join(", ", names) : null;
    }
}

/// <summary>Names in a text as the dictionary sees them; a request without one keeps the names rule (nothing was checked).</summary>
/// <param name="HasNames">A name, a place or an honorific is there, so the names rule is worth saying.</param>
/// <param name="Spellings">Names with their spelling for the model (<see cref="NameRules.Spellings"/>), or null.</param>
public sealed record NameNote(bool HasNames, string? Spellings);
