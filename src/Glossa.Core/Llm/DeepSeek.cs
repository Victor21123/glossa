using System.Text.Json.Nodes;

namespace Glossa.Core.Llm;

/// <summary>What Glossa knows about the DeepSeek API (api-docs.deepseek.com, read 2026-12-31).</summary>
public static class DeepSeek
{
    public const string Name = "DeepSeek";
    public const string BaseUrl = "https://api.deepseek.com";

    /// <summary>The fast model; the only one of theirs that also takes pictures.</summary>
    public const string Flash = "deepseek-flash";

    /// <summary>Where the user gets a key.</summary>
    public const string KeysPage = "https://platform.deepseek.com/api_keys";

    /// <summary>Names switched off on 2026-07-24; a request with them fails.</summary>
    public static bool IsRetired(string model) => model is "deepseek-chat" or "deepseek-reasoner";

    public static bool Is(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) && u.Host.Equals("api.deepseek.com", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A JSON schema as the example object a model is shown when the server cannot enforce the schema itself: the same keys
/// in the same order, so the fields arrive as the card shows them.
/// </summary>
public static class JsonShape
{
    public static string Of(JsonObject schema) => Sample(schema).ToJsonString(Plain);

    private static readonly System.Text.Json.JsonSerializerOptions Plain =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonNode Sample(JsonNode? schema)
    {
        if (schema?["enum"] is JsonArray values) return string.Join("|", values.Select(v => v?.ToString()));
        switch (schema?["type"]?.ToString())
        {
            case "object":
                var o = new JsonObject();
                if (schema["properties"] is JsonObject props)
                    foreach (var (key, value) in props) o[key] = Sample(value);
                return o;
            case "array":
                return new JsonArray(Sample(schema["items"]));
            case "integer" or "number":
                return 0;
            case "boolean":
                return false;
            default:
                return "...";
        }
    }
}
