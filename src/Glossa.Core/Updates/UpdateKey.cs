namespace Glossa.Core.Updates;

/// <summary>
/// The public half of the key that signs updates. The private half stays with the author, outside the repository
/// (glossa-cli secrets update-key). A new pair would cut off every Glossa already out: they trust this one.
/// </summary>
public static class UpdateKey
{
    /// <summary>ECDSA P-256, SubjectPublicKeyInfo in base64.</summary>
    public const string Public = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEOZlT/LvGmoUh8FPSiADnDJAREHFkKZVBcwolX1P6AlPipu2mGQHC571y1V1xGrXdh+TgtQ0NOPr94Fpn3atTBQ==";
}
