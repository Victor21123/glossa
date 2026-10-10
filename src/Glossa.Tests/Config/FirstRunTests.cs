using Glossa.Core.Config;
using Glossa.Core.Dictionaries;
using Glossa.Core.Llm;

namespace Glossa.Tests.Config;

public sealed class FirstRunTests : IDisposable
{
    private readonly TestFolders _folders = new();

    public void Dispose() => _folders.Dispose();

    [Fact]
    public void A_fresh_install_gets_the_wizard_and_a_settings_file_from_before_it_does_not()
    {
        var path = Path.Combine(_folders.New(), "settings.json");
        var store = new SettingsStore(path);

        var fresh = store.Load();
        Assert.False(fresh.SetupDone);
        store.Save(fresh); // the app writes the defaults at once
        Assert.False(store.Load().SetupDone); // and the wizard still comes until it is done

        File.WriteAllText(path, """{"Hotkey": "Alt+W"}"""); // a file of a version before the wizard
        Assert.True(store.Load().SetupDone);
        File.WriteAllText(path, "{ broken");
        Assert.True(store.Load().SetupDone); // the user was here
    }

    [Fact]
    public void Upgrading_from_0_1_0_keeps_every_choice_and_never_opens_the_wizard()
    {
        // A settings.json as 0.1.0 wrote it: no SetupDone key, choices that differ from the defaults.
        var path = Path.Combine(_folders.New(), "settings.json");
        File.WriteAllText(path, """
            {
              "Hotkey": "Ctrl+Shift+F",
              "PreferredCjk": "ja",
              "LocalAi": { "Profile": "gemma12b" }
            }
            """);
        var store = new SettingsStore(path);

        var settings = store.Load();

        Assert.True(settings.SetupDone);
        Assert.Equal("Ctrl+Shift+F", settings.Hotkey);
        Assert.Equal("ja", settings.PreferredCjk);
        Assert.Equal("gemma12b", settings.LocalAi.Profile);
        // Even with no words, no packs and no model on disk the wizard stays away: the flag is true.
        Assert.False(FirstRun.IsNeeded(settings, hasWords: false, packsInstalled: 0));

        store.Save(settings); // what the app does at its start; the choices survive a round trip
        var again = store.Load();
        Assert.True(again.SetupDone);
        Assert.Equal("Ctrl+Shift+F", again.Hotkey);
        Assert.Equal("ja", again.PreferredCjk);
        Assert.Equal("gemma12b", again.LocalAi.Profile);
    }

    [Fact]
    public void Words_dictionaries_or_a_model_mean_the_user_is_not_new()
    {
        var fresh = new AppSettings { SetupDone = false };

        Assert.True(FirstRun.IsNeeded(fresh, hasWords: false, packsInstalled: 0));
        Assert.False(FirstRun.IsNeeded(fresh, hasWords: true, packsInstalled: 0));
        Assert.False(FirstRun.IsNeeded(fresh, hasWords: false, packsInstalled: 2));
        Assert.False(FirstRun.IsNeeded(new AppSettings(), hasWords: false, packsInstalled: 0));
    }

    [Theory]
    [InlineData(16376, "gemma26b")]
    [InlineData(24564, "gemma26b")]
    [InlineData(12288, "gemma12b")]
    [InlineData(8188, "gemma12b")]
    [InlineData(6144, "light")]
    [InlineData(4096, "light")]
    [InlineData(2048, null)]
    [InlineData(-1, null)]
    public void The_model_is_the_one_that_fits_the_video_memory_whole(long vramMb, string? profile)
    {
        var advice = ModelAdvice.Recommend(vramMb);

        Assert.Equal(profile, advice.Profile);
        Assert.False(string.IsNullOrWhiteSpace(advice.Reason));
        if (profile is not null)
            Assert.Contains(ModelCatalog.Items, m => m.Profile == profile);
    }

    [Fact]
    public void The_dictionaries_follow_the_languages_levels_once_small_ones_first()
    {
        Assert.Empty(SetupPlan.Dictionaries([]));
        Assert.Equal(["levels", "wiktionary-en"], SetupPlan.Dictionaries(["en"]).Select(i => i.Id));
        Assert.Equal(["levels", "warodai", "jmdict"], SetupPlan.Dictionaries(["ja"]).Select(i => i.Id));
        // Every language, one twice: the level lists once, then from the smallest pack to the biggest.
        Assert.Equal(["levels", "cedict", "warodai", "jmdict", "bkrs", "wiktionary-en"],
            SetupPlan.Dictionaries(["en", "ja", "zh", "ja"]).Select(i => i.Id));
    }
}
