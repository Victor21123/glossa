using Glossa.Core.Config;
using Glossa.Core.Llm;

namespace Glossa.Tests.Llm;

public sealed class ModelListTests
{
    [Fact]
    public void OpenRouter_tells_what_a_model_can_do()
    {
        const string json = """
            {"data":[
              {"id":"openai/gpt-6-luna","name":"OpenAI: GPT-6 Luna","architecture":{"input_modalities":["image","text"],"output_modalities":["text"]},"supported_parameters":["structured_outputs","response_format"]},
              {"id":"x/plain","name":"Plain","architecture":{"input_modalities":["text"],"output_modalities":["text"]},"supported_parameters":["max_tokens"]},
              {"id":"x/half","name":"Half","architecture":{"input_modalities":["text"],"output_modalities":["text"]},"supported_parameters":["response_format"]},
              {"id":"x/plain:batch","name":"Plain (batch)","architecture":{"input_modalities":["text"],"output_modalities":["text"]}},
              {"id":"x/painter","name":"Painter","architecture":{"input_modalities":["text"],"output_modalities":["image"]}}
            ]}
            """;
        Assert.Equal(
            [
                new("openai/gpt-6-luna", "GPT-6 Luna", StructuredOutputMode.JsonSchema, true),
                new("x/half", "Half", StructuredOutputMode.JsonObject, false),
                new("x/plain", "Plain", StructuredOutputMode.PromptOnly, false),
            ],
            ModelList.Parse(json, CloudServices.OpenRouter));
    }

    [Fact]
    public void OpenAi_lists_only_models_that_talk()
    {
        const string json = """{"data":[{"id":"gpt-6-luna"},{"id":"gpt-6-audio"},{"id":"text-embedding-5"},{"id":"gpt-6.1-terra"}]}""";
        Assert.Equal(["GPT-6 Luna", "GPT-6.1 Terra"], ModelList.Parse(json, CloudServices.OpenAi).Select(m => m.Title));
    }

    [Fact]
    public void A_model_that_sees_reads_the_screen_unless_that_is_off()
    {
        var s = new AppSettings
        {
            CustomEndpoints = [new() { Name = "OpenAI", BaseUrl = CloudServices.OpenAi.BaseUrl, Model = "gpt-6-luna", SeesPictures = true }],
            DictionaryEngine = "OpenAI",
        };
        Assert.True(s.ReadsInCloud());
        s.CustomEndpoints[0].SeesPictures = false;
        Assert.False(s.ReadsInCloud());
        s.CustomEndpoints[0].SeesPictures = true;
        s.Performance.VisionReading = "off";
        Assert.False(s.ReadsInCloud());
    }
}
