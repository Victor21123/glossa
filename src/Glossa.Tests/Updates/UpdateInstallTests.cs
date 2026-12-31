using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Glossa.Core.Logging;
using Glossa.Core.Updates;

namespace Glossa.Tests.Updates;

/// <summary>«Обновить»: what is accepted from a release, how the files are replaced, and the way back.</summary>
public sealed class UpdateInstallTests : IDisposable
{
    private static readonly AppVersion V1 = AppVersion.Parse("0.1.0")!.Value, V2 = AppVersion.Parse("0.2.0")!.Value;

    private readonly string _dir = Directory.CreateTempSubdirectory("glossa-update-").FullName;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private string PublicKey => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string At(params string[] parts) => Path.Combine([_dir, .. parts]);

    private void Put(string text, params string[] parts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(parts))!);
        File.WriteAllText(At(parts), text);
    }

    private string Read(params string[] parts) => File.ReadAllText(At(parts));

    /// <summary>Every file below a folder with its text, for "nothing has changed".</summary>
    private Dictionary<string, string> Everything(string folder) =>
        Directory.EnumerateFiles(At(folder), "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(At(folder), f), File.ReadAllText);

    private sealed class Quiet : ILog
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
    }

    // ---- the signed description ----

    private static UpdateManifest Manifest(string version = "0.2.0", int data = 1, string? app = null, string? sha = null) =>
        new(version, data, new UpdatePackage(app ?? UpdateManifest.AppFile(version), 100, sha ?? new string('a', 64)), new UpdatePackage(UpdateManifest.FullFile(version), 200, new string('b', 64)));

    [Fact]
    public void A_signed_manifest_reads_back()
    {
        var (made, signed) = (Manifest(), Manifest().Sign(_key));
        var read = UpdateManifest.Read(signed, PublicKey)!;
        Assert.Equal((made.Version, made.Data, made.App, made.Full), (read.Version, read.Data, read.App, read.Full));
        Assert.Equal(signed, read.Signed);
    }

    [Fact]
    public void A_manifest_of_another_key_or_with_a_changed_byte_is_refused()
    {
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Null(UpdateManifest.Read(Manifest().Sign(stranger), PublicKey));

        var signed = Manifest().Sign(_key);
        var changed = signed.Replace(new string('a', 64), new string('c', 64));
        Assert.NotEqual(signed, changed);
        Assert.Null(UpdateManifest.Read(changed, PublicKey));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"manifest":null,"signature":null}""")]
    [InlineData("""{"manifest":"{}","signature":"not base64"}""")]
    [InlineData("""{"manifest":"{}","signature":""}""")]
    public void Anything_else_is_not_a_manifest(string? text) => Assert.Null(UpdateManifest.Read(text, PublicKey));

    [Fact]
    public void Even_signed_it_must_name_its_own_files_and_make_sense()
    {
        Assert.Null(UpdateManifest.Read(Manifest(app: @"..\..\evil.zip").Sign(_key), PublicKey));
        Assert.Null(UpdateManifest.Read(Manifest(app: "Glossa-0.3.0-update.zip").Sign(_key), PublicKey));
        Assert.Null(UpdateManifest.Read(Manifest(sha: "123").Sign(_key), PublicKey));
        Assert.Null(UpdateManifest.Read(Manifest(version: "../0.2.0").Sign(_key), PublicKey));
        Assert.Null(UpdateManifest.Read(Manifest(data: 0).Sign(_key), PublicKey));
        Assert.Null(UpdateManifest.Read((Manifest() with { App = null! }).Sign(_key), PublicKey));
    }

    [Fact]
    public void The_whole_archive_is_taken_only_when_the_data_set_is_newer()
    {
        Assert.Equal(UpdateManifest.AppFile("0.2.0"), Manifest(data: 1).For(1).File);
        Assert.Equal(UpdateManifest.FullFile("0.2.0"), Manifest(data: 2).For(1).File);
        Assert.Equal(UpdateManifest.AppFile("0.2.0"), Manifest(data: 1).For(2).File);
    }

    [Fact]
    public void The_key_built_into_the_app_is_a_key()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateKey.Public), out _);
        Assert.Equal(256, key.KeySize);
        Assert.Null(UpdateManifest.Read(Manifest().Sign(_key), UpdateKey.Public));
    }

    // ---- the download ----

    /// <summary>The release page: files by name; can cut a file off once, as a lost connection does.</summary>
    private sealed class Release : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public List<string> Asked { get; } = [];
        public int? CutAt { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.ToString());
            var name = request.RequestUri.Segments[^1];
            if (!Files.TryGetValue(name, out var bytes)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var from = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
            Stream body = new MemoryStream(bytes, from, bytes.Length - from);
            if (CutAt is { } cut && name.EndsWith(".zip")) (body, CutAt) = (new Broken(bytes, cut), null);
            return Task.FromResult(new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(body) });
        }

        private sealed class Broken(byte[] bytes, int cut) : MemoryStream(bytes, 0, cut)
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
                await base.ReadAsync(buffer, ct) is var n and > 0 ? n : throw new IOException("the connection was reset");
        }
    }

    private sealed class Dead : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new HttpRequestException("unreachable");
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return stream.ToArray();
    }

    private static UpdatePackage Package(string file, byte[] bytes) => new(file, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());

    /// <summary>A release 0.2.0 as tools\release.ps1 makes it; the "version" of a program file is its text.</summary>
    private Release NewRelease(int data = 1, string holds = "0.2.0+abc1234")
    {
        var app = Zip(("Glossa.exe", "new exe"), ("Glossa.dll", holds));
        var full = Zip(("Glossa/Glossa.exe", "new exe"), ("Glossa/Glossa.dll", holds), ("Glossa/GlossaData/models/ocr/a.onnx", "new model"));
        var manifest = new UpdateManifest("0.2.0", data, Package(UpdateManifest.AppFile("0.2.0"), app), Package(UpdateManifest.FullFile("0.2.0"), full));
        return new Release
        {
            Files = { [manifest.App.File] = app, [manifest.Full.File] = full, [UpdateManifest.FileName("0.2.0")] = Encoding.UTF8.GetBytes(manifest.Sign(_key)) },
        };
    }

    private UpdateDownload Download(HttpMessageHandler proxied, HttpMessageHandler? direct = null) =>
        new(new HttpClient(proxied), new HttpClient(direct ?? proxied), PublicKey, File.ReadAllText);

    private async Task<string> GetAsync(UpdateDownload download, int data = 1) =>
        await download.PrepareAsync(await download.ManifestAsync(V2, V1, default), data, At("updates"), null, default);

    /// <summary>A version downloaded but not installed, as «Автообновление» leaves it for the next start.</summary>
    private async Task KeptAsync(UpdateDownload download)
    {
        await GetAsync(download);
        UpdateDownload.Keep(await download.ManifestAsync(V2, V1, default), At("updates"));
    }

    [Fact]
    public async Task A_version_kept_for_the_next_start_is_installed_without_the_network()
    {
        await KeptAsync(Download(NewRelease()));
        var offline = Download(new Dead());

        var manifest = offline.Ready(At("updates"), V1, 1)!;
        Assert.Equal("0.2.0", manifest.Version);
        var unpacked = await offline.PrepareAsync(manifest, 1, At("updates"), null, default);
        Assert.Equal("new exe", File.ReadAllText(Path.Combine(unpacked, "Glossa.exe")));

        Assert.Null(offline.Ready(At("updates"), V1, 1)); // given out once: a start that fails on it does not fail forever
    }

    [Fact]
    public async Task What_is_kept_must_still_be_signed_newer_and_whole()
    {
        var download = Download(NewRelease());
        Assert.Null(download.Ready(At("updates"), V1, 1)); // nothing there

        await KeptAsync(download);
        Assert.Null(download.Ready(At("updates"), V2, 1)); // installed by hand meanwhile

        await KeptAsync(download);
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Put(Manifest().Sign(stranger), "updates", "ready.json");
        Assert.Null(download.Ready(At("updates"), V1, 1));

        await KeptAsync(download);
        File.WriteAllText(At("updates", UpdateManifest.AppFile("0.2.0")), "cut");
        Assert.Null(download.Ready(At("updates"), V1, 1));

        // The right size with other bytes gets no further than the unpacking.
        await KeptAsync(download);
        var zip = At("updates", UpdateManifest.AppFile("0.2.0"));
        File.WriteAllBytes(zip, new byte[new FileInfo(zip).Length]);
        var manifest = download.Ready(At("updates"), V1, 1)!;
        Assert.Equal(UpdateProblem.Damaged, await ProblemOf(() => download.PrepareAsync(manifest, 1, At("updates"), null, default)));
    }

    private static async Task<UpdateProblem> ProblemOf(Func<Task> work) => (await Assert.ThrowsAsync<UpdateException>(work)).Problem;

    [Fact]
    public async Task The_small_archive_is_downloaded_checked_and_unpacked()
    {
        var release = NewRelease();
        var root = await GetAsync(Download(release));
        Assert.Equal("new exe", File.ReadAllText(Path.Combine(root, "Glossa.exe")));
        Assert.Equal(["https://github.com/Victor21123/glossa/releases/download/v0.2.0/Glossa-0.2.0-update.json",
            "https://github.com/Victor21123/glossa/releases/download/v0.2.0/Glossa-0.2.0-update.zip"], release.Asked);
    }

    [Fact]
    public async Task A_newer_data_set_brings_the_whole_archive()
    {
        var root = await GetAsync(Download(NewRelease(data: 2)));
        Assert.Equal("new exe", File.ReadAllText(Path.Combine(root, "Glossa.exe")));
        Assert.Equal("new model", File.ReadAllText(Path.Combine(root, "GlossaData", "models", "ocr", "a.onnx")));
    }

    [Fact]
    public async Task Without_the_proxy_the_direct_line_is_used() => await GetAsync(Download(new Dead(), NewRelease()));

    private sealed class Hanging : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task A_proxy_that_takes_the_request_and_says_nothing_is_given_up_for_the_direct_line()
    {
        var hanging = new HttpClient(new Hanging()) { Timeout = TimeSpan.FromMilliseconds(200) };
        var release = NewRelease();
        await GetAsync(new UpdateDownload(hanging, new HttpClient(release), PublicKey, File.ReadAllText));
        Assert.Equal(2, release.Asked.Count);
    }

    [Fact]
    public async Task A_broken_download_goes_on_from_where_it_stopped()
    {
        var release = NewRelease();
        release.CutAt = 40;
        var download = Download(release);
        Assert.Equal(UpdateProblem.Offline, await ProblemOf(() => GetAsync(download)));
        Assert.Equal(40, new FileInfo(At("updates", "Glossa-0.2.0-update.zip.part")).Length);
        await GetAsync(download);
    }

    [Fact]
    public async Task What_an_earlier_update_left_in_the_folder_goes()
    {
        Put("old", "updates", "Glossa-0.1.5-update.zip");
        Put("old", "updates", "new", "stale.dll");
        var root = await GetAsync(Download(NewRelease()));
        Assert.False(File.Exists(At("updates", "Glossa-0.1.5-update.zip")));
        Assert.False(File.Exists(Path.Combine(root, "stale.dll")));
    }

    [Fact]
    public async Task An_archive_other_than_the_signed_one_is_refused_also_when_it_lay_there_already()
    {
        var release = NewRelease();
        var file = UpdateManifest.AppFile("0.2.0");
        var good = release.Files[file];
        release.Files[file] = [.. good.Select(b => (byte)(b ^ 1))];
        Assert.Equal(UpdateProblem.Damaged, await ProblemOf(() => GetAsync(Download(release))));

        Directory.CreateDirectory(At("updates"));
        File.WriteAllBytes(At("updates", file), release.Files[file]); // the right size, the wrong bytes: the downloader takes it as done
        Assert.Equal(UpdateProblem.Damaged, await ProblemOf(() => GetAsync(Download(release))));
        Assert.False(File.Exists(At("updates", file)));
        Assert.False(Directory.Exists(At("updates", "new")));
    }

    [Fact]
    public async Task An_archive_with_another_version_inside_is_refused() =>
        Assert.Equal(UpdateProblem.Damaged, await ProblemOf(() => GetAsync(Download(NewRelease(holds: "0.1.9")))));

    [Fact]
    public async Task Each_failure_has_its_own_name()
    {
        Assert.Equal(UpdateProblem.Offline, await ProblemOf(() => GetAsync(Download(new Dead()))));
        Assert.Equal(UpdateProblem.NoPackage, await ProblemOf(() => GetAsync(Download(new Release()))));

        var noArchive = NewRelease();
        noArchive.Files.Remove(UpdateManifest.AppFile("0.2.0"));
        Assert.Equal(UpdateProblem.NoPackage, await ProblemOf(() => GetAsync(Download(noArchive))));

        var stranger = NewRelease();
        stranger.Files[UpdateManifest.FileName("0.2.0")] = new byte[UpdateManifest.MaxBytes * 2];
        Assert.Equal(UpdateProblem.NotSigned, await ProblemOf(() => GetAsync(Download(stranger))));
    }

    [Fact]
    public async Task A_signed_manifest_of_another_version_is_no_way_back_to_it()
    {
        var release = NewRelease();
        // The old release's true manifest under the new one's name.
        release.Files[UpdateManifest.FileName("0.3.0")] = release.Files[UpdateManifest.FileName("0.2.0")];
        var download = Download(release);
        Assert.Equal(UpdateProblem.NotSigned, await ProblemOf(() => download.ManifestAsync(AppVersion.Parse("0.3.0")!.Value, V1, default)));
        Assert.Equal(UpdateProblem.NotSigned, await ProblemOf(() => download.ManifestAsync(V2, V2, default)));
        Assert.Equal(UpdateProblem.NotSigned, await ProblemOf(() => download.ManifestAsync(V2, AppVersion.Parse("0.3.0")!.Value, default)));
    }

    [Fact]
    public async Task Cancelling_is_not_a_failure()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download(NewRelease()).ManifestAsync(V2, V1, cancel.Token));
    }

    // ---- the files ----

    private UpdateSwap Swap(TimeSpan? patience = null) => new(At("new"), At("app"), At("app", ".previous"), patience: patience ?? TimeSpan.FromMilliseconds(300));

    private void TwoVersions()
    {
        Put("old", "app", "Glossa.exe");
        Put("same", "app", "same.dll");
        Put("mine", "app", "notes.txt");
        Put("old ru", "app", "ru", "texts.dll");
        Put("new", "new", "Glossa.exe");
        Put("same", "new", "same.dll");
        Put("new ru", "new", "ru", "texts.dll");
        Put("added", "new", "ja", "added.dll");
    }

    [Fact]
    public void Only_what_differs_is_replaced_and_foreign_files_stay()
    {
        TwoVersions();
        var swap = Swap();
        swap.Stage();
        Assert.Equal("old", Read("app", "Glossa.exe")); // nothing has happened yet
        swap.Commit();
        Assert.Equal(3, swap.Count);
        Assert.Equal("new", Read("app", "Glossa.exe"));
        Assert.Equal("new ru", Read("app", "ru", "texts.dll"));
        Assert.Equal("added", Read("app", "ja", "added.dll"));
        Assert.Equal("mine", Read("app", "notes.txt"));
        Assert.Equal("old", Read("app", ".previous", "Glossa.exe"));
        Assert.Empty(Directory.EnumerateFiles(At("app"), "*.glossa-new", SearchOption.AllDirectories));
    }

    [Fact]
    public void Undone_the_folder_is_as_it_was()
    {
        TwoVersions();
        var before = Everything("app");
        var swap = Swap();
        swap.Stage();
        swap.Commit();
        swap.Undo();
        Assert.Equal(before, Everything("app"));
    }

    [Fact]
    public void A_file_that_stays_locked_leaves_everything_as_it_was()
    {
        TwoVersions();
        var before = Everything("app");
        var swap = Swap();
        swap.Stage();
        using (new FileStream(At("app", "ru", "texts.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(swap.Commit);
        Assert.Equal(before, Everything("app"));
    }

    [Fact]
    public async Task A_file_let_go_in_time_is_replaced()
    {
        TwoVersions();
        var swap = Swap(TimeSpan.FromSeconds(20));
        swap.Stage();
        var held = new FileStream(At("app", "Glossa.exe"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var commit = Task.Run(swap.Commit);
        await Task.Delay(400);
        Assert.False(commit.IsCompleted);
        held.Dispose();
        await commit;
        Assert.Equal("new", Read("app", "Glossa.exe"));
    }

    // ---- the whole installation ----

    private UpdateJob Job(params string[] relaunch) =>
        new("id", "0.1.0", "0.2.0", At("data", "updates", "new"), At("app"), At("data"), At("data", "updates"), At("data", "logs"), relaunch);

    private void Installed()
    {
        Put("old", "app", "Glossa.exe");
        Put("old model", "data", "models", "ocr", "a.onnx");
        Put("words", "data", "library.db");
        Put("settings", "data", "settings.json");
        Put("new", "data", "updates", "new", "Glossa.exe");
        Put("added", "data", "updates", "new", "added.dll");
    }

    [Fact]
    public void A_job_survives_its_file()
    {
        Directory.CreateDirectory(At("data"));
        Job("--tray").Write(At("data", "job.json"));
        var read = UpdateJob.Read(At("data", "job.json"))!;
        Assert.Equal(Job("--tray") with { Relaunch = read.Relaunch }, read);
        Assert.Equal(["--tray"], read.Relaunch);
    }

    [Fact]
    public void The_new_version_is_installed_and_told_so()
    {
        Installed();
        List<string> started = [];
        Assert.True(Job("--tray").Run(args => { started.AddRange(args); return UpdateStart.Up; }, _ => Assert.Fail("no way back"), new Quiet()));
        Assert.Equal(["--tray", UpdateJob.Updated, "id"], started);
        Assert.Equal("new", Read("app", "Glossa.exe"));
        Assert.Equal("added", Read("app", "added.dll"));

        Assert.True(UpdateJob.CleanUp(At("app"), At("data", "updates")));
        Assert.Equal(["Glossa.exe", "added.dll"], Everything("app").Keys.Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(At("data", "updates")));
        Assert.Equal("words", Read("data", "library.db"));
    }

    [Fact]
    public void Data_of_the_whole_archive_goes_to_the_users_data_not_beside_the_program()
    {
        Installed();
        Put("new model", "data", "updates", "new", "GlossaData", "models", "ocr", "a.onnx");
        Assert.True(Job().Run(_ => UpdateStart.Up, _ => { }, new Quiet()));
        Assert.Equal("new model", Read("data", "models", "ocr", "a.onnx"));
        Assert.False(Directory.Exists(At("app", "GlossaData")));
        Assert.Equal("words", Read("data", "library.db"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // it could not even be started
    public void A_new_version_that_dies_brings_the_old_one_back_with_the_words_as_they_were(bool throws)
    {
        Installed();
        Put("new model", "data", "updates", "new", "GlossaData", "models", "ocr", "a.onnx");
        List<string> restarted = [];
        Assert.False(Job("--tray").Run(_ =>
        {
            Put("words in a newer shape", "data", "library.db"); // it migrated the library and then crashed
            Put("half a log", "data", "library.db-wal");
            Put("newer settings", "data", "settings.json");
            return throws ? throw new InvalidOperationException("no") : UpdateStart.Died;
        }, restarted.AddRange, new Quiet()));
        Assert.Equal(["--tray", UpdateJob.Failed, "0.2.0"], restarted);
        Assert.Equal("old", Read("app", "Glossa.exe"));
        Assert.False(File.Exists(At("app", "added.dll")));
        Assert.Equal("old model", Read("data", "models", "ocr", "a.onnx"));
        Assert.Equal("words", Read("data", "library.db"));
        Assert.False(File.Exists(At("data", "library.db-wal")));
        Assert.Equal("settings", Read("data", "settings.json"));
    }

    // ---- cut short: the power went, or the installer was killed ----

    /// <summary>The disk at this moment, as it would be found after a power cut; the job that was at work there.</summary>
    private UpdateJob CutShort(string name)
    {
        foreach (var top in new[] { "app", "data" })
            foreach (var file in Directory.EnumerateFiles(At(top), "*", SearchOption.AllDirectories))
            {
                var copy = At(name, Path.GetRelativePath(_dir, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
        return Job("--tray") with
        {
            Source = At(name, "data", "updates", "new"), Target = At(name, "app"), Data = At(name, "data"), Work = At(name, "data", "updates"),
        };
    }

    private void IsOldAgain(string at)
    {
        Assert.Equal(["Glossa.exe", "z.dll"], Everything(Path.Combine(at, "app")).Keys.Order(StringComparer.Ordinal));
        Assert.Equal("old", Read(at, "app", "Glossa.exe"));
        Assert.Equal("old z", Read(at, "app", "z.dll"));
        Assert.Equal("old model", Read(at, "data", "models", "ocr", "a.onnx"));
        Assert.Equal("words", Read(at, "data", "library.db"));
        Assert.False(File.Exists(At(at, "data", "library.db-wal")));
        Assert.False(UpdateJob.IsUnfinished(At(at, "data", "updates")));
    }

    private void InstalledWithMore()
    {
        Installed();
        Put("old z", "app", "z.dll");
        Put("new z", "data", "updates", "new", "z.dll");
        Put("new model", "data", "updates", "new", "GlossaData", "models", "ocr", "a.onnx");
    }

    [Fact]
    public async Task Cut_short_between_two_files_it_is_taken_back()
    {
        InstalledWithMore();
        UpdateJob? found = null;
        // The last file is held, so the installer stands in the middle: this is where the power goes.
        using (new FileStream(At("app", "z.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var installing = Task.Run(() => Job().Run(_ => UpdateStart.Died, _ => { }, new Quiet(), TimeSpan.FromSeconds(3)));
            while (!installing.IsCompleted && !(File.Exists(At("app", ".glossa-previous", "Glossa.exe")) && File.Exists(At("app", "added.dll")))) await Task.Delay(10); // no clock: a busy disk takes its time
            await Task.Delay(100);
            found = CutShort("cut");
            await installing;
        }
        Assert.Equal("new", Read("cut", "app", "Glossa.exe"));
        Assert.Equal("old z", Read("cut", "app", "z.dll"));

        Assert.False(UpdateJob.CleanUp(found.Target, found.Work)); // nothing it needs is cleared away
        List<string> restarted = [];
        Assert.False(found.Run(_ => throw new InvalidOperationException("only back"), restarted.AddRange, new Quiet()));
        Assert.Equal(["--tray", UpdateJob.Failed, "0.2.0"], restarted);
        IsOldAgain("cut");
    }

    [Fact]
    public void Cut_short_while_the_new_version_was_starting_it_is_taken_back_with_the_words()
    {
        InstalledWithMore();
        UpdateJob? found = null;
        Job().Run(_ =>
        {
            Put("words in a newer shape", "data", "library.db");
            Put("half a log", "data", "library.db-wal");
            found = CutShort("cut");
            return UpdateStart.Up;
        }, _ => { }, new Quiet());
        Assert.False(found!.Run(_ => throw new InvalidOperationException("only back"), _ => { }, new Quiet()));
        IsOldAgain("cut");
    }

    [Fact]
    public void Once_the_new_version_is_up_nothing_puts_the_old_words_back()
    {
        InstalledWithMore();
        UpdateJob? found = null;
        Job().Run(_ =>
        {
            UpdateJob.Confirm(At("data", "updates"), new Quiet()); // the new version says it is up
            Put("words and one more", "data", "library.db");
            found = CutShort("cut"); // and the installer is gone before it hears that
            return UpdateStart.Up;
        }, _ => { }, new Quiet());
        Assert.False(UpdateJob.IsUnfinished(found!.Work));
        UpdateJob.RestoreUserFiles(found.Data, found.Work);
        Assert.Equal("words and one more", Read("cut", "data", "library.db"));
        Assert.True(UpdateJob.CleanUp(found.Target, found.Work));
        Assert.Equal("new", Read("cut", "app", "Glossa.exe"));
    }

    [Fact]
    public void A_library_held_by_another_program_is_put_back_the_next_time_and_only_once()
    {
        InstalledWithMore();
        FileStream? held = null;
        var (quick, work) = (TimeSpan.FromMilliseconds(200), At("data", "updates"));
        Assert.False(Job().Run(_ =>
        {
            Put("words in a newer shape", "data", "library.db");
            held = new FileStream(At("data", "library.db"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return UpdateStart.Died;
        }, _ => { }, new Quiet(), quick));
        Assert.True(UpdateJob.IsUnfinished(work));
        Assert.False(UpdateJob.CleanUp(At("app"), work));
        Assert.ThrowsAny<Exception>(() => UpdateJob.RestoreUserFiles(At("data"), work, quick)); // the old version asks before it opens the library
        held!.Dispose();
        UpdateJob.RestoreUserFiles(At("data"), work, quick);
        Assert.Equal("words", Read("data", "library.db"));

        Put("words and one more", "data", "library.db");
        Assert.False(Job().Run(_ => throw new InvalidOperationException("only back"), _ => { }, new Quiet(), quick));
        Assert.Equal("words and one more", Read("data", "library.db"));
        Assert.False(UpdateJob.IsUnfinished(work));
    }

    [Fact]
    public void An_old_program_file_that_could_not_be_put_back_is_put_back_the_next_time()
    {
        InstalledWithMore();
        FileStream? held = null;
        var quick = TimeSpan.FromMilliseconds(200);
        Job().Run(_ =>
        {
            held = new FileStream(At("app", "z.dll"), FileMode.Open, FileAccess.Read, FileShare.Read);
            return UpdateStart.Died;
        }, _ => { }, new Quiet(), quick);
        Assert.Equal("old", Read("app", "Glossa.exe"));
        Assert.True(UpdateJob.IsUnfinished(At("data", "updates")));
        held!.Dispose();
        Job().Run(_ => throw new InvalidOperationException("only back"), _ => { }, new Quiet(), quick);
        Assert.Equal("old z", Read("app", "z.dll"));
        Assert.False(UpdateJob.IsUnfinished(At("data", "updates")));
    }

    [Fact]
    public void What_an_earlier_update_replaced_is_never_put_back_by_a_later_one()
    {
        InstalledWithMore();
        Assert.True(Job().Run(_ => UpdateStart.Up, _ => { }, new Quiet())); // its leftovers are not cleared yet
        Put("newest", "data", "updates", "new", "Glossa.exe");
        using (new FileStream(At("data", "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None)) // cannot be kept: ends before the first file
            Assert.False(Job().Run(_ => throw new InvalidOperationException("must not be started"), _ => { }, new Quiet(), TimeSpan.FromMilliseconds(200)));
        Assert.Equal("new", Read("app", "Glossa.exe"));
        Assert.Equal("new model", Read("data", "models", "ocr", "a.onnx"));
    }

    [Fact]
    public void A_slow_start_is_left_alone()
    {
        Installed();
        Assert.True(Job().Run(_ => UpdateStart.Silent, _ => Assert.Fail("two copies"), new Quiet()));
        Assert.Equal("new", Read("app", "Glossa.exe"));
    }

    [Fact]
    public void Files_that_cannot_be_replaced_leave_the_old_version_and_start_it()
    {
        Installed();
        Directory.CreateDirectory(At("app", "added.dll")); // a folder where the new file goes: it cannot take its name
        List<string> restarted = [];
        Assert.False(Job().Run(_ => throw new InvalidOperationException("must not be started"), restarted.AddRange, new Quiet(), TimeSpan.FromMilliseconds(200)));
        Assert.Equal([UpdateJob.Failed, "0.2.0"], restarted);
        Assert.Equal("old", Read("app", "Glossa.exe"));
        Assert.Equal("words", Read("data", "library.db"));
    }
}
