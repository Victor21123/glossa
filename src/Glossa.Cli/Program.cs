using System.Diagnostics;
using System.Text;
using Glossa.Core.Config;
using Glossa.Core.Dictionaries;

// Dictionary maintenance and checks without the UI:
//   glossa-cli list
//   glossa-cli install <catalog id> [--keep]
//   glossa-cli import <file>
//   glossa-cli lookup <lang> <term> [more candidates…]
//   glossa-cli level <lang> <term> [reading]
//   glossa-cli runtime [cuda|vulkan]
//   glossa-cli pictures <query…>   (meaning pictures: search, fetch, shrink; nothing written)
//   glossa-cli update-check [--as <version>]   (one real request to GitHub through the app's code path; nothing written)
Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0)
{
    Console.WriteLine("usage: list | install <id> [--keep] | import <file> | lookup <lang> <term…> | level <lang> <term> [reading]");
    return 1;
}

var sw = Stopwatch.StartNew();
var progress = new ConsoleProgress();
switch (args[0])
{
    case "list":
    {
        using var dicts = Open();
        foreach (var p in dicts.Installed)
            Console.WriteLine($"{p.Id,-16} {p.SourceLanguage}→{p.TargetLanguage}  {p.Entries,9:N0} entries  {p.SizeBytes >> 20,5} MB  {p.Title}");
        foreach (var item in DictionaryCatalog.Items)
            Console.WriteLine($"catalog {item.Id,-16} {(DictionaryCatalog.IsInstalled(item, DataPaths.Packs, DataPaths.Levels) ? "installed" : "-")}  {item.Title}");
        break;
    }
    case "install":
    {
        var item = DictionaryCatalog.Items.FirstOrDefault(i => i.Id == args[1]) ?? throw new ArgumentException("unknown id " + args[1]);
        using var http = new HttpClient { Timeout = TimeSpan.FromHours(2) };
        using var direct = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromHours(2) };
        var ctx = new CatalogContext(http, direct, DataPaths.Sources, DataPaths.Packs, DataPaths.Work, DataPaths.Levels,
            DataPaths.Cedict, progress, CancellationToken.None);
        await DictionaryCatalog.InstallAsync(item, ctx, keepSources: args.Contains("--keep"));
        Console.WriteLine();
        Console.WriteLine($"installed {item.Id} in {sw.Elapsed.TotalSeconds:F0} s");
        break;
    }
    case "runtime":
    {
        // The official llama.cpp build, downloaded and unpacked exactly as «Движок» → «Скачать» does.
        var entry = Glossa.Core.Llm.RuntimeCatalog.For(args.Length > 1 ? args[1] : "cuda") ?? throw new ArgumentException("cuda or vulkan");
        using var http = new HttpClient { Timeout = TimeSpan.FromHours(2) };
        using var direct = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromHours(2) };
        var shown = new Progress<Glossa.Core.Llm.ModelProgress>(p =>
            Console.Write($"\r{(p.Verifying ? "checking/unpacking" : "downloading")} {p.Done >> 20} / {p.Total >> 20} MB   "));
        var server = await new Glossa.Core.Llm.RuntimeInstaller(new Glossa.Core.Llm.ModelDownloader(http, direct))
            .InstallAsync(entry, DataPaths.Runtime, shown, CancellationToken.None);
        Console.WriteLine();
        Console.WriteLine($"{entry.Release} {entry.Id}: {server} in {sw.Elapsed.TotalSeconds:F0} s");
        break;
    }
    case "pictures":
    {
        // «Картинка значения» as the dialog finds it: the search, each thumbnail fetched and shrunk, all in memory.
        using var proxied = new HttpClient();
        using var direct = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var pictures = new Glossa.Core.Pictures.MeaningPictures(direct, proxied);
        var query = string.Join(' ', args.Skip(1));
        var search = await pictures.SearchAsync(query, CancellationToken.None);
        Console.WriteLine($"\"{query}\": {search.Found.Count} found{(search.Offline ? ", offline" : "")} in {sw.Elapsed.TotalSeconds:F1} s");
        foreach (var c in search.Found)
        {
            var t0 = sw.Elapsed;
            var bytes = await pictures.FetchAsync(c, CancellationToken.None);
            var stored = bytes is null ? null : Glossa.Core.Pictures.PictureFiles.Shrink(bytes);
            using var decoded = stored is null ? null : SkiaSharp.SKBitmap.Decode(stored);
            Console.WriteLine($"  {c.Source,-17} {(bytes is null ? "fetch failed" : $"{bytes.Length / 1024} KB")} -> "
                + $"{(decoded is null ? "not a picture" : $"{decoded.Width}x{decoded.Height} {stored!.Length / 1024} KB")} "
                + $"{(sw.Elapsed - t0).TotalMilliseconds:F0} ms  {c.Keep("").Credit}");
            Console.WriteLine($"    {c.ThumbUrl}");
        }
        break;
    }
    case "update-check":
    {
        // The update check as the app runs it (the system proxy first, then direct), without touching settings: what GitHub
        // names as latest and what the check would say for this version (--as <version> pretends to be another one).
        var asAt = Array.IndexOf(args, "--as");
        Glossa.Core.Updates.AppVersion running;
        if (asAt < 0) running = Glossa.Core.Updates.AppVersion.Current;
        else if (asAt + 1 >= args.Length || Glossa.Core.Updates.AppVersion.Parse(args[asAt + 1]) is not { } pretended)
        {
            Console.WriteLine("--as needs a version, for example --as 0.0.2" + (asAt + 1 < args.Length ? $" (got: {Glossa.Core.Updates.UpdateCheck.Plain(args[asAt + 1], 40)})" : ""));
            return 1;
        }
        else running = pretended;
        using var proxied = Glossa.Core.Updates.UpdateChecker.CreateClient(useSystemProxy: true);
        using var direct = Glossa.Core.Updates.UpdateChecker.CreateClient(useSystemProxy: false);
        var outcome = await new Glossa.Core.Updates.UpdateChecker(proxied, direct).CheckAsync(running, CancellationToken.None);
        Console.WriteLine($"running {running}: {Glossa.Core.Updates.UpdateTexts.For(outcome)} ({sw.Elapsed.TotalSeconds:F1} s)");
        if (outcome.Release is { } release)
        {
            // Everything printed from the answer is cleaned of control and bidi characters first.
            Console.WriteLine($"latest {release.Tag} \"{Glossa.Core.Updates.UpdateCheck.Plain(release.Name)}\", published {release.PublishedUtc:u}, draft {release.Draft}, prerelease {release.Prerelease}");
            Console.WriteLine($"page {release.Url}");
        }
        else Console.WriteLine($"failure {outcome.Failure}: {outcome.Detail}");
        var settings = new AppSettings();
        Console.WriteLine($"would notify: {(outcome.Release is { } r && Glossa.Core.Updates.UpdateCheck.ShouldNotify(r, running, settings.Updates) ? "yes" : "no")}");
        break;
    }
    case "import":
    {
        var info = DictionaryImport.Import(args[1], DataPaths.Packs, DataPaths.Work, null, progress, CancellationToken.None);
        Console.WriteLine();
        Console.WriteLine($"imported {info.Id}: {info.Title} {info.SourceLanguage}→{info.TargetLanguage}, {info.Entries:N0} entries, {info.SizeBytes >> 20} MB in {sw.Elapsed.TotalSeconds:F0} s");
        break;
    }
    case "lookup":
    {
        using var dicts = Open();
        var t0 = sw.Elapsed;
        var sections = dicts.Lookup(args[1], args.Skip(2).ToList(), perPack: 3);
        var ms = (sw.Elapsed - t0).TotalMilliseconds;
        foreach (var s in sections)
        {
            Console.WriteLine($"== {s.Pack.Title}");
            foreach (var e in s.Entries)
            {
                Console.WriteLine($"  {e.Headword}  {e.Reading}  (rank {e.Rank})");
                foreach (var line in DictMarkup.Parse(e.Body).Take(14))
                    Console.WriteLine("    " + new string(' ', line.Indent * 2) + string.Concat(line.Spans.Select(Render)));
            }
        }
        Console.WriteLine($"-- {sections.Count} sections in {ms:F1} ms; hint: {DictionaryService.Hint(sections, "ru", 200)}");
        break;
    }
    case "suggest":
    {
        // suggest <lang> <word>...: what the card offers when a misread word is corrected
        using var bench = new Bench();
        foreach (var word in args.Skip(2))
        {
            var t0 = sw.Elapsed;
            var list = bench.Words.Suggestions(args[1], word);
            Console.WriteLine($"{word} -> {string.Join(", ", list)}  ({(sw.Elapsed - t0).TotalMilliseconds:F0} ms)");
        }
        break;
    }
    case "level":
    {
        using var levels = new LevelService(DataPaths.Levels);
        Console.WriteLine(levels.LevelOf(args[1], args[2], args.Length > 3 ? args[3] : null) ?? "(none)");
        break;
    }
    case "ocr":
    {
        using var bench = new Bench();
        var page = await bench.OcrAsync(args[1]);
        foreach (var line in page.Lines)
            Console.WriteLine($"[{line.Box.Left:F0},{line.Box.Top:F0} {line.Box.Width:F0}x{line.Box.Height:F0}] {line.Text}");
        Console.WriteLine($"-- {page.Lines.Count} lines in {page.Elapsed.TotalMilliseconds:F0} ms");
        break;
    }
    case "ocr-at":
    {
        // ocr-at <image> <x> <y> [ja|zh|en]: one lookup at a point of a saved frame, lines and context as the app sees them
        using var bench = new Bench();
        await OcrEval.AtAsync(args[1], double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture),
            double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture), args.Length > 4 ? args[4] : null, bench.Words);
        break;
    }
    case "ocr-zone":
    {
        // ocr-zone <image> <left> <top> <right> <bottom> [en|ja|zh] [--vision <api root>]: «Зона» as the app makes it
        using var bench = new Bench();
        double Arg(int i) => double.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture);
        var zoneLang = args.Length > 6 && !args[6].StartsWith("--", StringComparison.Ordinal) ? args[6] : null;
        await OcrEval.ZoneAsync(args[1], new Glossa.Core.Ocr.PixelRect(Arg(2), Arg(3), Arg(4), Arg(5)), zoneLang,
            OcrEval.Options.Parse(args, zoneLang is null ? 6 : 7), bench.Words);
        break;
    }
    case "ocr-point":
    {
        // ocr-point <cases.json> --vision <api root> [center|marker|boxes] [--piece WxH]: stylized text at a point, read by the model
        using var bench = new Bench();
        await OcrPoint.RunAsync(args[1], args, bench.Words);
        break;
    }
    case "ocr-eval":
    {
        // ocr-eval <cases.json> [base|v5|v6|v6m] [--vision <api root>]: the word under the point on hard frames
        using var bench = new Bench();
        await OcrEval.RunAsync(args[1], OcrEval.Options.Parse(args, 2), bench.Words);
        break;
    }
    case "ocr-lines":
    {
        // ocr-lines <cases.json> [base|v5|v6|v6m] [--vision <api root>]: pieces of game screens, each true line against what was read
        using var bench = new Bench();
        await OcrEval.LinesAsync(args[1], OcrEval.Options.Parse(args, 2), bench.Words);
        break;
    }
    case "ocr-bench":
    {
        if (args.Length < 3) { Console.WriteLine("usage: ocr-bench <cases.json> <results.jsonl> [--label text] [--dump file] [base|v5|v6|v6m]"); return 1; }
        // ocr-bench <cases.json> <results.jsonl> [--label text] [--dump file] [base|v5|v6|v6m]: one warm-up pass and GLOSSA_OCR_RUNS timed ones, one JSON line appended
        using var bench = new Bench();
        await OcrBench.RunAsync(args, bench.Words);
        break;
    }
    case "ocr-points":
    {
        if (args.Length < 3) { Console.WriteLine("usage: ocr-points <eval_cases.json> <out.json>"); return 1; }
        // ocr-points <eval_cases.json> <out.json>: the S1 points, found once on the whole frames (never overwrites)
        using var bench = new Bench();
        await OcrBench.PointsAsync(args[1], args[2], bench.Words);
        break;
    }
    case "ocr-found":
    {
        // ocr-found <eval_cases.json> [base|v5|v6]: whether each word is read anywhere on its frame, and how many would be read again
        using var bench = new Bench();
        await OcrEval.FoundAsync(args[1], OcrEval.Options.Parse(args, 2), bench.Words);
        break;
    }
    case "dictcheck":
    {
        // dictcheck <cases.json> <results.json>: the "как в словаре" mark for translations of a finished eval run
        using var bench = new Bench();
        await bench.DictionaryCheckAsync(args[1], args[2]);
        break;
    }
    case "shot":
    case "plan":
    {
        // shot <image> <word> | plan <lang> "<line of text>" <word>
        using var bench = new Bench();
        var plan = await bench.PlanAsync(args[0] == "shot"
            ? new EvalCase { Image = args[1], Word = args[2] }
            : new EvalCase { Lang = args[1], Context = args[2], Word = args[3] });
        if (plan is null) { Console.WriteLine("word not found"); return 1; }
        Console.WriteLine($"hit '{plan.Hit.Word}' [{plan.Language}] form={plan.Seed.DictionaryForm} reading={plan.Seed.Reading} level={plan.Seed.Level}");
        Console.WriteLine($"context: {plan.Hit.Context}");
        Console.WriteLine($"candidates: {string.Join(" | ", plan.Candidates)}");
        foreach (var s in plan.Sections)
            Console.WriteLine($"{s.Pack.Title}: {string.Join(" | ", s.Entries.Select(e => e.Headword))}");
        Console.WriteLine($"hint: {plan.Hint}");
        break;
    }
    case "eval":
    {
        // eval <cases.json> <out.json> --card <url>[|model] [--tr <url>[|model]] [--dict-hint off]
        using var bench = new Bench { HintDictionary = Opt(args, "--dict-hint") != "off" };
        await bench.EvalAsync(args[1], args[2], Opt(args, "--card"), Opt(args, "--tr"));
        break;
    }
    case "secrets":
        // secrets init | secrets word   (the author's companion keys, outside the repository: SecretsTool)
        return SecretsTool.Run(args);
    case "companions":
        // companions pack [catalog]   (assets\companions -> <secrets>\companions.pack, encrypted)
        return SecretsTool.Pack(args);
    case "update-manifest":
        return await SecretsTool.Manifest(args);
    default:
        Console.WriteLine("unknown command");
        return 1;
}
return 0;

