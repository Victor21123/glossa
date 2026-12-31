using Glossa.Core.Config;

namespace Glossa.Tests.Config;

public class SettingsStoreTests
{
    [Fact]
    public void Writers_on_several_threads_never_collide_on_the_temp_file()
    {
        using var folders = new TestFolders();
        var store = new SettingsStore(Path.Combine(folders.New(), "settings.json"));
        var settings = new AppSettings();

        // The settings window, the tray, the hotkeys and the update check all save: one temp file, so one writer at a time.
        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        Parallel.For(0, 200, i =>
        {
            try
            {
                store.Save(settings);
            }
            catch (Exception e)
            {
                errors.Add(e);
            }
        });

        Assert.Empty(errors);
        Assert.Equal("Alt+Q", store.Load().Hotkey);
        Assert.False(File.Exists(store.Path + ".tmp"));
    }

    [Fact]
    public void Notifications_are_on_until_the_user_turns_them_off()
    {
        var path = Path.Combine(Path.GetTempPath(), "glossa-notices-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """{"Hotkey": "Alt+W"}"""); // a file from before the setting
            var store = new SettingsStore(path);
            var loaded = store.Load();
            Assert.True(loaded.Notifications);

            loaded.Notifications = false;
            store.Save(loaded);
            Assert.False(store.Load().Notifications);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }
}
