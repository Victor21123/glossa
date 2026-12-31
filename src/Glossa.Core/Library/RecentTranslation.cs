namespace Glossa.Core.Library;

/// <summary>
/// One of the last translations: a word looked up or a line translated. «Главная» shows both in one row whatever
/// Alt+Q does now (decided 2026-12-31): switching the action must not swap the history on view.
/// </summary>
public sealed record RecentTranslation(string Id, DateTime SeenUtc, SavedWord? Word, Quote? Quote)
{
    /// <summary>Words and lines together, the newest first.</summary>
    public static IReadOnlyList<RecentTranslation> Of(IEnumerable<SavedWord> words, IEnumerable<Quote> quotes) =>
        words.Select(w => new RecentTranslation(w.Id, w.LastSeenUtc, w, null))
            .Concat(quotes.Select(q => new RecentTranslation(q.Id, q.SeenUtc, null, q)))
            .OrderByDescending(r => r.SeenUtc)
            .ToList();
}
