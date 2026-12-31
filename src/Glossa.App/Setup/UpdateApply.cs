using System.ComponentModel;
using System.Diagnostics;
using Glossa.Core.Logging;
using Glossa.Core.Updates;
using Microsoft.Win32;

namespace Glossa.App.Setup;

/// <summary>
/// The new Glossa installing itself: Glossa.exe --apply-update &lt;job&gt; &lt;process&gt;, started from the folder it was unpacked
/// into, without WPF or a window. Tells the running one it is here, waits for it to end, replaces the program's files and
/// starts it again (<see cref="UpdateJob.Run"/> has the order and the way back). Reads its places from the job, never from
/// <c>DataPaths</c>: beside this exe there may be a GlossaData of the archive.
/// <para>The same start finishes an installation that was cut short: Windows does it at the next sign-in, or a Glossa that
/// finds one (<see cref="Launch"/>).</para>
/// </summary>
public static class UpdateApply
{
    private static readonly TimeSpan AnswerPatience = TimeSpan.FromSeconds(20), StartPatience = TimeSpan.FromMinutes(2);
    private static readonly string Installing = @"Global\Glossa.Updating" + Program.Copy;

    /// <summary>The program's files are being replaced right now: another Glossa must not start among them.</summary>
    public static bool InProgress
    {
        get
        {
            if (!Mutex.TryOpenExisting(Installing, out var held)) return false;
            held.Dispose();
            return true;
        }
    }

    /// <param name="file">The job.</param>
    /// <param name="starter">The Glossa that started this one and must end first; 0 when Windows did.</param>
    public static int Run(string file, int starter)
    {
        if (!File.Exists(file) || UpdateJob.Read(file) is not { } job) return 1; // settled meanwhile
        var log = new FileLogger(job.Logs);
        try
        {
            using var installing = new Mutex(false, Installing, out var alone);
            if (!alone) return 1;
            using var owner = Open(starter); // before it is told to go: its number may be another program's afterwards
            Signal(job.ReadySignal);
            owner?.WaitForExit(); // however long: it may still be closing, and nothing is touched under it
            AtSignIn(job, UpdateJob.UnfinishedFile(job.Work), log);
            var done = job.Run(args => StartAndWatch(job, args), args => Start(job, args).Dispose(), log);
            if (!UpdateJob.IsUnfinished(job.Work)) AtSignIn(job, null, log);
            return done ? 0 : 1;
        }
        catch (Exception e)
        {
            log.Error($"update {job.From} -> {job.To}", e);
            return 1;
        }
    }

    /// <summary>
    /// Starts the installer and waits until it answers; the caller then ends. False when it cannot run here (no .NET it
    /// needs, files gone) or another one is at work: nothing has been touched.
    /// </summary>
    public static bool Launch(UpdateJob job, string file)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, job.ReadySignal);
        using var installer = Process.Start(new ProcessStartInfo(Path.Combine(job.Source, UpdateDownload.Program))
        {
            UseShellExecute = false,
            WorkingDirectory = job.Source,
            ArgumentList = { UpdateJob.Apply, file, Environment.ProcessId.ToString() },
        })!;
        for (var until = DateTime.UtcNow + AnswerPatience; DateTime.UtcNow < until;)
        {
            if (ready.WaitOne(100)) return true;
            if (installer.HasExited) return false;
        }
        installer.Kill();
        return false;
    }

    /// <summary>Sets a signal someone waits for; nobody waiting is no error.</summary>
    public static void Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var signal)) return;
        using (signal) signal.Set();
    }

    /// <summary>
    /// Has Windows take the installation up at the next sign-in, or not any more (null). For the power going between two
    /// files: a Glossa of half old, half new files may not start to see to it itself.
    /// </summary>
    private static void AtSignIn(UpdateJob job, string? file, ILog log)
    {
        var name = "Glossa.Update" + Program.Copy;
        var command = $"\"{Path.Combine(job.Source, UpdateDownload.Program)}\" {UpdateJob.Apply} \"{file}\"";
        try
        {
            using var once = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\RunOnce");
            if (file is null) once.DeleteValue(name, throwOnMissingValue: false);
            else if (command.Length <= 260) once.SetValue(name, command); // Windows does not run a longer one
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            log.Warn($"update: the registry refused ({e.Message}); the installation goes on without it");
        }
    }

    private static UpdateStart StartAndWatch(UpdateJob job, string[] args)
    {
        using var up = new EventWaitHandle(false, EventResetMode.ManualReset, job.UpSignal);
        using var glossa = Start(job, args);
        for (var until = DateTime.UtcNow + StartPatience; DateTime.UtcNow < until;)
        {
            if (up.WaitOne(200)) return UpdateStart.Up;
            if (glossa.HasExited) return up.WaitOne(0) ? UpdateStart.Up : UpdateStart.Died;
        }
        return UpdateStart.Silent;
    }

    private static Process Start(UpdateJob job, string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(job.Target, UpdateDownload.Program)) { UseShellExecute = false, WorkingDirectory = job.Target };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info)!;
    }

    private static Process? Open(int id)
    {
        try
        {
            return id == 0 ? null : Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            return null; // gone already
        }
    }

    /// <summary>
    /// A start that finds an installation cut short (<see cref="UpdateJob.IsUnfinished"/>): it is taken back before the
    /// library is opened. False when this Glossa has to end: the installer goes on and starts it again, or the library
    /// cannot be put back yet (<paramref name="blocked"/>).
    /// </summary>
    /// <param name="undone">Started by an installer that has just tried it: only what the library needs is tried again.</param>
    public static bool Settle(string data, string work, string target, bool undone, ILog log, out bool blocked)
    {
        blocked = false;
        if (!UpdateJob.IsUnfinished(work)) return true;
        var own = false;
        try
        {
            var file = UpdateJob.UnfinishedFile(work);
            var job = UpdateJob.Read(file)!;
            own = string.Equals(job.Target, target, StringComparison.OrdinalIgnoreCase);
            if (own && !undone && File.Exists(Path.Combine(job.Source, UpdateDownload.Program)))
            {
                log.Warn($"update {job.From} -> {job.To}: found cut short");
                if (Launch(job, file) || InProgress) return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or System.Text.Json.JsonException)
        {
            log.Error("update: the unfinished one", e);
        }
        try
        {
            UpdateJob.RestoreUserFiles(data, work);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Error("update: the library and settings were not put back", e);
            blocked = true;
            return false;
        }
        // Nothing is left that could take the program's files back, and they do run: that is how they stay.
        if (own && !undone) UpdateJob.Confirm(work, log);
        return true;
    }
}
