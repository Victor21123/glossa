using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glossa.App.Theme;
using Wc = System.Windows.Controls;
using Glossa.Core.Config;
using Glossa.Core.Lookup;
using Glossa.Core.Ocr;

namespace Glossa.App.Views;

/// <summary>
/// Design check without a game: <c>Glossa.exe --render-card &lt;folder&gt;</c> draws the card in every preset and
/// theme with sample words to PNG files and exits. Nothing is shown on screen.
/// </summary>
internal static class CardSnapshots
{
    public static void Render(string folder, ThemeManager theme)
    {
        Directory.CreateDirectory(folder);
        foreach (var themeName in new[] { "dark", "light", "disco" })
        {
            theme.Apply(themeName);
            foreach (var preset in new[] { "less", "standard", "more" })
            foreach (var (name, fill) in Samples)
            {
                var vm = new LookupViewModel();
                var popup = new LookupPopup(vm);
                fill(vm);
                popup.ApplyLook(new PopupSettings { Preset = preset }, theme);
                Save(popup, Path.Combine(folder, $"{themeName}-{preset}-{name}.png"));
                popup.Close();
            }
            // Только перевод: «Реплика» (the card) and «Живой перевод» (the subtitle).
            {
                var vm = new LookupViewModel();
                var popup = new LookupPopup(vm);
                vm.BeginTranslation("GARTE, THE CAFETERIA MANAGER - \"Not so fast.\" He points to you. \"You owe me 130 real.\"", "en");
                vm.ContextTranslation = "ГАРТЕ, ЗАВЕДУЮЩИЙ СТОЛОВОЙ — «Не так быстро». Он указывает на тебя. «Ты должен мне 130 реалов».";
                vm.IsBusy = false;
                vm.Timing = "ИИ 0,6 с, gemma26b";
                popup.ApplyLook(new PopupSettings(), theme);
                Save(popup, Path.Combine(folder, $"{themeName}-translation.png"));
                popup.Close();

                var subtitle = new SubtitleOverlay();
                subtitle.Preview("Перевод", "Я иду прямиком к той девке, у которой самая большая грудь.", 620);
                Save(subtitle, Path.Combine(folder, $"{themeName}-subtitle.png"));
                subtitle.Close();
            }

            // «Свой»: narrower, see-through, tinted, its own accent, part of the lines hidden.
            foreach (var (name, fill) in Samples)
            {
                var vm = new LookupViewModel();
                var popup = new LookupPopup(vm);
                fill(vm);
                popup.ApplyLook(new PopupSettings
                {
                    Preset = "custom", Accent = "custom", AccentHue = 20, Tint = true, TintHue = 200,
                    Custom = new CustomCard { Base = "standard", Width = 480, Transparency = 25, Hidden = ["pos", "forms", "synonyms", "footer"] },
                }, theme);
                Save(popup, Path.Combine(folder, $"{themeName}-custom-{name}.png"));
                popup.Close();
            }
            RenderMark(folder, theme, themeName);
        }
    }

