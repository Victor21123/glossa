using System.Text;

namespace Glossa.Core.Updates;

/// <summary>File steps an update must be able to rely on after a power cut, and with an antivirus looking at the same files.</summary>
internal static class SafeFile
{
    /// <summary>A copy that is on the disk, not only in Windows' cache, when this returns: it is renamed into place afterwards.</summary>
    public static void Copy(string from, string to)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        source.CopyTo(copy, 1 << 16);
        copy.Flush(flushToDisk: true);
    }

    /// <summary>The whole text or nothing: never half a file under this name.</summary>
    public static void Write(string file, string text)
    {
        var draft = file + ".draft";
        using (var stream = new FileStream(draft, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }
        File.Move(draft, file, overwrite: true);
    }

    /// <summary>Tries a step again while something holds the file.</summary>
    public static void Patiently(TimeSpan patience, Action step)
    {
        var until = DateTime.UtcNow + patience;
        while (true)
        {
            try
            {
                step();
                return;
            }
            catch (Exception e) when (e is (IOException or UnauthorizedAccessException) and not (FileNotFoundException or DirectoryNotFoundException) && DateTime.UtcNow < until)
            {
                Thread.Sleep(150);
            }
        }
    }
}
