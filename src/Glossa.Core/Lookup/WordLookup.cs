using Glossa.Core.Config;
using Glossa.Core.Dictionaries;
using Glossa.Core.Ocr;
using Glossa.Core.Text;

namespace Glossa.Core.Lookup;

/// <summary>Everything known about a word before the AI answers.</summary>
/// <param name="Known">
/// Whether an offline dictionary or level list has the word in any of its forms; null when there is none for the
/// language. An unknown word is often a misread one (the lookup then reads the piece of screen again).
/// </param>
public sealed record LookupPlan(
    WordHit Hit,
    string Language,
    string Target,
    WordCard Seed,
    IReadOnlyList<string> Candidates,
    IReadOnlyList<DictSection> Sections,
    string? Hint,
    bool? Known = null);

/// <summary>
/// The deterministic half of a lookup, shared by the app and glossa-cli: word under a point, its language,
/// dictionary form and reading, offline dictionary articles, listed level and the dictionary hint for the AI.
/// </summary>
public sealed class WordLookup(
    Func<JapaneseAnalyzer?> japanese,
    Func<ChineseDictionary?> chinese,
    DictionaryService dictionaries,
    Func<LevelService?> levels)
{
    private readonly HitTester _hitTester = new();

    public WordHit? Hit(OcrPage page, double x, double y, string preferredCjk) =>
        _hitTester.Hit(page, x, y, Matcher(preferredCjk));

    /// <summary>
    /// Japanese spelling fixes (<see cref="JapaneseText"/>) for a page read as Japanese: the game's language says so,
    /// or kana on the page do while the game is not set to Chinese.
    /// </summary>
    public OcrPage Normalize(OcrPage page, string? language)
    {
        var japanese = language == "ja" || (language is null && page.Lines.Any(l => Scripts.Dominant(l.Text) == Script.Kana));
        return japanese ? JapaneseText.Normalize(page, JapaneseExists) : page;
    }

    /// <summary>Word boundaries in Japanese and Chinese lines, as a lookup draws them (a still frame steps word by word).</summary>
    public ITermMatcher Matcher(string preferredCjk) =>
        new CjkMatcher(japanese(), chinese(), preferredCjk, JapaneseHeadword, ChineseExists);

    /// <summary>What the dictionary finds about names in a Japanese text (<see cref="NameRules.Note"/>); null when it cannot check.</summary>
    public NameNote? Names(string text, string language, string target) =>
        language == "ja" && japanese() is { } ja ? NameRules.Note(text, ja.Tokenize(text), target) : null;

    /// <param name="language">The user's choice for a word typed in by hand; null detects it from the text.</param>
    public LookupPlan Plan(WordHit hit, string preferredCjk, string nativeLanguage, DictionarySettings ds, string? language = null)
    {
        var lang = language ?? Languages.Detect(hit, preferredCjk);
        var target = Languages.TargetFor(lang, nativeLanguage);
        var (seed, candidates) = Seed(hit, lang);

        var phrase = candidates.Count > 0 && candidates[0].Contains(' ');
        var sections = ds.ShowInPopup || ds.HintAi
            ? dictionaries.Lookup(lang, candidates, seed.Reading, ds.EntriesPerDictionary + (phrase ? 1 : 0))
            : [];
        seed = seed with { Level = LevelOf(lang, seed, sections) };

        var hint = ds.HintAi ? DictionaryService.Hint(sections, target) : null;
        if (hint is null && lang == "zh") hint = chinese()?.SensesOf(seed.DictionaryForm ?? hit.Word);
        return new LookupPlan(hit, lang, target, seed, candidates, sections, hint, Known(lang, hit, seed, candidates, sections));
    }

    /// <summary>
    /// Whether the word is in a dictionary in any of its search forms, or in the level list; null when neither exists
    /// for the language. Chinese counts CC-CEDICT too, whose words the line was cut into; an English word counts
    /// without "'s", and a hyphenated one when every part is known ("shit-stained", "50-year").
    /// </summary>
    private bool? Known(string lang, WordHit hit, WordCard seed, IReadOnlyList<string> candidates, IReadOnlyList<DictSection> sections)
    {
        var lists = levels() is { Available: true };
        var zh = lang == "zh" ? chinese() : null;
        if (!dictionaries.AnyFor(lang) && !lists && zh is null) return null;
        if (sections.Count > 0 || seed.Level is not null || candidates.Any(c => dictionaries.HasKey(lang, c))
            || zh?.Contains(seed.DictionaryForm ?? hit.Word) == true) return true;
        if (lang != "en") return false;
        var word = hit.Word.EndsWith("'s", StringComparison.OrdinalIgnoreCase) || hit.Word.EndsWith("’s", StringComparison.OrdinalIgnoreCase)
            ? hit.Word[..^2] : hit.Word;
        var parts = word.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.All(p => p.All(char.IsDigit) || dictionaries.HasKey("en", p)
            || dictionaries.Lookup("en", [p], perPack: 1).Count > 0);
    }

    /// <summary>
    /// Spellings to offer when the user corrects a misread word: dictionary words one letter away (two for words over
    /// four letters), the commonest first by the listed level of the word or its headword (watching, as watch A1, before
    /// witching). Latin script only: a misread kanji, hanzi or kana is not near by letters.
    /// </summary>
    public IReadOnlyList<string> Suggestions(string language, string word, int count = 4)
    {
        if (Scripts.Dominant(word) != Script.Latin) return [];
        // Every near key is ranked, not the first few: an inflected form (watching) is as likely as a rare headword.
        var near = dictionaries.Near(language, word, word.Length <= 4 ? 1 : 2, limit: 3000);
        // A common word two letters off beats a rare one a letter off: OCR drops and swaps letters of real words
        // (Wching: Watching, as watch A1, before Whing).
        // A word with a level of its own goes before one that only inherits it (business before bidness, which
        // Wiktionary lists among the forms of business).
        return near
            .Select((n, i) => (n.Key, Order: i, Level: Level(n.Key)))
            .Select(n => (n.Key, n.Order, n.Level.Own, Score: near[n.Order].Distance * 2 + Rarity(n.Level.Level)))
            .OrderBy(n => n.Score).ThenBy(n => n.Own ? 0 : 1).ThenBy(n => n.Order)
            .Take(count).Select(n => LikeCase(n.Key, word)).ToList();

        // The key's own level, else the level of the word it is an inflected form of (watching → watch A1). Another
        // spelling does not count: Wiktionary links bihness to business, and a misspelling is not a common word.
        (string? Level, bool Own) Level(string key)
        {
            if (levels() is not { Available: true } lv) return (null, false);
            if (lv.LevelOf(language, key) is { } own) return (own, true);
            var inherited = dictionaries.Lookup(language, [key], null, 8).SelectMany(s => s.Entries).Where(e => e.Rank == DictKey.Form)
                .Select(e => lv.LevelOf(language, e.Headword)).Where(l => l is not null).MinBy(Rarity);
            return (inherited, false);
        }
    }

    /// <summary>CEFR A → 0, B → 1, C → 2; no level (or not CEFR) → 3.</summary>
    private static int Rarity(string? level) => level is { Length: 2 } && level[0] is >= 'A' and <= 'C' ? level[0] - 'A' : 3;

    /// <summary>Dictionary keys are lower case; a suggestion is written like the word on screen (Wching → Watching).</summary>
    private static string LikeCase(string key, string like)
    {
        if (like.Length > 1 && like.All(c => !char.IsLetter(c) || char.IsUpper(c))) return key.ToUpperInvariant();
        return char.IsUpper(like[0]) ? char.ToUpperInvariant(key[0]) + key[1..] : key;
    }

    /// <summary>Articles for the dictionary form the AI named, when the form on screen found nothing.</summary>
    public IReadOnlyList<DictSection> LookupLemma(string language, string lemma, string? reading, int perPack) =>
        dictionaries.Lookup(language, [lemma], reading, perPack);

    /// <summary>
    /// Fields known without AI (Japanese dictionary form and reading from UniDic, Chinese pinyin from CC-CEDICT)
    /// and the forms to look up offline, best first.
    /// </summary>
    private (WordCard Seed, IReadOnlyList<string> Candidates) Seed(WordHit hit, string lang)
    {
        var seed = new WordCard { Word = hit.Word, Language = lang };
        IReadOnlyList<string> candidates = [hit.Word];
        if (lang == "ja" && japanese() is { } ja && hit.ContextOffset >= 0)
        {
            var word = ja.WordAt(hit.Context, hit.ContextOffset, JapaneseHeadword);
            if (word is not null && word.DictionaryForm.Length > 0)
            {
                var hasKanji = word.DictionaryForm.Any(c => Scripts.Of(c) == Script.Han);
                seed = seed with { DictionaryForm = word.DictionaryForm, Reading = hasKanji ? word.Reading : null };
                candidates = word.Candidates;
            }
        }
        else if (lang == "zh" && chinese() is { } zh)
        {
            // The word or phrase was matched against dictionaries: the AI describes it rather than renaming it,
            // so pinyin, level and dictionary articles all belong to the same headword.
            seed = seed with { DictionaryForm = hit.Word, Reading = zh.PhrasePinyinOf(hit.Word) };
            // Traditional characters on screen: the simplified spelling is what БКРС is keyed by.
            candidates = new[] { hit.Word }.Concat(zh.Lookup(hit.Word).Select(e => e.Simplified)).Distinct().ToList();
        }
        else if (lang == "en")
        {
            candidates = EnglishPhrases.Candidates(hit);
        }
        return (seed, candidates);
    }

    private bool JapaneseExists(string term) => dictionaries.HasKey("ja", term);

    /// <summary>
    /// A phrase or word as dictionaries head it: not one of Wiktionary's inflected forms, or 合体していく would stop at
    /// the form 合体して and take it for the dictionary form (B-01).
    /// </summary>
    private bool JapaneseHeadword(string term) => dictionaries.HasKey("ja", term, DictKey.Alias);

    private bool ChineseExists(string term) => dictionaries.HasKey("zh", term) || chinese()?.Contains(term) == true;

    /// <summary>Listed level of the word, else of the headwords the dictionaries matched it to (abandoned → abandon).</summary>
    private string? LevelOf(string lang, WordCard seed, IReadOnlyList<DictSection> sections)
    {
        if (levels() is not { Available: true } lv) return null;
        var level = lv.LevelOf(lang, seed.DictionaryForm ?? seed.Word, seed.Reading);
        if (level is not null) return level;
        foreach (var e in sections.SelectMany(s => s.Entries).Take(4))
        {
            var headword = lang == "ja" && e.Headword.IndexOf('【') is var b and > 0 ? e.Headword[(b + 1)..].TrimEnd('】').Split('・')[0] : e.Headword;
            level = lv.LevelOf(lang, headword, e.Reading);
            if (level is not null) return level;
        }
        return null;
    }

    /// <summary>
    /// Japanese via UniDic tokens extended to the longest dictionary phrase, Chinese via CC-CEDICT segmentation
    /// extended the same way; a single character otherwise.
    /// </summary>
    private sealed class CjkMatcher(
        JapaneseAnalyzer? ja, ChineseDictionary? zh, string preferredCjk, Func<string, bool> jaExists, Func<string, bool> zhExists) : ITermMatcher
    {
        public (int Start, int Length) Match(string text, int index)
        {
            var isJapanese = Scripts.Dominant(text) == Script.Kana || preferredCjk == "ja";
            if (isJapanese && ja is not null)
                return ja.WordAt(text, index, jaExists) is { } w ? (w.Start, w.Length) : (index, 1);
            if (!isJapanese && zh is not null) return zh.MatchPhrase(text, index, zhExists);
            return (index, 1);
        }
    }
}
