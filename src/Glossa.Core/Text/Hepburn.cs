using System.Text;

namespace Glossa.Core.Text;

/// <summary>
/// A Japanese name spelled from its kana by Hepburn (decided 2026-10-11): romaji for English, and for Russian the same
/// sounds in Cyrillic (し = ши, ち = чи, つ = цу, じ = джи, ふ = фу; てしま = Тешима, not Тэсима). A long o or u is
/// written once, as names are spelled without macrons (こうざき = Kozaki, おおの = Ono); ei stays (けいこ = Кейко).
/// </summary>
public static class Hepburn
{
    public static string? Romaji(string kana) => Spell(kana, cyrillic: false);

    public static string? Cyrillic(string kana) => Spell(kana, cyrillic: true);

    private static readonly Dictionary<string, (string Romaji, string Cyrillic)> Morae = Build();

    private static Dictionary<string, (string Romaji, string Cyrillic)> Build()
    {
        string[][] rows =
        [
            ["あ", "a", "а"], ["い", "i", "и"], ["う", "u", "у"], ["え", "e", "э"], ["お", "o", "о"],
            ["か", "ka", "ка"], ["き", "ki", "ки"], ["く", "ku", "ку"], ["け", "ke", "ке"], ["こ", "ko", "ко"],
            ["が", "ga", "га"], ["ぎ", "gi", "ги"], ["ぐ", "gu", "гу"], ["げ", "ge", "ге"], ["ご", "go", "го"],
            ["さ", "sa", "са"], ["し", "shi", "ши"], ["す", "su", "су"], ["せ", "se", "се"], ["そ", "so", "со"],
            ["ざ", "za", "за"], ["じ", "ji", "джи"], ["ず", "zu", "зу"], ["ぜ", "ze", "зе"], ["ぞ", "zo", "зо"],
            ["た", "ta", "та"], ["ち", "chi", "чи"], ["つ", "tsu", "цу"], ["て", "te", "те"], ["と", "to", "то"],
            ["だ", "da", "да"], ["ぢ", "ji", "джи"], ["づ", "zu", "зу"], ["で", "de", "де"], ["ど", "do", "до"],
            ["な", "na", "на"], ["に", "ni", "ни"], ["ぬ", "nu", "ну"], ["ね", "ne", "не"], ["の", "no", "но"],
            ["は", "ha", "ха"], ["ひ", "hi", "хи"], ["ふ", "fu", "фу"], ["へ", "he", "хе"], ["ほ", "ho", "хо"],
            ["ば", "ba", "ба"], ["び", "bi", "би"], ["ぶ", "bu", "бу"], ["べ", "be", "бе"], ["ぼ", "bo", "бо"],
            ["ぱ", "pa", "па"], ["ぴ", "pi", "пи"], ["ぷ", "pu", "пу"], ["ぺ", "pe", "пе"], ["ぽ", "po", "по"],
            ["ま", "ma", "ма"], ["み", "mi", "ми"], ["む", "mu", "му"], ["め", "me", "ме"], ["も", "mo", "мо"],
            ["や", "ya", "я"], ["ゆ", "yu", "ю"], ["よ", "yo", "ё"],
            ["ら", "ra", "ра"], ["り", "ri", "ри"], ["る", "ru", "ру"], ["れ", "re", "ре"], ["ろ", "ro", "ро"],
            ["わ", "wa", "ва"], ["ゐ", "i", "и"], ["ゑ", "e", "э"], ["を", "o", "о"],
        ];
        var morae = rows.ToDictionary(r => r[0], r => (r[1], r[2]));
        // きゃ = kya = кя, しゃ = sha = ша, じょ = jo = джо.
        foreach (var i in "きぎしじちぢにひびぴみり")
        {
            var (romaji, cyrillic) = morae[i.ToString()];
            var r = romaji[..^1];
            var c = cyrillic[..^1];
            var plain = r is "sh" or "ch" or "j";
            foreach (var (small, vowel, soft, hard) in new[] { ('ゃ', "a", "я", "а"), ('ゅ', "u", "ю", "у"), ('ょ', "o", "ё", "о") })
                morae[$"{i}{small}"] = (plain ? r + vowel : r + "y" + vowel, c + (plain ? hard : soft));
        }
        return morae;
    }

    /// <summary>The name spelled from hiragana (as <see cref="JapaneseAnalyzer.ToHiragana"/> gives it), or null for a sign it cannot spell.</summary>
    private static string? Spell(string kana, bool cyrillic)
    {
        bool StartsVowel(int at) => at < kana.Length && "あいうえおやゆよ".Contains(kana[at]);

        var sb = new StringBuilder();
        var last = "";
        var doubled = false;
        for (var i = 0; i < kana.Length;)
        {
            var c = kana[i];
            if (c == 'ー') { i++; continue; }
            if (c == 'っ') { doubled = true; i++; continue; }
            if (c == 'ん')
            {
                // しんや = Shin'ya = Шинъя: the sign keeps n from joining the next vowel.
                sb.Append(StartsVowel(i + 1) ? (cyrillic ? "нъ" : "n'") : cyrillic ? "н" : "n");
                last = "n";
                i++;
                continue;
            }
            var key = i + 1 < kana.Length && Morae.ContainsKey(kana.Substring(i, 2)) ? kana.Substring(i, 2) : c.ToString();
            if (!Morae.TryGetValue(key, out var mora)) return null;
            i += key.Length;

            // A long vowel is written once (こう, おお, しゅういち); いのうえ keeps its う, which starts 上 うえ.
            var vowel = last.Length > 0 ? last[^1] : ' ';
            if ((key == "う" && vowel is 'o' or 'u' || key == "お" && vowel == 'o') && !(i < kana.Length && kana[i] == 'え'))
            {
                last = mora.Romaji;
                continue;
            }

            var (r, cy) = mora;
            if (key == "い" && vowel == 'e') cy = "й";
            if (doubled)
            {
                // っち = tchi = тчи; other consonants are doubled (っか = kka = кка, っし = sshi = шши).
                r = (r.StartsWith("ch") ? "t" : r[..1]) + r;
                cy = (cy.StartsWith('ч') ? "т" : cy[..1]) + cy;
                doubled = false;
            }
            sb.Append(cyrillic ? cy : r);
            last = mora.Romaji;
        }
        if (sb.Length == 0) return null;
        sb[0] = char.ToUpperInvariant(sb[0]);
        return sb.ToString();
    }
}
