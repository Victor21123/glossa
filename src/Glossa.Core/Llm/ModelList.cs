using System.Net.Http.Headers;
using System.Text.Json;

namespace Glossa.Core.Llm;

/// <summary>A model a service offers, with what Glossa must know to ask it.</summary>
/// <param name="Structured">How it can be held to the card's fields.</param>
/// <param name="Sees">It takes pictures; false also when the service does not say.</param>
public sealed record ListedModel(string Id, string Title, StructuredOutputMode Structured, bool Sees);

/// <summary>The models of a cloud service, from its own list (GET models: free, the same shape at all three services).</summary>
public static class ModelList
{
    public static async Task<IReadOnlyList<ListedModel>> FetchAsync(HttpClient http, CloudService service, string? key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, service.BaseUrl + "/models");
        // OpenRouter's list is public; the key is not sent where it is not needed.
        if (key is { Length: > 0 } && service != CloudServices.OpenRouter) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false), service);
    }

    /// <summary>Models that answer with text, by name. Batch variants answer in hours, so they are left out.</summary>
    internal static IReadOnlyList<ListedModel> Parse(string json, CloudService service)
    {
        using var doc = JsonDocument.Parse(json);
        var models = new List<ListedModel>();
        foreach (var m in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            if (!m.TryGetProperty("id", out var idValue) || idValue.GetString() is not { Length: > 0 } id || id.EndsWith(":batch", StringComparison.Ordinal)) continue;
            if (service == CloudServices.OpenAi && !Chats(id)) continue;
            var known = service.Models.FirstOrDefault(k => k.Id == id);
            var title = known?.Title ?? (m.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : id);
            var structured = service.Structured;
            var sees = known?.Sees ?? false;
            if (m.TryGetProperty("architecture", out var a) && a.ValueKind == JsonValueKind.Object)
            {
                if (!Has(a, "output_modalities", "text")) continue;
                sees = Has(a, "input_modalities", "image");
            }
            if (m.TryGetProperty("supported_parameters", out var p) && p.ValueKind == JsonValueKind.Array)
                structured = Has(m, "supported_parameters", "structured_outputs") ? StructuredOutputMode.JsonSchema
                    : Has(m, "supported_parameters", "response_format") ? StructuredOutputMode.JsonObject : StructuredOutputMode.PromptOnly;
            models.Add(new ListedModel(id, title, structured, sees));
        }
        return models.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>OpenAI lists everything it serves by bare names: speech, pictures and embeddings are not for a translator.</summary>
    private static bool Chats(string id) =>
        id.StartsWith("gpt-", StringComparison.Ordinal)
        && !new[] { "audio", "realtime", "image", "transcribe", "tts", "search", "instruct", "codex" }.Any(x => id.Contains(x, StringComparison.Ordinal));

    private static bool Has(JsonElement owner, string list, string value) =>
        owner.TryGetProperty(list, out var a) && a.ValueKind == JsonValueKind.Array && a.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == value);
}
