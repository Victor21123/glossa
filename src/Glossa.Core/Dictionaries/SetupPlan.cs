namespace Glossa.Core.Dictionaries;

/// <summary>
/// The dictionaries the first-run wizard installs for the game languages (P5, 2026-10-04): the level lists once, then
/// each language's packs, small ones first, so a lookup works early while the big ones are still coming. The slang
/// Wiktionaries of Japanese and Chinese (18+) stay a choice in the settings.
/// </summary>
public static class SetupPlan
{
    private static readonly Dictionary<string, string[]> ByLanguage = new()
    {
        ["en"] = ["wiktionary-en"],
        ["ja"] = ["jmdict", "warodai"],
        ["zh"] = ["cedict", "bkrs"],
    };

    /// <param name="languages">"en", "ja", "zh".</param>
    public static IReadOnlyList<CatalogItem> Dictionaries(IEnumerable<string> languages)
    {
        var ids = languages.Distinct().SelectMany(l => ByLanguage.GetValueOrDefault(l) ?? []).ToList();
        if (ids.Count == 0)
            return [];
        return [.. DictionaryCatalog.Items.Where(i => i.Id == DictionaryCatalog.LevelsId),
            .. ids.Select(id => DictionaryCatalog.Items.First(i => i.Id == id)).OrderBy(i => i.DownloadMb)];
    }
}
