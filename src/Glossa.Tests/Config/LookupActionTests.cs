using System.Text.Json;
using Glossa.Core.Config;

namespace Glossa.Tests.Config;

/// <summary>The one choice of the tray menu over the two settings behind it.</summary>
public class LookupActionTests
{
    [Theory]
    [InlineData("zone")]
    [InlineData("screen")]
    [InlineData("live")]
    public void A_way_of_translating_switches_the_keys_to_translation(string action)
    {
        var s = new AppSettings { LookupAction = action };
        Assert.Equal(("translate", action, action), (s.Purpose, s.TranslateMode, s.LookupAction));
    }

    [Fact]
    public void Back_to_the_word_the_way_of_translating_is_kept()
    {
        var s = new AppSettings { LookupAction = "live" };
        s.LookupAction = "word";
        Assert.Equal(("dictionary", "live", "word"), (s.Purpose, s.TranslateMode, s.LookupAction));
    }

    [Fact]
    public void It_is_not_a_setting_of_its_own_in_the_file() =>
        Assert.DoesNotContain("LookupAction", JsonSerializer.Serialize(new AppSettings()));
}