    /// <summary>The looked-up word marked in the game, in every accent (the marks lie on the lines of a drawn dialogue box).</summary>
    private static void RenderMark(string folder, ThemeManager theme, string themeName)
    {
        const string line = "I'd reconsider the offer if I were you.", word = "reconsider";
        foreach (var accent in Palettes.Accents)
        {
            var mark = new WordMark();
            mark.ApplyLook(new PopupSettings { Accent = accent }, theme);
            var box = SampleScene.WordBox([line], 0, word);
            var at = WordMark.Around(new PixelRect(box.Left, box.Top, box.Right, box.Bottom));
            var root = (FrameworkElement)mark.Content;
            root.Measure(at.Size);
            root.Arrange(new Rect(at.Size));
            root.UpdateLayout();
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawDrawing(SampleScene.Draw([line]));
                dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None }, null, at);
            }
            var bitmap = new RenderTargetBitmap((int)SampleScene.Width, (int)SampleScene.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(folder, $"{themeName}-mark-{accent}.png"));
            png.Save(stream);
            mark.Close();
        }
    }

    /// <summary>
    /// <c>Glossa.exe --render-main &lt;folder&gt;</c>: the main window with sample words, dark and light, viewing
    /// and editing. Uses its own data folder inside <paramref name="folder"/>, never the user's library; the game frame is
    /// a scene drawn here.
    /// </summary>
    public static void RenderMain(string folder, ThemeManager theme)
    {
        Directory.CreateDirectory(folder);
        var data = Path.Combine(folder, "data");
        if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
        Environment.SetEnvironmentVariable("GLOSSA_DATA", data); // before anything reads DataPaths
        Directory.CreateDirectory(Path.Combine(data, "shots"));

        // A scene drawn here rather than a game's frame: the snapshots (and the README made from them) show no one
        // else's art, and they no longer need the test scenes on this computer.
        var (shot, reconsiderBox, stainedBox) = DrawScene(data);
        var library = new Glossa.Core.Library.LibraryStore(Glossa.Core.Config.DataPaths.Library);
        foreach (var (w, fresh) in SampleWords(shot, reconsiderBox, stainedBox)) library.Record(w, fresh);
        var pinned = library.List().First(w => w.Headword == "俺様");
        library.SetPinned(pinned.Id, true);
        var exam = library.CreateCollection("К экзамену N3", filter: null);
        library.AddToCollection(exam, pinned.Id);
        library.AddToCollection(exam, library.List().First(w => w.Headword == "reconsider").Id);
        library.CreateCollection("Сленг и мат", new Glossa.Core.Library.SmartFilter { Language = "en", Register = null, MinLookups = null });
        library.CreateCollection("Искал 2+ раза", new Glossa.Core.Library.SmartFilter { MinLookups = 2 });

        // «Цитаты»: lines of the drawn scene as «Только перевод» keeps them, the frame downscaled with the line ringed; one
        // from another game without a frame, one live subtitle.
        using (var scene = SkiaSharp.SKBitmap.Decode(Path.Combine(data, shot)))
        {
            var bgra = scene.Bytes;
            Glossa.Core.Library.QuoteFrame Frame(PixelRect line)
            {
                var (file, jpeg, scale) = Glossa.Core.Library.ShotStore.EncodeQuoteFrame(bgra, scene.Width, scene.Height, scene.RowBytes);
                return new(file, jpeg, new PixelRect(line.Left * scale, line.Top * scale, line.Right * scale, line.Bottom * scale));
            }
            var now = DateTime.UtcNow;
            library.RecordQuote(new Glossa.Core.Library.Quote
            {
                Language = "en", Text = "He looks at his shit-stained coat with a grim expression.",
                Translation = "Он с мрачным видом смотрит на свой заляпанный дерьмом плащ.", AppExe = "NightHarbor.exe", WindowTitle = "Night Harbor",
                CreatedUtc = now.AddMinutes(-9), SeenUtc = now.AddMinutes(-9), Source = Glossa.Core.Library.QuoteSource.Line,
            }, Frame(new PixelRect(245, 912, 1330, 962)));
            library.RecordQuote(new Glossa.Core.Library.Quote
            {
                Language = "ja", Text = "スライムたちが どんどん 合体していく！", Translation = "Слаймы всё больше и больше сливаются воедино!",
                AppExe = "DQXIS.exe", WindowTitle = "Dragon Quest XI S", CreatedUtc = now.AddHours(-2), SeenUtc = now.AddHours(-2),
                Source = Glossa.Core.Library.QuoteSource.Zone,
            });
            library.RecordQuote(new Glossa.Core.Library.Quote
            {
                Language = "en", Text = "Let's get out of here before the tide turns.", Translation = "Уходим отсюда, пока не сменился прилив.",
                AppExe = "NightHarbor.exe", WindowTitle = "Night Harbor", CreatedUtc = now.AddDays(-1), SeenUtc = now.AddDays(-1),
                Source = Glossa.Core.Library.QuoteSource.Live,
            });
            // The newest, met twice: counted, not copied.
            for (var i = 0; i < 2; i++)
                library.RecordQuote(new Glossa.Core.Library.Quote
                {
                    Language = "en", Text = "I'd reconsider the offer if I were you.", Translation = "На твоём месте я бы пересмотрел предложение.",
                    AppExe = "NightHarbor.exe", WindowTitle = "Night Harbor", CreatedUtc = now.AddMinutes(-40), SeenUtc = now.AddMinutes(-2 + i),
                    Source = Glossa.Core.Library.QuoteSource.Line,
                }, Frame(new PixelRect(245, 850, 1010, 900)));
        }

        // The days with Glossa: two months of lookups, lines and answers, full and partial days, one miss a freeze covered
        // (after a week in a row) and one break.
        var activityNow = DateTime.UtcNow;
        for (var back = 60; back >= 0; back--)
        {
            if (back is 30 or 31 or 12) continue; // a break of two days, then later one missed day the freeze covers
            var at = activityNow.AddDays(-back);
            var weight = (back * 7 + 3) % 13;
            library.AddActivity(Glossa.Core.Library.DayAction.Line, at, 1 + weight);
            if (back % 3 == 0) library.AddActivity(Glossa.Core.Library.DayAction.Lookup, at, 2 + back % 4);
        }

        // «Картинка значения»: drawn stand-ins, credited as a Commons picture is; reconsider has none (it cannot be pictured).
        foreach (var (head, seed, query) in new[] { ("tsundere", 1, "tsundere anime girl"), ("shit-stained", 3, "stained coat") })
        {
            var pictured = library.List().First(w => w.Headword == head);
            library.SetPicture(pictured.Id, new Glossa.Core.Pictures.MeaningPicture(
                Glossa.Core.Pictures.PictureFiles.Save(data, pictured.Id, SamplePicture(seed))!, "Wikimedia Commons", "Jane Doe", "CC BY-SA 4.0"), query);
        }

        // Study: two words learned earlier and due now (one overdue), answers on the last days for the footer.
        var studyNow = DateTime.UtcNow;
        var studyToday = Glossa.Core.Study.StudyClock.Local.Day(studyNow);
        foreach (var (head, late, interval) in new[] { ("reconsider", 2, 3), ("tsundere", 0, 8) })
        {
            if (library.List().FirstOrDefault(w => w.Headword == head) is not { } learned) continue;
            for (var back = interval + late; back >= 0; back -= interval + late)
            {
                var at = studyNow.AddDays(-back - 1);
                library.SaveAnswer(
                    new Glossa.Core.Study.ReviewState
                    {
                        WordId = learned.Id, Queue = Glossa.Core.Study.CardQueue.Review, IntervalDays = interval, Ease = 2.5f, Reps = 4,
                        DueDay = studyToday.AddDays(-late), AnsweredUtc = at,
                    },
                    new Glossa.Core.Study.ReviewAnswer
                    {
                        WordId = learned.Id, AnsweredUtc = at, Rating = Glossa.Core.Study.Rating.Good, QueueBefore = Glossa.Core.Study.CardQueue.Review,
                        IntervalBefore = 1, IntervalAfter = interval, Ease = 2.5f, TakenMs = 9000,
                    });
            }
        }

        // «Открыть кадр»: the copy the viewer gets, with the word outlined.
        if (library.List().FirstOrDefault(w => w.ShotFile is not null && w.WordBox is not null) is { } framed)
            File.Copy(FrameExport.Outlined(Path.Combine(data, framed.ShotFile!), framed.WordBox!.Value, Path.Combine(data, "tmp", "frames")),
                Path.Combine(folder, "frame-outlined.jpg"), overwrite: true);

        // «Кадры в папку»: every sample word's frames, with the names the tester gets (frames.txt).
        var frameJobs = Glossa.Core.Export.FrameJobs.Collect(library.List(), data, (_, title) => title, File.Exists);
        var framesFolder = Path.Combine(folder, "export-frames"); // its own name: never a folder of the user
        if (Directory.Exists(framesFolder)) Directory.Delete(framesFolder, recursive: true);
        Glossa.Core.Export.FrameOutline.WriteAll(frameJobs, framesFolder, null, CancellationToken.None);
        File.WriteAllLines(Path.Combine(folder, "frames.txt"), frameJobs.Select(j => j.Name));

        var log = new Glossa.Core.Logging.FileLogger(Path.Combine(data, "logs"));
        var http = new HttpClient();
        var settings = new AppSettings { GamepadCombo = "LB+RB" };
        settings.Games.AddRange(SampleGames());
        var dictionaries = new Glossa.Core.Dictionaries.DictionaryService(@"D:\GlossaData\dict\packs");
        dictionaries.Reload(settings.Dictionaries.Order, settings.Dictionaries.Disabled);
        var host = new Ai.LlamaServerHost(log, http, () => -1, () => -1);
        var keys = new Ai.KeyStore(Path.Combine(data, "keys.json"));
        var services = new AppServices(() => settings, _ => { }, library, keys,
            new Speech.SpeechService(Path.Combine(data, "audio"), () => settings.Speech),
            new Ai.AiRouter(() => settings, host, http, http, _ => null, log), dictionaries, () => null, () => { }, http, http, http, theme, log);
        services.Games = new Games.GameRegistry(() => settings, _ => { }, log);
        // The companion: the shipped art beside the build, one picked so the snapshot is the same every time.
        var keeper = AppServices.NewKeeper(library, log, outsideCopy: false)
            ?? throw new InvalidOperationException("snapshots need the companion secrets (a build from the author's PC)");
        keeper.Pick("estelle", DateTime.UtcNow.AddDays(-4));
        services.Companions = keeper;
        // «Обновления»: a newer version known from the last check. Snapshots never touch the network: the checker is a stub.
        settings.Updates.LastCheckUtc = DateTime.UtcNow.AddHours(-3);
        settings.Updates.LatestVersion = "0.2.0";
        settings.Updates.LatestUrl = Glossa.Core.Updates.UpdateCheck.ReleasesPage + "/tag/v0.2.0";
        var knownUpdate = (settings.Updates.LastCheckUtc, settings.Updates.LatestVersion, settings.Updates.LatestUrl);
        services.Updates = StubUpdates(settings, log, "v0.2.0");

        // One lookup as the selftest measured it, and a load sample, so the settings panels show real shapes.
        services.SampleLoad = () => new Diagnostics.LoadSample(DateTime.Now, 520, 2700, 1, 1, 13100, 16311);
        services.Report(new Lookup.LookupReport(DateTime.Now, "Alt+Q", "слово \"reconsider\", 3,0 с", true, 3.04, "gemma26b",
            new Lookup.LookupStages(18, 362, 364, 372, 1076, 3040)));

#if DEBUG
        RenderHome(folder, theme, data, settings, (own, companions) => new AppServices(() => settings, _ => { }, own, keys, services.Speech, services.Ai,
            dictionaries, () => null, () => { }, http, http, http, theme, log) { Games = services.Games, Companions = companions(own, log), Updates = services.Updates });
#endif

        foreach (var themeName in new[] { "dark", "light" })
        {
            theme.Apply(themeName);
            var window = new MainWindow(services);
            SaveWindow(window, Path.Combine(folder, $"home-{themeName}.png"));
#if DEBUG
            // «Обновить»: the offer and every stage after it.
            var update = new Glossa.Core.Updates.PendingUpdate("0.2.0", Glossa.Core.Updates.UpdateCheck.ReleasesPage + "/tag/v0.2.0");
            foreach (var (name, stage, progress, problem) in new (string, Setup.UpdateStage, Glossa.Core.Llm.ModelProgress?, Glossa.Core.Updates.UpdateProblem)[]
            {
                ("", Setup.UpdateStage.Idle, null, default),
                ("-asking", Setup.UpdateStage.Downloading, null, default),
                ("-downloading", Setup.UpdateStage.Downloading, new(11L << 20, 25L << 20, false), default),
                ("-ready", Setup.UpdateStage.Ready, null, default),
                ("-restarting", Setup.UpdateStage.Restarting, null, default),
                ("-offline", Setup.UpdateStage.Failed, null, Glossa.Core.Updates.UpdateProblem.Offline),
                ("-undone", Setup.UpdateStage.Failed, null, Glossa.Core.Updates.UpdateProblem.NotInstalled),
            })
            {
                window.SnapshotUpdate(stage, update, progress, problem);
                SaveWindow(window, Path.Combine(folder, $"update-{themeName}{name}.png"));
            }
            window.CloseModal();
#endif
            SaveWindow(window, Path.Combine(folder, $"home-{themeName}-min.png"), 1100, 700); // the smallest window
            SaveWindow(window, Path.Combine(folder, $"home-{themeName}-min-companion.png"), 1100, 1900); // the whole page
            window.HomePage.Say(Glossa.Core.Companions.SpeechEvents.StudyDue); // the speech bubble on the snapshot
            SaveWindow(window, Path.Combine(folder, $"home-{themeName}-companion.png"));
#if DEBUG
            window.HomePage.ShowAdmin(true); // the admin menu beside the companion
            window.HomePage.Say(Glossa.Core.Companions.SpeechEvents.StudyDue);
            SaveWindow(window, Path.Combine(folder, $"home-{themeName}-companion-admin.png"));
            window.HomePage.ShowAdmin(false);
#endif
            // The bubble over other heads: a flask raised higher (Уэно), the tallest (Геральт), a scythe over the head
            // (Ренне); in the smallest window too.
            foreach (var id in new[] { "ueno", "geralt", "renne" })
            {
                keeper.Pick(id, DateTime.UtcNow.AddDays(-4));
                window.HomePage.Refresh();
                window.HomePage.Say(Glossa.Core.Companions.SpeechEvents.StudyDue);
                SaveWindow(window, Path.Combine(folder, $"home-{themeName}-companion-{id}.png"));
                SaveWindow(window, Path.Combine(folder, $"home-{themeName}-min-companion-{id}.png"), 1100, 1900);
            }
            // Caught forged (the snapshots' own library, changed by hand): the grey silhouette and the last words.
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Glossa.Core.Config.DataPaths.Library};Pooling=False"))
            {
                db.Open();
                using var forge = db.CreateCommand();
                forge.CommandText = "UPDATE companions SET adopted_utc = '2026-01-01T00:00:00.0000000Z' WHERE status = 'active'";
                forge.ExecuteNonQuery();
            }
            window.HomePage.Refresh();
            window.HomePage.Say(Glossa.Core.Companions.SpeechEvents.Leave);
            SaveWindow(window, Path.Combine(folder, $"home-{themeName}-companion-away.png"));
            keeper.Pick("estelle", DateTime.UtcNow.AddDays(-4)); // the admin's pick ends the week away
            window.HomePage.Refresh();
            window.ShowTab(MainTab.Words);
            SaveWindow(window, Path.Combine(folder, $"main-{themeName}.png"));
            var vm = (ViewModels.LibraryViewModel)window.WordsPage.DataContext;
            vm.Selected = vm.Items.First(i => i.Headword == "reconsider");
            vm.BeginEdit();
            SaveWindow(window, Path.Combine(folder, $"main-{themeName}-edit.png"));
            vm.CancelEdit();
            RenderSelection(services, theme, themeName, folder);
            if (themeName == "dark")
            {
                theme.Apply("disco"); // the selection colour must follow this theme too
                RenderSelection(services, theme, "disco", folder);
                theme.Apply(themeName);
            }
            window.OpenAddWord("合体する");
            SaveWindow(window, Path.Combine(folder, $"main-{themeName}-add.png"));
            window.OpenCollection(null);
            window.CollectionKind.SelectedIndex = 1;
            SaveWindow(window, Path.Combine(folder, $"main-{themeName}-collection.png"));
            window.CloseModal();
            // A word with its meaning picture (a tall window: the row is below the frame), then the dialog that finds one.
            vm.Selected = vm.Items.First(i => i.Headword == "tsundere");
            SaveWindow(window, Path.Combine(folder, $"main-{themeName}-picture.png"), 2048, 1900);
            window.PreviewPicturePicker(vm.Selected.Word, SamplePictures());
            SaveWindow(window, Path.Combine(folder, $"main-{themeName}-picker.png"));
            window.CloseModal();
            vm.Selected = vm.Items.First(i => i.Headword == "reconsider");
            // «Словарь» → «Цитаты»: the newest quote with its frame, then two chosen at once.
            window.ShowDictionary(quotes: true);
            SaveWindow(window, Path.Combine(folder, $"quotes-{themeName}.png"));
            var quotes = window.QuotesPage.Model!;
            quotes.Sort = ViewModels.QuotesViewModel.Sorts.First(x => x.Name == "По игре");
            SaveWindow(window, Path.Combine(folder, $"quotes-{themeName}-by-game.png"));
            quotes.Sort = ViewModels.QuotesViewModel.Sorts.First(x => x.Name == "По алфавиту");
            quotes.Period = ViewModels.QuotesViewModel.Periods.First(x => x.Days == 1);
            SaveWindow(window, Path.Combine(folder, $"quotes-{themeName}-by-text-today.png"));
            quotes.Search = "такого точно нет";
            SaveWindow(window, Path.Combine(folder, $"quotes-{themeName}-nothing.png"));
            (quotes.Search, quotes.Sort, quotes.Period) = ("", ViewModels.QuotesViewModel.Sorts[0], ViewModels.QuotesViewModel.Periods[0]);
            window.QuotesPage.QuotesList.SelectedItems.Clear();
            foreach (var item in window.QuotesPage.QuotesList.Items.Cast<object>().Take(2)) window.QuotesPage.QuotesList.SelectedItems.Add(item);
            SaveWindow(window, Path.Combine(folder, $"quotes-{themeName}-chosen.png"));
            window.ShowDictionary(quotes: false);
            // «Учёба»: today's session, then the first card before and after Space.
            window.ShowTab(MainTab.Study);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}.png"));
            // English only: the first card is then the word with a game frame.
            window.StudyPage.LanguageFilter.SelectedItem = window.StudyPage.LanguageFilter.Items.OfType<System.Windows.Controls.ListBoxItem>()
                .First(i => i.Tag as string == "en");
            window.StudyPage.HandleKey(System.Windows.Input.Key.Space);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-front.png"));
            window.StudyPage.HandleKey(System.Windows.Input.Key.Space);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-back.png"));
            // The next card, shit-stained, has its meaning picture on the back.
            window.StudyPage.HandleKey(System.Windows.Input.Key.D3);
            window.StudyPage.HandleKey(System.Windows.Input.Key.Space);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-back-picture.png"));
            // The same back with «Картинки значения» switched off: the picture and the "подобрать" link are gone.
            settings.MeaningPictures = false;
            window.StudyPage.PreviewMeaning();
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-back-picture-off.png"));
            settings.MeaningPictures = true;
            window.StudyPage.HandleKey(System.Windows.Input.Key.Escape);
            // «Перевод -> слово»: a card asked by its meaning, then answered with the word, its line and frame.
            settings.Study.Direction = "reverse";
            window.ShowTab(MainTab.Home);
            window.ShowTab(MainTab.Study);
            window.StudyPage.LanguageFilter.SelectedItem = window.StudyPage.LanguageFilter.Items.OfType<System.Windows.Controls.ListBoxItem>()
                .First(i => i.Tag as string == "en");
            window.StudyPage.HandleKey(System.Windows.Input.Key.Space);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-reverse-front.png"));
            window.StudyPage.HandleKey(System.Windows.Input.Key.Space);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-reverse-back.png"));
            window.StudyPage.HandleKey(System.Windows.Input.Key.Escape);
            settings.Study.Direction = "forward";
            // «Ещё N слов»: the day's new limit used up. First beside "Начать" (two reviews are due), then one answer and the
            // end-of-session banner, then with no review allowed either, so the portion is the main button.
            // The day's quota spent: one new word answered today, the limit 1.
            if (library.ReviewStates() is var started && library.List().FirstOrDefault(w => !w.Pinned && !started.ContainsKey(new Glossa.Core.Study.CardKey(w.Id, Glossa.Core.Study.CardDirection.Forward))) is { } spent)
            {
                var at = DateTime.UtcNow.AddMinutes(-5);
                library.SaveAnswer(
                    new Glossa.Core.Study.ReviewState
                    {
                        WordId = spent.Id, Queue = Glossa.Core.Study.CardQueue.Learning, RemainingSteps = 1, DueAt = at.AddMinutes(60), Reps = 1, AnsweredUtc = at,
                    },
                    new Glossa.Core.Study.ReviewAnswer
                    {
                        WordId = spent.Id, AnsweredUtc = at, Rating = Glossa.Core.Study.Rating.Good, QueueBefore = Glossa.Core.Study.CardQueue.New, TakenMs = 6000,
                    });
            }
            settings.Study.NewPerDay = 1;
            window.StudyPage.LanguageFilter.SelectedIndex = 0; // all languages: the dark pass leaves nothing new in English
            window.ShowTab(MainTab.Home);
            window.ShowTab(MainTab.Study);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-more.png"));
            window.StudyPage.HandleKey(System.Windows.Input.Key.Space);
            window.StudyPage.HandleKey(System.Windows.Input.Key.Space);
            window.StudyPage.HandleKey(System.Windows.Input.Key.D3);
            window.StudyPage.HandleKey(System.Windows.Input.Key.Escape);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-more-done.png"));
            settings.Study.ReviewsPerDay = 0;
            window.ShowTab(MainTab.Home);
            window.ShowTab(MainTab.Study);
            SaveWindow(window, Path.Combine(folder, $"study-{themeName}-more-main.png"));
            settings.Study.NewPerDay = 20;
            settings.Study.ReviewsPerDay = 200;
            foreach (var section in new[] { "card", "keys", "languages", "ai", "sources", "library", "study", "speech", "games", "load", "app" })
            {
                window.ShowTab(MainTab.Settings);
                window.SettingsPage.Show(section);
                SaveWindow(window, Path.Combine(folder, $"settings-{themeName}-{section}.png"));
            }
            // Приложение with the other answers of a check: up to date, and no network (the stub answers like GitHub or like a dead line).
            foreach (var (answer, tag) in new[] { ("latest", "v0.0.3"), ("offline", (string?)null) })
            {
                (settings.Updates.LastCheckUtc, settings.Updates.LatestVersion, settings.Updates.LatestUrl) = (null, "", "");
                var shownUpdates = services.Updates = StubUpdates(settings, log, tag);
                shownUpdates.CheckNowAsync(CancellationToken.None).GetAwaiter().GetResult();
                var appWindow = new MainWindow(services);
                appWindow.ShowTab(MainTab.Settings);
                appWindow.SettingsPage.Show("app");
                SaveWindow(appWindow, Path.Combine(folder, $"settings-{themeName}-app-{answer}.png"));
                appWindow.Close();
            }
            (settings.Updates.LastCheckUtc, settings.Updates.LatestVersion, settings.Updates.LatestUrl) = knownUpdate;
            services.Updates = StubUpdates(settings, log, "v0.2.0");
            // Вызов и клавиши while a key is recorded (the keys held show as caps), then after a typing key was taken.
            window.SettingsPage.Show("keys");
            if (window.SettingsPage.Section("keys") is Settings.KeysSection keysSection)
            {
                keysSection.PreviewRecording("LeftCtrl", "G");
                SaveWindow(window, Path.Combine(folder, $"settings-{themeName}-keys-recording.png"));
                keysSection.PreviewTypingWarning();
                SaveWindow(window, Path.Combine(folder, $"settings-{themeName}-keys-typing.png"));
            }
            // ИИ и модели scrolled to the eyes.
            window.SettingsPage.Show("ai");
            if (window.SettingsPage.Section("ai") is Settings.AiSection ai)
            {
                ai.ScrollToEyes();
                SaveWindow(window, Path.Combine(folder, $"settings-{themeName}-ai-eyes.png"));
            }
            // The services: no key, a refused one, each connected, the list of models; the home page names who translates.
            {
                var cloud = new MainWindow(services);
                cloud.ShowTab(MainTab.Settings);
                cloud.SettingsPage.Show("ai");
                var section = (Settings.AiSection)cloud.SettingsPage.Section("ai")!;
                section.Preview("OpenRouter");
                SaveWindow(cloud, Path.Combine(folder, $"settings-{themeName}-ai-no-key.png"), 2048, 1152);
                section.Preview("DeepSeek").PreviewSays(null, "DeepSeek не принял ключ, он не сохранён. Скопируй его целиком, он начинается с sk-.");
                SaveWindow(cloud, Path.Combine(folder, $"settings-{themeName}-ai-refused.png"), 2048, 1152);
                foreach (var service in Glossa.Core.Llm.CloudServices.All)
                {
                    settings.CustomEndpoints.Add(new CustomEndpoint
                    {
                        Name = service.Name, BaseUrl = service.BaseUrl, Model = service.Models[0].Id, Structured = service.Structured, SeesPictures = true,
                        CheckedUtc = DateTime.UtcNow,
                    });
                    keys.Set(service.Name, "snapshot, not a key");
                    settings.DictionaryEngine = settings.TranslatorEngine = service.Name;
                    var editor = section.Preview(service.Name);
                    SaveWindow(cloud, Path.Combine(folder, $"settings-{themeName}-ai-{service.Name.ToLowerInvariant()}.png"), 2048, 1152);
                    if (service != Glossa.Core.Llm.CloudServices.OpenRouter) continue;
                    editor.OpenModels();
                    SaveWindow(cloud, Path.Combine(folder, $"settings-{themeName}-ai-models.png"), 2048, 1152);
                    editor.CloseModels();
                    SaveWindow(cloud, Path.Combine(folder, $"settings-{themeName}-ai-min.png"), 1100, 1300);
                }
                cloud.ShowTab(MainTab.Home);
                cloud.HomePage.RefreshAi();
                SaveWindow(cloud, Path.Combine(folder, $"home-{themeName}-deepseek.png"));
                cloud.Close();
                foreach (var service in Glossa.Core.Llm.CloudServices.All) keys.Set(service.Name, null);
                settings.CustomEndpoints.Clear();
                settings.DictionaryEngine = settings.TranslatorEngine = "local";
            }
            // Учёба with «Дополнительно» open, scrolled to it.
            window.SettingsPage.Show("study");
            if (window.SettingsPage.Section("study") is Settings.StudySection study)
            {
                study.OpenMore();
                SaveWindow(window, Path.Combine(folder, $"settings-{themeName}-study-more.png"));
            }
            window.Close();

            // «Картинки значения» switched off: no «Картинка» row, the Anki and study checkboxes greyed.
            settings.MeaningPictures = false;
            var noPictures = new MainWindow(services);
            noPictures.ShowTab(MainTab.Words);
            var offVm = (ViewModels.LibraryViewModel)noPictures.WordsPage.DataContext;
            offVm.Selected = offVm.Items.First(i => i.Headword == "tsundere");
            SaveWindow(noPictures, Path.Combine(folder, $"main-{themeName}-picture-off.png"), 2048, 1900);
            noPictures.ShowTab(MainTab.Settings);
            noPictures.SettingsPage.Show("library");
            SaveWindow(noPictures, Path.Combine(folder, $"settings-{themeName}-library-pictures-off.png"));
            noPictures.SettingsPage.Show("study");
            SaveWindow(noPictures, Path.Combine(folder, $"settings-{themeName}-study-pictures-off.png"));
            noPictures.Close();
            settings.MeaningPictures = true;

            // Notifications off: the tick in «Приложение», the reminders' row greyed with the reason.
            settings.Notifications = false;
            var quiet = new MainWindow(services);
            quiet.ShowTab(MainTab.Settings);
            quiet.SettingsPage.Show("app");
            SaveWindow(quiet, Path.Combine(folder, $"settings-{themeName}-app-quiet.png"));
            quiet.SettingsPage.Show("study");
            SaveWindow(quiet, Path.Combine(folder, $"settings-{themeName}-study-quiet.png"));
            quiet.Close();
            settings.Notifications = true;

            // Карточка слова with «Свой» chosen: its rows open, own accent and tint on.
            settings.Popup = new PopupSettings
            {
                Preset = "custom", Accent = "custom", AccentHue = 20, Tint = true, TintHue = 200,
                Custom = new CustomCard { Width = 480, Transparency = 25, Hidden = ["pos", "forms", "synonyms", "footer"] },
            };
            var custom = new MainWindow(services);
            custom.ShowTab(MainTab.Settings);
            custom.SettingsPage.Show("card");
            SaveWindow(custom, Path.Combine(folder, $"settings-{themeName}-card-custom.png"));
            custom.Close();
            settings.Popup = new PopupSettings();

            // Вызов и клавиши with «Только перевод» chosen: the way of translating and what it does.
            settings.Purpose = "translate";
            settings.TranslateMode = "live";
            var translate = new MainWindow(services);
            SaveWindow(translate, Path.Combine(folder, $"home-{themeName}-translate.png"));
            // «Словарь» in «Только перевод»: only its quotes, no switch to words.
            translate.ShowTab(MainTab.Words);
            SaveWindow(translate, Path.Combine(folder, $"quotes-{themeName}-translate.png"));
            translate.ShowTab(MainTab.Settings);
            translate.SettingsPage.Show("keys");
            SaveWindow(translate, Path.Combine(folder, $"settings-{themeName}-keys-translate.png"));
            translate.Close();
            settings.Purpose = "dictionary";
            settings.TranslateMode = "zone";

            // The still frame as the gamepad sees it, through the real path: the picture recognized as a whole, the
            // words of its biggest block, two steps to the right from the first one.
            if (StillWords(Path.Combine(data, shot), folder) is { } walk)
            {
                var still = new FrozenFrame();
                still.Preview(walk.Picture, walk.Word, Lookup.LookupSessions.PadHint);
                // The sample words that are on this frame get their frames, as over a game.
                var known = new Glossa.Core.Library.KnownWords(library.List());
                still.ShowKnown(walk.Words.All.Select(w => (w.Box, Pinned: known.Find(w.Text)))
                    .Where(m => m.Pinned is not null).Select(m => (m.Box, m.Pinned!.Value)).ToList());
                SaveWindow(still, Path.Combine(folder, $"still-{themeName}.png"), walk.Picture.PixelWidth, walk.Picture.PixelHeight);
                still.Close();
            }

            // The same with vertical Japanese (ja_vert_vn.png: three columns): marks of known words along the columns, the
            // outline after the D-pad walk (still.txt has the steps), and «Весь экран» plates with stub translations.
            if (VerticalStill(folder) is { } vertical)
            {
                var still = new FrozenFrame();
                still.Preview(vertical.Picture, vertical.Word, Lookup.LookupSessions.PadHint);
                var known = new Glossa.Core.Library.KnownWords(VerticalKnownWords());
                still.ShowKnown(vertical.Words.All.Select(w => (w.Box, Pinned: known.Find(w.Text)))
                    .Where(m => m.Pinned is not null).Select(m => (m.Box, m.Pinned!.Value)).ToList());
                SaveWindow(still, Path.Combine(folder, $"still-vertical-{themeName}.png"), vertical.Picture.PixelWidth, vertical.Picture.PixelHeight);
                still.Close();

                var plates = new FrozenFrame();
                var blocks = Glossa.Core.Text.TextBlocks.Of(vertical.Page);
                plates.Preview(vertical.Picture, default, $"Переведено: {blocks.Count}, щелчок по переводу - оригинал, Esc - вернуться в игру");
                plates.Mark(null);
                foreach (var block in blocks)
                    plates.AddTranslation(block, blocks.Where(b => b != block).Select(b => b.Box))(block.Text.StartsWith("今日", StringComparison.Ordinal)
                        ? "Сегодня хорошая погода, не правда ли? Не хотите прогуляться? Да, с радостью."
                        : "(тестовый перевод)");
                SaveWindow(plates, Path.Combine(folder, $"screen-vertical-{themeName}.png"), vertical.Picture.PixelWidth, vertical.Picture.PixelHeight);
                plates.Close();
            }

            var tray = new TrayMenu();
            tray.Fill(new TrayState("отвечает DeepSeek", "Alt+Q", true, "zone", "auto"));
            Save(tray, Path.Combine(folder, $"tray-{themeName}.png"));
            tray.Close();
            foreach (var (name, state) in new[]
                     {
                         ("local", new TrayState("локальная модель", "Alt+Q", true, "word", "ja", new TrayModel(Settings.ProfileTile.Title("gemma26b"), false, false, false))),
                         ("leaving", new TrayState("локальная модель", "Alt+Q", true, "screen", "auto", new TrayModel(Settings.ProfileTile.Title("gemma26b"), true, true, true))),
                         ("paused", new TrayState("Gemma 4 26B скачивается, 13%", "Ctrl+Shift+F12", false, "live", "zh")),
                     })
            {
                var other = new TrayMenu();
                other.Fill(state);
                Save(other, Path.Combine(folder, $"tray-{themeName}-{name}.png"));
                other.Close();
            }
            var trayUpdate = new TrayMenu();
            trayUpdate.Fill(new TrayState("отвечает DeepSeek", "Alt+Q", true, "word", "auto",
                UpdateItem: Glossa.Core.Updates.UpdateTexts.TrayItem("0.2.0")));
            Save(trayUpdate, Path.Combine(folder, $"tray-{themeName}-update.png"));
            trayUpdate.Close();
        }
    }

