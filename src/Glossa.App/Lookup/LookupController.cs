using System.Diagnostics;
using Glossa.App.Ai;
using Glossa.App.Capture;
using Glossa.App.Interop;
using Glossa.App.Views;
using Glossa.Core.Config;
using Glossa.Core.Dictionaries;
using Glossa.Core.Library;
using Glossa.Core.Llm;
using Glossa.Core.Logging;
using Glossa.Core.Lookup;
using Glossa.Core.Ocr;
using Glossa.Core.Text;

namespace Glossa.App.Lookup;

/// <summary>
/// One lookup, end to end: capture → OCR around the cursor → word + context → card skeleton →
/// AI fields streamed in → word saved. A new lookup cancels the one in flight.
/// </summary>
public sealed class LookupController(
    Func<AppSettings> settings,
    OcrEngine ocr,
    WordLookup words,
    AiRouter ai,
    EyesService eyesService,
    LibraryStore library,
    LookupPopup popup,
    LookupViewModel vm,
    Speech.SpeechService speech,
    ILog log)
{
    private static readonly System.Globalization.CultureInfo Russian = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");

    private readonly CardService _cards = new();
    private readonly TranslationService _translator = new();
    private CancellationTokenSource? _cts;
    private Pending? _pending;
    private Func<Task>? _deferred;
    private readonly CardCache _cache = new(300);

    /// <summary>The program the last word was looked up in (the AI unloads sooner while it stays in front).</summary>
    public string? LastAppExe { get; private set; }

    /// <summary>How each lookup ended, for the check list in Настройки → Вызов и клавиши.</summary>
    public event Action<LookupReport>? Reported;

    /// <summary>What the current card would save.</summary>
    private sealed class Pending
    {
        public required WordHit Hit { get; set; }
        public required CapturedFrame Frame { get; init; }
        public required Run Run { get; init; }
        public required string AppExe { get; init; }
        public required string WindowTitle { get; init; }
        public required WordCard Card { get; set; }
        public string? SavedId { get; set; }

        /// <summary>What the first save added to the library, taken back if the user corrects the word or unsaves it.</summary>
        public RecordedLookup? Added { get; set; }

        /// <summary>The user took the word back out (S on a saved card): the finished card must not autosave it again.</summary>
        public bool Declined { get; set; }

        /// <summary>The word as recognized, when the model read it differently (offered back when correcting).</summary>
        public string? Misread { get; set; }
    }

    /// <summary>One lookup's frame, point, game and settings, and when each stage finished (ms from the key press).</summary>
    private sealed class Run(CapturedFrame frame, Native.POINT cursor, LookupContext context, Stopwatch sw, AppSettings settings,
        string? forced, string cjk, CancellationToken ct)
    {
        public CapturedFrame Frame => frame;
        public Native.POINT Cursor => cursor;
        public LookupContext Context => context;
        public Stopwatch Sw => sw;
        public AppSettings Settings => settings;
        public string? Forced => forced;
        public string Cjk => cjk;
        public CancellationToken Ct => ct;
        public long Capture { get; init; }
        public long Ocr { get; init; }
        public long Plan { get; set; }
        public long Card { get; set; }

        /// <summary>Saved even with autosave off: the corrected word of a card the user had saved.</summary>
        public bool SaveAnyway { get; init; }

        /// <summary>The word was read by the model from the picture where the recognizer found no text: not read again.</summary>
        public bool Seen { get; set; }

        public LookupStages Stages(long? first = null, long? ai = null) => new(Capture, Ocr, Plan, Card, first, ai);
    }

    /// <summary>The word the card is about, as the frame reads it (what F2 starts correcting).</summary>
    public string? CurrentWord => _pending?.Hit.Word;

    /// <summary>The card shown now and the place it was made for (the selftest writes them down to judge the AI).</summary>
    public (WordHit Hit, WordCard Card)? Current => _pending is { } p ? (p.Hit, p.Card) : null;

    /// <summary>
    /// Spellings to offer when the user corrects the word: the recognizer's own reading if the model changed it, then
    /// dictionary words a letter or two away (Latin script), the commonest first. Takes up to ~0.1 s: call off the UI thread.
    /// </summary>
    public IReadOnlyList<string> CorrectionChoices()
    {
        if (_pending is not { } p) return [];
        var current = p.Hit.Word;
        var choices = new List<string>();
        if (p.Misread is { } misread) choices.Add(misread);
        choices.AddRange(words.Suggestions(p.Card.Language, current));
        return choices.Where(c => !string.Equals(c, current, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
    }

    /// <summary>
    /// The user's spelling of a misread word (F2 or a click on it in the card): whatever the lookup of the misread word
    /// added to the library is taken back, and the card is made again for the corrected word in the same sentence, frame
    /// and game - saved in its place.
    /// </summary>
    public async Task CorrectAsync(string word)
    {
        word = word.Trim();
        if (_pending is not { } p || word.Length == 0 || word == p.Hit.Word) return;
        _deferred = null;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        // The misread card is gone: S (or the save button) meanwhile must not save it again.
        _pending = null;
        vm.IsSaved = false;
        var wasSaved = p.Added is not null;
        try
        {
            if (p.Added is { } added)
            {
                try
                {
                    foreach (var shot in library.Retract(added)) DeleteShot(shot);
                }
                catch (Exception ex)
                {
                    log.Error("Retract failed", ex); // the misread word stays in the library; the correction goes on
                }
                p.Added = null;
            }
            log.Info($"lookup: corrected '{p.Hit.Word}' -> '{word}'");
            var old = p.Run;
            // A word saved by hand (autosave off) is saved again under its corrected spelling.
            var run = new Run(old.Frame, old.Cursor, old.Context, Stopwatch.StartNew(), settings(), old.Forced, old.Cjk, cts.Token)
            {
                SaveAnyway = wasSaved,
            };
            await ShowAsync(run, p.Hit.Respelled(word), page: null);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            log.Error("Corrected lookup failed", ex);
            vm.Error = ex.Message;
            vm.IsBusy = false;
        }
    }

    private void DeleteShot(string shot)
    {
        try
        {
            File.Delete(Path.Combine(DataPaths.Root, shot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"shot not deleted: {shot} ({ex.Message})");
        }
    }

    /// <summary>
    /// A lookup at a point of a captured frame, errors reported to the card and the check list. <paramref name="page"/>
    /// is a still frame recognized once as a whole; without it the region around the point is recognized.
    /// </summary>
    public async Task LookupAsync(CapturedFrame frame, int x, int y, LookupContext context, Stopwatch sw, OcrPage? page = null)
    {
        try
        {
            await RunAsync(frame, x, y, context, sw, page);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            log.Error("Lookup failed", ex);
            vm.IsBusy = false;
            if (popup.IsVisible)
            {
                vm.Error = ex.Message;
            }
            else
            {
                // Failed before the card came up (the recognition): without it nothing is seen, and a paused game wakes only
                // when the card closes.
                vm.ShowMessage("Не получилось: " + ex.Message);
                popup.ShowNear(new PixelRect(x, y, x + 1, y + 1));
            }
            Report(context.Trigger, "ошибка: " + ex.Message, ok: false);
        }
    }

    /// <summary>Stops the lookup in flight (a still frame closed under it).</summary>
    public void Cancel()
    {
        _deferred = null;
        _cts?.Cancel();
    }

    private void Report(string trigger, string result, bool ok, double? aiSeconds = null, string? model = null, LookupStages? stages = null) =>
        Reported?.Invoke(new LookupReport(DateTime.Now, trigger, result, ok, aiSeconds, model, stages));

    /// <summary>A word left the library from the card (S on a saved word): the open "Словарь" reloads.</summary>
    public event Action? WordRemoved;

    /// <summary>
    /// S, the bookmark or X on the pad: saves the card's word, and on a saved card takes this lookup back out - a word
    /// it created goes away with its frame, a word that was there before loses only this sentence (its study stays).
    /// </summary>
    public void ToggleSave()
    {
        if (_pending is not { } p) return;
        if (p.Run.Context.Trial)
        {
            vm.Status = "Это проба: слово не сохраняется.";
            return;
        }
        if (p.SavedId is null)
        {
            p.Declined = false;
            Save(p);
        }
        else
        {
            Unsave(p);
        }
    }

    private void Unsave(Pending p)
    {
        try
        {
            if (p.Added is { } added)
                foreach (var shot in library.Retract(added)) DeleteShot(shot);
            p.Added = null;
            p.SavedId = null;
            p.Declined = true;
            vm.IsSaved = false;
            WordRemoved?.Invoke();
        }
        catch (Exception ex)
        {
            log.Error("Unsave failed", ex);
            vm.Error = "Не удалось убрать слово: " + ex.Message;
        }
    }

    /// <summary>
    /// Whether the card goes to the library when it is ready: by autosave (or as the corrected spelling of a saved word)
    /// unless the user took it back out, and always when the user saved it by hand while the AI was still writing - the
    /// first save held only the dictionary part.
    /// </summary>
    private static bool Keeps(Pending p, Run run, AppSettings s) =>
        !run.Context.Trial && !p.Declined && (s.AutoSaveWords || run.SaveAnyway || p.SavedId is not null);

    /// <summary>Pronounces the headword of the current card.</summary>
    public async void Speak()
    {
        if (_pending is not { } p) return;
        var text = p.Card.DictionaryForm ?? p.Hit.Word;
        try
        {
            if (!await speech.SpeakAsync(text, p.Card.Language))
                vm.Status = $"Нет голоса для языка \"{Languages.RussianName(p.Card.Language)}\" - установите его: Параметры -> Время и язык -> Речь.";
        }
        catch (Exception ex)
        {
            log.Error("TTS failed", ex);
        }
    }

    /// <summary>
    /// The lookup on a frame already captured, with <paramref name="sw"/> started at the key press. Glossa.exe
    /// --selftest drives it with saved screenshots, so the whole path is checked without touching the screen.
    /// </summary>
    public Task RunAsync(CapturedFrame frame, int x, int y, string title, string exe, Stopwatch sw) =>
        RunAsync(frame, x, y, new LookupContext(settings().Hotkey, title, exe) { Trial = Trial }, sw, null);

    private async Task RunAsync(CapturedFrame frame, int x, int y, LookupContext context, Stopwatch sw, OcrPage? whole)
    {
        _deferred = null;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        var cursor = new Native.POINT { X = x, Y = y };
        var tCapture = sw.ElapsedMilliseconds;

        var s = settings();
        // The game's profile may read its text in one language (Игры и профили), else as in Языки.
        var screenLanguage = context.Choices?.Language ?? s.ScreenLanguage;
        OcrPage page;
        if (whole is not null)
        {
            page = whole; // a still frame: recognized once, every word on it is at hand
        }
        else
        {
            var family = screenLanguage == "ru" ? OcrModelFamily.Cyrillic : OcrModelFamily.CjkLatin;
            var (read, crop) = await RecognizeAroundAsync(frame, cursor.X, cursor.Y, family, screenLanguage, ct);
            page = read;
            if (s.DebugOcrDumps)
            {
                var dump = ShotStore.SaveJpeg(DataPaths.Logs, crop.Bgra, crop.Width, crop.Height, crop.Stride, quality: 92);
                log.Info($"debug: cursor=({cursor.X},{cursor.Y}) monitor={frame.Bounds} roi={crop.Region} " +
                         $"size={crop.Width}x{crop.Height} lines={page.Lines.Count} dump={dump}");
            }
        }
        ct.ThrowIfCancellationRequested();
        var tOcr = sw.ElapsedMilliseconds;

        // A game always in one language (Языки, or its profile) skips the guessing: its text is read as that language.
        var forced = screenLanguage is "en" or "ja" or "zh" ? screenLanguage : null;
        var cjk = forced is "ja" or "zh" ? forced : s.PreferredCjk;
        var run = new Run(frame, cursor, context, sw, s, forced, cjk, ct) { Capture = tCapture, Ocr = tOcr };
        page = words.Normalize(page, forced);
        var hit = words.Hit(page, cursor.X, cursor.Y, cjk);
        if (hit is not null)
        {
            await ShowAsync(run, hit, page);
            return;
        }
        log.Info($"lookup: no text recognized (capture {tCapture} ms, ocr {tOcr} ms, {page.Lines.Count} lines)");
        // A stylized font (neon outlines, glow: a title menu, 2026-09-30) the recognizer does not find at all: the model
        // with sight reads the piece of screen around the point - at once, or on Tab when the AI waits for it. Not beside
        // a column of vertical text: the model's piece of screen is a horizontal one, it would read the neighbours' strokes.
        if (VisionReading.NearVertical(page, cursor.X, cursor.Y))
        {
            NoText(run, hint: false);
        }
        else if (context.Choices?.Ai == "off")
        {
            NoText(run);
        }
        else if (s.Performance.AiOnDemand)
        {
            vm.ShowMessage("Под курсором не найден текст. Tab - прочитать по картинке");
            popup.ShowNear(new PixelRect(cursor.X, cursor.Y, cursor.X + 1, cursor.Y + 1));
            _deferred = () => SeeAsync(run, page);
            Report(context.Trigger, "под курсором нет текста, по картинке - Tab", ok: false, stages: run.Stages());
        }
        else
        {
            await SeeAsync(run, page);
        }
    }

    /// <summary>
    /// The recognition of a lookup at a point: the window around it (<see cref="LookupRegion.Around"/>), and once more in a
    /// window as tall as the screen when a column of vertical text near the cursor reaches the top or bottom of the first
    /// (a column is long: the low window reads half of it). The second recognition is paid only then.
    /// </summary>
    private async Task<(OcrPage Page, (byte[] Bgra, int Width, int Height, int Stride, PixelRect Region) Crop)> RecognizeAroundAsync(
        CapturedFrame frame, double x, double y, OcrModelFamily family, string? language, CancellationToken ct)
    {
        var crop = frame.Crop(LookupRegion.Around(x, y));
        var page = await ocr.RecognizeAsync(crop.Bgra, crop.Width, crop.Height, crop.Stride, crop.Region, family, ct, frame.Width, language);
        // A long line near the cursor cut at the window's side is read once more in the window moved over it.
        if (LookupRegion.Sideways(page, crop.Region, frame.Bounds, x, y) is { } side)
        {
            ct.ThrowIfCancellationRequested();
            var moved = frame.Crop(side);
            var whole = await ocr.RecognizeAsync(moved.Bgra, moved.Width, moved.Height, moved.Stride, moved.Region, family, ct, frame.Width, language);
            log.Info($"lookup: a line runs past the side of the region, read again in {moved.Region} " +
                     $"({page.Elapsed.TotalMilliseconds:F0} + {whole.Elapsed.TotalMilliseconds:F0} ms)");
            return (LookupRegion.MergeRows(page, whole), moved);
        }
        if (family != OcrModelFamily.CjkLatin || !LookupRegion.NeedsTaller(page, crop.Region, frame.Bounds, x)) return (page, crop);

        ct.ThrowIfCancellationRequested();
        var tall = frame.Crop(LookupRegion.Taller(x, y, frame.Bounds));
        var again = await ocr.RecognizeAsync(tall.Bgra, tall.Width, tall.Height, tall.Stride, tall.Region, family, ct, frame.Width, language);
        log.Info($"lookup: a column of vertical text reaches the edge of the region, read again in {tall.Region} " +
                 $"({page.Elapsed.TotalMilliseconds:F0} + {again.Elapsed.TotalMilliseconds:F0} ms)");
        // The tall window is narrower: the horizontal lines of the first page stay whole, the columns come from the second.
        return (LookupRegion.Merge(page, again), tall);
    }

    /// <param name="why">Why the picture was not read either (the model not downloaded, the AI off for lack of memory).</param>
    private void NoText(Run run, string? why = null, bool hint = true)
    {
        // A stylized font is the usual reason on the 12B and E4B, and without the eyes it reads worse.
        why ??= hint && !run.Settings.ReadsInCloud() && run.Settings.LocalAi.MissesEyes(run.Settings.Eyes)
            ? "стилизованный шрифт лучше читают Глаза: Настройки -> ИИ и модели -> Глаза -> Скачать" : null;
        vm.ShowMessage(why is null ? "Под курсором не найден текст" : $"Под курсором не найден текст ({why})");
        popup.ShowNear(new PixelRect(run.Cursor.X, run.Cursor.Y, run.Cursor.X + 1, run.Cursor.Y + 1));
        Report(run.Context.Trigger, "под курсором нет текста", ok: false, stages: run.Stages());
    }

    /// <summary>
    /// The point the recognizer found no text at (<paramref name="page"/>), read by the model with sight: the card for its
    /// word there, or "no text" - also without sight, with the AI unavailable, or when the reading fails.
    /// </summary>
    private async Task SeeAsync(Run run, OcrPage page)
    {
        var (cursor, ct) = (run.Cursor, run.Ct);
        vm.ShowMessage(ai.MustLoad ? "Загружаю модель..." : "Читаю текст по картинке...");
        vm.IsBusy = true;
        popup.ShowNear(new PixelRect(cursor.X, cursor.Y, cursor.X + 1, cursor.Y + 1));
        PointReading? seen = null;
        string? why = null;
        using (ai.Use())
        using (eyesService.Use())
        {
            try
            {
                var clients = await ai.GetAsync(ct, run.Context.Choices?.Ai == "lowvram" ? "lowvram" : null);
                ct.ThrowIfCancellationRequested();
                if (eyesService.UsesEyes(run.Settings) && eyesService.Device is null) vm.ShowMessage("Загружаю глаза...");
                if (await PointReaderAsync(clients, run) is { } reader)
                {
                    vm.ShowMessage("Читаю текст по картинке...");
                    vm.IsBusy = true;
                    seen = await ReadPointAsync(reader, run, page);
                }
            }
            catch (LlmException ex)
            {
                log.Warn($"lookup: no AI to read the point ({ex.Message})");
                why = ex.Message;
            }
        }
        ct.ThrowIfCancellationRequested();
        if (seen is not { Hit: { } hit })
        {
            NoText(run, why);
            return;
        }
        log.Info($"lookup: the model read '{hit.Word}' where the recognizer found no text, at {run.Sw.ElapsedMilliseconds} ms");
        run.Seen = true;
        await ShowAsync(run, hit, seen.Page);
    }

    /// <summary>
    /// A reading of the text at a lookup's point: its word there (null - no text) over its page. <paramref name="Direct"/>:
    /// the eyes read the line under the point again on its own, and its word is taken as it is.
    /// </summary>
    private sealed record PointReading(OcrPage Page, WordHit? Hit, bool Direct);

    /// <summary>First looks at pieces of screen by the picture sent: a menu looked up again needs no second look.</summary>
    private readonly ReadingMemory _pointReadings = new();

    /// <summary>
    /// Who reads the text at a point: the eyes when the model's own sight misreads stylized text (their server brought
    /// up first when needed), else that sight; null - no one can.
    /// </summary>
    private async Task<(ILlmClient Client, bool Eyes)?> PointReaderAsync(AiClients clients, Run run)
    {
        if (eyesService.UsesEyes(run.Settings) && await eyesService.EnsureAsync(run.Ct) is { } eyes) return (eyes, true);
        return clients.Vision is { } sight ? (sight, false) : null;
    }

    /// <summary>
    /// The text around the lookup's point read by the picture (<see cref="VisionReading.PointPiece"/>) and the word it
    /// gives at the point; null when the reading failed or ran over its limit (logged). Only a newer lookup's
    /// cancellation passes through.
    /// </summary>
    private async Task<PointReading?> ReadPointAsync((ILlmClient Client, bool Eyes) reader, Run run, OcrPage recognized)
    {
        var (x, y) = (run.Cursor.X, run.Cursor.Y);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(run.Ct);
        limit.CancelAfter(reader.Eyes ? EyesReadingLimit : ReadingLimit);
        try
        {
            if (reader.Eyes) return await ReadWithEyesAsync(reader.Client, run, recognized, limit.Token);
            var piece = run.Frame.Crop(VisionReading.PointPiece(x, y));
            if (piece.Width < 4 || piece.Height < 4) return null; // the point is off the frame
            var png = VisionReading.Png(piece.Bgra, piece.Width, piece.Height, piece.Stride);
            var banned = VisionReading.Banned(run.Forced, recognized);
            var key = ReadingMemory.Key(reader.Client.Endpoint.Model, banned is null ? "" : "ban",
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)));
            var known = _pointReadings.TryGet(key, out var remembered);
            var answer = known ? remembered : await VisionReading.ReadLinesAsync(reader.Client, png, banned, limit.Token);
            if (VisionReading.LinesPage(answer, piece.Region) is not { } lines)
            {
                log.Warn($"lookup: the model's reading of the point is not its lines' JSON: {answer[..Math.Min(answer.Length, 200)]}");
                return null;
            }
            if (!known) _pointReadings.Set(key, answer);
            var seen = words.Normalize(lines, run.Forced);
            var hit = words.Hit(seen, x, y, run.Cjk);
            log.Info($"lookup: the model read {seen.Lines.Count} lines around the point, '{hit?.Word}' at it");
            return new PointReading(seen, hit, Direct: false);
        }
        catch (Exception ex) when (!run.Ct.IsCancellationRequested)
        {
            log.Warn($"lookup: reading the point failed ({ex.GetType().Name}): {ex.Message}");
            return null;
        }
    }

    /// <summary>The eyes' two looks at the point; a server that died under them (out of video memory) is started again once.</summary>
    private async Task<PointReading?> ReadWithEyesAsync(ILlmClient eyes, Run run, OcrPage recognized, CancellationToken ct)
    {
        var pointWords = new PointWords(p => words.Normalize(p, run.Forced), (p, px, py) => words.Hit(p, px, py, run.Cjk));
        Task<EyesResult?> Read(ILlmClient client, CancellationToken token) =>
            EyesReading.ReadPointAsync(client, run.Frame.Crop, run.Cursor.X, run.Cursor.Y, recognized, pointWords, run.Forced, _pointReadings, null, token);
        EyesResult? read;
        try
        {
            read = await Read(eyes, ct);
        }
        catch (Exception ex) when (ex is LlmException or HttpRequestException or IOException && !eyesService.IsAlive && !ct.IsCancellationRequested)
        {
            // The second try gets a limit of its own: the restart (on the processor) has taken part of the first one.
            log.Warn($"lookup: the eyes died while reading ({ex.Message}); once more");
            if (await eyesService.RecoverAsync(run.Ct) is not { } again) return null;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(run.Ct);
            limit.CancelAfter(EyesReadingLimit);
            read = await Read(again, limit.Token);
        }
        if (read is null)
        {
            log.Warn("lookup: the eyes' reading of the point is not their lines' JSON");
            return null;
        }
        log.Info($"lookup: the eyes read {read.Page.Lines.Count} lines, '{read.Hit?.Word}' at the point" +
                 $" ({read.Language ?? "-"}: '{read.Reading}'), {read.Pass1.TotalMilliseconds:F0} + {read.Pass2.TotalMilliseconds:F0} ms");
        return new PointReading(read.Page, read.Hit, read.Direct);
    }

    /// <summary>
    /// The card for a word on the frame: offline dictionaries at once, then the AI card streamed in and saved. With the
    /// recognized <paramref name="page"/> a doubtful word may be read again by the model from the picture; without it
    /// (the user's own spelling, <see cref="CorrectAsync"/>) the word is taken as given.
    /// </summary>
    private async Task ShowAsync(Run run, WordHit hit, OcrPage? page)
    {
        var (frame, cursor, context, sw, s, forced, cjk, ct) = (run.Frame, run.Cursor, run.Context, run.Sw, run.Settings, run.Forced, run.Cjk, run.Ct);
        var (title, exe, trigger) = (context.Title, context.Exe, context.Trigger);
        LookupStages Stages(long? first = null, long? ai = null) => run.Stages(first, ai);
        void Report(string result, bool ok, double? aiSeconds = null, string? model = null, LookupStages? stages = null) =>
            this.Report(trigger, result, ok, aiSeconds, model, stages);

        // Offline dictionaries answer in milliseconds, before the AI model is even loaded.
        var ds = s.Dictionaries;
        var plan = await Task.Run(() => words.Plan(hit, cjk, s.NativeLanguage, ds, forced), ct);
        // A newer lookup started meanwhile: do not show this card over it.
        ct.ThrowIfCancellationRequested();
        run.Plan = sw.ElapsedMilliseconds;
        var (lang, target, seed, sections) = (plan.Language, plan.Target, plan.Seed, plan.Sections);

        vm.Begin(hit, seed, lang, library.Contains(lang, seed.DictionaryForm ?? hit.Word));
        if (ds.ShowInPopup) vm.Dictionaries = ToItems(sections);
        // Sight that reads stylized text poorly (12B, E4B: neon 0-1 of 3, measured 2026-09-30): its word is marked.
        // DeepSeek's has not been measured on game fonts yet, so its word is marked as well.
        var sightTrusted = s.CardEndpoint() is null && ModelCatalog.For(s.LocalAi.Profile)?.ReadsStylized == true;
        if (run.Seen && !sightTrusted) vm.SetRecognition(unsure: true, readFrom: null);
        popup.ShowNear(hit.Box, mark: true);
        run.Card = sw.ElapsedMilliseconds;
        // A lookup counts once: the word corrected by hand (F2) is the same lookup shown again.
        if (page is not null) CountActivity(DayAction.Lookup, run.Context);
        log.Info($"lookup '{hit.Word}' [{lang}] capture {run.Capture} ms, ocr {run.Ocr} ms" +
                 (page is null ? " (spelled by the user)" : $" ({page.Elapsed.TotalMilliseconds:F0})") +
                 $", card {run.Card} ms, {sections.Count} dictionaries");

        var pending = _pending = new Pending { Hit = hit, Frame = frame, Run = run, AppExe = exe, WindowTitle = title, Card = seed };
        LastAppExe = exe;
        if (s.Popup.AutoPlayAudio) Speak();

        // A doubtful word (not in the dictionaries, unsure letters, a letter lost at the line's end, a scrap of a stylized
        // label) is marked on the card only while the doubt stands: the model did not read it again (off, no vision, no AI
        // yet) or failed to. A word the model itself read from the picture is not read again.
        var doubtful = page is not null && !run.Seen && (VisionReading.Doubtful(hit, plan.Known, page) || VisionReading.Scrap(hit));
        void StillUnsure()
        {
            if (doubtful) vm.SetRecognition(unsure: true, readFrom: null);
        }

        // The same word in the same line again (a re-read dialogue, a menu): the card is already known.
        string CacheKey() => $"{lang}|{target}|{s.AnswersBy()}|{s.MeaningPictures}|{hit.Word}|{hit.Context}";
        var cacheKey = CacheKey();
        bool Cached()
        {
            if (!s.Performance.CacheCards || _cache.Get(cacheKey) is not { } known) return false;
            vm.Apply(known);
            StillUnsure();
            pending.Card = known;
            if (DictionaryCheck.Of(known.Translation, sections, target) is { } knownCheck) vm.SetDictionaryMark(knownCheck.Matches);
            vm.IsBusy = false;
            vm.Timing = string.Format(Russian, "готовая карточка, {0:0.0} с", sw.Elapsed.TotalSeconds);
            Report($"слово \"{hit.Word}\", готовая карточка", ok: true, stages: Stages(sw.ElapsedMilliseconds, sw.ElapsedMilliseconds));
            if (Keeps(pending, run, s)) Save(pending);
            return true;
        }
        if (Cached()) return;

        // Dictionaries first, the AI on Tab: the video card works only when the AI is really wanted.
        if (s.Performance.AiOnDemand && sections.Count > 0)
        {
            vm.IsBusy = false;
            vm.Status = "Tab - спросить ИИ";
            StillUnsure(); // Tab may still have the model read it again
            _deferred = CardAsync;
            Report($"слово \"{hit.Word}\", справочники, ИИ по Tab", ok: true, stages: Stages());
            return;
        }
        await CardAsync();

        async Task CardAsync()
        {
        // «ИИ в этой игре → Только справочники»: the video card stays the game's.
        if (context.Choices?.Ai == "off")
        {
            vm.Status = sections.Count > 0 ? "ИИ в этой игре выключен - показаны справочники" : "ИИ в этой игре выключен";
            vm.IsBusy = false;
            StillUnsure();
            Report($"слово \"{hit.Word}\", только справочники (профиль игры)", ok: true, stages: Stages());
            return;
        }
        using var busy = ai.Use();
        AiClients clients;
        try
        {
            if (ai.MustLoad) vm.Status = "Загружаю модель...";
            clients = await ai.GetAsync(ct, context.Choices?.Ai == "lowvram" ? "lowvram" : null);
            ct.ThrowIfCancellationRequested();
        }
        catch (LlmException ex)
        {
            vm.Error = ex.Message;
            vm.IsBusy = false;
            StillUnsure();
            Report($"слово \"{hit.Word}\", ИИ: {ex.Message}", ok: false, stages: Stages());
            return;
        }
        if (clients.Dictionary is null)
        {
            vm.Status = sections.Count > 0
                ? "ИИ выключен (мало видеопамяти или режим \"выкл.\") - показаны словари"
                : "ИИ выключен - мало видеопамяти или режим \"выкл.\"";
            vm.IsBusy = false;
            StillUnsure();
            Report($"слово \"{hit.Word}\", только справочники", ok: true, stages: Stages());
            return;
        }
        vm.Status = null;

        // A word no dictionary knows, or one the recognizer was unsure of, is read again by the model from the picture
        // (a game's cursor over the letters, a stylized font); the card and its dictionaries follow the new reading.
        // A failed reading only costs the second look: the card is made from the word as recognized.
        if (doubtful && page is not null)
        {
            WordHit? again;
            var fromLines = VisionReading.Scrap(hit);
            if (fromLines)
            {
                // A scrap of a stylized label (回想モード read as 回想毛): the model reads the piece around the point as
                // lines, and its word stands in when it lies in the same line of screen (not in the same line: unconfirmed).
                vm.Status = eyesService.UsesEyes(run.Settings) && eyesService.Device is null ? "Загружаю глаза..." : "Перечитываю слово...";
                PointReading? seen = null;
                using (eyesService.Use())
                    if (await PointReaderAsync(clients, run) is { } reader) seen = await ReadPointAsync(reader, run, page);
                ct.ThrowIfCancellationRequested();
                vm.Status = null;
                // The eyes' word, read again from the line under the point alone, is taken as it is (the same-row check
                // lost right readings of small letters, measured 2026-09-30).
                var settled = seen is { Direct: true } direct ? direct.Hit : seen is { } read ? VisionReading.Settle(hit, read.Hit, read.Page) : hit;
                if (settled is null)
                {
                    // No text there for the model: the scrap was an icon or a drawing (x, 西 on a microphone).
                    log.Info($"lookup: '{hit.Word}' is no text for the model");
                    _pending = null;
                    NoText(run);
                    return;
                }
                again = ReferenceEquals(settled, hit) ? null : settled;
                if (seen is not null) log.Info($"lookup: scrap '{hit.Word}' read as '{again?.Word}' at {sw.ElapsedMilliseconds} ms");
            }
            else
            {
                var reading = clients.Vision is { } eyes ? await ReadAgainAsync(eyes, frame, hit, cursor.X, cursor.Y, ct) : null;
                again = reading is null ? null : words.Hit(words.Normalize(VisionReading.Correct(page, hit, reading), forced), cursor.X, cursor.Y, cjk);
                if (reading is not null) log.Info($"lookup: read again '{hit.Word}' -> '{again?.Word}' at {sw.ElapsedMilliseconds} ms");
            }
            if (again is null)
            {
                StillUnsure(); // no vision, or it could not read the piece
            }
            else
            {
                doubtful = false; // the model has read it: agreeing leaves no mark
                // The user already typing a spelling of their own (F2 during the second look) keeps the card as it is.
                if ((again.Word != hit.Word || again.Context != hit.Context) && !vm.IsCorrecting)
                {
                    var misread = hit.Word;
                    hit = again;
                    plan = await Task.Run(() => words.Plan(hit, cjk, s.NativeLanguage, ds, forced), ct);
                    ct.ThrowIfCancellationRequested();
                    (lang, target, seed, sections) = (plan.Language, plan.Target, plan.Seed, plan.Sections);
                    vm.Begin(hit, seed, lang, library.Contains(lang, seed.DictionaryForm ?? hit.Word));
                    if (ds.ShowInPopup) vm.Dictionaries = ToItems(sections);
                    if (hit.Word != misread)
                    {
                        vm.SetRecognition(unsure: fromLines && !sightTrusted, readFrom: misread);
                        pending.Misread = misread;
                    }
                    pending.Hit = hit;
                    pending.Card = seed;
                    popup.MarkWord(hit.Box); // the word read again may be longer or shorter
                    cacheKey = CacheKey();
                    if (Cached()) return;
                }
            }
        }

        // The context line comes from its own translation request when the router says so (a dedicated translator,
        // or the local model with its translator prompt); it is queued first, so it shows up first.
        var dedicatedTranslator = clients.SeparateTranslation && clients.Translator is not null;
        var translation = dedicatedTranslator
            ? TranslateAsync(clients.Translator!, hit.Context, lang, target, ct)
            : Task.CompletedTask;

        var request = new CardRequest(hit, lang, target, title, seed, plan.Hint, WithContextTranslation: !dedicatedTranslator,
            WithPicture: s.MeaningPictures, Names: words.Names(hit.Context, lang, target));
        long? tFirst = null;
        // The card is repainted at most every 60 ms while the model streams; the first translation shows at once.
        long lastPaint = -1000;
        WordCard? unpainted = null;
        await foreach (var card in _cards.StreamAsync(clients.Dictionary, request, ct))
        {
            pending.Card = card;
            var shown = dedicatedTranslator ? card with { ContextTranslation = null } : card;
            if (tFirst is null && !string.IsNullOrEmpty(card.Translation))
            {
                tFirst = sw.ElapsedMilliseconds;
                lastPaint = -1000;
            }
            if (sw.ElapsedMilliseconds - lastPaint >= 60)
            {
                vm.Apply(shown);
                lastPaint = sw.ElapsedMilliseconds;
                unpainted = null;
            }
            else
            {
                unpainted = shown;
            }
        }
        if (unpainted is not null) vm.Apply(unpainted);
        // The card is ready whatever became of the line: without it the word is still shown and kept.
        string? lineError = null;
        try
        {
            await translation;
        }
        catch (LlmException ex)
        {
            lineError = ex.Message;
            log.Warn($"lookup '{hit.Word}': the line was not translated ({ex.Message})");
        }
        if (dedicatedTranslator) pending.Card = pending.Card with { ContextTranslation = vm.ContextTranslation };

        // Nothing offline for the form on screen, but the AI named the dictionary form: look that up instead.
        var checkedAgainst = sections;
        if (sections.Count == 0 && ds.ShowInPopup && pending.Card.DictionaryForm is { } lemma && lemma != hit.Word)
        {
            var late = await Task.Run(() => words.LookupLemma(lang, lemma, pending.Card.Reading, ds.EntriesPerDictionary), ct);
            ct.ThrowIfCancellationRequested();
            if (late.Count > 0) vm.Dictionaries = ToItems(late);
            checkedAgainst = late;
        }
        // Shown to the user only; the model never sees it (the context decides the sense).
        if (DictionaryCheck.Of(pending.Card.Translation, checkedAgainst, target) is { } check)
            vm.SetDictionaryMark(check.Matches);

        vm.IsBusy = false;
        if (lineError is not null) vm.Status = "Реплика не переведена: " + lineError;
        // "ИИ 2,1 с · gemma26b": the local profile name or the user's endpoint name, as in the mockups.
        var endpoint = clients.Dictionary.Endpoint;
        vm.Timing = string.Format(Russian, "ИИ {0:0.0} с, {1}", sw.Elapsed.TotalSeconds, endpoint.IsLocal ? s.LocalAi.Profile : endpoint.Name);
        log.Info($"lookup '{hit.Word}' done in {sw.ElapsedMilliseconds} ms via {clients.Description}");
        var model = endpoint.IsLocal ? s.LocalAi.Profile : endpoint.Name;
        Report(string.Format(Russian, "слово \"{0}\", {1:0.0} с", hit.Word, sw.Elapsed.TotalSeconds), ok: true, sw.Elapsed.TotalSeconds, model,
            Stages(tFirst, sw.ElapsedMilliseconds));

        if (pending.Card.Error is null && lineError is null && !ct.IsCancellationRequested) _cache.Put(cacheKey, pending.Card);
        if (Keeps(pending, run, s) && pending.Card.Error is null && !ct.IsCancellationRequested) Save(pending);
        }
    }

    /// <summary>A reading that takes longer than this is given up (a stuck server; on the processor one takes ~4 s).</summary>
    private static readonly TimeSpan ReadingLimit = TimeSpan.FromSeconds(20);

    /// <summary>The eyes' two looks on the processor: ~11 s on an i5-11400 (estimated 2026-09-30), more beside a busy game.</summary>
    private static readonly TimeSpan EyesReadingLimit = TimeSpan.FromSeconds(40);

    /// <summary>The model's readings by the misread word and its line: the same line again needs no second look.</summary>
    private readonly Dictionary<string, string> _readings = [];

    /// <summary>
    /// The model's reading of the piece of screen around the point, or null when it failed or ran over
    /// <see cref="ReadingLimit"/> (logged). Only a newer lookup's cancellation passes through.
    /// </summary>
    private async Task<string?> ReadAgainAsync(ILlmClient eyes, CapturedFrame frame, WordHit hit, int x, int y, CancellationToken ct)
    {
        var key = $"{hit.Word}|{hit.Line}";
        lock (_readings)
            if (_readings.TryGetValue(key, out var known)) return known;
        vm.Status = "Перечитываю слово...";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ReadingLimit);
        try
        {
            var region = frame.Crop(VisionReading.Region(x, y));
            if (region.Width < 2 || region.Height < 2) return null; // the point is off the frame
            var png = VisionReading.Png(region.Bgra, region.Width, region.Height, region.Stride);
            var reading = await VisionReading.ReadAsync(eyes, png, limit.Token);
            lock (_readings)
            {
                if (_readings.Count >= 200) _readings.Clear();
                _readings[key] = reading;
            }
            return reading;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.Warn($"lookup: second reading failed ({ex.GetType().Name}): {ex.Message}");
            return null;
        }
        finally
        {
            // A newer lookup cancelled this one: the status line is already its own.
            if (!ct.IsCancellationRequested) vm.Status = null;
        }
    }

    private readonly Dictionary<string, string> _translations = [];

    /// <summary>The last «Реплика» translation, original and result (Glossa.exe --selftest reports it).</summary>
    public (string Original, string Translation)? LastTranslation { get; private set; }

    /// <summary>
    /// Только перевод, «Реплика»: the paragraph under the point translated whole in a small card; no word card, nothing
    /// saved. Errors go to the card and the check list.
    /// </summary>
    public async Task TranslateLineAsync(CapturedFrame frame, int x, int y, LookupContext context, Stopwatch sw)
    {
        try
        {
            await RunTranslationAsync(frame, x, y, context, sw);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (ex is not LlmException) log.Error("Translation failed", ex);
            vm.Error = ex.Message;
            vm.IsBusy = false;
            Report(context.Trigger, "перевод: " + ex.Message, ok: false);
        }
    }

    /// <summary>At most this many pieces of a zone are read again by the model (on the processor ~3.6 s each).</summary>
    private const int ZoneReadings = 3;

    /// <summary>
    /// Только перевод, «Зона»: the text inside a rectangle drawn on a still, recognized at full size, doubtful words read
    /// again by the model, translated whole in a small card beside it; no word card, nothing saved. Errors go to the card
    /// and the check list.
    /// </summary>
    public async Task TranslateZoneAsync(CapturedFrame frame, PixelRect zone, LookupContext context, Stopwatch sw)
    {
        try
        {
            await RunZoneAsync(frame, zone, context, sw);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (ex is not LlmException) log.Error("Zone translation failed", ex);
            vm.Error = ex.Message;
            vm.IsBusy = false;
            Report(context.Trigger, "перевод выделения: " + ex.Message, ok: false);
        }
    }

    private async Task RunZoneAsync(CapturedFrame frame, PixelRect zone, LookupContext context, Stopwatch sw)
    {
        _deferred = null;
        _pending = null; // S has nothing to save here
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        var s = settings();
        var screenLanguage = context.Choices?.Language ?? s.ScreenLanguage;
        var forced = screenLanguage is "en" or "ja" or "zh" ? screenLanguage : null;
        var cjk = forced is "ja" or "zh" ? forced : s.PreferredCjk;
        // Read within at least the lookup's own height of screen, then only the words inside the zone (Zones.Around); a
        // column of vertical text that reaches the edge of that piece is read once more in a taller one (Zones.Taller).
        var piece = Zones.Around(zone);
        var crop = frame.Crop(piece);
        var family = screenLanguage == "ru" ? OcrModelFamily.Cyrillic : OcrModelFamily.CjkLatin;
        OcrPage page;
        if (crop.Width < 4 || crop.Height < 4 || zone.Width < 4 || zone.Height < 4)
        {
            page = OcrPage.Empty(zone);
        }
        else
        {
            var read = await ocr.RecognizeAsync(crop.Bgra, crop.Width, crop.Height, crop.Stride, crop.Region, family, ct, frame.Width, screenLanguage);
            if (family == OcrModelFamily.CjkLatin && LookupRegion.NeedsTaller(read, crop.Region, frame.Bounds, zone.Left, zone.Right))
            {
                var tall = frame.Crop(Zones.Taller(piece, frame.Bounds));
                ct.ThrowIfCancellationRequested();
                read = LookupRegion.Merge(read, await ocr.RecognizeAsync(tall.Bgra, tall.Width, tall.Height, tall.Stride, tall.Region, family, ct, frame.Width, screenLanguage));
                log.Info($"translate zone: a column of vertical text reaches the edge of the piece, read again in {tall.Region}");
            }
            page = words.Normalize(read, forced).Within(zone);
        }
        ct.ThrowIfCancellationRequested();
        var tOcr = sw.ElapsedMilliseconds;

        var text = TextBlocks.Joined(page);
        var readByEyes = false;
        // A stylized font (neon outlines, glow: a title menu, 2026-09-30) leaves the recognizer with no lines, or with
        // rubbish in a button: the model with sight reads the zone whole from the picture.
        if (context.Choices?.Ai != "off"
            && (text.Length == 0 || VisionReading.ReadWholeZone(page, VisionReading.DoubtfulWords(page, words, cjk, s.NativeLanguage, forced).Count, zone)))
        {
            vm.BeginTranslation(text, forced ?? (text.Length > 0 ? Languages.DetectText(text, s.PreferredCjk) : s.PreferredCjk));
            vm.Status = ai.MustLoad ? "Загружаю модель..." : "Читаю текст по картинке...";
            popup.ShowNear(zone);
            if (await ReadZoneByEyesAsync(frame, zone, context.Choices?.Ai, ct) is { } seen)
            {
                log.Info($"translate zone: read by the model instead of '{text.Replace('\n', ' ')}'");
                text = seen;
                readByEyes = true;
            }
        }
        if (text.Length == 0)
        {
            log.Info($"translate zone: no text (ocr {tOcr} ms, {page.Lines.Count} lines, zone {zone.Width:F0}x{zone.Height:F0})");
            vm.ShowMessage("В выделении не найден текст");
            popup.ShowNear(zone);
            Report(context.Trigger, "в выделении нет текста", ok: false, stages: new LookupStages(0, tOcr, tOcr, 0, null, null));
            return;
        }
        var lang = forced ?? Languages.DetectText(text, s.PreferredCjk);
        var target = Languages.TargetFor(lang, s.NativeLanguage);
        vm.BeginTranslation(text, lang);
        popup.ShowNear(zone);
        var tCard = sw.ElapsedMilliseconds;
        LastAppExe = context.Exe;
        log.Info($"translate zone [{lang}] {text.Length} chars, ocr {tOcr} ms, card {tCard} ms" + (readByEyes ? ", read by the model" : ""));

        if (context.Choices?.Ai != "off" && !readByEyes)
        {
            if (ai.MustLoad) vm.Status = "Загружаю модель...";
            var reread = await ReadZoneAgainAsync(frame, page, forced, cjk, context.Choices?.Ai, ct);
            if (!ReferenceEquals(reread, page) && TextBlocks.Joined(reread) is { Length: > 0 } fixedText && fixedText != text)
            {
                log.Info($"translate zone: read again, {text.Length} -> {fixedText.Length} chars");
                text = fixedText;
                vm.BeginTranslation(text, lang);
            }
        }

        var (translation, model) = await TranslateTextAsync(text, lang, target, context.Choices?.Ai, t => vm.ContextTranslation = t, ct);
        vm.ContextTranslation = translation;
        LastTranslation = (text, translation);
        KeepQuote(frame, zone, text, translation, lang, context, QuoteSource.Zone);
        CountActivity(DayAction.Zone, context);
        vm.IsBusy = false;
        vm.Status = null;
        vm.Timing = string.Format(Russian, "ИИ {0:0.0} с, {1}", sw.Elapsed.TotalSeconds, model);
        Report(context.Trigger, string.Format(Russian, "перевод выделения, {0:0.0} с", sw.Elapsed.TotalSeconds), ok: true, sw.Elapsed.TotalSeconds,
            model, new LookupStages(0, tOcr, tOcr, tCard, null, sw.ElapsedMilliseconds));
    }

    /// <summary>
    /// The text of a zone the recognizer found nothing in, as the model with sight reads it from the picture (one screen
    /// line per line); null without sight, with the AI off or unavailable, when the reading fails or runs over
    /// <see cref="ReadingLimit"/>, or when the picture holds no text.
    /// </summary>
    private async Task<string?> ReadZoneByEyesAsync(CapturedFrame frame, PixelRect zone, string? gameAi, CancellationToken ct)
    {
        using var busy = ai.Use();
        AiClients clients;
        try
        {
            clients = await ai.GetAsync(ct, gameAi == "lowvram" ? "lowvram" : null);
        }
        catch (LlmException ex)
        {
            log.Warn($"translate zone: no AI to read it ({ex.Message})");
            return null;
        }
        if (clients.Vision is not { } eyes) return null;
        var piece = frame.Crop(VisionReading.ZonePiece(zone));
        if (piece.Width < 4 || piece.Height < 4) return null;
        vm.Status = "Читаю текст по картинке...";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ReadingLimit);
        try
        {
            var png = VisionReading.Png(piece.Bgra, piece.Width, piece.Height, piece.Stride);
            var text = VisionReading.ZoneText(await VisionReading.ReadAsync(eyes, png, limit.Token, VisionReading.ZonePrompt));
            log.Info($"translate zone: the model read {text?.Length ?? 0} chars");
            return text;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.Warn($"translate zone: reading failed ({ex.GetType().Name}): {ex.Message}");
            return null;
        }
        finally
        {
            if (!ct.IsCancellationRequested) vm.Status = null;
        }
    }

    /// <summary>
    /// The zone with its doubtful words (no dictionary knows them, the recognizer was unsure, the line goes on past its
    /// last word) read again by the model with sight, one piece of screen for all the doubtful words inside it, at most
    /// <see cref="ZoneReadings"/> pieces. Without sight, or when the AI is off, the page as recognized.
    /// </summary>
    private async Task<OcrPage> ReadZoneAgainAsync(CapturedFrame frame, OcrPage page, string? forced, string cjk, string? gameAi,
        CancellationToken ct)
    {
        using var busy = ai.Use();
        AiClients clients;
        try
        {
            clients = await ai.GetAsync(ct, gameAi == "lowvram" ? "lowvram" : null);
        }
        catch (LlmException)
        {
            return page; // the translation reports why the AI is not there
        }
        vm.Status = null;
        if (clients.Vision is not { } eyes) return page;
        return await VisionReading.CorrectDoubtfulAsync(page, words, cjk, settings().NativeLanguage, forced,
            hit => ReadAgainAsync(eyes, frame, hit, (int)hit.Box.CenterX, (int)hit.Box.CenterY, ct), ZoneReadings, ct);
    }

    private async Task RunTranslationAsync(CapturedFrame frame, int x, int y, LookupContext context, Stopwatch sw)
    {
        _deferred = null;
        _pending = null; // S has nothing to save here
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        var s = settings();
        var screenLanguage = context.Choices?.Language ?? s.ScreenLanguage;
        var family = screenLanguage == "ru" ? OcrModelFamily.Cyrillic : OcrModelFamily.CjkLatin;
        var forced = screenLanguage is "en" or "ja" or "zh" ? screenLanguage : null;
        var (read, _) = await RecognizeAroundAsync(frame, x, y, family, screenLanguage, ct);
        ct.ThrowIfCancellationRequested();
        // The spelling fixes of a word lookup: a line translated as read kept 一 for ー and digits for katakana (B-50).
        var page = words.Normalize(read, forced);
        var tOcr = sw.ElapsedMilliseconds;

        if (TextBlocks.At(page, x, y) is not { } block)
        {
            vm.ShowMessage("Под курсором не найден текст");
            popup.ShowNear(new PixelRect(x, y, x + 1, y + 1));
            Report(context.Trigger, "под курсором нет текста", ok: false, stages: new LookupStages(0, tOcr, tOcr, 0, null, null));
            return;
        }
        var lang = forced ?? Languages.DetectText(block.Text, s.PreferredCjk);
        var target = Languages.TargetFor(lang, s.NativeLanguage);
        vm.BeginTranslation(block.Text, lang);
        popup.ShowNear(block.Box);
        var tCard = sw.ElapsedMilliseconds;
        LastAppExe = context.Exe;
        log.Info($"translate line [{lang}] {block.Text.Length} chars, ocr {tOcr} ms, card {tCard} ms");

        if (ai.MustLoad && context.Choices?.Ai != "off") vm.Status = "Загружаю модель...";
        var (text, model) = await TranslateTextAsync(block.Text, lang, target, context.Choices?.Ai, t => vm.ContextTranslation = t, ct);
        vm.ContextTranslation = text;
        LastTranslation = (block.Text, text);
        KeepQuote(frame, block.Box, block.Text, text, lang, context, QuoteSource.Line);
        CountActivity(DayAction.Line, context);
        vm.IsBusy = false;
        vm.Status = null;
        vm.Timing = string.Format(Russian, "ИИ {0:0.0} с, {1}", sw.Elapsed.TotalSeconds, model);
        Report(context.Trigger, string.Format(Russian, "перевод реплики, {0:0.0} с", sw.Elapsed.TotalSeconds), ok: true, sw.Elapsed.TotalSeconds,
            model, new LookupStages(0, tOcr, tOcr, tCard, null, sw.ElapsedMilliseconds));
    }

    /// <summary>A quote went into the library (raised off the UI thread).</summary>
    public event Action? QuoteKept;

    /// <summary>An action counted for the days with Glossa (may be raised off the UI thread).</summary>
    public event Action? ActivityCounted;

    /// <summary>Off for --selftest: it runs on the user's library and must not add days to their series.</summary>
    public bool Counting { get; set; } = true;

    /// <summary>
    /// The first-run wizard's trial scene (P5, 2026-10-04): the card shows as usual, but the word is not saved and the
    /// lookup is not a day of the series - nothing of the trial stays. Read at the key press into
    /// <see cref="LookupContext.Trial"/>, which every save and count checks; set on the window's thread.
    /// </summary>
    public bool Trial
    {
        get => Volatile.Read(ref _trial);
        set => Volatile.Write(ref _trial, value);
    }

    private bool _trial;

    /// <summary>
    /// One action for the series of days with Glossa, the same in every mode (decided 2026-09-30): a word looked up, a
    /// line translated. Study answers count where they are saved. Never fails the lookup or translation it follows.
    /// </summary>
    public void CountActivity(string kind, LookupContext context)
    {
        if (!Counting || context.Trial) return;
        try
        {
            library.AddActivity(kind, DateTime.UtcNow);
            ActivityCounted?.Invoke();
        }
        catch (Exception ex)
        {
            log.Error("count activity", ex);
        }
    }

    /// <summary>
    /// «Цитаты» (decided 2026-09-30): a line translated in «Только перевод» is kept whole with its translation and game,
    /// and the frame downscaled to 1280 px when wanted; the same line again only counts. It runs beside the translation
    /// (the frame takes ~30-50 ms to encode) and never fails it: a quote that cannot be kept is only logged.
    /// </summary>
    /// <param name="box">The text on screen, in desktop pixels.</param>
    /// <returns>Whether the line goes to the quotes (saving quotes on, a line and its translation there).</returns>
    public bool KeepQuote(CapturedFrame? frame, PixelRect box, string text, string translation, string lang, LookupContext context,
        string source)
    {
        var s = settings().Quotes;
        if (!s.Save || context.Trial || string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(translation)) return false;
        var quote = new Quote
        {
            Language = lang, Text = text.Trim(), Translation = translation.Trim(), Source = source,
            AppExe = string.IsNullOrEmpty(context.Exe) ? null : context.Exe, WindowTitle = string.IsNullOrEmpty(context.Title) ? null : context.Title,
        };
        var withFrame = s.SaveFrames && frame is not null;
        _ = Task.Run(() =>
        {
            try
            {
                // Encoded here, off the library's lock, and only for a quote that has no frame yet.
                QuoteFrame? shot = null;
                if (withFrame && !library.QuoteHasFrame(quote.Text, quote.AppExe))
                {
                    var (file, jpeg, scale) = ShotStore.EncodeQuoteFrame(frame!.Bgra, frame.Width, frame.Height, frame.Stride);
                    var b = frame.Bounds;
                    shot = new QuoteFrame(file, jpeg, new PixelRect((box.Left - b.Left) * scale, (box.Top - b.Top) * scale,
                        (box.Right - b.Left) * scale, (box.Bottom - b.Top) * scale));
                }
                library.RecordQuote(quote, shot);
                QuoteKept?.Invoke();
            }
            catch (Exception ex)
            {
                log.Error("keep quote", ex); // a side effect: the translation on screen stays as it is
            }
        });
        return true;
    }

    /// <summary>
    /// The spelling fixes of a lookup for a page read elsewhere (still frame, live translation): 一 read for ー, digits
    /// read for katakana in a pixel font (B-50). <paramref name="language"/> is the screen language, if one is set.
    /// </summary>
    public OcrPage Normalize(OcrPage page, string? language) => words.Normalize(page, language is "en" or "ja" or "zh" ? language : null);

    /// <summary>
    /// A text translated by the translator model (with its prompt, loop cut-off and length limit), streamed to
    /// <paramref name="shown"/> on the caller's context; the same text again comes from memory at once. The three ways
    /// of «Только перевод» share it. Throws <see cref="LlmException"/> when the AI is off or not there.
    /// </summary>
    public async Task<(string Text, string Model)> TranslateTextAsync(string text, string lang, string target, string? gameAi,
        Action<string>? shown, CancellationToken ct)
    {
        var key = $"{settings().AnswersBy()}|{target}|{TextBlocks.Key(text)}";
        lock (_translations)
        {
            if (_translations.TryGetValue(key, out var known))
            {
                shown?.Invoke(known);
                return (known, "готовый перевод");
            }
        }
        if (gameAi == "off") throw new LlmException("ИИ в этой игре выключен - Игры и профили.");
        using var busy = ai.Use();
        var clients = await ai.GetAsync(ct, gameAi == "lowvram" ? "lowvram" : null);
        if (clients.Translator is not { } llm) throw new LlmException("ИИ выключен: режим \"Выключен\" или мало видеопамяти.");
        var result = "";
        await foreach (var sofar in _translator.StreamAsync(llm, text, lang, target, ct, words.Names(text, lang, target)))
        {
            result = sofar.Trim();
            shown?.Invoke(result);
        }
        if (result.Length == 0) throw new LlmException($"{llm.Endpoint.Name}: пустой ответ, повтори");
        lock (_translations)
        {
            if (_translations.Count >= 500) _translations.Clear();
            _translations[key] = result;
        }
        return (result, llm.Endpoint.IsLocal ? settings().LocalAi.Profile : llm.Endpoint.Name);
    }

    /// <summary>Tab in the card: asks the AI when the card waits for it (AI on Tab), otherwise folds or unfolds as usual.</summary>
    public async void OnDetails()
    {
        if (Interlocked.Exchange(ref _deferred, null) is not { } run)
        {
            popup.ToggleDetails();
            return;
        }
        vm.Status = null;
        vm.IsBusy = true;
        try
        {
            await run();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            log.Error("Lookup failed", ex);
            vm.Error = ex.Message;
            vm.IsBusy = false;
        }
    }

    /// <summary>The program whose window is in front now ("game.exe"), or "".</summary>
    public static string ForegroundExe() => ProcessName(Native.GetForegroundWindow());

    private async Task TranslateAsync(ILlmClient llm, string text, string source, string target, CancellationToken ct)
    {
        await foreach (var sofar in _translator.StreamAsync(llm, text, source, target, ct, words.Names(text, source, target)))
            vm.ContextTranslation = sofar.Trim();
    }

    /// <summary>
    /// «Новое слово»: a word typed in by hand goes through the same dictionaries and AI card as a lookup in a game,
    /// just without a screenshot. It is recorded at once with what the dictionaries know, then completed by the AI.
    /// </summary>
    public async Task<string> AddWordAsync(NewWord input, CancellationToken ct)
    {
        var s = settings();
        var word = input.Word.Trim();
        var sentence = string.IsNullOrWhiteSpace(input.Sentence) ? null : input.Sentence.Trim();
        var context = sentence ?? word;
        var offset = Math.Max(0, context.IndexOf(word, StringComparison.OrdinalIgnoreCase));
        var hit = new WordHit(word, default, context, context, offset, Scripts.Dominant(word));
        var plan = await Task.Run(() => words.Plan(hit, s.PreferredCjk, s.NativeLanguage, s.Dictionaries, input.Language), ct);

        SavedWord Saved(WordCard card) => SavedWord.FromCard(card, sentence ?? "", sentence is null ? -1 : offset) with
        {
            Context = sentence,
            WindowTitle = input.Game,
        };
        var id = library.Record(Saved(plan.Seed), newLookup: true);

        var clients = await ai.GetAsync(ct);
        if (clients.Dictionary is null) return id;
        var request = new CardRequest(hit, plan.Language, plan.Target, input.Game, plan.Seed, plan.Hint, WithContextTranslation: sentence is not null,
            WithPicture: s.MeaningPictures, Names: words.Names(context, plan.Language, plan.Target));
        var card = plan.Seed;
        await foreach (var c in _cards.StreamAsync(clients.Dictionary, request, ct)) card = c;
        if (card.Error is not null) log.Warn($"add '{word}': {card.Error}");
        library.Record(Saved(card) with { Id = id }, newLookup: false);
        log.Info($"added '{word}' [{plan.Language}] by hand");
        return id;
    }

    private static IReadOnlyList<DictSectionItem> ToItems(IReadOnlyList<DictSection> sections) =>
        sections.Select(s => new DictSectionItem(s.Pack.Title,
            s.Entries.Select(e => new DictEntryItem(e.Headword, e.Reading == e.Headword ? null : e.Reading, e.Body)).ToList())).ToList();

    private void Save(Pending p)
    {
        try
        {
            var shot = ShotStore.SaveJpeg(DataPaths.Root, p.Frame.Bgra, p.Frame.Width, p.Frame.Height, p.Frame.Stride);
            var box = p.Hit.Box.Offset(-p.Frame.Bounds.Left, -p.Frame.Bounds.Top);
            var word = SavedWord.FromCard(p.Card, p.Hit.Context, p.Hit.ContextOffset) with
            {
                AppExe = p.AppExe,
                WindowTitle = p.WindowTitle,
                ShotFile = shot,
                WordBox = box,
            };
            // The first save of a lookup counts it; saving the same lookup again (S after autosave) only refreshes it.
            var first = p.SavedId is null;
            p.SavedId = library.Record(p.SavedId is { } saved ? word with { Id = saved } : word, newLookup: first, out var added);
            if (first) p.Added = added;
            vm.IsSaved = true;
        }
        catch (Exception ex)
        {
            log.Error("Save failed", ex);
            vm.Error = "Не удалось сохранить слово: " + ex.Message;
        }
    }

    private static string ProcessName(IntPtr hwnd)
    {
        try
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName + ".exe";
        }
        catch (Exception)
        {
            return "";
        }
    }
}

/// <summary>
/// Where a lookup came from: the keys or button that started it ("Alt+Q", "Кнопка 5", "LB+RB"), the game's window title
/// and program ("P5R.exe", stored with the word), and what the game's profile chose (language, AI), if any.
/// </summary>
public sealed record LookupContext(string Trigger, string Title, string Exe, Glossa.Core.Games.GameChoices? Choices = null)
{
    /// <summary>
    /// Started on the first-run wizard's trial step (<see cref="LookupController.Trial"/> at the key press): nothing of it
    /// stays - no word, no quote, no day of the series - even if the card is still being made when the trial step is left.
    /// </summary>
    public bool Trial { get; init; }
}

/// <summary>One lookup as the user saw it: when, which keys, what came of it; the AI time when there was a card.</summary>
public sealed record LookupReport(DateTime At, string Keys, string Result, bool Ok, double? AiSeconds = null, string? Model = null,
    LookupStages? Stages = null);

/// <summary>When each stage finished, in ms from the key press: screenshot, text recognition, dictionaries, card on
/// screen, first AI field (the translation), whole AI card.</summary>
public sealed record LookupStages(long CaptureMs, long OcrMs, long DictionariesMs, long CardMs, long? FirstFieldMs, long? AiMs);
