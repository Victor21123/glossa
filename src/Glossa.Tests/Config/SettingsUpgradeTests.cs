using Glossa.Core.Config;

namespace Glossa.Tests.Config;

/// <summary>A settings file from an older Glossa takes the new defaults, but never loses what the user chose.</summary>
public sealed class SettingsUpgradeTests : IDisposable
{
    private readonly TestFolders _folders = new();

    public void Dispose() => _folders.Dispose();

    private SettingsStore Store(string json)
    {
        var path = Path.Combine(_folders.New(), "settings.json");
        File.WriteAllText(path, json);
        return new SettingsStore(path);
    }

    [Fact]
    public void The_old_three_minutes_in_a_game_become_fifteen()
    {
        var settings = Store("""{ "Performance": { "GameIdleUnloadMinutes": 3 } }""").Load();

        Assert.Equal(15, settings.Performance.GameIdleUnloadMinutes);
        Assert.Equal(AppSettings.CurrentSettingsVersion, settings.SettingsVersion);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(0)] // "как вне игр"
    public void A_time_the_user_chose_in_an_old_file_stays(int minutes)
    {
        var settings = Store($$"""{ "Performance": { "GameIdleUnloadMinutes": {{minutes}} } }""").Load();

        Assert.Equal(minutes, settings.Performance.GameIdleUnloadMinutes);
    }

    [Fact]
    public void An_old_file_without_the_setting_gets_fifteen()
    {
        Assert.Equal(15, Store("""{ "Hotkey": "Alt+Q" }""").Load().Performance.GameIdleUnloadMinutes);
    }

    [Fact]
    public void Three_minutes_chosen_after_the_upgrade_stay_three()
    {
        var store = Store("""{ "Performance": { "GameIdleUnloadMinutes": 3 } }""");
        var upgraded = store.Load();
        store.Save(upgraded);
        Assert.Equal(15, store.Load().Performance.GameIdleUnloadMinutes); // the upgrade is written down

        var chosen = store.Load();
        chosen.Performance.GameIdleUnloadMinutes = 3; // Настройки -> Нагрузка на ПК, "через 3 минуты"
        store.Save(chosen);

        Assert.Equal(3, store.Load().Performance.GameIdleUnloadMinutes);
    }

    [Fact]
    public void A_fresh_install_starts_at_fifteen_and_up_to_date()
    {
        var store = new SettingsStore(Path.Combine(_folders.New(), "settings.json"));

        var fresh = store.Load();
        store.Save(fresh);
        var again = store.Load();

        Assert.Equal(15, again.Performance.GameIdleUnloadMinutes);
        Assert.Equal(AppSettings.CurrentSettingsVersion, again.SettingsVersion);
    }
}
