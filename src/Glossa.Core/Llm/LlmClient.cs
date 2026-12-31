using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Glossa.Core.Llm;

public enum LlmProviderKind
{
    /// <summary>llama.cpp llama-server started by Glossa itself.</summary>
    LlamaServer,
    /// <summary>Any /v1/chat/completions API: OpenAI, OpenRouter, DeepSeek, Gemini-compat, LM Studio, Ollama.</summary>
    OpenAiCompatible,
    Anthropic,
}

/// <summary>Where a request goes. <see cref="BaseUrl"/> ends with the API root, e.g. "http://127.0.0.1:8091/v1".</summary>
public sealed record LlmEndpoint(
    string Name,
    LlmProviderKind Kind,
    string BaseUrl,
    string Model,
    string? ApiKey = null,
    StructuredOutputMode Structured = StructuredOutputMode.JsonSchema)
{
    public bool IsLocal => Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) && u.IsLoopback;

    public bool IsDeepSeek => DeepSeek.Is(BaseUrl);

    public bool IsOpenAi => CloudServices.OpenAi.Is(BaseUrl);

    public bool IsOpenRouter => CloudServices.OpenRouter.Is(BaseUrl);
}

public enum StructuredOutputMode
{
    /// <summary>response_format json_schema (llama.cpp, OpenAI, Gemini-compat).</summary>
    JsonSchema,
    /// <summary>response_format json_object plus the schema in the prompt (DeepSeek and similar).</summary>
    JsonObject,
    /// <summary>No server-side enforcement; the schema is described in the prompt only.</summary>
    PromptOnly,
}

/// <param name="Image">A PNG shown to the model with the text (llama-server started with a vision file); only the
/// OpenAI-compatible client sends it.</param>
public sealed record LlmMessage(string Role, string Content, byte[]? Image = null);

public sealed record LlmRequest(
    IReadOnlyList<LlmMessage> Messages,
    JsonObject? JsonSchema = null,
    double Temperature = 0.2,
    int MaxTokens = 700,
    double? TopP = null,
    int? TopK = null,
    double? RepeatPenalty = null,
    IReadOnlyList<string>? BannedTokens = null)
{
    /// <summary>The messages already show the shape of the answer, so the client does not write it after them.</summary>
    public bool ShapeInMessages { get; init; }
}

public interface ILlmClient
{
    LlmEndpoint Endpoint { get; }

    /// <summary>Streams text deltas of the assistant reply.</summary>
    IAsyncEnumerable<string> StreamAsync(LlmRequest request, CancellationToken ct);
}

public sealed class LlmException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The HTTP status of a refusal; null when the service did not answer at all.</summary>
    public int? Status { get; init; }
}

/// <summary>Client for the OpenAI chat-completions wire format, including llama-server.</summary>
public sealed class OpenAiCompatibleClient(HttpClient http, LlmEndpoint endpoint) : ILlmClient
{
    public LlmEndpoint Endpoint { get; } = endpoint;

    public async IAsyncEnumerable<string> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var json = BuildBody(request, _plain).ToJsonString();
        // A cloud service that falls silent is given up, not waited for: the card would spin with no word of why. A local
        // server has its own limits (loading, a long line on the processor).
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        void Heard()
        {
            if (!Endpoint.IsLocal) quiet.CancelAfter(Silence);
        }
        Heard();
        using var resp = await OpenAsync(json, quiet.Token, ct, () => BuildBody(request, plain: true).ToJsonString()).ConfigureAwait(false);
        await using var stream = await resp.Content.ReadAsStreamAsync(quiet.Token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        // Reasoning models may still think aloud despite enable_thinking=false, and a proxy may glue chunks together.
        var thinking = new ThinkFilter();
        while (await NextLineAsync(reader, quiet.Token, ct).ConfigureAwait(false) is { } line)
        {
            // Lines that start with ":" only keep the connection alive while the request waits its turn: still silence.
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            Heard();
            var data = line[5..].Trim();
            if (data == "[DONE]") break;

            var delta = ExtractDelta(data);
            if (string.IsNullOrEmpty(delta)) continue;
            var shown = thinking.Feed(delta);
            if (shown.Length > 0) yield return shown;
        }
        var rest = thinking.Flush();
        if (rest.Length > 0) yield return rest;
    }

    /// <summary>The service refused the usual request (400): this client asks without sampling and reasoning settings.</summary>
    private volatile bool _plain;

    /// <summary>How long a cloud service may send nothing before the request is given up.</summary>
    internal TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The wait before the one repeat of a request a cloud service was too busy for.</summary>
    internal TimeSpan BusyPause { get; init; } = TimeSpan.FromMilliseconds(700);