static string? Opt(string[] a, string name) => Array.IndexOf(a, name) is var i and >= 0 && i + 1 < a.Length ? a[i + 1] : null;

static DictionaryService Open()
{
    var d = new DictionaryService(DataPaths.Packs);
    foreach (var e in d.Reload([], [])) Console.WriteLine("! " + e);
    return d;
}

// Styles as plain-text hints: *bold*, _italic_, <label>, «accent», {example}, ~muted~, →ref.
static string Render(MarkupSpan s)
{
    var t = s.Text;
    if (s.Style.HasFlag(SpanStyle.Label)) t = $"<{t}>";
    if (s.Style.HasFlag(SpanStyle.Accent)) t = $"«{t}»";
    if (s.Style.HasFlag(SpanStyle.Example)) t = $"{{{t}}}";
    if (s.Style.HasFlag(SpanStyle.Ref)) t = "→" + t;
    if (s.Style.HasFlag(SpanStyle.Bold)) t = $"*{t}*";
    return t;
}

sealed class ConsoleProgress : IProgress<ImportProgress>
{
    private string _last = "";
    private DateTime _at;

    public void Report(ImportProgress value)
    {
        var line = $"{value.Stage} {value.Fraction:P0}";
        if (line == _last || (DateTime.UtcNow - _at).TotalMilliseconds < 500 && value.Fraction < 1) return;
        _last = line;
        _at = DateTime.UtcNow;
        Console.Write("\r" + line.PadRight(70));
    }
}
