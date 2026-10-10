using Glossa.Core.Ocr;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;

namespace Glossa.Tests.Ocr;

/// <summary>
/// The measuring code of docs/research/ocr-speed.md (P1): the numbers it reports, the knobs it reads, and that with no knob
/// set the engine is what the app has run so far.
/// </summary>
public class OcrMeasuringTests
{
    private const string ModelsDir = @"D:\GlossaData\models\ocr";

    [Fact]
    public void Median_takes_the_middle_and_the_mean_of_two()
    {
        Assert.Equal(3, OcrScoring.Median([5, 1, 3]));
        Assert.Equal(2.5, OcrScoring.Median([4, 1, 2, 3]));
        Assert.Equal(7, OcrScoring.Median([7]));
        Assert.Equal(0, OcrScoring.Median([]));
    }

    [Fact]
    public void P90_is_the_nearest_rank()
    {
        var ten = Enumerable.Range(1, 10).Select(i => (double)i).ToList();
        Assert.Equal(9, OcrScoring.P90(ten));
        Assert.Equal(3, OcrScoring.P90([1, 2, 3])); // ceil(0.9 * 3) = 3rd
        Assert.Equal(5, OcrScoring.P90([5]));
        Assert.Equal(0, OcrScoring.P90([]));
        Assert.Equal(10, OcrScoring.Percentile(ten, 100));
    }

    [Fact]
    public void Cer_counts_edits_over_letters_and_digits_only()
    {
        Assert.Equal(0, OcrScoring.Cer("Hello, World!", "hello world"));
        Assert.Equal(1 / 5.0, OcrScoring.Cer("Hxllo", "Hello"), 6);
        Assert.Equal(1.0, OcrScoring.Cer("", "abc"), 6);
        Assert.Equal(0, OcrScoring.Cer("", ""));
        Assert.Equal("ABC123", OcrScoring.Letters("a-b c, 1 2.3"));
    }

    [Fact]
    public void SubstringDistance_ignores_what_surrounds_the_line()
    {
        Assert.Equal(0, OcrScoring.SubstringDistance("WORLD", "HELLOWORLDAGAIN"));
        Assert.Equal(1, OcrScoring.SubstringDistance("WORLD", "HELLOWORDAGAIN"));
    }

    [Fact]
    public void Engine_defaults_are_what_the_app_runs_today()
    {
        var engine = new OcrEngine("nowhere");
        Assert.Equal(GraphOptimizationLevel.ORT_ENABLE_ALL, engine.GraphLevel);
        Assert.Equal(GraphOptimizationLevel.ORT_ENABLE_ALL, OcrEngine.DefaultGraphLevel);
        Assert.False(engine.Spinning);
        Assert.Equal(736, engine.LimitSideLen);
        Assert.Equal(1, engine.RecParallelism);
        Assert.Equal(OcrRecModel.Auto, engine.RecModel);
        Assert.Equal(4, engine.Threads);
        Assert.Equal(OcrEngine.DefaultThreads, engine.Threads);
    }

    [Fact]
    public void Engine_defaults_equal_the_librarys_own()
    {
        using var so = RapidOcr.GetDefaultSessionOptions(1);
        // The one intended difference: Glossa's graph level is all, the library's is extended.
        Assert.Equal(OcrEngine.LibraryGraphLevel, so.GraphOptimizationLevel);
        Assert.Equal(GraphOptimizationLevel.ORT_ENABLE_EXTENDED, so.GraphOptimizationLevel);
        Assert.NotEqual(OcrEngine.LibraryGraphLevel, OcrEngine.DefaultGraphLevel);
        // The presets the engine uses: a LimitSideLen or RecMaxDegreeOfParallelism set only when it differs never touches these.
        Assert.Equal(OcrEngine.DefaultLimitSideLen, RapidOcrOptions.PythonCompat.LimitSideLen);
        Assert.Equal(OcrEngine.DefaultLimitSideLen, RapidOcrOptions.PPOCRv6.LimitSideLen);
        Assert.Equal(1, RapidOcrOptions.PythonCompat.RecMaxDegreeOfParallelism);
        Assert.Equal(1, RapidOcrOptions.PPOCRv6.RecMaxDegreeOfParallelism);
    }

    [Theory]
    [InlineData(GraphOptimizationLevel.ORT_ENABLE_ALL)]
    [InlineData(GraphOptimizationLevel.ORT_ENABLE_EXTENDED)]
    [InlineData(GraphOptimizationLevel.ORT_ENABLE_BASIC)]
    [InlineData(GraphOptimizationLevel.ORT_DISABLE_ALL)]
    public void Graph_level_reaches_the_session_options_whatever_it_is(GraphOptimizationLevel level)
    {
        using var so = RapidOcr.GetDefaultSessionOptions(1);
        OcrEngine.ApplyGraphLevel(so, level);
        Assert.Equal(level, so.GraphOptimizationLevel);
    }

