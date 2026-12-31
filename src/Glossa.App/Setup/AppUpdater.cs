using Glossa.Core.Config;
using Glossa.Core.Llm;
using Glossa.Core.Logging;
using Glossa.Core.Updates;

namespace Glossa.App.Setup;

/// <summary>How far «Обновить» has got.</summary>
public enum UpdateStage
{
    /// <summary>Nothing was asked for.</summary>
    Idle,

    /// <summary>The archive is on its way, being checked or unpacked.</summary>
    Downloading,

    /// <summary>Everything is ready; the window is not in front, so the restart waits for a click: never in the middle of a game.</summary>
    Ready,

    /// <summary>The new version is being started; Glossa is about to go.</summary>
    Restarting,

    /// <summary>It did not go through (<see cref="AppUpdater.Problem"/>).</summary>
    Failed,
}

/// <summary>
/// «Обновить» (decided 2026-12-31): downloads the new version, checks its signature, then hands over to it
/// (<see cref="UpdateApply"/>) and quits. Lives with the app, not the window: a download goes on while the window is closed.
/// With «Автообновление Glossa» on the app starts it by itself (<see cref="Auto"/>) and picks the moment to restart.
/// Everything here runs on the UI thread.
/// </summary>
/// <param name="download">The network and the checks.</param>
/// <param name="current">The running version.</param>
/// <param name="log">The log.</param>
/// <param name="inFront">Whether the user is in Glossa's window now: then it restarts by itself.</param>
/// <param name="windowOpen">Whether the window is open: the new version opens it again.</param>
/// <param name="quit">Ends this Glossa.</param>
public sealed class AppUpdater(UpdateDownload download, AppVersion current, ILog log, Func<bool> inFront, Func<bool> windowOpen, Action quit)
{
    private CancellationTokenSource? _cancel;
    private string? _unpacked;

    /// <summary>The updates' own folder: the archive, the unpacked version, what was replaced.</summary>
    public static string Work => Path.Combine(DataPaths.Root, "updates");

    /// <summary>The folder Glossa runs from.</summary>
    public static string Program => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    public UpdateStage Stage { get; private set; }

    /// <summary>The version it is about; null while nothing was asked for.</summary>
    public PendingUpdate? Update { get; private set; }

    /// <summary>How much of the archive has come; null before the first bytes and after the last.</summary>
    public ModelProgress? Progress { get; private set; }

    public UpdateProblem Problem { get; private set; }

    /// <summary>Glossa does it by itself: the window says nothing about it until the user asks (<see cref="TakeOver"/>).</summary>
    public bool Auto { get; private set; }

    /// <summary>The window has shown this stage and the user has closed it: it does not come up by itself again.</summary>
    public bool Told { get; private set; }

    /// <summary>The stage or the progress has changed.</summary>
    public event Action? Changed;

    /// <summary>«Обновить» and «Повторить»; <paramref name="auto"/> - Glossa itself, then it stops at <see cref="UpdateStage.Ready"/>.</summary>
    public async Task StartAsync(PendingUpdate update, bool auto = false)
    {
        if (Stage is UpdateStage.Downloading or UpdateStage.Restarting) return;
        (Update, Auto) = (update, auto);
        using var cancel = _cancel = new CancellationTokenSource();
        Go(UpdateStage.Downloading);
        try
        {
            if (AppVersion.Parse(update.Version) is not { } wanted) throw new UpdateException(UpdateProblem.NoPackage, $"not a version: {update.Version}");
            // Its folder holds what the unfinished one goes back with.
            if (UpdateJob.IsUnfinished(Work)) throw new UpdateException(UpdateProblem.Unfinished, "the last one has not been taken back to the end");
            CheckWritable();
            log.Info($"update {current} -> {wanted}: started");
            var manifest = await download.ManifestAsync(wanted, current, cancel.Token);
            var progress = new Progress<ModelProgress>(p =>
            {
                if (Stage != UpdateStage.Downloading) return; // a late report
                Progress = p;
                Changed?.Invoke();
            });
            _unpacked = await download.PrepareAsync(manifest, UpdateManifest.CurrentData, Work, progress, cancel.Token);
            log.Info($"update {current} -> {wanted}: {manifest.For(UpdateManifest.CurrentData).File} is checked and unpacked");
            cancel.Token.ThrowIfCancellationRequested(); // «Отмена» while it was being unpacked
            if (Auto) UpdateDownload.Keep(manifest, Work); // no quiet moment today: the next start installs it
            if (!Auto && inFront()) await RestartAsync();
            else Go(UpdateStage.Ready);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            log.Info("update: cancelled");
            Go(UpdateStage.Idle);
        }
        catch (Exception e)
        {
            Fail(e);
        }
        finally
        {
            _cancel = null;
        }
    }

