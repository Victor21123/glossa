namespace Glossa.Core.Llm;

/// <summary>
/// A cloud service offered on the page «ИИ и модели»: a key and a model are all the user gives. Addresses, models and
/// what the models can do were read from the services' own pages on 2026-12-31.
/// </summary>
/// <param name="KeysPage">Where the user gets a key.</param>
/// <param name="KeyCheck">An address that answers only to a good key and costs nothing; relative to <paramref name="BaseUrl"/>.</param>
/// <param name="Models">Fast models that answer without reasoning first, the default one first.</param>
public sealed record CloudService(string Name, string BaseUrl, string KeysPage, string KeyCheck, StructuredOutputMode Structured,
    IReadOnlyList<CloudModel> Models)
{
    public bool Is(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) && u.Host.Equals(new Uri(BaseUrl).Host, StringComparison.OrdinalIgnoreCase);
}

/// <param name="Note">What sets it apart, for the list.</param>
/// <param name="Sees">It takes pictures, so it may read a doubtful word from the screen.</param>
public sealed record CloudModel(string Id, string Title, string Note, bool Sees = true);

public static class CloudServices
{
    public static CloudService OpenRouter { get; } = new("OpenRouter", "https://openrouter.ai/api/v1", "https://openrouter.ai/settings/keys", "key",
        StructuredOutputMode.JsonSchema,
        [
            new("openai/gpt-6-luna", "GPT-6 Luna", "быстрая и дешёвая"),
            new("openai/gpt-6.1-terra", "GPT-6.1 Terra", "умнее, в 10 раз дороже"),
            new("deepseek/deepseek-v4.1-flash", "DeepSeek V4.1 Flash", "самая дешёвая"),
        ]);

    public static CloudService OpenAi { get; } = new("OpenAI", "https://api.openai.com/v1", "https://platform.openai.com/api-keys", "models",
        StructuredOutputMode.JsonSchema,
        [
            new("gpt-6-luna", "GPT-6 Luna", "быстрая и дешёвая"),
            new("gpt-6.1-terra", "GPT-6.1 Terra", "умнее, в 10 раз дороже"),
        ]);

    public static CloudService DeepSeek { get; } = new(Llm.DeepSeek.Name, Llm.DeepSeek.BaseUrl, Llm.DeepSeek.KeysPage, "models",
        StructuredOutputMode.JsonObject,
        [new(Llm.DeepSeek.Flash, "DeepSeek Flash", "быстрая и дешёвая")]);

    /// <summary>In the order of the page.</summary>
    public static IReadOnlyList<CloudService> All { get; } = [OpenRouter, OpenAi, DeepSeek];

    public static CloudService? Of(string baseUrl) => All.FirstOrDefault(s => s.Is(baseUrl));
}
