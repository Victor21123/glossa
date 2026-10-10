using System.Globalization;
using Microsoft.ML.OnnxRuntime;

namespace Glossa.Core.Ocr;

/// <summary>Which recognizer reads the lines of <see cref="OcrModelFamily.CjkLatin"/>. For measuring.</summary>
public enum OcrRecModel
{
    /// <summary>Today's choice: PP-OCRv6 medium (PP-OCRv5 mobile when the medium file is not there).</summary>
    Auto,

    /// <summary>PP-OCRv6 medium.</summary>
    V6Medium,

    /// <summary>PP-OCRv6 small.</summary>
    V6Small,

    /// <summary>PP-OCRv5 mobile, the reader before 2026-09-29.</summary>
    V5Mobile,
}

/// <summary>
/// Measuring only: what a run changes from the app's behaviour, parsed from names and values (the CLI hands it the
/// GLOSSA_OCR_* environment). Null is "as the app is today". Nothing here is read by the app itself.
/// </summary>
public sealed record OcrKnobs
{
    /// <summary>GLOSSA_OCR_GRAPH: off | basic | extended | all (or 0, 1, 2, 99).</summary>
    public GraphOptimizationLevel? Graph { get; init; }

    /// <summary>GLOSSA_OCR_SPIN: 0 | 1.</summary>
    public bool? Spinning { get; init; }

    /// <summary>GLOSSA_OCR_THREADS: processor threads of one recognition.</summary>
    public int? Threads { get; init; }

    /// <summary>GLOSSA_OCR_LIMIT: the detector's short-side target in pixels.</summary>
    public int? LimitSideLen { get; init; }

    /// <summary>GLOSSA_OCR_RECPAR: lines the recognizer reads at once.</summary>
    public int? RecParallelism { get; init; }

    /// <summary>GLOSSA_OCR_REC: v6m | v6s | v5.</summary>
    public OcrRecModel? Rec { get; init; }

    /// <summary>GLOSSA_OCR_REGION: width of the lookup's window in pixels (1800 today).</summary>
    public int? RegionWidth { get; init; }

    /// <summary>GLOSSA_OCR_RUNS: timed passes after the warm-up pass.</summary>
    public int? Runs { get; init; }

    /// <summary>Whether any knob that changes the engine is set (all unset: the app's own behaviour; the pass count alone does not count).</summary>
    public bool Any => this with { Runs = null } != new OcrKnobs();

    /// <summary>Reads the knobs through <paramref name="get"/> (name to value, null or empty when unset). A bad value throws: a typo must not measure the baseline.</summary>
    public static OcrKnobs Parse(Func<string, string?> get)
    {
        string? Value(string name) => get(name) is { Length: > 0 } v ? v.Trim() : null;
        int? Number(string name, int min, int max)
        {
            if (Value(name) is not { } text) return null;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < min || n > max)
                throw new ArgumentException($"{name}={text}: a whole number from {min} to {max} is expected");
            return n;
        }

        return new OcrKnobs
        {
            Graph = Value("GLOSSA_OCR_GRAPH") is { } g ? ParseGraph(g) : null,
            Spinning = Value("GLOSSA_OCR_SPIN") is { } s ? ParseFlag("GLOSSA_OCR_SPIN", s) : null,
            Threads = Number("GLOSSA_OCR_THREADS", 1, 128),
            LimitSideLen = Number("GLOSSA_OCR_LIMIT", 32, 4096),
            RecParallelism = Number("GLOSSA_OCR_RECPAR", 1, 64),
            Rec = Value("GLOSSA_OCR_REC") is { } r ? ParseRec(r) : null,
            RegionWidth = Number("GLOSSA_OCR_REGION", 64, 16384),
            Runs = Number("GLOSSA_OCR_RUNS", 1, 1000),
        };
    }

    /// <summary>The set knobs as name and value, for the results line.</summary>
    public IReadOnlyDictionary<string, string> Describe()
    {
        var d = new Dictionary<string, string>();
        if (Graph is { } g) d["graph"] = GraphName(g);
        if (Spinning is { } s) d["spin"] = s ? "1" : "0";
        if (Threads is { } t) d["threads"] = t.ToString(CultureInfo.InvariantCulture);
        if (LimitSideLen is { } l) d["limit"] = l.ToString(CultureInfo.InvariantCulture);
        if (RecParallelism is { } p) d["recpar"] = p.ToString(CultureInfo.InvariantCulture);
        if (Rec is { } r) d["rec"] = r.ToString();
        if (RegionWidth is { } w) d["region"] = w.ToString(CultureInfo.InvariantCulture);
        return d;
    }

    internal static GraphOptimizationLevel ParseGraph(string text) => text.ToLowerInvariant() switch
    {
        "off" or "none" or "0" => GraphOptimizationLevel.ORT_DISABLE_ALL,
        "basic" or "1" => GraphOptimizationLevel.ORT_ENABLE_BASIC,
        "extended" or "2" => GraphOptimizationLevel.ORT_ENABLE_EXTENDED,
        "all" or "99" => GraphOptimizationLevel.ORT_ENABLE_ALL,
        _ => throw new ArgumentException($"GLOSSA_OCR_GRAPH={text}: off, basic, extended or all is expected"),
    };

    internal static string GraphName(GraphOptimizationLevel level) => level switch
    {
        GraphOptimizationLevel.ORT_DISABLE_ALL => "off",
        GraphOptimizationLevel.ORT_ENABLE_BASIC => "basic",
        GraphOptimizationLevel.ORT_ENABLE_EXTENDED => "extended",
        GraphOptimizationLevel.ORT_ENABLE_ALL => "all",
        _ => level.ToString(),
    };

    private static bool ParseFlag(string name, string text) => text.ToLowerInvariant() switch
    {
        "1" or "true" or "on" or "yes" => true,
        "0" or "false" or "off" or "no" => false,
        _ => throw new ArgumentException($"{name}={text}: 0 or 1 is expected"),
    };

    private static OcrRecModel ParseRec(string text) => text.ToLowerInvariant() switch
    {
        "auto" => OcrRecModel.Auto,
        "v6m" or "medium" => OcrRecModel.V6Medium,
        "v6s" or "small" => OcrRecModel.V6Small,
        "v5" or "mobile" => OcrRecModel.V5Mobile,
        _ => throw new ArgumentException($"GLOSSA_OCR_REC={text}: v6m, v6s or v5 is expected"),
    };
}