    /// <summary>The user has pressed «Обновить» for what Glossa is already doing by itself: from here on it is told in the window.</summary>
    public void TakeOver() => Auto = false;

    /// <summary>«Отмена»: what has come stays on the disk, the next try goes on from there.</summary>
    public void Cancel()
    {
        if (_cancel is not { } running) return;
        Cancelled = DateTime.UtcNow;
        running.Cancel();
    }

    /// <summary>When a download was last cancelled (UTC): it is not begun again by itself right after.</summary>
    public DateTime? Cancelled { get; private set; }

    /// <summary>The user has closed the window's notice of this stage.</summary>
    public void Dismiss()
    {
        Told = true;
        if (Stage == UpdateStage.Failed) Go(UpdateStage.Idle);
    }

    /// <summary>«Перезапустить»: starts the new version, which waits for this one to end, replaces its files and opens it again.</summary>
    public async Task RestartAsync()
    {
        if (_unpacked is not { } unpacked || Update is not { } update || Stage == UpdateStage.Restarting) return;
        Go(UpdateStage.Restarting);
        try
        {
            var job = new UpdateJob(Guid.NewGuid().ToString("N"), current.ToString(), update.Version, unpacked, Program, DataPaths.Root, Work, DataPaths.Logs,
                windowOpen() ? [] : ["--tray"]);
            var file = Path.Combine(Work, "job.json");
            job.Write(file);
            // Until the new version has answered, this one stays: a build that cannot start here (no .NET it needs) must not leave the user without Glossa.
            if (!await Task.Run(() => UpdateApply.Launch(job, file)))
                throw new UpdateException(UpdateProblem.NotInstalled, $"{update.Version} does not start on this PC");
            log.Info($"update {current} -> {update.Version}: handing over");
            quit();
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    /// <summary>
    /// The start of Glossa, before anything is loaded: a version downloaded earlier that found no quiet moment is handed over
    /// to at once. False when there is none, or it cannot be done: then this start goes on as ever.
    /// </summary>
    /// <param name="tried">Notes the version as tried, before anything can go wrong with it.</param>
    public static bool AtStart(UpdateDownload download, UpdateSettings updates, AppVersion current, ILog log, string[] relaunch, Action<string> tried)
    {
        try
        {
            if (UpdateAuto.Next(updates, current) is not { } next || UpdateJob.IsUnfinished(Work)
                || download.Ready(Work, current, UpdateManifest.CurrentData) is not { } manifest || manifest.Version != next.Version) return false;
            log.Info($"update {current} -> {next.Version}: downloaded earlier, installing at the start");
            tried(next.Version);
            CheckWritable();
            var unpacked = Task.Run(() => download.PrepareAsync(manifest, UpdateManifest.CurrentData, Work, null, CancellationToken.None)).GetAwaiter().GetResult();
            var job = new UpdateJob(Guid.NewGuid().ToString("N"), current.ToString(), next.Version, unpacked, Program, DataPaths.Root, Work, DataPaths.Logs, relaunch);
            var file = Path.Combine(Work, "job.json");
            job.Write(file);
            if (UpdateApply.Launch(job, file)) return true;
            log.Warn($"update: {next.Version} does not start on this PC");
        }
        catch (Exception e)
        {
            log.Error("update at the start", e); // whatever it is, the Glossa that is here must open
        }
        return false;
    }

    /// <summary>The new version was put back (<see cref="UpdateJob.Failed"/>): the window tells.</summary>
    public void WasUndone(string version)
    {
        Update = new PendingUpdate(version, UpdateCheck.ReleasesPage);
        Fail(UpdateJob.IsUnfinished(Work)
            ? new UpdateException(UpdateProblem.Unfinished, $"{version} was not installed, {current} is back but for some files")
            : new UpdateException(UpdateProblem.NotInstalled, $"{version} was not installed, {current} is back"));
    }

    private void Fail(Exception e)
    {
        Problem = (e as UpdateException)?.Problem ?? UpdateProblem.Other;
        if (e is UpdateException) log.Warn($"update: {Problem} ({e.Message})");
        else log.Error("update", e);
        Go(UpdateStage.Failed);
    }

    private void Go(UpdateStage stage)
    {
        (Stage, Progress, Told) = (stage, null, false);
        Changed?.Invoke();
    }

    /// <summary>Asked before the download: a folder like Program Files would refuse the new files only after it.</summary>
    private static void CheckWritable()
    {
        var probe = Path.Combine(Program, ".glossa-write");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            throw new UpdateException(UpdateProblem.NoRights, $"{Program}: {e.Message}", e);
        }
    }
}