    /// <summary>
    /// The answer's headers. Repeated once when nothing was streamed yet and a second try can help: the connection failed
    /// (a kept-alive one the server closed at that moment), or a cloud service was too busy.
    /// </summary>
    private async Task<HttpResponseMessage> OpenAsync(string json, CancellationToken quiet, CancellationToken ct, Func<string> plain)
    {
        for (var last = false; ; last = true)
        {
            HttpResponseMessage resp;
            try
            {
                resp = await SendAsync(json, quiet).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                if (!last) continue;
                throw new LlmException($"{Endpoint.Name}: нет соединения ({ex.Message})", ex);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw NoAnswer(ex);
            }
            if (resp.IsSuccessStatusCode) return resp;

            using (resp)
            {
                var status = (int)resp.StatusCode;
                if (!last && !Endpoint.IsLocal && status is 429 or >= 500)
                {
                    await Task.Delay(BusyPause, ct).ConfigureAwait(false);
                    continue;
                }
                var body = await ReadBodyAsync(resp, quiet, ct).ConfigureAwait(false);
                // Of the models a user may pick some always reason, some take no temperature: said once, then remembered.
                if (!Endpoint.IsLocal && !_plain && status == 400)
                {
                    _plain = true;
                    json = plain();
                    last = false;
                    continue;
                }
                throw new LlmException(Explain(status, body)) { Status = status };
            }
        }
    }

    private async Task<string> ReadBodyAsync(HttpResponseMessage resp, CancellationToken quiet, CancellationToken ct)
    {
        try
        {
            return await resp.Content.ReadAsStringAsync(quiet).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return ""; // the status alone says enough
        }
    }

    /// <summary>The next line of the stream; a broken or silent connection is an <see cref="LlmException"/>, never a cancellation.</summary>
    private async Task<string?> NextLineAsync(StreamReader reader, CancellationToken quiet, CancellationToken ct)
    {
        try
        {
            return await reader.ReadLineAsync(quiet).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw NoAnswer(ex);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw new LlmException($"{Endpoint.Name}: связь оборвалась посреди ответа, повтори", ex);
        }
    }

    private LlmException NoAnswer(Exception ex) => new($"{Endpoint.Name}: нет ответа, повтори или проверь интернет", ex);

    /// <summary>A refusal in words the user can act on; an unusual one with the service's own text.</summary>
    private string Explain(int status, string body)
    {
        if (!Endpoint.IsLocal)
        {
            var what = status switch
            {
                401 => "ключ не подошёл. Проверь его: Настройки -> ИИ и модели",
                402 => "на счёте закончились деньги",
                403 => "доступ закрыт: сервис не пускает из этой страны или ключу не разрешена эта модель",
                404 => $"нет модели {Endpoint.Model}. Выбери другую: Настройки -> ИИ и модели",
                // OpenAI says "no money" with the status of "too many requests".
                429 when body.Contains("insufficient_quota", StringComparison.Ordinal) => "на счёте закончились деньги",
                429 => "слишком много запросов, повтори через минуту",
                >= 500 => $"сервис перегружен или не работает ({status}), повтори позже",
                _ => null,
            };
            if (what is not null) return $"{Endpoint.Name}: {what}";
        }
        return $"{Endpoint.Name}: HTTP {status} {Trim(body, 300)}";
    }

