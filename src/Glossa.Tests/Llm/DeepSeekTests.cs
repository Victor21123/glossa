using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Glossa.Core.Config;
using Glossa.Core.Llm;
using Glossa.Core.Lookup;
using Glossa.Core.Text;

namespace Glossa.Tests.Llm;

/// <summary>The DeepSeek engine without the network: what is sent, and what each way of failing becomes.</summary>
public sealed class DeepSeekTests
{
    private static readonly LlmEndpoint Endpoint = new(DeepSeek.Name, LlmProviderKind.OpenAiCompatible, DeepSeek.BaseUrl, DeepSeek.Flash,
        "sk-test", StructuredOutputMode.JsonObject);

    /// <summary>Answers from a script, one per request, and keeps the bodies sent.</summary>
    private sealed class Service(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public List<string> Urls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            Urls.Add(request.RequestUri!.ToString());
            return answers[Math.Min(Bodies.Count, answers.Length) - 1]();
        }
    }

    private static Func<HttpResponseMessage> Status(int code, string body = "{}") =>
        () => new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body) };

    private static Func<HttpResponseMessage> Stream(params string[] deltas) => () => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(": keep-alive\n\n" + string.Concat(deltas.Select(d =>
            "data: " + new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = d } }) }.ToJsonString() + "\n\n"))
            + "data: [DONE]\n\n", Encoding.UTF8, "text/event-stream"),
    };

    private static OpenAiCompatibleClient Client(Service service, LlmEndpoint? endpoint = null, TimeSpan? silence = null) =>
        new(new HttpClient(service), endpoint ?? Endpoint) { BusyPause = TimeSpan.Zero, Silence = silence ?? TimeSpan.FromSeconds(30) };

    private static readonly LlmRequest Line = new([new LlmMessage("user", "hi")]);

    private static CardRequest Card()
    {
        const string text = "You should reconsider.";
        return new CardRequest(new WordHit("reconsider", default, text, text, 11, Script.Latin), "en", "ru", null, new WordCard { Word = "reconsider", Language = "en" });
    }

    private static async Task<WordCard> LastCardAsync(Service service)
    {
        WordCard? last = null;
        await foreach (var c in new CardService().StreamAsync(Client(service), Card(), CancellationToken.None)) last = c;
        return last!;
    }

    [Fact]
    public async Task Thinking_is_switched_off_and_llama_options_are_not_sent()
    {
        var service = new Service(Stream("привет"));

        Assert.Equal("привет", await Client(service).CompleteAsync(Line with { TopK = 20, BannedTokens = ["get"] }, CancellationToken.None));

        Assert.Equal("https://api.deepseek.com/chat/completions", Assert.Single(service.Urls));
        var body = JsonNode.Parse(service.Bodies[0])!;
        Assert.Equal("disabled", body["thinking"]!["type"]!.ToString());
        Assert.Null(body["top_k"]);
        Assert.Null(body["logit_bias"]);
    }

    [Fact]
    public void Other_services_get_no_thinking_switch()
    {
        var other = Endpoint with { BaseUrl = "https://api.openai.com/v1" };
        Assert.Null(new OpenAiCompatibleClient(new HttpClient(), other).BuildBody(Line)["thinking"]);
    }

    private static readonly LlmEndpoint OpenAi = new("OpenAI", LlmProviderKind.OpenAiCompatible, CloudServices.OpenAi.BaseUrl, "gpt-6-luna", "sk-test");
    private static readonly LlmEndpoint OpenRouter = new("OpenRouter", LlmProviderKind.OpenAiCompatible, CloudServices.OpenRouter.BaseUrl, "openai/gpt-6-luna", "sk-test");

    [Fact]
    public void Gpt_is_asked_without_reasoning_and_by_the_new_name_of_the_token_limit()
    {
        var body = new OpenAiCompatibleClient(new HttpClient(), OpenAi).BuildBody(Line);
        Assert.Equal("none", body["reasoning_effort"]!.ToString());
        Assert.Equal(700, (int)body["max_completion_tokens"]!);
        Assert.Null(body["max_tokens"]);
        Assert.Null(body["provider"]);
    }

    [Fact]
    public void OpenRouter_is_asked_without_reasoning_and_for_the_provider_that_answers_first()
    {
        var body = new OpenAiCompatibleClient(new HttpClient(), OpenRouter).BuildBody(Line);
        Assert.Equal("none", body["reasoning"]!["effort"]!.ToString());
        Assert.Equal("latency", body["provider"]!["sort"]!.ToString());
        Assert.Equal(700, (int)body["max_tokens"]!);
        Assert.Null(body["reasoning_effort"]);
    }

    [Fact]
    public async Task A_model_that_refuses_the_settings_is_asked_plainly_and_that_is_remembered()
    {
        var service = new Service(Status(400, """{"error":{"message":"Unsupported value: reasoning_effort"}}"""), Stream("да"));
        var client = Client(service, OpenAi);

        Assert.Equal("да", await client.CompleteAsync(Line, CancellationToken.None));
        Assert.Equal("да", await client.CompleteAsync(Line, CancellationToken.None));

        Assert.Equal(3, service.Bodies.Count); // the refused one, its repeat, the next request at once in the plain form
        foreach (var body in service.Bodies.Skip(1).Select(b => JsonNode.Parse(b)!))
        {
            Assert.Null(body["temperature"]);
            Assert.Null(body["top_p"]);
            Assert.Null(body["reasoning_effort"]);
            Assert.True((int)body["max_completion_tokens"]! > 700); // room for the thoughts it cannot be kept from
        }
    }

    [Fact]
    public async Task A_request_wrong_in_itself_is_an_error_after_one_repeat()
    {
        var service = new Service(Status(400, """{"error":{"message":"bad"}}"""));
        await Assert.ThrowsAsync<LlmException>(() => Client(service, OpenAi).CompleteAsync(Line, CancellationToken.None));
        Assert.Equal(2, service.Bodies.Count);
    }

    [Theory]
    [InlineData("""{"choices":[{"delta":{"refusal":"I can't help with that."}}]}""")]
    [InlineData("""{"choices":[{"delta":{},"finish_reason":"content_filter"}]}""")]
    public async Task A_model_that_will_not_translate_says_so(string chunk)
    {
        var service = new Service(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"data: {chunk}\n\n") });
        var ex = await Assert.ThrowsAsync<LlmException>(() => Client(service, OpenAi).CompleteAsync(Line, CancellationToken.None));
        Assert.Contains("отказалась", ex.Message);
    }

    [Fact]
    public async Task The_shape_of_the_card_is_written_into_the_request_when_the_service_has_no_schemas()
    {
        var service = new Service(Stream("""{"translation_ru":"передумать"}"""));

        var card = await LastCardAsync(service);

        Assert.Equal("передумать", card.Translation);
        var body = JsonNode.Parse(service.Bodies[0])!;
        Assert.Equal("json_object", body["response_format"]!["type"]!.ToString());
        var prompt = body["messages"]!.AsArray()[^1]!["content"]!.ToString();
        Assert.Contains("json", prompt); // their json mode refuses a request without the word
        foreach (var key in CardService.Schema(Card())["properties"]!.AsObject().Select(p => p.Key)) Assert.Contains($"\"{key}\"", prompt);
        Assert.Contains("neutral|informal", prompt);
        Assert.True(prompt.IndexOf("translation_ru", StringComparison.Ordinal) < prompt.IndexOf("synonyms", StringComparison.Ordinal));
    }

    [Fact]
    public void A_server_with_schemas_gets_the_prompt_as_it_was()
    {
        var local = new LlmEndpoint("local", LlmProviderKind.LlamaServer, "http://127.0.0.1:1/v1", "gemma");
        var body = new OpenAiCompatibleClient(new HttpClient(), local).BuildBody(Line with { JsonSchema = CardService.Schema(Card()) });
        Assert.Equal("hi", body["messages"]![0]!["content"]!.ToString());
    }

    [Theory]
    [InlineData(401, "ключ не подошёл")]
    [InlineData(402, "закончились деньги")]
    public async Task A_refusal_is_said_in_words_and_not_repeated(int code, string words)
    {
        var service = new Service(Status(code, """{"error":{"message":"x"}}"""));

        var ex = await Assert.ThrowsAsync<LlmException>(() => Client(service).CompleteAsync(Line, CancellationToken.None));

        Assert.Contains(words, ex.Message);
        Assert.Single(service.Bodies);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task A_busy_service_is_asked_once_more(int code)
    {
        var service = new Service(Status(code), Stream("да"));
        Assert.Equal("да", await Client(service).CompleteAsync(Line, CancellationToken.None));

        var busy = new Service(Status(code));
        await Assert.ThrowsAsync<LlmException>(() => Client(busy).CompleteAsync(Line, CancellationToken.None));
        Assert.Equal(2, busy.Bodies.Count);
    }

    /// <summary>Headers arrive, then nothing.</summary>
    private sealed class SilentStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    [Fact]
    public async Task Silence_is_an_error_not_a_cancellation()
    {
        // As a cancellation it vanished without a word and the card went on spinning.
        var service = new Service(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SilentStream()) });
        var client = Client(service, silence: TimeSpan.FromMilliseconds(100));

        var ex = await Assert.ThrowsAsync<LlmException>(() => client.CompleteAsync(Line, CancellationToken.None));
        Assert.Contains("нет ответа", ex.Message);
    }

    [Fact]
    public async Task A_newer_lookup_still_cancels()
    {
        using var newer = new CancellationTokenSource(50);
        var service = new Service(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SilentStream()) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(service).CompleteAsync(Line, newer.Token));
    }

    [Fact]
    public async Task An_error_inside_the_stream_is_not_an_empty_answer()
    {
        var service = new Service(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("data: {\"error\":{\"message\":\"overloaded\"}}\n\n"),
        });
        var ex = await Assert.ThrowsAsync<LlmException>(() => Client(service).CompleteAsync(Line, CancellationToken.None));
        Assert.Contains("overloaded", ex.Message);
    }

    [Fact]
    public async Task A_blank_card_is_asked_again_and_a_second_blank_is_an_error()
    {
        var once = new Service(Stream("   "), Stream("""{"translation_ru":"передумать"}"""));
        Assert.Null((await LastCardAsync(once)).Error);
        Assert.Equal(2, once.Bodies.Count);

        Assert.NotNull((await LastCardAsync(new Service(Stream("   ")))).Error); // with an error it is neither kept nor saved
    }

    [Fact]
    public void Old_settings_move_to_the_model_that_works()
    {
        var s = new AppSettings
        {
            CustomEndpoints =
            [
                new() { Name = "DeepSeek", BaseUrl = "https://api.deepseek.com/v1", Model = "deepseek-chat" },
                new() { Name = "Свой", BaseUrl = "https://example.com/v1", Model = "deepseek-chat" },
            ],
        };
        s.Upgrade();
        Assert.Equal([DeepSeek.Flash, "deepseek-chat"], s.CustomEndpoints.Select(e => e.Model));
    }

    [Fact]
    public void Answers_of_different_engines_are_remembered_apart()
    {
        var s = new AppSettings { CustomEndpoints = [new() { Name = "DeepSeek", BaseUrl = DeepSeek.BaseUrl, Model = DeepSeek.Flash }] };
        var local = s.AnswersBy();
        s.TranslatorEngine = "DeepSeek";
        var line = s.AnswersBy();
        s.DictionaryEngine = "DeepSeek";
        var both = s.AnswersBy();
        s.CustomEndpoints[0].Model = "deepseek-v4-pro";
        Assert.Equal(4, new[] { local, line, both, s.AnswersBy() }.Distinct().Count());
    }

    [Fact]
    public void Pictures_go_to_the_cloud_only_with_the_seeing_model_and_reading_on()
    {
        var s = new AppSettings
        {
            DictionaryEngine = "DeepSeek",
            CustomEndpoints = [new() { Name = "DeepSeek", BaseUrl = DeepSeek.BaseUrl, Model = DeepSeek.Flash }],
        };
        Assert.True(s.ReadsInCloud());
        s.Performance.VisionReading = "off";
        Assert.False(s.ReadsInCloud());
        s.Performance.VisionReading = "cpu";
        s.CustomEndpoints[0].Model = "deepseek-v4-pro";
        Assert.False(s.ReadsInCloud());
    }
}
