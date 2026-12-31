using System.Text.Json;
using System.Text.Json.Serialization;
using Glossa.Core.Logging;

namespace Glossa.Core.Updates;

/// <summary>How a Glossa that was started after its files changed fared.</summary>
public enum UpdateStart
{
    /// <summary>It said it is up.</summary>
    Up,

    /// <summary>It ended before it was up.</summary>
    Died,

    /// <summary>It runs but has not said anything for a long time: it is left alone.</summary>
    Silent,
}

/// <summary>
/// What the running Glossa hands to the new one that installs itself (Glossa.exe --apply-update &lt;file&gt;, started from the
/// unpacked archive): a running program cannot replace its own files. A file, so that later versions may add to it.
/// <para>From the first replaced file until the new version is up the job lies in the updates' folder as «unfinished»: an
/// installation cut short there (the power, a killed process) is taken back by whoever finds it, and nothing that is needed
/// for that is cleared away before.</para>
/// </summary>
/// <param name="Id">Names the signals between the two.</param>
/// <param name="From">The version that is replaced.</param>
/// <param name="To">The version that is installed.</param>
/// <param name="Source">The unpacked new Glossa.</param>
/// <param name="Target">The program's folder.</param>
/// <param name="Data">The folder with the user's data.</param>
/// <param name="Work">The updates' own folder, inside the data.</param>
/// <param name="Logs">The log's folder.</param>
/// <param name="Relaunch">What the program is started with again.</param>
public sealed record UpdateJob(string Id, string From, string To, string Source, string Target, string Data, string Work, string Logs, string[] Relaunch)
{
    /// <summary>The arguments: the installer's, and what the program started again is told (then the job's id; the version that did not make it).</summary>
    public const string Apply = "--apply-update", Updated = "--updated", Failed = "--update-failed";

    /// <summary>The installer sets it: it is running, the old Glossa may go.</summary>
    [JsonIgnore]
    public string ReadySignal => $@"Local\Glossa.Update.{Id}.ready";

    /// <summary>The new version sets it: it is up.</summary>
    [JsonIgnore]
    public string UpSignal => UpSignalOf(Id);

    public static string UpSignalOf(string id) => $@"Local\Glossa.Update.{id}.up";

    private const string DataFolder = "GlossaData";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <summary>Where the replaced program files wait until the new version is up.</summary>
    public static string PreviousProgram(string target) => Path.Combine(target, ".glossa-previous");

    private string PreviousData => Path.Combine(Work, "previous-data");
    private static string PreviousUser(string work) => Path.Combine(work, "previous-user");

    /// <summary>The names of the user's files that are kept; while it is there they are to be put back.</summary>
    private static string Kept(string work) => Path.Combine(PreviousUser(work), ".kept");

    /// <summary>The job of an installation that has begun to replace files and has not ended.</summary>
    public static string UnfinishedFile(string work) => Path.Combine(work, "unfinished.json");

    public static bool IsUnfinished(string work) => File.Exists(UnfinishedFile(work));

    public static UpdateJob? Read(string file) => JsonSerializer.Deserialize<UpdateJob>(File.ReadAllText(file));

    public void Write(string file) => SafeFile.Write(file, JsonSerializer.Serialize(this));