#if DEBUG
    /// <summary>
    /// «Главная» as on the approved mockup (2026-12-31), with libraries of its own: full, without frames, empty, only lines.
    /// Drawn at 125%, the user's monitor: 2048x1152 points, the default window and the smallest one.
    /// </summary>
    private static void RenderHome(string folder, ThemeManager theme, string data, AppSettings settings,
        Func<Glossa.Core.Library.LibraryStore, Func<Glossa.Core.Library.LibraryStore, Glossa.Core.Logging.ILog, Glossa.Core.Companions.CompanionKeeper?>, AppServices> services)
    {
        const double scale = 1.25;
        var now = DateTime.UtcNow;
        (string Lang, string Word, string? Reading, string Translation, string Pos, string Level, string Line, string LineRu, string Game, string? Note)[] words =
        [
            ("en", "reconsider", null, "передумать", "глагол", "B2", "I always thought... if I could just train harder than you, she'd reconsider. And give the task to me.",
                "Я всегда думала... тренируйся я упорнее тебя, она бы передумала. И поручила это мне.", "Hades II", "изменить решение и выбрать её"),
            ("ja", "合体", "がったい", "сливаться, объединяться", "сущ.", "N4", "スライムたちが どんどん 合体していく！", "Слаймы всё больше сливаются воедино!", "Dragon Quest XI S", "слаймы собираются в одного большого"),
            ("ja", "俺様", "おれさま", "я (высокомерно)", "мест.", "N1", "そいつらが進んで俺様を守ったんだよ。", "Они сами вызвались меня, великого, защищать.", "Persona 5 Royal", null),
            ("en", "shit-stained", null, "испачканный в дерьме", "прил.", "B1", "He looks at his shit-stained Lickra(TM) with a grim expression.", "Он мрачно смотрит на свою обосранную Лайкру(TM).", "Disco Elysium", null),
            ("en", "underworld", null, "подземный мир", "сущ.", "B2", "Princess of the underworld", "Принцесса Подземного мира", "Hades II", null),
            ("zh", "房东", "fángdōng", "арендодатель", "сущ.", "HSK 3", "房东今天又来催房租了。", "Хозяин квартиры сегодня опять пришёл требовать плату.", "Love Is All Around", null),
            ("en", "arrest", null, "арестовывать", "глагол", "B1", "You can't do that. Listen to me, officer, for once in your life: you can't arrest me, I haven't done anything.", "Вы не можете меня арестовать, я ничего не сделал.", "Disco Elysium", null),
            ("ja", "得", "とく", "выгода", "сущ.", "N3", "みんなで『得』するためにな。", "Чтобы всем вышла выгода.", "Persona 5 Royal", null),
        ];

        // Each frame is the drawn scene with the word's own line and a tint of its own.
        (string File, PixelRect Word, PixelRect Line) Shot(int i, string line, string word)
        {
            string[] lines = line.Length > 60 && line.IndexOf(' ', line.Length / 2) is > 0 and var cut ? [line[..cut], line[(cut + 1)..]] : [line];
            var on = Array.FindIndex(lines, l => l.Contains(word, StringComparison.Ordinal));
            Color[] tints = [Colors.DarkGreen, Colors.Navy, Colors.DarkRed, Colors.DimGray, Colors.Teal, Colors.SaddleBrown, Colors.Indigo, Colors.Olive];
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawDrawing(SampleScene.Draw(lines));
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x50, tints[i].R, tints[i].G, tints[i].B)), null, new Rect(0, 0, SampleScene.Width, SampleScene.Height));
            }
            var bitmap = new RenderTargetBitmap((int)SampleScene.Width, (int)SampleScene.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var file = Path.Combine("shots", $"home{i}.jpg");
            var jpeg = new JpegBitmapEncoder { QualityLevel = 92 };
            jpeg.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(data, file))) jpeg.Save(stream);
            var box = SampleScene.WordBox(lines, on, word);
            var all = SampleScene.WordBox(lines, 0, lines[0]);
            for (var n = 1; n < lines.Length; n++) all.Union(SampleScene.WordBox(lines, n, lines[n]));
            return (file, new PixelRect(box.Left, box.Top, box.Right, box.Bottom), new PixelRect(all.Left, all.Top, all.Right, all.Bottom));
        }

        Glossa.Core.Library.LibraryStore Library(string name, int frames, bool fill = true)
        {
            var library = new Glossa.Core.Library.LibraryStore(Path.Combine(data, name + ".db"));
            if (!fill) return library;
            for (var i = words.Length - 1; i >= 0; i--)
            {
                var w = words[i];
                var at = now.AddMinutes(-7 - i * 50);
                var shot = i < frames && w.Game != "Love Is All Around" ? Shot(i, w.Line, w.Word) : default;
                library.Record(new Glossa.Core.Library.SavedWord
                {
                    Language = w.Lang, Word = w.Word, Reading = w.Reading, Translation = w.Translation, PartOfSpeech = w.Pos, Level = w.Level,
                    Context = w.Line, ContextOffset = w.Line.IndexOf(w.Word, StringComparison.Ordinal), ContextTranslation = w.LineRu, UsageNote = w.Note,
                    Definition = i == 0 ? "To think again about a decision and possibly change it." : null, WindowTitle = w.Game, CreatedUtc = at,
                    ShotFile = shot.File, WordBox = shot.File is null ? null : shot.Word,
                }, true);
                library.RecordQuote(new Glossa.Core.Library.Quote
                {
                    Language = w.Lang, Text = w.Line, Translation = w.LineRu, WindowTitle = w.Game, CreatedUtc = at, SeenUtc = at, Source = Glossa.Core.Library.QuoteSource.Line,
                }, shot.File is null ? null : new(Path.Combine(Glossa.Core.Library.ShotStore.QuotesFolder, $"home{i}.jpg"), File.ReadAllBytes(Path.Combine(data, shot.File)), shot.Line));
            }
            for (var back = 60; back >= 0; back--)
                if (back is not (30 or 31 or 12))
                    library.AddActivity(Glossa.Core.Library.DayAction.Line, now.AddDays(-back), back == 0 ? 6 : 1 + (back * 7 + 3) % 13);
            return library;
        }

        MainWindow Open(Glossa.Core.Library.LibraryStore library, string companion = "kiryu")
        {
            var window = new MainWindow(services(library, (own, log) => AppServices.NewKeeper(own, log, outsideCopy: false)));
            window.HomePage.PreviewCompanion(companion, scale);
            return window;
        }

        void Click(MainWindow window, int tile) => window.HomePage.Recent.Children[tile].RaiseEvent(
            new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

        void Save(MainWindow window, string name, int width = 2048, int height = 1152)
        {
            var file = Path.Combine(folder, $"home-a-{name}.png");
            SaveWindow(window, file, width, height, scale); // asks for the frames this size shows
            window.HomePage.FinishFrames();
            window.HomePage.Say(settings.Purpose == "translate" ? Glossa.Core.Companions.SpeechEvents.Click(Glossa.Core.Companions.Mood.Calm)
                : Glossa.Core.Companions.SpeechEvents.StudyDue);
            SaveWindow(window, file, width, height, scale);
        }

        var full = Library("home", frames: words.Length);
        // A service answers, as on the mockup; the last ones below show the local model.
        var cloud = Glossa.Core.Llm.CloudServices.OpenRouter;
        settings.CustomEndpoints.Add(new CustomEndpoint { Name = cloud.Name, BaseUrl = cloud.BaseUrl, Model = cloud.Models[0].Id });
        settings.DictionaryEngine = settings.TranslatorEngine = cloud.Name;
        foreach (var themeName in new[] { "dark", "light", "disco" })
        {
            theme.Apply(themeName);
            var window = Open(full);
            Save(window, themeName);
            Click(window, 2);
            Save(window, themeName + "-clicked"); // the third of the row on view, marked
            Click(window, 5); // one without a frame: its place stays
            Save(window, themeName + "-clicked-no-frame");
            Click(window, 0);
            Save(window, themeName + "-maximized", 2048, 1104); // over the taskbar
            Save(window, themeName + "-1600", 1600, 1000);
            Save(window, themeName + "-1100", 1100, 700);
            Save(window, themeName + "-1100-all", 1100, 1900);
            window.Close();
        }

        theme.Apply("dark");
        var sizes = Open(full, "estelle");
        Save(sizes, "dark-1440", 1440, 800);
        Save(sizes, "dark-3440", 2752, 1152); // 3440x1440 at 125%
        Save(sizes, "dark-1100-estelle", 1100, 1900);
        settings.HomeStats = false;
        sizes.HomePage.Refresh();
        Save(sizes, "dark-no-stats");
        settings.HomeStats = true;
        sizes.Close();

        settings.CustomEndpoints.Clear();
        settings.DictionaryEngine = settings.TranslatorEngine = "local";
        // The local model downloaded, not loaded: any file stands in for the model and the engine.
        var (model, server) = (settings.LocalAi.Gemma26bModel, settings.LocalAi.LlamaServerPath);
        settings.LocalAi.Gemma26bModel = settings.LocalAi.LlamaServerPath = Path.Combine(data, "home.db");
        var local = Open(full);
        Save(local, "dark-local");
        local.Close();
        (settings.LocalAi.Gemma26bModel, settings.LocalAi.LlamaServerPath) = (model, server);

        foreach (var (name, library) in new[] { ("no-frames", Library("home-no-frames", frames: 0)), ("empty", Library("home-empty", 0, fill: false)) })
        {
            var window = Open(library);
            Save(window, "dark-" + name);
            Save(window, $"dark-{name}-1100", 1100, 1500);
            window.Close();
        }

        settings.Purpose = "translate";
        foreach (var themeName in new[] { "dark", "light" })
        {
            theme.Apply(themeName);
            var window = Open(full);
            Save(window, themeName + "-translate");
            Click(window, 1);
            Save(window, themeName + "-translate-clicked");
            Click(window, 0);
            Save(window, themeName + "-translate-1100", 1100, 1900);
            window.Close();
        }
        settings.Purpose = "dictionary";
    }
