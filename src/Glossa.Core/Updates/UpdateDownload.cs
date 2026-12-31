using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using Glossa.Core.Llm;

namespace Glossa.Core.Updates;

/// <summary>Why «Обновить» could not go through.</summary>
public enum UpdateProblem
{
    /// <summary>GitHub did not answer, or the connection broke.</summary>
    Offline,

    /// <summary>The release has no files for updating from inside the app.</summary>
    NoPackage,

    /// <summary>The release's description is not signed by the author, or is of another version.</summary>
    NotSigned,

    /// <summary>The archive is not the one that was signed, or is not a Glossa.</summary>
    Damaged,

    /// <summary>The program's folder cannot be written to.</summary>
    NoRights,

    /// <summary>The disk is full.</summary>
    NoSpace,

    /// <summary>The new version does not start on this PC, or its files could not be put in place: the old one stays.</summary>
    NotInstalled,

    /// <summary>An earlier installation has not been taken back to the end: some old files are held by another program.</summary>
    Unfinished,

    /// <summary>Anything else; the log has it.</summary>
    Other,
}

/// <summary>An update that did not go through; the message is for the log, the window's words are <see cref="UpdateTexts.For(UpdateProblem)"/>.</summary>
public sealed class UpdateException(UpdateProblem problem, string message, Exception? inner = null) : Exception(message, inner)
{
    public UpdateProblem Problem => problem;
}

/// <summary>
/// Gets a release ready to be installed: its signed description, the archive it names (through the system proxy, then
/// directly; a broken download goes on from where it stopped), the check of its bytes, and the unpacked new Glossa.
/// Touches nothing but its own folder.
/// </summary>
/// <param name="proxied">A client that goes through the system proxy; follows redirects (GitHub hands files out from another address).</param>
/// <param name="direct">The same without the proxy.</param>
/// <param name="publicKey">Whose signature counts; tests pass their own.</param>
/// <param name="versionOf">Reads the version of a program file; tests pass their own.</param>
public sealed class UpdateDownload(HttpClient proxied, HttpClient direct, string publicKey = UpdateKey.Public, Func<string, string?>? versionOf = null)
{
    private static readonly TimeSpan ManifestTimeout = TimeSpan.FromSeconds(15);
    private const int DiskFull = unchecked((int)0x80070070), HandleDiskFull = unchecked((int)0x80070027);

    /// <summary>The program's own file in every archive: its version is the archive's.</summary>
    public const string Program = "Glossa.exe", Library = "Glossa.dll";

