using Glossa.Core.Library;

namespace Glossa.Tests.Library;

public class QuoteOrderTests
{
    private static readonly DateTime Day = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    private static Quote Q(string text, string? translation, string? game, int created, int seen, int times = 1) => new()
    {
        Language = "en", Text = text, Translation = translation, WindowTitle = game,
        CreatedUtc = Day.AddDays(created), SeenUtc = Day.AddDays(seen), Seen = times,
    };

    private static readonly Quote[] All =
    [
        Q("\"banana\"", "Яблоко", "Hades", created: 1, seen: 9, times: 2),
        Q("Apple", null, null, created: 5, seen: 5),
        Q("...cherry", "\"арбуз\"", "Disco", created: 3, seen: 7, times: 4),
    ];

    [Theory]
    [InlineData(QuoteSort.Newest, "bca")]
    [InlineData(QuoteSort.Oldest, "acb")]
    [InlineData(QuoteSort.Added, "acb")]
    [InlineData(QuoteSort.Text, "abc")]
    [InlineData(QuoteSort.Translation, "cba")] // without a translation - last
    [InlineData(QuoteSort.Game, "cba")] // without a game - last
    [InlineData(QuoteSort.Often, "cba")]
    public void Every_order_of_the_list(QuoteSort sort, string expected)
    {
        var names = QuoteOrder.Sort(All, sort, q => q.WindowTitle).Select(q => q.Text.First(char.IsLetter)).Select(char.ToLowerInvariant);
        Assert.Equal(expected, string.Concat(names));
    }

    [Fact]
    public void Lines_equal_in_the_order_stand_newest_first()
    {
        var quotes = new[] { Q("same", "x", "G", 0, 1), Q("same", "x", "G", 0, 3), Q("same", "x", "G", 0, 2) };
        foreach (var sort in new[] { QuoteSort.Text, QuoteSort.Translation, QuoteSort.Game, QuoteSort.Often, QuoteSort.Added })
            Assert.Equal([3, 2, 1], QuoteOrder.Sort(quotes, sort, q => q.WindowTitle).Select(q => (q.SeenUtc - Day).Days));
    }

    [Theory]
    [InlineData(0, -400, true)]
    [InlineData(1, 0, true)]
    [InlineData(1, -1, false)]
    [InlineData(7, -6, true)]
    [InlineData(7, -7, false)]
    public void Days_are_counted_by_the_calendar_with_today(int days, int back, bool within)
    {
        var today = new DateTime(2026, 12, 31, 0, 5, 0);
        Assert.Equal(within, QuoteOrder.Within(today.Date.AddDays(back).AddHours(23), days, today));
    }
}
