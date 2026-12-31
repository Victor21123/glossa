using Glossa.Core.Config;

namespace Glossa.Core.Updates;

/// <summary>What Glossa and the PC are busy with, as far as a restart would be noticed.</summary>
/// <param name="WindowOpen">Glossa's window or the first-run wizard is open, a minimized one too.</param>
/// <param name="CardOpen">A card, a still frame or the live translation is on the screen.</param>
/// <param name="Working">A model is being downloaded or loaded, or is kept in memory by hand.</param>
/// <param name="FullScreen">Something runs in full screen: a game, a film, a presentation.</param>
/// <param name="InGame">The program of the last lookup is in front.</param>
/// <param name="SinceUse">Since the last lookup or translation, or since the start.</param>
public readonly record struct UpdateMoment(bool WindowOpen, bool CardOpen, bool Working, bool FullScreen, bool InGame, TimeSpan SinceUse);

/// <summary>
/// «Автообновление Glossa» (decided 2026-12-31): with the tick on, a new version is downloaded and installed without a
/// click. The restart takes seconds, but Alt+Q is dead for them, so it waits until Glossa sits unused beside the clock;
/// what did not get such a moment is installed at the next start. Each version is tried once: one that does not come up
/// here is only offered in the window from then on, not tried at every start.
/// </summary>
public static class UpdateAuto
{
    /// <summary>How long Glossa must have been unused.</summary>
    public static readonly TimeSpan Unused = TimeSpan.FromMinutes(10);

    /// <summary>How long a download that found no network is left alone.</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromHours(1);

    /// <summary>The version to install without asking, if any: the tick is on, it is newer and has not been tried yet.</summary>
    public static PendingUpdate? Next(UpdateSettings updates, AppVersion current) =>
        updates.CheckForUpdates && UpdateCheck.Pending(updates, current) is { } pending
        && AppVersion.Parse(updates.TriedVersion)?.ToString() != pending.Version ? pending : null;

    /// <summary>Whether the download may run now: not beside a game.</summary>
    public static bool MayDownload(UpdateMoment now) => !now.FullScreen && !now.InGame;

    /// <summary>Whether Glossa may restart now without anyone missing it.</summary>
    public static bool MayRestart(UpdateMoment now, TimeSpan? unused = null) =>
        now is { WindowOpen: false, CardOpen: false, Working: false, FullScreen: false, InGame: false } && now.SinceUse >= (unused ?? Unused);

    /// <summary>Whether a download that failed is worth another try by itself; anything but a lost line is for the user to see.</summary>
    public static bool IsPassing(UpdateProblem problem) => problem is UpdateProblem.Offline or UpdateProblem.Unfinished;
}