    [Fact]
    public void Default_engine_and_the_extended_knob_pick_different_levels()
    {
        Assert.Equal(GraphOptimizationLevel.ORT_ENABLE_ALL, new OcrEngine("nowhere").GraphLevel);
        var knobs = OcrKnobs.Parse(n => n == "GLOSSA_OCR_GRAPH" ? "extended" : null);
        Assert.Equal(GraphOptimizationLevel.ORT_ENABLE_EXTENDED, new OcrEngine("nowhere") { GraphLevel = knobs.Graph ?? OcrEngine.DefaultGraphLevel }.GraphLevel);
    }

    [Fact]
    public void Lookup_window_is_1800_wide_unless_asked()
    {
        Assert.Equal(LookupRegion.Around(1000, 500, 900), LookupRegion.Around(1000, 500));
        Assert.Equal(1800, LookupRegion.Around(1000, 500).Width);
        Assert.Equal(1200, LookupRegion.Around(1000, 500, 600).Width);
    }

    [Fact]
    public void No_knob_set_is_no_change()
    {
        var knobs = OcrKnobs.Parse(_ => null);
        Assert.False(knobs.Any);
        Assert.Empty(knobs.Describe());
        Assert.False(OcrKnobs.Parse(_ => "").Any);
    }

    [Fact]
    public void Knobs_are_read_by_their_names()
    {
        var env = new Dictionary<string, string>
        {
            ["GLOSSA_OCR_GRAPH"] = "all", ["GLOSSA_OCR_SPIN"] = "1", ["GLOSSA_OCR_THREADS"] = "6", ["GLOSSA_OCR_LIMIT"] = "640",
            ["GLOSSA_OCR_RECPAR"] = "3", ["GLOSSA_OCR_REC"] = "v6s", ["GLOSSA_OCR_REGION"] = "1400", ["GLOSSA_OCR_RUNS"] = "5",
        };
        var knobs = OcrKnobs.Parse(name => env.GetValueOrDefault(name));

        Assert.True(knobs.Any);
        Assert.Equal(GraphOptimizationLevel.ORT_ENABLE_ALL, knobs.Graph);
        Assert.True(knobs.Spinning);
        Assert.Equal(6, knobs.Threads);
        Assert.Equal(640, knobs.LimitSideLen);
        Assert.Equal(3, knobs.RecParallelism);
        Assert.Equal(OcrRecModel.V6Small, knobs.Rec);
        Assert.Equal(1400, knobs.RegionWidth);
        Assert.Equal(5, knobs.Runs);
        Assert.Equal("all", knobs.Describe()["graph"]);
        Assert.Equal("V6Small", knobs.Describe()["rec"]);
        Assert.False(knobs.Describe().ContainsKey("runs")); // the pass count is not a setting of the engine
    }

    [Theory]
    [InlineData("GLOSSA_OCR_GRAPH", "fast")]
    [InlineData("GLOSSA_OCR_SPIN", "maybe")]
    [InlineData("GLOSSA_OCR_THREADS", "0")]
    [InlineData("GLOSSA_OCR_THREADS", "four")]
    [InlineData("GLOSSA_OCR_LIMIT", "-5")]
    [InlineData("GLOSSA_OCR_REC", "v7")]
    [InlineData("GLOSSA_OCR_RUNS", "0")]
    public void A_bad_knob_value_stops_the_run(string name, string value)
    {
        Assert.Throws<ArgumentException>(() => OcrKnobs.Parse(n => n == name ? value : null));
    }

    [Theory]
    [InlineData("off", GraphOptimizationLevel.ORT_DISABLE_ALL)]
    [InlineData("basic", GraphOptimizationLevel.ORT_ENABLE_BASIC)]
    [InlineData("2", GraphOptimizationLevel.ORT_ENABLE_EXTENDED)]
    [InlineData("EXTENDED", GraphOptimizationLevel.ORT_ENABLE_EXTENDED)]
    [InlineData("99", GraphOptimizationLevel.ORT_ENABLE_ALL)]
    public void Graph_levels_have_short_names(string text, GraphOptimizationLevel level)
    {
        Assert.Equal(level, OcrKnobs.ParseGraph(text));
        Assert.Equal(level, OcrKnobs.Parse(n => n == "GLOSSA_OCR_GRAPH" ? text : null).Graph);
    }

