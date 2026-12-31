using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Glossa.Core.Updates;

/// <summary>One archive of a release: its name there, its size and the SHA-256 of its bytes (lower-case hex).</summary>
public sealed record UpdatePackage(string File, long Size, string Sha256);

/// <summary>
/// What a release offers a running Glossa (decided 2026-12-31: the button «Обновить»): the program alone, and the whole
/// archive for a release whose recognition models or dictionaries changed too. It travels as
/// Glossa-&lt;version&gt;-update.json beside the archives, signed with the author's key: a file put on GitHub by anyone
/// else, or an older version passed off as a newer one, is not installed. tools\release.ps1 writes it (glossa-cli update-manifest).
/// </summary>
/// <param name="Version">"0.2.0", as <see cref="AppVersion.ToString"/> writes it.</param>
/// <param name="Data">The number of the data set it needs (<see cref="CurrentData"/> of that build).</param>
/// <param name="App">The program without GlossaData.</param>
/// <param name="Full">The whole portable archive.</param>
public sealed partial record UpdateManifest(string Version, int Data, UpdatePackage App, UpdatePackage Full)
{
    /// <summary>
    /// The number of the data set this build works with: the OCR models, UniDic and CC-CEDICT that tools\release.ps1 puts
    /// into GlossaData. Raise it when that set changes: older versions then take the whole archive instead of the small one.
    /// </summary>
    public const int CurrentData = 1;

    /// <summary>The signed file this was read from; null for one just made.</summary>
    [JsonIgnore]
    public string? Signed { get; private init; }

    /// <summary>The largest manifest file read.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>No archive of Glossa comes near this (0.1.0: 172 MB).</summary>
    private const long MaxPackage = 2L << 30;

    [GeneratedRegex(@"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Shape();

    /// <summary>The signed file: the manifest as the text that was signed, and the signature.</summary>
    private sealed record Envelope(string Manifest, string Signature);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string FileName(string version) => $"Glossa-{version}-update.json";
    public static string AppFile(string version) => $"Glossa-{version}-update.zip";
    public static string FullFile(string version) => $"Glossa-{version}-win-x64.zip";

    /// <summary>The archive a Glossa with this data set needs.</summary>
    public UpdatePackage For(int data) => Data > data ? Full : App;

    /// <summary>The file of the release: this manifest signed with the author's private key.</summary>
    public string Sign(ECDsa key)
    {
        var text = JsonSerializer.Serialize(this, Json);
        return JsonSerializer.Serialize(new Envelope(text, Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256))), Json);
    }

    /// <summary>
    /// The manifest of a release file, or null when the signature is not the key's, or anything in it is not as the release
    /// script writes it. Nothing in the text is looked at before the signature holds.
    /// </summary>
    /// <param name="publicKey">SubjectPublicKeyInfo, base64 (<see cref="UpdateKey.Public"/>).</param>
    public static UpdateManifest? Read(string? json, string publicKey)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxBytes) return null;
        try
        {
            if (JsonSerializer.Deserialize<Envelope>(json, Json) is not { Manifest: { } text, Signature: { } signature }) return null;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (!key.VerifyData(Encoding.UTF8.GetBytes(text), Convert.FromBase64String(signature), HashAlgorithmName.SHA256)) return null;
            return JsonSerializer.Deserialize<UpdateManifest>(text, Json) is { } manifest && manifest.IsSound() ? manifest with { Signed = json } : null;
        }
        catch (Exception e) when (e is JsonException or FormatException or CryptographicException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The names are the ones this version's files have (they become paths and addresses), the numbers make sense.</summary>
    private bool IsSound() =>
        AppVersion.Parse(Version)?.ToString() == Version && Data > 0
        && IsSound(App, AppFile(Version)) && IsSound(Full, FullFile(Version));

    private static bool IsSound(UpdatePackage? package, string file) =>
        package is { Size: > 0 and < MaxPackage, Sha256: { } sha } && package.File == file && Sha256Shape().IsMatch(sha);
}