    /// <summary>The signed description of <paramref name="wanted"/>: of that very version, and newer than <paramref name="current"/>.</summary>
    public async Task<UpdateManifest> ManifestAsync(AppVersion wanted, AppVersion current, CancellationToken ct)
    {
        var version = wanted.ToString();
        var url = UpdateCheck.FileUrl(version, UpdateManifest.FileName(version));
        string? text;
        try
        {
            text = await TextAsync(proxied, url, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (IsLine(e, ct))
        {
            try
            {
                text = await TextAsync(direct, url, ct).ConfigureAwait(false);
            }
            catch (Exception e2) when (IsLine(e2, ct))
            {
                throw new UpdateException(UpdateProblem.Offline, $"{url}: {e.Message}; {e2.Message}", e2);
            }
        }
        if (text is null) throw new UpdateException(UpdateProblem.NoPackage, $"{url}: 404");
        if (UpdateManifest.Read(text, publicKey) is not { } manifest) throw new UpdateException(UpdateProblem.NotSigned, $"{url}: the signature does not hold");
        if (manifest.Version != version || !(wanted > current))
            throw new UpdateException(UpdateProblem.NotSigned, $"{url} describes {manifest.Version}, asked for {version}, running {current}");
        return manifest;
    }

    private const string ReadyFile = "ready.json";

    /// <summary>
    /// Leaves a downloaded version for the next start (<see cref="Ready"/>): its signed description beside its archive.
    /// </summary>
    public static void Keep(UpdateManifest manifest, string folder)
    {
        if (manifest.Signed is { } signed) SafeFile.Write(Path.Combine(folder, ReadyFile), signed);
    }

    /// <summary>
    /// The version left by <see cref="Keep"/>, or null: described by the author's signature, newer than <paramref name="current"/>,
    /// its archive there in full. <see cref="PrepareAsync"/> then needs no network. It is given out once: the note goes.
    /// </summary>
    public UpdateManifest? Ready(string folder, AppVersion current, int data)
    {
        var note = Path.Combine(folder, ReadyFile);
        if (!File.Exists(note)) return null;
        var manifest = UpdateManifest.Read(File.ReadAllText(note), publicKey);
        File.Delete(note);
        return manifest is not null && AppVersion.Parse(manifest.Version) > current
            && new FileInfo(Path.Combine(folder, manifest.For(data).File)) is { Exists: true } zip && zip.Length == manifest.For(data).Size ? manifest : null;
    }

    /// <summary>The archive for this data set, checked and unpacked under <paramref name="folder"/>. Returns the folder with the new Glossa.exe.</summary>
    public async Task<string> PrepareAsync(UpdateManifest manifest, int data, string folder, IProgress<ModelProgress>? progress, CancellationToken ct)
    {
        var package = manifest.For(data);
        var fetching = false;
        try
        {
            Directory.CreateDirectory(folder);
            KeepOnly(folder, package.File);
            fetching = true;
            var zip = await new ModelDownloader(proxied, direct)
                .DownloadAsync(UpdateCheck.FileUrl(manifest.Version, package.File), package.File, package.Size, package.Sha256, folder, progress, ct).ConfigureAwait(false);
            fetching = false;
            // A file left from an earlier try is taken by its size alone: what is unpacked is always checked here.
            if (await ModelDownloader.HashAsync(zip, ct).ConfigureAwait(false) != package.Sha256)
            {
                File.Delete(zip);
                throw new UpdateException(UpdateProblem.Damaged, $"{package.File}: the SHA-256 is not the signed one");
            }
            var unpacked = Path.Combine(folder, "new");
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, unpacked, overwriteFiles: true), ct).ConfigureAwait(false);
            // The whole archive has one folder at its top, the small one has none.
            var root = File.Exists(Path.Combine(unpacked, Program)) ? unpacked : Path.Combine(unpacked, "Glossa");
            if (!File.Exists(Path.Combine(root, Program)) || !File.Exists(Path.Combine(root, Library)))
                throw new UpdateException(UpdateProblem.Damaged, $"{package.File} has no {Program}");
            var version = AppVersion.Parse(AppVersion.Strip((versionOf ?? VersionOf)(Path.Combine(root, Library))));
            if (version?.ToString() != manifest.Version)
                throw new UpdateException(UpdateProblem.Damaged, $"{package.File} holds version {version}, not {manifest.Version}");
            return root;
        }
        catch (Exception e) when (e is not (UpdateException or OperationCanceledException) || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException(ProblemOf(e, fetching), $"{package.File}: {e.Message}", e);
        }
    }

    /// <summary>What an error of the network or the disk means for the user.</summary>
    private static UpdateProblem ProblemOf(Exception e, bool fetching) => e switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => UpdateProblem.NoPackage,
        HttpRequestException or OperationCanceledException => UpdateProblem.Offline,
        IOException { HResult: DiskFull or HandleDiskFull } => UpdateProblem.NoSpace,
        IOException when fetching => UpdateProblem.Offline, // a connection cut in the middle of the file is a plain IOException
        InvalidDataException => UpdateProblem.Damaged,
        UnauthorizedAccessException => UpdateProblem.NoRights,
        _ => UpdateProblem.Other,
    };

    /// <summary>Whatever an earlier update left in the folder goes; the archive being fetched and its unfinished part stay.</summary>
    private static void KeepOnly(string folder, string file)
    {
        foreach (var old in Directory.EnumerateFiles(folder))
            if (Path.GetFileName(old) is var name && name != file && name != file + ".part") File.Delete(old);
        foreach (var old in Directory.EnumerateDirectories(folder)) Directory.Delete(old, recursive: true);
    }

    private static string? VersionOf(string file) => FileVersionInfo.GetVersionInfo(file).ProductVersion;

    /// <summary>A small text file; null when GitHub says there is none.</summary>
    private static async Task<string?> TextAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ManifestTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "Glossa/" + AppVersion.Current);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        var bytes = new byte[UpdateManifest.MaxBytes + 1];
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, limit.Token).ConfigureAwait(false);
        return Encoding.UTF8.GetString(bytes, 0, length); // one longer than the limit is refused by the reader
    }

    /// <summary>The line's fault, not the user's «Отмена».</summary>
    private static bool IsLine(Exception e, CancellationToken ct) =>
        e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested);
}