    [Fact]
    public void Detector_input_grows_the_short_side_to_the_limit_in_steps_of_32()
    {
        Assert.Equal((2752, 736), OcrTimings.DetectorInput(1800, 480, 736)); // the lookup window, 2.3 times its area
        Assert.Equal((1920, 1088), OcrTimings.DetectorInput(1920, 1080, 736)); // a long short side stays
        Assert.Equal((1792, 480), OcrTimings.DetectorInput(1800, 480, 480)); // at the limit already: only rounded
    }

    [Fact]
    public void Reader_input_is_the_box_scaled_to_height_48()
    {
        Assert.Equal(480, OcrTimings.ReaderInput(400, 40)); // 48 * 10
        Assert.Equal(480, OcrTimings.ReaderInput(40, 400)); // a tall box is laid on its side
        Assert.Equal(48, OcrTimings.ReaderInput(30, 30));
    }

    [Fact]
    public void Two_looks_of_one_lookup_add_up()
    {
        var a = new OcrTimings(2752, 736, 120, 80, 4, 1000, 3, 220, 5, 0);
        var b = new OcrTimings(1536, 1088, 100, 40, 2, 400, 2, 150, 20, 15);
        var sum = a + b;
        Assert.Equal(220, sum.DetectorMs);
        Assert.Equal(120, sum.ReaderThreadMs);
        Assert.Equal(6, sum.Lines);
        Assert.Equal(1400, sum.ReaderInputWidth);
        Assert.Equal(370, sum.LibraryMs);
        Assert.Equal(15, sum.VerticalMs);
        Assert.Equal(2752, sum.DetectorWidth);
        Assert.Equal(20, a.LibraryOtherMs, 6); // 220 - 120 - 80
    }

    [Fact]
    public void A_recognizer_that_is_not_on_disk_stops_the_run_instead_of_falling_back()
    {
        var empty = Directory.CreateTempSubdirectory("glossa-ocr-");
        try
        {
            using var engine = new OcrEngine(empty.FullName) { RecModel = OcrRecModel.V6Small };
            Assert.Throws<FileNotFoundException>(() => engine.Warm(OcrModelFamily.CjkLatin));
        }
        finally
        {
            empty.Delete(true);
        }
    }

    [Fact]
    public void Merge_of_two_looks_carries_both_timings()
    {
        var region = new PixelRect(0, 0, 100, 100);
        var a = new OcrTimings(32, 32, 10, 5, 1, 100, 1, 20, 1, 0);
        var first = new OcrPage([], region, TimeSpan.FromMilliseconds(20)) { Timings = a };
        var taller = new OcrPage([], region, TimeSpan.FromMilliseconds(30)) { Timings = a };

        var merged = LookupRegion.Merge(first, taller);

        Assert.Equal(20, merged.Timings!.DetectorMs);
        Assert.Equal(first.Timings, LookupRegion.Merge(first, taller with { Timings = null }).Timings);
    }

    [Fact]
    public async Task A_page_carries_the_librarys_timing_split_when_the_models_and_frame_are_on_this_machine()
    {
        // The test project has no skip mechanism; like its other model tests this one passes without checking when the
        // models or the frame are not on the disk (they live in D:\GlossaData, outside the repository).
        if (!OcrEngine.ModelsPresent(ModelsDir)) return;
        var scene = @"D:\GlossaData\test\screens\en_disco_05.jpg";
        if (!File.Exists(scene)) return;
        using var decoded = SKBitmap.Decode(scene)!;
        using var bgra = decoded.Copy(SKColorType.Bgra8888);
        using var engine = new OcrEngine(ModelsDir);

        var page = await engine.RecognizeAsync(bgra.GetPixelSpan().ToArray(), bgra.Width, bgra.Height, bgra.RowBytes,
            new PixelRect(0, 0, bgra.Width, bgra.Height), OcrModelFamily.CjkLatin, CancellationToken.None);

        var t = page.Timings;
        Assert.NotNull(t);
        Assert.True(t.DetectorMs > 0);
        Assert.True(t.ReaderThreadMs > 0);
        Assert.True(t.ReaderWallMs > 0);
        Assert.Equal(page.Lines.Count > 0, t.Lines > 0);
        Assert.True(t.LibraryMs >= t.DetectorMs, "the library's call holds the detector run");
        Assert.True(t.PrepMs + t.LibraryMs + t.AfterMs <= page.Elapsed.TotalMilliseconds + 1, "the stages do not overlap");
    }
}
