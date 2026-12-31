using System.Security.Cryptography;
using System.Text.Json;

namespace Glossa.Core.Updates;

/// <summary>
/// Puts the files of one folder over another's so that it can be taken back: <see cref="Stage"/> copies what differs beside
/// the old files (slow, harmless), <see cref="Commit"/> renames old ones away and new ones in (quick; it undoes itself when
/// it fails), <see cref="Undo"/> puts everything back, also from another process after this one was cut short: what it is
/// about to do lies written down beside the old files. Files the new folder does not have are left alone: they may be the
/// user's. A renamed file may still be running or open.
/// </summary>
/// <param name="source">The new files.</param>
/// <param name="target">Where they go.</param>
/// <param name="backup">Where the replaced files wait; on the target's disk, emptied first.</param>
/// <param name="skip">Files of the source that stay out, by their relative path.</param>
/// <param name="patience">How long a file held by something (an antivirus) is tried again.</param>
public sealed class UpdateSwap(string source, string target, string backup, Func<string, bool>? skip = null, TimeSpan? patience = null)
{
    private const string New = ".glossa-new";

    private sealed record Step(string File, bool Replaces);

    private readonly TimeSpan _patience = patience ?? TimeSpan.FromSeconds(15);
    private List<Step> _steps = [];

    /// <summary>The files that differ, after <see cref="Stage"/>.</summary>
    public int Count => _steps.Count;

    /// <summary>What is replaced and what is added. While it is there, <see cref="Undo"/> has something to do.</summary>
    private string Journal => Path.Combine(backup, ".files");

    public void Stage()
    {
        if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
        try
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(source, f)))
            {
                var to = Path.Combine(target, file);
                if (skip?.Invoke(file) == true || Same(Path.Combine(source, file), to)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                _steps.Add(new Step(file, File.Exists(to)));
                SafeFile.Copy(Path.Combine(source, file), to + New);
            }
            Directory.CreateDirectory(backup);
            SafeFile.Write(Journal, JsonSerializer.Serialize(_steps));
        }
        catch
        {
            Unstage();
            throw;
        }
    }

    /// <summary>Takes back <see cref="Stage"/> alone: nothing has been replaced yet.</summary>
    public void Unstage()
    {
        foreach (var step in _steps) DropStaged(step);
    }

    public void Commit()
    {
        try
        {
            foreach (var (file, replaces) in _steps)
            {
                var to = Path.Combine(target, file);
                if (replaces)
                {
                    var old = Path.Combine(backup, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    SafeFile.Patiently(_patience, () => File.Move(to, old, overwrite: true));
                }
                SafeFile.Patiently(_patience, () => File.Move(to + New, to));
            }
        }
        catch
        {
            Undo();
            throw;
        }
    }

    /// <summary>
    /// The folder as it was before <see cref="Commit"/>, however far that got; nothing to do when it is so already. Goes on
    /// past a file that cannot be put back and throws at the end; called again it takes up what is left.
    /// </summary>
    public void Undo()
    {
        if (!File.Exists(Journal)) return;
        List<Exception> failed = [];
        foreach (var step in JsonSerializer.Deserialize<List<Step>>(File.ReadAllText(Journal))!)
        {
            var (to, old) = (Path.Combine(target, step.File), Path.Combine(backup, step.File));
            try
            {
                // An old file not in the backup was never taken away, or is back already.
                if (step.Replaces && File.Exists(old)) SafeFile.Patiently(_patience, () => File.Move(old, to, overwrite: true));
                else if (!step.Replaces && File.Exists(to)) SafeFile.Patiently(_patience, () => File.Delete(to));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add(e);
            }
            DropStaged(step);
        }
        if (failed.Count > 0) throw new AggregateException("some files could not be put back", failed);
        File.Delete(Journal);
    }

    private void DropStaged(Step step)
    {
        try { File.Delete(Path.Combine(target, step.File + New)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // litter, not a failure
    }

    private static bool Same(string a, string b)
    {
        var (x, y) = (new FileInfo(a), new FileInfo(b));
        if (!y.Exists || x.Length != y.Length) return false;
        using var s = x.OpenRead();
        using var t = y.OpenRead();
        return SHA256.HashData(s).AsSpan().SequenceEqual(SHA256.HashData(t));
    }
}