    private Task<HttpResponseMessage> SendAsync(string body, CancellationToken ct)
    {
        var msg = new HttpRequestMessage(HttpMethod.Post, Endpoint.BaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(Endpoint.ApiKey))
            msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Endpoint.ApiKey);
        // llama-server closes kept-alive connections on its own schedule, and a request racing that close fails
        // ("connection aborted", ~1 in 100 lookups). A new localhost connection costs well under a millisecond.
        if (Endpoint.Kind == LlmProviderKind.LlamaServer) msg.Headers.ConnectionClose = true;
        return http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    /// <param name="plain">Without temperature, top_p and the reasoning switch, and with room for thoughts: for a model that refused them.</param>
    internal JsonObject BuildBody(LlmRequest r, bool plain = false)
    {
        var messages = new JsonArray();
        foreach (var m in WithShape(r))
            messages.Add(new JsonObject { ["role"] = m.Role, ["content"] = m.Image is null ? m.Content : WithImage(m) });

        var body = new JsonObject
        {
            ["model"] = Endpoint.Model,
            ["messages"] = messages,
            ["stream"] = true,
        };
        // OpenAI's own API has dropped max_tokens for its reasoning models, which every current GPT is.
        body[Endpoint.IsOpenAi ? "max_completion_tokens" : "max_tokens"] = plain ? r.MaxTokens + ThoughtTokens : r.MaxTokens;
        if (!plain)
        {
            body["temperature"] = r.Temperature;
            if (r.TopP is { } topP) body["top_p"] = topP;
            // GPT and the models at OpenRouter think before answering unless told not to, like DeepSeek below.
            if (Endpoint.IsOpenAi) body["reasoning_effort"] = "none";
            if (Endpoint.IsOpenRouter) body["reasoning"] = new JsonObject { ["effort"] = "none" };
        }
        // Of the providers serving the model the one that starts answering first; by default the cheapest.
        if (Endpoint.IsOpenRouter) body["provider"] = new JsonObject { ["sort"] = "latency" };

        if (Endpoint.Kind == LlmProviderKind.LlamaServer)
        {
            // llama.cpp extensions: sampling knobs and disabling the reasoning phase of Qwen-style models.
            if (r.TopK is { } topK) body["top_k"] = topK;
            if (r.RepeatPenalty is { } rp) body["repeat_penalty"] = rp;
            if (r.BannedTokens is { Count: > 0 } banned)
            {
                // [["text", false]]: llama.cpp never samples the tokens of that text.
                var bias = new JsonArray();
                foreach (var t in banned) bias.Add(new JsonArray(t, false));
                body["logit_bias"] = bias;
            }
            body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
            body["cache_prompt"] = true;
        }

        // DeepSeek thinks before every answer unless told not to: seconds of waiting, and the thoughts eat max_tokens.
        if (Endpoint.IsDeepSeek) body["thinking"] = new JsonObject { ["type"] = "disabled" };

        if (r.JsonSchema is not null)
        {
            body["response_format"] = Endpoint.Structured switch
            {
                StructuredOutputMode.JsonSchema => new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject
                    {
                        ["name"] = "result",
                        ["strict"] = true,
                        ["schema"] = r.JsonSchema.DeepClone(),
                    },
                },
                StructuredOutputMode.JsonObject => new JsonObject { ["type"] = "json_object" },
                _ => null,
            };
            if (body["response_format"] is null) body.Remove("response_format");
        }
        return body;
    }

    /// <summary>
    /// The messages, with the shape of the answer written into the last one when the server does not enforce the schema
    /// itself (json_object, or nothing at all).
    /// </summary>
    private IEnumerable<LlmMessage> WithShape(LlmRequest r)
    {
        if (r.JsonSchema is null || r.ShapeInMessages || Endpoint.Structured == StructuredOutputMode.JsonSchema || r.Messages.Count == 0) return r.Messages;
        var last = r.Messages[^1];
        return [.. r.Messages.Take(r.Messages.Count - 1), last with
        {
            Content = last.Content.TrimEnd() + "\n\nReply with one json object with exactly these keys in this order (\"a|b\" - pick one), nothing else:\n"
                + JsonShape.Of(r.JsonSchema),
        }];
    }

    /// <summary>The picture first, then the text: the order the vision chat templates expect.</summary>
    private static JsonArray WithImage(LlmMessage m) =>
    [
        new JsonObject
        {
            ["type"] = "image_url",
            ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64," + Convert.ToBase64String(m.Image!) },
        },
        new JsonObject { ["type"] = "text", ["text"] = m.Content },
    ];

    /// <summary>What a model that cannot be kept from reasoning may spend on it besides the answer.</summary>
    private const int ThoughtTokens = 4000;

    private string? ExtractDelta(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            // An answer that began well can still fail: the service says so inside the stream.
            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind is not JsonValueKind.Null)
                throw new LlmException($"{Endpoint.Name}: {Trim(error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var m) ? m.ToString() : error.ToString(), 300)}");
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) return null;
            var choice = choices[0];
            // A model that will not translate the line says so in a field of its own, or is stopped by a filter.
            if (choice.TryGetProperty("delta", out var said) && said.ValueKind == JsonValueKind.Object
                    && said.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String && refusal.GetString()!.Length > 0
                || choice.TryGetProperty("finish_reason", out var end) && end.ValueKind == JsonValueKind.String && end.ValueEquals("content_filter"))
                throw new LlmException($"{Endpoint.Name}: модель отказалась переводить этот текст. Выбери другую: Настройки -> ИИ и модели");
            if (choice.TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var content)
                && content.ValueKind == JsonValueKind.String)
                return content.GetString();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}

public static class LlmClientExtensions
{
    /// <summary>Collects the whole reply.</summary>
    public static async Task<string> CompleteAsync(this ILlmClient client, LlmRequest request, CancellationToken ct)
    {
        var sb = new StringBuilder();
        await foreach (var d in client.StreamAsync(request, ct).ConfigureAwait(false)) sb.Append(d);
        return sb.ToString();
    }
}