    /// <summary>
    /// Installs, starts the new version, and goes back to the old one if the new one does not come up: its files, and the
    /// library and settings as they were (the new version may have changed them on its way). An installation that was cut
    /// short is only taken back. Returns whether the new version is in.
    /// </summary>
    /// <param name="start">Starts the program with these arguments and waits until it is up, or gone.</param>
    /// <param name="restart">Starts the old one again, without waiting.</param>
    /// <param name="log">The program's own log.</param>
    /// <param name="patience">How long a held file is tried again.</param>
    public bool Run(Func<string[], UpdateStart> start, Action<string[]> restart, ILog log, TimeSpan? patience = null)
    {
        var program = new UpdateSwap(Source, Target, PreviousProgram(Target), f => f.StartsWith(DataFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), patience);
        // The whole archive brings models and dictionaries: they go where the data is, not beside the program.
        var data = new UpdateSwap(Path.Combine(Source, DataFolder), Data, PreviousData, patience: patience);
        if (IsUnfinished(Work))
        {
            log.Warn($"update {From} -> {To}: it was cut short, going back");
            return GoBack();
        }
        try
        {
            if (Directory.Exists(PreviousData)) Directory.Delete(PreviousData, recursive: true); // of an earlier update
            KeepUserFiles();
            if (Directory.Exists(Path.Combine(Source, DataFolder))) data.Stage();
            program.Stage();
            Write(UnfinishedFile(Work));
            log.Info($"update {From} -> {To}: {program.Count} program files, {data.Count} data files");
            data.Commit();
            program.Commit();
        }
        catch (Exception e)
        {
            log.Error($"update {From} -> {To}: the files were not replaced", e);
            return GoBack();
        }

        var began = Started(start, [.. Relaunch, Updated, Id], log);
        if (began != UpdateStart.Died)
        {
            log.Info($"update {From} -> {To}: {(began == UpdateStart.Up ? "the new version is up" : "the new version runs but has not reported, left alone")}");
            Confirm(Work, log); // it has done so itself when it is up
            return true;
        }
        log.Warn($"update {From} -> {To}: the new version ended before it was up, going back");
        return GoBack();

        bool GoBack()
        {
            var whole = true;
            // Not unfinished: it failed before the first file was replaced, only the copies beside the old ones go.
            Action[] steps = IsUnfinished(Work) ? [program.Undo, data.Undo, () => RestoreUserFiles(Data, Work, patience)] : [program.Unstage, data.Unstage];
            foreach (var step in steps)
            {
                try
                {
                    step();
                }
                catch (Exception e) when (e is AggregateException or IOException or UnauthorizedAccessException)
                {
                    log.Error("update: going back", e);
                    whole = false;
                }
            }
            if (whole) Confirm(Work, log); // else the next start, or the next sign-in to Windows, takes it up again
            restart([.. Relaunch, Failed, To]);
            return false;
        }
    }

    private static UpdateStart Started(Func<string[], UpdateStart> start, string[] args, ILog log)
    {
        try
        {
            return start(args);
        }
        catch (Exception e)
        {
            log.Error("update: the new version could not be started", e);
            return UpdateStart.Died;
        }
    }

    /// <summary>
    /// The files stay as they are now. The new version says so itself, before the user can do anything in it: from then on
    /// nobody may put the library back over what is added.
    /// </summary>
    public static void Confirm(string work, ILog log)
    {
        foreach (var file in new[] { Kept(work), UnfinishedFile(work) })
        {
            try
            {
                if (File.Exists(file)) SafeFile.Patiently(Patience, () => File.Delete(file));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Error($"update: {file} could not be deleted", e);
            }
        }
    }

    private const string Library = "library.db";

    /// <summary>What a new version may change by itself when it starts: the library (its schema) and the settings.</summary>
    private static readonly string[] UserFiles = [Library, Library + "-wal", Library + "-shm", "settings.json"];

    private void KeepUserFiles()
    {
        var folder = PreviousUser(Work);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        var there = UserFiles.Where(f => File.Exists(Path.Combine(Data, f))).ToArray();
        foreach (var file in there) SafeFile.Copy(Path.Combine(Data, file), Path.Combine(folder, file));
        SafeFile.Write(Kept(Work), JsonSerializer.Serialize(there));
    }

    /// <summary>
    /// The library and the settings as they were kept; nothing when they are not to be put back. Until it gets through to the
    /// end nobody may open the library. Can be repeated from any point.
    /// </summary>
    public static void RestoreUserFiles(string data, string work, TimeSpan? patience = null)
    {
        if (!File.Exists(Kept(work))) return;
        var kept = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Kept(work)))!;
        var wait = patience ?? Patience;
        // The newer version's log goes first: SQLite would play it into the older library put beside it.
        foreach (var file in UserFiles.Where(f => f.StartsWith(Library + "-", StringComparison.Ordinal) || !kept.Contains(f)))
            if (Path.Combine(data, file) is var live && File.Exists(live)) SafeFile.Patiently(wait, () => File.Delete(live));
        foreach (var file in kept)
        {
            var (copy, live) = (Path.Combine(data, file + ".glossa-new"), Path.Combine(data, file));
            SafeFile.Copy(Path.Combine(PreviousUser(work), file), copy);
            SafeFile.Patiently(wait, () => File.Move(copy, live, overwrite: true));
        }
        SafeFile.Patiently(wait, () => File.Delete(Kept(work)));
    }

    /// <summary>
    /// Clears what an update left behind, some time after the new version is up; nothing while one is unfinished. Never
    /// throws: litter waits for the next time.
    /// </summary>
    public static bool CleanUp(string target, string work)
    {
        if (IsUnfinished(work)) return false;
        try
        {
            foreach (var folder in new[] { PreviousProgram(target), work })
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
