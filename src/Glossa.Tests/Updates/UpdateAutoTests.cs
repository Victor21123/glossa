using Glossa.Core.Config;
using Glossa.Core.Updates;

namespace Glossa.Tests.Updates;

/// <summary>«Автообновление Glossa»: which version installs itself, and at which moment.</summary>
public sealed class UpdateAutoTests
{
    private static readonly AppVersion Running = AppVersion.Parse("0.2.0")!.Value;
    private static readonly UpdateMoment Unused = new(false, false, false, false, false, TimeSpan.FromMinutes(10));

    private static UpdateSettings Found(string version, bool on = true, string tried = "") =>
        new() { CheckForUpdates = on, LatestVersion = version, TriedVersion = tried };

    [Fact]
    public void A_newer_version_installs_itself_while_the_tick_is_on()
    {
        Assert.Equal("0.3.0", UpdateAuto.Next(Found("0.3.0"), Running)?.Version);
        Assert.Null(UpdateAuto.Next(Found("0.3.0", on: false), Running));
        Assert.Null(UpdateAuto.Next(Found("0.2.0"), Running));
        Assert.Null(UpdateAuto.Next(Found(""), Running));
    }

    [Fact]
    public void A_version_is_tried_once_and_the_next_one_again()
    {
        Assert.Null(UpdateAuto.Next(Found("0.3.0", tried: "0.3.0"), Running));
        Assert.Null(UpdateAuto.Next(Found("0.3.0", tried: "v0.3.0"), Running));
        Assert.Equal("0.3.1", UpdateAuto.Next(Found("0.3.1", tried: "0.3.0"), Running)?.Version);
        Assert.Equal("0.3.0", UpdateAuto.Next(Found("0.3.0", tried: "what is this"), Running)?.Version);
    }

    [Fact]
    public void Glossa_restarts_only_when_nobody_will_miss_it()
    {
        Assert.True(UpdateAuto.MayRestart(Unused));
        Assert.False(UpdateAuto.MayRestart(Unused with { WindowOpen = true }));
        Assert.False(UpdateAuto.MayRestart(Unused with { CardOpen = true }));
        Assert.False(UpdateAuto.MayRestart(Unused with { Working = true }));
        Assert.False(UpdateAuto.MayRestart(Unused with { FullScreen = true }));
        Assert.False(UpdateAuto.MayRestart(Unused with { InGame = true }));
        Assert.False(UpdateAuto.MayRestart(Unused with { SinceUse = TimeSpan.FromMinutes(9.9) }));
    }

    [Fact]
    public void The_download_waits_for_the_game_to_end_but_not_for_the_window()
    {
        Assert.True(UpdateAuto.MayDownload(Unused with { WindowOpen = true, SinceUse = TimeSpan.Zero }));
        Assert.False(UpdateAuto.MayDownload(Unused with { FullScreen = true }));
        Assert.False(UpdateAuto.MayDownload(Unused with { InGame = true }));
    }

    [Fact]
    public void Only_a_lost_line_or_a_held_file_is_tried_again_by_itself() =>
        Assert.Equal([UpdateProblem.Offline, UpdateProblem.Unfinished], Enum.GetValues<UpdateProblem>().Where(UpdateAuto.IsPassing));
}
