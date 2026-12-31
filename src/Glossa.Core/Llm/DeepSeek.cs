using System.Collections.Concurrent;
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
/// Makes DeepSeek keep the rules of a request in its cache to their very end. By itself it keeps what two requests had in
/// common, less one step of 128 tokens, and keeps whole only what a request ended with - so the rules are sent once
/// without a word after them. Measured 2026-12-31 on 61 words: 258 tokens of a card paid in full instead of 380. A
/// request under some 600 tokens is not kept this way, so it is of no use to the translation of a line.
/// </summary>
public sealed class DeepSeekCache
{
    private readonly ConcurrentDictionary<string, int> _seen = new();

    /// <summary>
    /// To be called after an answer. The second request with the same rules sends them alone, once while the program runs:
    /// after a single lookup it would cost more than it saves.
    /// </summary>
    /// <param name="opening">How the user's message begins in every such request.</param>
    public void Used(ILlmClient llm, LlmMessage rules, string opening)
    {
        if (llm.Endpoint.IsDeepSeek && _seen.AddOrUpdate(llm.Endpoint.Model + rules.Content, 1, (_, n) => n + 1) == 2)
            _ = StoreAsync(llm, new LlmRequest([rules, new LlmMessage("user", opening)], Temperature: 0, MaxTokens: 1));
    }

    private static async Task StoreAsync(ILlmClient llm, LlmRequest request)
    {
        try { await llm.CompleteAsync(request, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { } // only a saving: the next lookup says what is wrong with the service
    }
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
