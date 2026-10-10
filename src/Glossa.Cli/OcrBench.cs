using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Glossa.Core.Config;
using Glossa.Core.Lookup;
using Glossa.Core.Ocr;
using SkiaSharp;

/// <summary>
/// The OCR speed measurements (docs/research/ocr-speed.md, P1). <c>ocr-bench &lt;cases.json&gt; &lt;results.jsonl&gt; [--label
/// text] [--dump file] [base|v5|v6|v6m]</c> runs one set once per process: one warm-up pass over all cases and
/// GLOSSA_OCR_RUNS timed passes, then prints each case's median and appends one JSON line (set, knobs, times, processor
/// seconds, memory, accuracy, a hash of the text) to the results file. The knobs are the GLOSSA_OCR_* variables (see
/// <see cref="OcrKnobs"/>); with none set the engine is the app's own. A set is a list of point cases (id, image, x, y and
/// word and/or line and/or context and/or replica, lang) read as a lookup reads them, or of line cases (id, image, lines,
/// lang) read whole. <c>ocr-points &lt;eval_cases.json&gt; &lt;out.json&gt;</c> freezes the points of the S1 set.
/// </summary>
public static class OcrBench
{
    /// <summary>One lookup at a point. Word: any of "a|b"; Line: the line the word sits in; Context or Replica: the paragraph.</summary>
    public sealed record PointCase(string Id, string Image, double X, double Y, string? Word, string? Line, string? Context, string? Replica, string? Lang);

    private static readonly JsonSerializerOptions ReadJson = new() { PropertyNameCaseInsensitive = true };

    private static readonly JsonSerializerOptions WriteJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly JsonSerializerOptions LineJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What one lookup of a case gave in a pass: its time, the library's split and a signature of the text.</summary>
    private sealed record Sample(double Ms, double Cpu, OcrTimings? Timings);

    /// <summary>The accuracy of one case (a null field: the case has nothing to compare it with).</summary>
    private sealed record Score(bool? Word, bool? LineExact, double? LineCer, bool? Context, double? ContextCer);

