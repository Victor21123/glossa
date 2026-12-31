namespace Glossa.Core.Library;

public enum QuoteSort
{
    /// <summary>By the last time the line was met, the newest first.</summary>
    Newest,
    Oldest,
    /// <summary>By the day the line was first kept, the newest first.</summary>
    Added,
    Text,
    Translation,
    Game,
    /// <summary>Lines met most often first.</summary>
    Often,
}

/// <summary>The order of «Цитаты» and the days they are shown for.</summary>
public static class QuoteOrder
{
    /// <param name="game">The game's name as the list shows it; quotes without one go last.</param>
    public static IReadOnlyList<Quote> Sort(IEnumerable<Quote> quotes, QuoteSort sort, Func<Quote, string?> game)
    {
        var text = StringComparer.CurrentCultureIgnoreCase;
        var newest = quotes.OrderByDescending(q => q.SeenUtc);
        return (sort switch
        {
            QuoteSort.Oldest => newest.OrderBy(q => q.SeenUtc),
            QuoteSort.Added => newest.OrderByDescending(q => q.CreatedUtc),
            QuoteSort.Text => newest.OrderBy(q => Letters(q.Text), text),
            QuoteSort.Translation => newest.OrderBy(q => string.IsNullOrWhiteSpace(q.Translation)).ThenBy(q => Letters(q.Translation), text),
            QuoteSort.Game => newest.OrderBy(q => game(q) is null).ThenBy(game, text).ThenByDescending(q => q.SeenUtc),
            QuoteSort.Often => newest.OrderByDescending(q => q.Seen).ThenByDescending(q => q.SeenUtc),
            _ => newest,
        }).ToList();
    }

    /// <summary>The line from its first letter or digit: a quotation mark or dots do not decide its place in the alphabet.</summary>
    private static string Letters(string? text)
    {
        var s = text ?? "";
        var from = 0;
        while (from < s.Length && !char.IsLetterOrDigit(s[from]) && !char.IsSurrogate(s[from])) from++;
        return from == s.Length ? s : s[from..];
    }

    /// <summary>Whether a moment is one of the last <paramref name="days"/> days, today counted; 0 days is any time.</summary>
    public static bool Within(DateTime local, int days, DateTime today) => days == 0 || local.Date > today.Date.AddDays(-days);
}