#endif

    /// <summary>
    /// The update service for the snapshots: the real service and checker over a fake line that answers as GitHub's "latest
    /// release" does with <paramref name="latestTag"/>, or as a dead network when it is null.
    /// </summary>
    private static Glossa.Core.Updates.UpdateService StubUpdates(AppSettings settings, Glossa.Core.Logging.ILog log, string? latestTag)
    {
        var line = new HttpClient(new StubGithub(latestTag));
        return new Glossa.Core.Updates.UpdateService(() => settings, () => { }, new Glossa.Core.Updates.UpdateChecker(line, line),
            Glossa.Core.Updates.AppVersion.Current, log);
    }

    private sealed class StubGithub(string? latestTag) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (latestTag is null) throw new HttpRequestException("no network in the snapshots");
            var json = $$"""{"tag_name": "{{latestTag}}", "name": "Glossa {{latestTag}}", "html_url": "https://github.com/Victor21123/glossa/releases/tag/{{latestTag}}"}""";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    /// <summary>
    /// The sample scene (<see cref="SampleScene"/>) with two lines, saved as the sample shot. Returns its path in the data
    /// folder and where "reconsider" and "shit-stained" stand on it, measured from the same layout that drew them.
    /// </summary>
    private static (string Shot, PixelRect Reconsider, PixelRect Stained) DrawScene(string data)
    {
        string[] lines = ["I'd reconsider the offer if I were you.", "He looks at his shit-stained coat with a grim expression."];
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawDrawing(SampleScene.Draw(lines));
        var bitmap = new RenderTargetBitmap((int)SampleScene.Width, (int)SampleScene.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var rel = Path.Combine("shots", "scene.jpg");
        var jpeg = new JpegBitmapEncoder { QualityLevel = 92 };
        jpeg.Frames.Add(BitmapFrame.Create(bitmap));
        using (var fs = File.Create(Path.Combine(data, rel))) jpeg.Save(fs);

        PixelRect Box(int line, string word)
        {
            var r = SampleScene.WordBox(lines, line, word);
            return new PixelRect(r.Left, r.Top, r.Right, r.Bottom);
        }
        return (rel, Box(0, "reconsider"), Box(1, "shit-stained"));
    }

    /// <summary>A stand-in for a picture from the internet (the snapshots show no one else's work): flat shapes.</summary>
    private static byte[] SamplePicture(int seed)
    {
        const int w = 500, h = 360;
        (uint From, uint To)[] hues = [(0x3d5a80, 0xe9d8b4), (0x5b4a3c, 0xd9a679), (0x2a6f66, 0xe9c46a), (0x264653, 0xcfd8d3), (0x35503f, 0xb8c9a3), (0x1d3557, 0xa8dadc)];
        var (from, to) = hues[seed % hues.Length];
        static Color C(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(C(to)), null, new Rect(0, 0, w, h));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x60, 0xff, 0xff, 0xff)), null, new Point(120 + 45 * (seed % 6), 140), 64, 64);
            dc.DrawGeometry(new SolidColorBrush(C(from)), null,
                Geometry.Parse("M0,290 L110,210 L220,262 L350,176 L500,250 L500,360 L0,360 Z"));
        }
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        png.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Six pictures as the three sources would give them.</summary>
    private static IReadOnlyList<(Glossa.Core.Pictures.PictureCandidate, byte[])> SamplePictures() =>
        Enumerable.Range(0, 6).Select(i => (new Glossa.Core.Pictures.PictureCandidate(
            i < 2 ? "Википедия" : i < 5 ? "Wikimedia Commons" : "Openverse", $"https://example.org/{i}.jpg", null, "Jane Doe", "CC BY-SA 4.0"),
            SamplePicture(i))).ToList();

    private static IEnumerable<(Glossa.Core.Library.SavedWord Word, bool Fresh)> SampleWords(string shot, PixelRect reconsider, PixelRect stained)
    {
        var now = DateTime.UtcNow;
        Glossa.Core.Library.SavedWord W(string lang, string word, string tr, string? level, string? pos, string ctx, string ctxTr, string here,
            string game, DateTime at, string? reading = null, string? register = null, string? usageTr = null) => new()
        {
            Language = lang, Word = word, Translation = usageTr ?? tr, Level = level, PartOfSpeech = pos, Reading = reading, Register = register,
            Context = ctx, ContextOffset = ctx.IndexOf(word, StringComparison.Ordinal), ContextTranslation = ctxTr, UsageNote = here,
            WindowTitle = game, CreatedUtc = at, Definition = lang == "en" ? "To think again about a decision and possibly change it." : null,
            DefinitionTranslation = lang == "en" ? "Обдумать решение ещё раз и, возможно, изменить его." : null,
        };
        yield return (W("en", "shit-stained", "испачканный в дерьме", "B1", "прил.", "He looks at his shit-stained coat with a grim expression.",
            "Он с мрачным видом смотрит на свой заляпанный дерьмом плащ.", "отвращение, брезгливость", "Night Harbor", now.AddMinutes(-30),
            register: "vulgar") with { ShotFile = shot, WordBox = stained }, true);
        yield return (W("en", "reconsider", "передумать", "B2", "гл.", "You should reconsider your position, mortal.",
            "Тебе стоит пересмотреть свою позицию, смертный.", "Мелиноя угрожает: «одумайся», вежливая форма звучит как предупреждение",
            "Hades II", now.AddDays(-2)), true);
        yield return (W("en", "reconsider", "передумать", "B2", "гл.", "I'd reconsider the offer if I were you.",
            "На твоём месте я бы пересмотрел предложение.", "совет с оттенком угрозы: \"подумай ещё раз\"", "Night Harbor", now.AddMinutes(-10),
            usageTr: "пересмотреть") with { ShotFile = shot, WordBox = reconsider }, true);
        yield return (W("ja", "合体する", "сливаться, объединяться", "N4", "гл. suru", "スライムたちが どんどん 合体していく！",
            "Слаймы всё больше и больше сливаются воедино!", "слаймы сливаются в одного большого", "Dragon Quest XI S", now.AddMinutes(-20),
            reading: "がったいする") with { Word = "合体" }, true);
        yield return (W("ja", "俺様", "я (высокомерно)", "N1", "мест.", "俺様に逆らうとは、いい度胸だ。", "Перечить мне — смелости хватает.",
            "надменное «я»: персонаж подчёркивает своё превосходство", "Persona 5 Royal", now.AddHours(-3), reading: "おれさま"), true);
        yield return (W("zh", "房东", "арендодатель", "HSK 3", "сущ.", "房东今天又来催房租了。", "Хозяин квартиры сегодня опять пришёл требовать плату.",
            "хозяин съёмной квартиры", "Love Is All Around", now.AddDays(-1), reading: "fángdōng"), true);
        yield return (W("en", "tsundere", "цундэрэ", null, "сущ.", "She's such a tsundere, it's adorable.", "Она такая цундэрэ, это мило.",
            "характер «колючая снаружи, нежная внутри»", "HuniePop 2", now.AddDays(-1).AddHours(-2), register: "slang"), true);
    }

    private static (BitmapSource Picture, PixelRect Word, Glossa.Core.Text.FrameWords Words)? _walk;
    private static (BitmapSource Picture, PixelRect Word, Glossa.Core.Text.FrameWords Words, OcrPage Page)? _verticalWalk;

    /// <summary>A few words of ja_vert_vn.png as a lookup's dictionary matcher would cut them (the rest goes by character).</summary>
    private sealed class VerticalSampleMatcher : Glossa.Core.Text.ITermMatcher
    {
        private static readonly string[] Terms = ["今日", "天気", "散歩", "行き", "喜ん"];

        public (int Start, int Length) Match(string text, int index)
        {
            foreach (var term in Terms)
                for (var start = Math.Max(0, index - term.Length + 1); start <= index && start + term.Length <= text.Length; start++)
                    if (string.CompareOrdinal(text, start, term, 0, term.Length) == 0) return (start, term.Length);
            return (index, 1);
        }
    }

    /// <summary>Saved words of the vertical frame: one plain, one pinned.</summary>
    private static IEnumerable<Glossa.Core.Library.SavedWord> VerticalKnownWords() =>
    [
        new() { Language = "ja", Word = "天気", Translation = "погода" },
        new() { Language = "ja", Word = "散歩", Translation = "прогулка", Pinned = true },
    ];

    /// <summary>
    /// Recognizes ja_vert_vn.png with the real models and steps over its words as the D-pad would (Down along a column, Left to
    /// the next one); the steps go to still.txt beside the pictures. Null without the models or the frame.
    /// </summary>
    private static (BitmapSource Picture, PixelRect Word, Glossa.Core.Text.FrameWords Words, OcrPage Page)? VerticalStill(string folder)
    {
        if (_verticalWalk is not null) return _verticalWalk;
        const string models = @"D:\GlossaData\models\ocr", frame = @"D:\GlossaData\test\tategaki\ja_vert_vn.png";
        if (!OcrEngine.ModelsPresent(models) || !File.Exists(frame)) return null;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.UriSource = new Uri(frame);
        picture.EndInit();
        var bgra = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var pixels = new byte[stride * h];
        bgra.CopyPixels(pixels, stride, 0);
        using var ocr = new OcrEngine(models);
        var page = ocr.RecognizeAsync(pixels, w, h, stride, new PixelRect(0, 0, w, h), OcrModelFamily.CjkLatin, CancellationToken.None)
            .GetAwaiter().GetResult();
        var words = Glossa.Core.Text.FrameWords.Build(page, new VerticalSampleMatcher());
        if (words.Current is null) return null;
        var steps = new List<string> { $"start: {words.Current.Text} (line {words.LineIndex})" };
        foreach (var button in new[] { Glossa.Core.Input.PadButtons.DPadDown, Glossa.Core.Input.PadButtons.DPadDown, Glossa.Core.Input.PadButtons.DPadLeft,
                     Glossa.Core.Input.PadButtons.DPadDown, Glossa.Core.Input.PadButtons.DPadLeft })
            steps.Add($"{button}: " + (words.Move(button) ? $"{words.Current.Text} (line {words.LineIndex}, box {words.Current.Box})" : "no move"));
        File.AppendAllText(Path.Combine(folder, "still.txt"),
            Environment.NewLine + $"vertical ja_vert_vn.png: {page.Lines.Count} lines ({page.Lines.Count(l => l.Vertical)} columns) in {page.Elapsed.TotalMilliseconds:F0} ms; "
            + string.Join("; ", steps) + Environment.NewLine);
        return _verticalWalk = (picture, words.Current.Box, words, page);
    }

    /// <summary>
    /// Recognizes the scene with the real OCR models and steps over its words as the D-pad would; the words visited go to
    /// still.txt beside the pictures. Null without the models.
    /// </summary>
    private static (BitmapSource Picture, PixelRect Word, Glossa.Core.Text.FrameWords Words)? StillWords(string jpeg, string folder)
    {
        if (_walk is not null) return _walk;
        const string models = @"D:\GlossaData\models\ocr";
        if (!OcrEngine.ModelsPresent(models)) return null;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.UriSource = new Uri(jpeg);
        picture.EndInit();
        var bgra = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var pixels = new byte[stride * h];
        bgra.CopyPixels(pixels, stride, 0);
        using var ocr = new OcrEngine(models);
        var page = ocr.RecognizeAsync(pixels, w, h, stride, new PixelRect(0, 0, w, h), OcrModelFamily.CjkLatin, CancellationToken.None)
            .GetAwaiter().GetResult();
        var words = Glossa.Core.Text.FrameWords.Build(page, null);
        if (words.Current is null) return null;
        var visited = new List<string> { words.Current.Text };
        for (var i = 0; i < 2 && words.Move(Glossa.Core.Input.PadButtons.DPadRight); i++) visited.Add(words.Current.Text);
        File.WriteAllText(Path.Combine(folder, "still.txt"),
            $"{page.Lines.Count} lines in {page.Elapsed.TotalMilliseconds:F0} ms; words visited: {string.Join(" → ", visited)}; box {words.Current.Box}");
        return _walk = (picture, words.Current.Box, words);
    }

    /// <summary>Sample profiles for Игры и профили: the games of the sample words, one of them behind an anti-cheat.</summary>
    private static IEnumerable<Glossa.Core.Games.GameProfile> SampleGames()
    {
        var now = DateTime.UtcNow;
        yield return new() { Name = "Persona 5 Royal", FirstTitle = "P5R", Programs = [@"E:\SteamLibrary\steamapps\common\P5R\P5R.exe"],
            Language = "ja", WindowMode = "borderless", CreatedUtc = now.AddDays(-17) };
        yield return new() { Name = "Disco Elysium", FirstTitle = "Disco Elysium", Programs = [@"D:\Games\Disco Elysium\disco.exe"],
            DuringLookup = "frame", WindowMode = "windowed", CreatedUtc = now.AddDays(-9) };
        yield return new() { Name = "Dragon Quest XI S", FirstTitle = "DRAGON QUEST XI S", Programs = [@"D:\Games\DQXIS\DQXIS.exe"],
            Ai = "lowvram", WindowMode = "exclusive", CreatedUtc = now.AddDays(-5) };
        yield return new() { Name = "HuniePop 2", FirstTitle = "HuniePop 2 - Double Date", Programs = [@"D:\Games\HuniePop 2\HuniePop 2.exe"],
            CreatedUtc = now.AddDays(-4) };
        yield return new() { Name = "Hades II", FirstTitle = "Hades II", Programs = [@"D:\Games\Hades II\Ship\Hades2.exe"], CreatedUtc = now.AddDays(-3) };
        yield return new() { Name = "Genshin Impact", FirstTitle = "Genshin Impact", Programs = [@"D:\Games\Genshin Impact\GenshinImpact.exe"],
            AntiCheat = "HoYoProtect", DuringLookup = "pause", CreatedUtc = now.AddDays(-1) };
    }

    /// <summary>
    /// A selection paints only in a window that has a screen: a window of its own, shown far off screen and not activated
    /// (no focus taken), so the other snapshots keep their layout. The translation selected, then the replica, then a
    /// switch to another word (the selection must be gone).
    /// </summary>
    private static void RenderSelection(AppServices services, ThemeManager theme, string themeName, string folder)
    {
        var picking = new MainWindow(services);
        try
        {
            picking.ShowTab(MainTab.Words);
            var vm = (ViewModels.LibraryViewModel)picking.WordsPage.DataContext;
            vm.Selected = vm.Items.First(i => i.Headword == "reconsider");
            picking.WindowStartupLocation = WindowStartupLocation.Manual;
            picking.Left = picking.Top = -32000;
            picking.ShowActivated = false;
            picking.Show();
            picking.Width = 2048 / VisualTreeHelper.GetDpi(picking).DpiScaleX;
            picking.Height = 1152 / VisualTreeHelper.GetDpi(picking).DpiScaleY;
            picking.PreviewSelection(replica: false);
            var held = picking.SelectionPreviewText();
            SaveWindow(picking, Path.Combine(folder, $"main-{themeName}-select.png"));
            picking.PreviewSelection(replica: true);
            held += " / " + picking.SelectionPreviewText();
            SaveWindow(picking, Path.Combine(folder, $"main-{themeName}-select-replica.png"));
            vm.Selected = vm.Items.First(i => i.Headword == "tsundere");
            vm.Selected = vm.Items.First(i => i.Headword == "reconsider");
            File.WriteAllText(Path.Combine(folder, $"main-{themeName}-select.txt"),
                $"selected: {held}\nafter switching words: {picking.SelectionPreviewText()}\n");
        }
        finally
        {
            picking.Close();
        }
    }

    /// <summary>
    /// <c>Glossa.exe --render-wizard &lt;folder&gt;</c> (debug build): the first-run wizard, every step, as a fresh install
    /// sees it - a data folder of its own, nothing installed, nothing downloaded (the download lines are made up), the
    /// card fixed so the pictures are the same on any PC: 16 GB, then 8 GB with the 26B chosen anyway, then none.
    /// </summary>
    public static void RenderWizard(string folder, ThemeManager theme)
    {
        Directory.CreateDirectory(folder);
        var data = Path.Combine(folder, "data");
        if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
        Environment.SetEnvironmentVariable("GLOSSA_DATA", data); // before anything reads DataPaths
        var log = new Glossa.Core.Logging.FileLogger(Path.Combine(data, "logs"));
        var http = new HttpClient();
        var settings = new AppSettings { SetupDone = false };
        var library = new Glossa.Core.Library.LibraryStore(DataPaths.Library);
        var dictionaries = new Glossa.Core.Dictionaries.DictionaryService(DataPaths.Packs);
        var host = new Ai.LlamaServerHost(log, http, () => -1, () => -1);
        var services = new AppServices(() => settings, _ => { }, library, new Ai.KeyStore(Path.Combine(data, "keys.json")),
            new Speech.SpeechService(Path.Combine(data, "audio"), () => settings.Speech),
            new Ai.AiRouter(() => settings, host, http, http, _ => null, log), dictionaries, () => null, () => { }, http, http, http, theme, log);
        var runtime = Glossa.Core.Llm.RuntimeCatalog.For("cuda")!;
        var big = Glossa.Core.Llm.ModelCatalog.For("gemma26b")!;
        (string?, long) card16 = ("NVIDIA GeForce RTX 5060 Ti", 16311), card8 = ("NVIDIA GeForce RTX 3070", 8192), none = (null, -1);
        IReadOnlyList<(string, bool, string?)> lines =
        [
            ("JMdict: 40%, ещё 2 в очереди", false, null),
            ("Движок llama.cpp: готово", false, null),
            (string.Format(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"), "Gemma 4 26B: 2,1 из {0:0.0} ГБ", big.TotalSize / 1e9), false, null),
            (Setup.DownloadStatus.Failed("Глаза", "Не удалось скачать: сеть недоступна"), true, "Не удалось скачать: сеть недоступна"),
        ];
        const int w = 1200, h = 820;

        foreach (var themeName in new[] { "dark", "light" })
        {
            theme.Apply(themeName);
            var wizard = new Setup.SetupWizard(services, card16, runtime);
            wizard.Preview(0, []);
            SaveWindow(wizard, Path.Combine(folder, $"wizard-1-empty-{themeName}.png"), w, h);
            wizard.Preview(0, ["en", "ja"]);
            SaveWindow(wizard, Path.Combine(folder, $"wizard-1-languages-{themeName}.png"), w, h);
            wizard.Preview(1, ["en", "ja"], lines);
            SaveWindow(wizard, Path.Combine(folder, $"wizard-2-model-16gb-{themeName}.png"), w, h);
            wizard.Preview(2, ["en", "ja"], lines);
            SaveWindow(wizard, Path.Combine(folder, $"wizard-3-key-{themeName}.png"), w, h);
            wizard.PreviewRecording("LeftCtrl", "G");
            SaveWindow(wizard, Path.Combine(folder, $"wizard-3-key-recording-{themeName}.png"), w, h);
            wizard.Preview(3, ["en", "ja", "zh"], lines);
            SaveWindow(wizard, Path.Combine(folder, $"wizard-4-trial-{themeName}.png"), w, h);
            wizard.Preview(3, ["en"], lines);
            SaveWindow(wizard, Path.Combine(folder, $"wizard-4-trial-en-{themeName}.png"), w, h);
            wizard.Close();
        }

        foreach (var themeName in new[] { "dark", "light" })
        {
            theme.Apply(themeName);
            var small = new Setup.SetupWizard(services, card8, runtime);
            small.Preview(1, ["zh"]);
            SaveWindow(small, Path.Combine(folder, $"wizard-2-model-8gb-{themeName}.png"), w, h);
            small.PreviewModel("gemma26b"); // more than the card holds: the warning
            SaveWindow(small, Path.Combine(folder, $"wizard-2-model-8gb-26b-{themeName}.png"), w, h);
            small.PreviewModel("light"); // the eyes offered
            SaveWindow(small, Path.Combine(folder, $"wizard-2-model-8gb-lightmodel-{themeName}.png"), w, h);
            small.Close();
            var bare = new Setup.SetupWizard(services, none, runtime);
            bare.Preview(1, ["ja"]);
            SaveWindow(bare, Path.Combine(folder, $"wizard-2-model-nogpu-{themeName}.png"), w, h);
            bare.Close();
        }
    }

    /// <summary>
    /// <c>Glossa.exe --render-companions &lt;folder&gt;</c>: every companion of the build in every mood, dark and light,
    /// at 125% as on the user's monitor (2560x1440). A sprite pixel must be whole device pixels: looked at closely here.
    /// </summary>
    public static void RenderCompanions(string folder, ThemeManager theme)
    {
        Directory.CreateDirectory(folder);
        var catalog = AppServices.ShippedCompanions(new Glossa.Core.Logging.FileLogger(Path.Combine(folder, "logs")));
        if (catalog.All.Count == 0)
            return; // nothing beside this build to draw (the log says why)
        var moods = Enum.GetValues<Glossa.Core.Companions.Mood>();
        const double dpi = 1.25;
        const double cellW = 230, cellH = 250;
        foreach (var themeName in new[] { "dark", "light" })
        {
            theme.Apply(themeName);
            var grid = new Wc.Grid();
            grid.SetResourceReference(Wc.Panel.BackgroundProperty, "Surface");
            foreach (var _ in moods) grid.ColumnDefinitions.Add(new Wc.ColumnDefinition { Width = new GridLength(cellW) });
            for (var i = 0; i < catalog.All.Count; i++)
            {
                var c = catalog.All[i];
                grid.RowDefinitions.Add(new Wc.RowDefinition { Height = new GridLength(cellH) });
                for (var j = 0; j < moods.Length; j++)
                {
                    var sprite = new CompanionSprite { Animate = false, Dpi = dpi, MaxScale = 1, Margin = new Thickness(4, 22, 4, 4) };
                    sprite.Show(c, moods[j], catalog.TallestHeight);
                    var label = new Wc.TextBlock
                    {
                        Text = $"{c.Name}: {Glossa.Core.Companions.CompanionLabels.Mood(new(moods[j], Glossa.Core.Companions.MoodReason.None), c.Gender)}",
                        FontSize = 10.5,
                        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 4, 6, 0),
                    };
                    label.SetResourceReference(Wc.TextBlock.ForegroundProperty, "Muted");
                    var cell = new Wc.Grid();
                    cell.Children.Add(sprite);
                    cell.Children.Add(label);
                    Wc.Grid.SetRow(cell, i);
                    Wc.Grid.SetColumn(cell, j);
                    grid.Children.Add(cell);
                }
            }
            var size = new Size(cellW * moods.Length, cellH * catalog.All.Count);
            grid.Measure(size);
            grid.Arrange(new Rect(size));
            grid.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi), (int)Math.Ceiling(size.Height * dpi),
                96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
            bitmap.Render(grid);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(folder, $"companions-{themeName}.png"));
            png.Save(stream);
        }
    }

    internal static void SaveWindow(Window window, string file, int width = 2048, int height = 1152, double scale = 1)
    {
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var backdrop = new DrawingVisual();
        using (var dc = backdrop.RenderOpen())
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
        bitmap.Render(backdrop);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        png.Save(stream);
    }

    private static void Save(Window popup, string file)
    {
        var root = (FrameworkElement)popup.Content;
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        root.UpdateLayout();

        const double scale = 1.25; // the user's 2560×1440 monitor at 125%
        var size = new Size(root.ActualWidth + root.Margin.Left + root.Margin.Right, root.ActualHeight + root.Margin.Top + root.Margin.Bottom);
        var backdrop = new DrawingVisual();
        using (var dc = backdrop.RenderOpen())
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x44, 0x3C)), null, new Rect(size));
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(backdrop);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        png.Save(stream);
    }

    private static readonly (string Name, Action<LookupViewModel> Fill)[] Samples =
    [
        ("en", vm =>
        {
            vm.Language = "en";
            vm.Headword = "shit-stained";
            vm.Level = "B1";
            vm.PartOfSpeech = "прил.";
            vm.Translation = "испачканный в дерьме";
            vm.UsageNote = "отвращение, брезгливость";
            vm.Definition = "Covered or soiled with excrement.";
            vm.DefinitionTranslation = "Покрытый или испачканный экскрементами.";
            vm.Context = "He looks at his shit-stained Lickra(TM) with a grim expression.";
            vm.ContextOffset = 16;
            vm.WordLength = 12;
            vm.ContextTranslation = "Он с мрачным видом смотрит на свою заляпанную дерьмом Ликру(TM).";
            vm.Synonyms = "soiled, filthy, feculent";
            vm.SetDictionaryMark(false);
            vm.IsSaved = true;
            vm.Timing = "ИИ 2,1 с, gemma26b";
        }),
        ("ja", vm =>
        {
            vm.Language = "ja";
            vm.Headword = "合体する";
            vm.Reading = "がったいする";
            vm.Level = "N4";
            vm.PartOfSpeech = "гл. suru";
            vm.Translation = "сливаться, объединяться";
            vm.UsageNote = "слаймы сливаются в одного большого";
            vm.Context = "スライムたちが どんどん 合体していく！";
            vm.ContextOffset = 13;
            vm.WordLength = 2;
            vm.ContextTranslation = "Слаймы всё больше и больше сливаются воедино!";
            vm.Components = [new CardComponent("合", "ごう", "соединять"), new CardComponent("体", "たい", "тело")];
            vm.Dictionaries =
            [
                new DictSectionItem("Warodai", [new DictEntryItem("合体", "がったい", "слияние, объединение; ～する сливаться")]),
            ];
            vm.SetDictionaryMark(true);
            vm.Timing = "ИИ 2,4 с, gemma26b";
        }),
        // Recognition: the doubt stands (no second look); the model read it again differently; the word being corrected.
        ("unsure", vm =>
        {
            Watching(vm, "Wching");
            vm.SetRecognition(unsure: true, readFrom: null);
        }),
        ("reread", vm =>
        {
            Watching(vm, "watching");
            vm.SetRecognition(unsure: false, readFrom: "Wching");
        }),
        ("correcting", vm =>
        {
            Watching(vm, "Wching");
            vm.SetRecognition(unsure: true, readFrom: null);
            vm.Correction = "Wching";
            vm.CorrectionChoices = ["Watching", "Whing", "Waking", "Washing"];
            vm.IsCorrecting = true;
        }),
    ];

    private static void Watching(LookupViewModel vm, string headword)
    {
        vm.Language = "en";
        vm.Headword = headword;
        vm.Level = "A1";
        vm.PartOfSpeech = "гл.";
        vm.Translation = "следить, смотреть";
        vm.UsageNote = "угроза: я за тобой слежу";
        vm.Context = $"Remember, I'm {headword} you. Always.";
        vm.ContextOffset = 14;
        vm.WordLength = headword.Length;
        vm.ContextTranslation = "Помни, я слежу за тобой. Всегда.";
        vm.SetDictionaryMark(true);
        vm.Timing = "ИИ 2,3 с, gemma26b";
    }
}