    /// <summary>
    /// One set, one process: <paramref name="args"/> is the command line (ocr-bench, cases, results file, then --label, --dump or the model).
    /// Peak working set in the results is the process lifetime peak (warm-up pass and dictionaries included): for comparing runs, not the
    /// app's memory. The set p90 is taken over the per-case medians.
    /// </summary>
    public static async Task RunAsync(string[] args, WordLookup words)
    {
        string? label = null, dump = null, model = "base";
        for (var i = 3; i < args.Length; i++)
        {
            if (args[i] == "--label" && i + 1 < args.Length) label = args[++i];
            else if (args[i] == "--dump" && i + 1 < args.Length) dump = args[++i];
            else if (args[i] is "base" or "v5" or "v6" or "v6m") model = args[i];
            else throw new ArgumentException($"unknown argument '{args[i]}': --label <text>, --dump <file> or base|v5|v6|v6m is expected");
        }
        var casesPath = args[1];
        var resultsPath = args[2];
        var knobs = Knobs.Current;
        var runs = knobs.Runs ?? 1;
        var family = OcrEval.Family(model);
        if (knobs.Rec is not null && family != OcrModelFamily.CjkLatin)
            throw new ArgumentException($"GLOSSA_OCR_REC only applies to the base model, not {model}");
        var text = File.ReadAllText(casesPath);
        var lines = JsonDocument.Parse(text).RootElement.EnumerateArray().Any(c => c.TryGetProperty("lines", out _));
        var pointCases = lines ? [] : JsonSerializer.Deserialize<List<PointCase>>(text, ReadJson) ?? [];
        var lineCases = lines ? JsonSerializer.Deserialize<List<OcrEval.LinesCase>>(text, ReadJson) ?? [] : [];
        var count = lines ? lineCases.Count : pointCases.Count;
        var ids = lines ? lineCases.Select(c => c.Id).ToList() : pointCases.Select(c => c.Id).ToList();

        var born = Stopwatch.StartNew();
        using var ocr = OcrEval.Engine();
        ocr.Warm(family);
        var sessionMs = born.Elapsed.TotalMilliseconds;

        // One lookup of case i: the page as the lookup reads it, its time and the processor time it took.
        async Task<(OcrPage Page, Sample Sample)> Look(int i)
        {
            if (lines)
            {
                var c = lineCases[i];
                using var decoded = SKBitmap.Decode(c.Image) ?? throw new InvalidDataException("not an image: " + c.Image);
                using var bgra = decoded.Copy(SKColorType.Bgra8888);
                var bytes = bgra.GetPixelSpan().ToArray();
                var cpu0 = Cpu();
                var sw = Stopwatch.StartNew();
                var page = await ocr.RecognizeAsync(bytes, bgra.Width, bgra.Height, bgra.RowBytes, new PixelRect(0, 0, bgra.Width, bgra.Height),
                    family, CancellationToken.None, language: c.Lang);
                sw.Stop();
                return (page, new Sample(sw.Elapsed.TotalMilliseconds, (Cpu() - cpu0).TotalSeconds, page.Timings));
            }
            else
            {
                var c = pointCases[i];
                using var decoded = SKBitmap.Decode(c.Image) ?? throw new InvalidDataException("not an image: " + c.Image);
                var cpu0 = Cpu();
                var sw = Stopwatch.StartNew();
                var page = await OcrEval.RecognizeAround(ocr, decoded, c.X, c.Y, family, c.Lang, quiet: true);
                sw.Stop();
                return (page, new Sample(sw.Elapsed.TotalMilliseconds, (Cpu() - cpu0).TotalSeconds, page.Timings));
            }
        }

        // Warm-up: every case once, nothing recorded (the first pass pays for lazy allocations and the vertical session).
        for (var i = 0; i < count; i++) await Look(i);

        var samples = Enumerable.Range(0, count).Select(_ => new List<Sample>()).ToList();
        var passTotals = new List<double>();
        var signatures = new List<string>();
        OcrPage[] lastPages = new OcrPage[count];
        for (var pass = 0; pass < runs; pass++)
        {
            double total = 0;
            var signature = new StringBuilder();
            for (var i = 0; i < count; i++)
            {
                var (page, sample) = await Look(i);
                samples[i].Add(sample);
                total += sample.Ms;
                lastPages[i] = page;
                signature.Append(Dump(page, null, null, false)).Append('\n');
            }
            passTotals.Add(total);
            signatures.Add(signature.ToString());
        }

        // Accuracy and the text dump come from the last pass, with the words the lookup would plan with.
        var scores = new List<Score>();
        var dumpText = new StringBuilder();
        var hashText = new StringBuilder(); // the same without the scores: ORT's graph fusion moves them in the third decimal, never the text
        for (var i = 0; i < count; i++)
        {
            if (lines)
            {
                var c = lineCases[i];
                var page = words.Normalize(lastPages[i], c.Lang);
                scores.AddRange(ScoreLines(page, c));
                dumpText.AppendLine("=== " + c.Id).Append(Dump(page, null, null, true)).AppendLine();
                hashText.AppendLine("=== " + c.Id).Append(Dump(page, null, null, false)).AppendLine();
            }
            else
            {
                var c = pointCases[i];
                var forced = c.Lang is "en" or "ja" or "zh" ? c.Lang : null;
                var cjk = c.Lang == "ja" || (c.Lang is null && c.Replica is not null) ? "ja" : "zh";
                var page = words.Normalize(lastPages[i], forced);
                var hit = words.Hit(page, c.X, c.Y, cjk);
                scores.Add(ScorePoint(hit, c));
                dumpText.AppendLine("=== " + c.Id).Append(Dump(page, c, hit, true)).AppendLine();
                hashText.AppendLine("=== " + c.Id).Append(Dump(page, c, hit, false)).AppendLine();
            }
        }
        var stableText = signatures.Distinct().Count() == 1;
        var textHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashText.ToString())))[..16].ToLowerInvariant();
        if (dump is not null) File.WriteAllText(dump, dumpText.ToString(), new UTF8Encoding(false));

        // Per case and per set.
        var medians = samples.Select(s => OcrScoring.Median(s.Select(x => x.Ms))).ToList();
        for (var i = 0; i < count; i++)
        {
            var t = samples[i].Select(x => x.Timings).Where(x => x is not null).ToList();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{ids[i],-20} {medians[i],6:F0} ms  [{samples[i].Min(x => x.Ms):F0}..{samples[i].Max(x => x.Ms):F0}]  detector {OcrScoring.Median(t.Select(x => x!.DetectorMs)):F0}  reader wall {OcrScoring.Median(t.Select(x => x!.ReaderWallMs)):F0} thread {OcrScoring.Median(t.Select(x => x!.ReaderThreadMs)):F0}  lines {OcrScoring.Median(t.Select(x => (double)x!.Lines)):F0}"));
        }
        var all = samples.SelectMany(s => s).ToList();
        var timings = all.Where(x => x.Timings is not null).Select(x => x.Timings!).ToList();
        using var me = Process.GetCurrentProcess();
        me.Refresh();
        var cpuPerLookup = all.Sum(x => x.Cpu) / Math.Max(all.Count, 1);
        var setName = Path.GetFileNameWithoutExtension(casesPath);
        if (setName == "cases") setName = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(casesPath))) + "_cases"; // tategaki\cases.json
        double Rnd(double v) => Math.Round(v, 2);
        double Med(Func<OcrTimings, double> f) => Rnd(OcrScoring.Median(timings.Select(f)));
        var (dw, dh) = timings.Count > 0 ? (timings[0].DetectorWidth, timings[0].DetectorHeight) : (0, 0);

        int Yes(Func<Score, bool?> f) => scores.Count(s => f(s) == true);
        int Has(Func<Score, bool?> f) => scores.Count(s => f(s) is not null);
        double Mean(Func<Score, double?> f) => scores.Where(s => f(s) is not null).Select(s => f(s)!.Value).DefaultIfEmpty(0).Average();
        var result = new Dictionary<string, object?>
        {
            ["time"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
            ["label"] = label,
            ["set"] = setName,
            ["kind"] = lines ? "lines" : "points",
            ["model"] = model,
            ["cases"] = count,
            ["knobs"] = knobs.Describe(),
            ["runs"] = runs,
            ["sessionMs"] = Rnd(sessionMs),
            ["verticalSessionMs"] = Rnd(ocr.VerticalSessionMs),
            ["ms"] = new Dictionary<string, object?>
            {
                ["median"] = Rnd(OcrScoring.Median(medians)),
                ["p90"] = Rnd(OcrScoring.P90(medians)),
                ["mean"] = Rnd(medians.DefaultIfEmpty(0).Average()),
                ["passTotalMedian"] = Rnd(OcrScoring.Median(passTotals)),
                ["passTotals"] = passTotals.Select(Rnd).ToList(),
            },
            ["split"] = new Dictionary<string, object?>
            {
                ["detectorMs"] = Med(t => t.DetectorMs),
                ["readerThreadMs"] = Med(t => t.ReaderThreadMs),
                ["readerWallMs"] = Med(t => t.ReaderWallMs),
                ["libraryOtherMs"] = Med(t => t.LibraryOtherMs),
                ["prepMs"] = Med(t => t.PrepMs),
                ["afterMs"] = Med(t => t.AfterMs),
                ["verticalMs"] = Med(t => t.VerticalMs),
                ["lines"] = Med(t => t.Lines),
                ["readerInputWidth"] = Med(t => t.ReaderInputWidth),
                ["detectorInputFirst"] = $"{dw}x{dh}",
            },
            ["cpuSecPerLookup"] = Math.Round(cpuPerLookup, 3),
            ["peakWorkingSetMb"] = me.PeakWorkingSet64 >> 20,
            ["privateMb"] = me.PrivateMemorySize64 >> 20,
            ["accuracy"] = new Dictionary<string, object?>
            {
                ["wordOk"] = Yes(s => s.Word), ["wordN"] = Has(s => s.Word),
                ["lineExact"] = Yes(s => s.LineExact), ["lineN"] = Has(s => s.LineExact), ["lineCer"] = Math.Round(Mean(s => s.LineCer), 4),
                ["contextOk"] = Yes(s => s.Context), ["contextN"] = Has(s => s.Context), ["contextCer"] = Math.Round(Mean(s => s.ContextCer), 4),
            },
            ["stableText"] = stableText,
            ["textHash"] = textHash,
        };
        var json = JsonSerializer.Serialize(result, LineJson);
        File.AppendAllText(resultsPath, json + Environment.NewLine, new UTF8Encoding(false));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"-- {setName} {(label is null ? "" : label + " ")}[{string.Join(" ", knobs.Describe().Select(k => k.Key + "=" + k.Value))}] {count} cases x {runs}: median {OcrScoring.Median(medians):F0} ms, p90 {OcrScoring.P90(medians):F0} ms, "
            + $"detector {Med(t => t.DetectorMs):F0} reader wall {Med(t => t.ReaderWallMs):F0} thread {Med(t => t.ReaderThreadMs):F0}; cpu {cpuPerLookup:F2} s/lookup; peak {me.PeakWorkingSet64 >> 20} MB, private {me.PrivateMemorySize64 >> 20} MB; "
            + $"words {Yes(s => s.Word)}/{Has(s => s.Word)}, lines {Yes(s => s.LineExact)}/{Has(s => s.LineExact)} cer {Mean(s => s.LineCer):0.000}, context {Yes(s => s.Context)}/{Has(s => s.Context)}; "
            + $"session {sessionMs:F0} ms; text {textHash}{(stableText ? "" : " UNSTABLE between passes")}"));
    }

    private static TimeSpan Cpu()
    {
        using var p = Process.GetCurrentProcess();
        return p.TotalProcessorTime;
    }

    /// <summary>The word, line and paragraph a point case asks for, against what the lookup found.</summary>
    private static Score ScorePoint(Glossa.Core.Text.WordHit? hit, PointCase c)
    {
        bool? word = null;
        if (c.Word is not null) word = c.Word.Split('|').Any(w => OcrScoring.Letters(w) == OcrScoring.Letters(hit?.Word ?? ""));
        else if (c.Replica is not null) word = hit is { Word.Length: > 0 } && hit.Word.All(ch => c.Replica.Contains(ch));
        bool? lineExact = null;
        double? lineCer = null;
        if (c.Line is not null)
        {
            lineCer = OcrScoring.Cer(hit?.Line ?? "", c.Line);
            lineExact = OcrScoring.Letters(hit?.Line ?? "") == OcrScoring.Letters(c.Line);
        }
        bool? context = null;
        double? contextCer = null;
        if ((c.Context ?? c.Replica) is { } expected)
        {
            var got = OcrScoring.Letters(hit?.Context ?? "");
            var want = OcrScoring.Letters(expected);
            context = got.Contains(want, StringComparison.Ordinal);
            contextCer = OcrScoring.SubstringDistance(want, got) / (double)Math.Max(want.Length, 1);
        }
        return new Score(word, lineExact, lineCer, context, contextCer);
    }

    /// <summary>Each true line of a line case, looked for in what was read (a line glued to its neighbour still counts).</summary>
    private static IEnumerable<Score> ScoreLines(OcrPage page, OcrEval.LinesCase c)
    {
        var read = page.Lines.Select(l => OcrScoring.Letters(l.Text)).ToList();
        foreach (var want in c.Lines)
        {
            var w = OcrScoring.Letters(want);
            var best = read.Count == 0 ? w.Length : read.Min(r => OcrScoring.SubstringDistance(w, r));
            yield return new Score(null, best == 0, best / (double)Math.Max(w.Length, 1), null, null);
        }
    }

    /// <summary>The text of a page, line by line with boxes in whole pixels (and scores) and the pieces of each line, and what the point found.</summary>
    private static string Dump(OcrPage page, PointCase? c, Glossa.Core.Text.WordHit? hit, bool withScore)
    {
        var sb = new StringBuilder();
        foreach (var l in page.Lines.OrderBy(l => l.Box.Top).ThenBy(l => l.Box.Left))
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"[{l.Box.Left:F0},{l.Box.Top:F0} {l.Box.Width:F0}x{l.Box.Height:F0}]{(l.Vertical ? " V" : "")}{(withScore ? $" {l.Score:0.000}" : "")} {l.Text} | {string.Join(" ", l.Words.Select(w => $"{w.Text}@{w.Box.Left:F0}-{w.Box.Right:F0}"))}"));
        if (c is not null)
            sb.AppendLine(hit is null ? "-- no text under the point"
                : $"-- word [{hit.Word}] line [{hit.Line}] context [{hit.Context}] at {hit.ContextOffset}");
        return sb.ToString();
    }

    /// <summary>
    /// <c>ocr-points &lt;eval_cases.json&gt; &lt;out.json&gt;</c>: freezes the S1 points once. Where each word is comes from the whole
    /// frame read by a separate default engine, as <c>--selftest</c> finds it (the first line holding the word, the middle of
    /// the word's first character); the line and paragraph the lookup finds there on that reading are the truth to compare with.
    /// An existing output is never overwritten.
    /// </summary>
    public static async Task PointsAsync(string casesPath, string outPath, WordLookup words)
    {
        if (File.Exists(outPath)) throw new IOException(outPath + " exists: the points are frozen once");
        var cases = JsonSerializer.Deserialize<List<OcrEval.Case>>(File.ReadAllText(casesPath), ReadJson) ?? [];
        using var locator = new OcrEngine(DataPaths.OcrModels); // the default engine: the knobs do not move the frozen points
        var frozen = new List<PointCase>();
        foreach (var c in cases.Where(c => c.Image is not null && File.Exists(c.Image)))
        {
            using var decoded = SKBitmap.Decode(c.Image) ?? throw new InvalidDataException("not an image: " + c.Image);
            using var bgra = decoded.Copy(SKColorType.Bgra8888);
            var page = await locator.RecognizeAsync(bgra.GetPixelSpan().ToArray(), bgra.Width, bgra.Height, bgra.RowBytes,
                new PixelRect(0, 0, bgra.Width, bgra.Height), OcrModelFamily.CjkLatin, CancellationToken.None);
            var line = page.Lines.FirstOrDefault(l => l.Text.Contains(c.Word, StringComparison.Ordinal));
            if (line is null)
            {
                Console.WriteLine($"no point: {c.Id} ({c.Word})");
                continue;
            }
            var at = line.Text.IndexOf(c.Word, StringComparison.Ordinal);
            var x = (int)(line.Box.Left + line.Box.Width * (at + 0.5) / line.Text.Length);
            var y = (int)line.Box.CenterY;
            var forced = c.Lang is "en" or "ja" or "zh" ? c.Lang : null;
            var hit = words.Hit(words.Normalize(page, forced), x, y, c.Lang == "ja" ? "ja" : "zh");
            Console.WriteLine($"{c.Id,-18} ({x},{y}) word [{c.Word}] -> hit [{hit?.Word}] line [{hit?.Line}]");
            frozen.Add(new PointCase(c.Id, c.Image, x, y, c.Word, hit?.Line, hit?.Context, null, c.Lang));
        }
        File.WriteAllText(outPath, JsonSerializer.Serialize(frozen, WriteJson), new UTF8Encoding(false));
        Console.WriteLine($"-- {frozen.Count} points of {cases.Count(c => c.Image is not null)} cases written to {outPath}");
    }
}

/// <summary>The GLOSSA_OCR_* measuring knobs of this process (read once; a bad value stops the run).</summary>
internal static class Knobs
{
    private static OcrKnobs? _current;

    /// <summary>Parsed on first use, not in a static initializer: a bad value then reaches the user as its own message, not a TypeInitializationException.</summary>
    public static OcrKnobs Current => _current ??= OcrKnobs.Parse(Environment.GetEnvironmentVariable);
}
