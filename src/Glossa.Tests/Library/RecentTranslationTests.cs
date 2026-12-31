using Glossa.Core.Library;

namespace Glossa.Tests.Library;

public class RecentTranslationTests
{
    private static readonly DateTime Day = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    private static SavedWord Word(string word, int at, int? metAgain = null) => new()
    {
        Word = word, Language = "en", CreatedUtc = Day.AddMinutes(at),
        Contexts = metAgain is { } again ? [new WordContext { CreatedUtc = Day.AddMinutes(again), Context = word }] : [],
    };

    private static Quote Line(string text, int at) =>
        new() { Language = "en", Text = text, CreatedUtc = Day, SeenUtc = Day.AddMinutes(at) };

    private static string Row(SavedWord[] words, Quote[] quotes) =>
        string.Join(" ", RecentTranslation.Of(words, quotes).Select(r => r.Word?.Word ?? r.Quote!.Text));

    [Fact]
    public void Words_and_lines_stand_in_one_row_the_newest_first() =>
        Assert.Equal("line3 word2 line1 word0", Row([Word("word0", 0), Word("word2", 2)], [Line("line1", 1), Line("line3", 3)]));

    [Fact]
    public void A_word_met_again_comes_first() =>
        Assert.Equal("old line", Row([Word("old", 0, metAgain: 5)], [Line("line", 3)]));

    [Fact]
    public void Either_side_may_be_empty()
    {
        Assert.Equal("word", Row([Word("word", 0)], []));
        Assert.Equal("line", Row([], [Line("line", 0)]));
        Assert.Empty(RecentTranslation.Of([], []));
    }
}
