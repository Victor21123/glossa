using Glossa.Core.Library;
using Glossa.Core.Ocr;

namespace Glossa.Tests.Library;

public class FrameViewTests
{
    // «Словарь» on a 2560x1440 monitor at 125%: the frame's place, and the chips along its bottom.
    private const double W = 913, H = 560, Chips = 58;

    private static PixelRect Box(double x, double y, double w, double h) => new(x, y, x + w, y + h);

    [Fact]
    public void Small_text_comes_close_enough_to_be_read()
    {
        var word = Box(812, 353, 49, 23); // "window" in a code editor: 8 points on the whole frame
        var place = FrameView.Fit(W, H, 2560, 1440, word, below: Chips);
        Assert.Equal(FrameView.Readable, word.Height * place.Scale, 3);
        var on = place.Of(word);
        Assert.Equal(W / 2, on.CenterX, 3);
        Assert.Equal((H - Chips) / 2, on.CenterY, 3);
    }

    [Fact]
    public void Large_game_text_keeps_the_whole_scene()
    {
        var word = Box(1200, 1100, 200, 96); // the median word of Persona 5 Royal
        Assert.Equal(H / 1440, FrameView.Fit(W, H, 2560, 1440, word).Scale, 6);
    }

    [Fact]
    public void Tiny_text_is_not_blown_up_into_a_blur()
    {
        Assert.Equal(FrameView.Closest, FrameView.Fit(W, H, 2560, 1440, Box(1000, 700, 30, 8)).Scale, 6);
    }

    [Fact]
    public void A_long_line_is_never_cut_for_its_size()
    {
        var line = Box(300, 1200, 1500, 24);
        var on = FrameView.Fit(W, H, 2560, 1440, line).Of(line);
        Assert.True(on.Left >= 0 && on.Right <= W, $"{on.Left}..{on.Right}");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2500, 1410)]
    [InlineData(1200, 1410)]
    public void The_frame_always_covers_its_place(double x, double y)
    {
        var place = FrameView.Fit(W, H, 2560, 1440, Box(x, y, 50, 22), below: Chips);
        Assert.True(place.Left <= 0 && place.Top <= 0);
        Assert.True(place.Left + 2560 * place.Scale >= W - 0.001);
        Assert.True(place.Top + 1440 * place.Scale >= H - 0.001);
    }

    [Fact]
    public void A_thumbnail_and_a_frame_without_a_word_stay_whole()
    {
        Assert.Equal(H / 1440 * 1.35, FrameView.Fit(W, H, 2560, 1440, Box(812, 353, 49, 23), zoom: 1.35, readable: 0).Scale, 6);
        Assert.Equal(H / 1440, FrameView.Fit(W, H, 2560, 1440, null).Scale, 6);
    }

    [Theory]
    [InlineData(49, 23, "window", 23, 23)] // a word
    [InlineData(12, 23, "k", 23, 23)] // one letter is no column
    [InlineData(30, 90, "見る人", 30, 30)] // a word written downwards
    [InlineData(600, 30, "I should have told you about it earlier.", 30, 30)] // a quote in one line
    [InlineData(428, 189, "だって、いくら洗っても、この手についた血の匂いは消えないんだもの。", 50, 75)] // one of several lines
    public void The_height_of_one_line_is_told_from_the_box_and_the_text(double w, double h, string text, double least, double most) =>
        Assert.InRange(FrameView.LineOf(Box(0, 0, w, h), text), least, most);
}
