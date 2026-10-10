using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Glossa.App.Ai;
using Glossa.App.Views;
using Glossa.App.Views.Settings;
using Glossa.Core.Config;
using Glossa.Core.Dictionaries;
using Glossa.Core.Input;
using Glossa.Core.Llm;

namespace Glossa.App.Setup;

/// <summary>
/// The first-run wizard (P5, decided with the user 2026-10-04): the game languages (their dictionaries), the model by the
/// video memory, the lookup key, then a trial on a drawn scene with the real key and the real card. What a step chose
/// starts downloading as the step is left and goes on in the background - the wizard never waits, and the main window
/// shows the progress after it. Closing it at any step counts as done (the app marks it); everything is in the settings.
/// </summary>
public partial class SetupWizard : Window
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly string[] StepNames = ["Языки игр", "Модель ИИ", "Клавиша поиска", "Проба"];
    private const int TrialStep = 3;

    private readonly AppServices _services;
    private readonly HotkeyCapture _capture;
    private readonly ModelAdvice _advice;
    private readonly string? _gpuName;
    private readonly long _vramMb;
    private readonly RuntimeEntry _runtime;
    private int _step;

    /// <summary>The model downloads this wizard started: a choice changed on the way back stops what it no longer wants.</summary>
    private readonly HashSet<string> _started = [];

    /// <summary>Downloads stopped by a changed choice, still winding down; and those of them wanted again meanwhile.</summary>
    private readonly HashSet<string> _cancelled = [], _restart = [];

    /// <summary>
    /// Opened again from the settings (set up before): the tiles start from the user's own choices, not the advice, and
    /// a step left as it was changes nothing.
    /// </summary>
    private readonly bool _again;

    /// <summary>The model tile chosen when the step was first shown (none for one's own GGUF model).</summary>
    private RadioButton? _modelAtStart;

    /// <summary>The languages ticked when the wizard opened (those whose dictionaries are installed).</summary>
    private List<string> _languagesAtStart = [];

    /// <summary>The dictionaries of the chosen languages, as last queued.</summary>
    private IReadOnlyList<CatalogItem> _plan = [];

    /// <summary>Design snapshots: the download lines to show (nothing is downloaded in a snapshot).</summary>
    private IReadOnlyList<(string Text, bool Warn, string? Full)>? _previewLines;

    /// <summary>The trial step came (true) or went (false): lookups then neither save the word nor count the day.</summary>
    public event Action<bool>? TrialChanged;

    /// <summary>Design snapshots: no download starts.</summary>
    internal bool DesignPreview { get; set; }

    /// <param name="gpu">The card, for snapshots; read from the PC when null.</param>
    /// <param name="runtime">The llama.cpp build, for snapshots; the one for this PC's card when null.</param>
    public SetupWizard(AppServices services, (string? Name, long VramMb)? gpu = null, RuntimeEntry? runtime = null)
    {
        _services = services;
        _again = services.Settings.SetupDone;
        InitializeComponent();
        (_gpuName, _vramMb) = gpu ?? Hardware.Gpu();
        _advice = ModelAdvice.Recommend(_vramMb);
        _runtime = runtime ?? AiRouter.RecommendedRuntime();

        _capture = new HotkeyCapture(Recorder, services);
        _capture.HeldChanged += ShowHeld;
        _capture.Taken += TakeKey;
        _capture.Ended += was =>
        {
            ChangeButton.Content = "Изменить";
            ChangeButton.IsEnabled = true;
            CancelButton.Visibility = Visibility.Collapsed;
            if (was) ShowHotkey();
        };
        _capture.FailedToStart += () => Result(ok: false, "Не удалось начать запись: нажми \"Изменить\" ещё раз.");

        FillLanguages();
        FillModels();
        ShowHotkey();
        services.ModelDownloads.Changed += OnModelDownload;
        services.DictionaryDownloads.Changed += ShowDownloads;
        Closed += (_, _) =>
        {
            _capture.Stop(); // the hotkeys come back if a recording was left open
            services.ModelDownloads.Changed -= OnModelDownload;
            services.DictionaryDownloads.Changed -= ShowDownloads;
            if (_step == TrialStep) TrialChanged?.Invoke(false);
        };
        ShowStep(0);
    }

    // ================= Steps =================

    private void ShowStep(int step)
    {
        var wasTrial = _step == TrialStep;
        _step = step;
        ScrollViewer[] panels = [StepLanguages, StepModel, StepKey, StepTrial];
        for (var i = 0; i < panels.Length; i++)
            panels[i].Visibility = i == step ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = step > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = step == TrialStep ? "Готово" : "Далее";
        SkipButton.Visibility = step < TrialStep ? Visibility.Visible : Visibility.Collapsed;
        if (step == TrialStep) ShowTrial();
        if ((step == TrialStep) != wasTrial) TrialChanged?.Invoke(step == TrialStep);
        ShowRail();
        ShowDownloads(); // also tidies the texts
    }

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (_step == TrialStep)
        {
            Close();
            return;
        }
        Leave(_step);
        ShowStep(_step + 1);
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_step == 0) return;
        if (_step == 2) _capture.Stop();
        ShowStep(_step - 1);
    }

    private void OnSkip(object sender, RoutedEventArgs e) => Close();

    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    /// <summary>What a step chose takes effect as it is left: saved, and its downloads started.</summary>
    private void Leave(int step)
    {
        switch (step)
        {
            case 0: ApplyLanguages(); break;
            case 1: ApplyModel(); break;
            case 2: _capture.Stop(); break;
        }
    }

    /// <summary>The steps on the left: done ones ticked with what they chose, the current one filled.</summary>
    private void ShowRail()
    {
        StepRail.Children.Clear();
        for (var i = 0; i < StepNames.Length; i++)
        {
            var current = i == _step;
            var done = i < _step;
            var mark = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.5),
                VerticalAlignment = VerticalAlignment.Top,
            };
            mark.SetResourceReference(Border.BorderBrushProperty, current ? "Ink" : done ? "InkSoft" : "Rule");
            if (current) mark.SetResourceReference(Border.BackgroundProperty, "Ink");
            if (done)
            {
                var tick = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M7,13 L11,16.5 L18.5,8.5"), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                };
                tick.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "InkSoft");
                mark.Child = tick;
            }
            else
            {
                var number = new TextBlock
                {
                    Text = (i + 1).ToString(CultureInfo.InvariantCulture), FontSize = 13, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                number.SetResourceReference(TextBlock.ForegroundProperty, current ? "Page" : "Muted");
                mark.Child = number;
            }
            var text = new StackPanel { Margin = new Thickness(14, 4, 0, 0) };
            var name = new TextBlock { Text = StepNames[i], FontSize = 14.5, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal };
            name.SetResourceReference(TextBlock.ForegroundProperty, current ? "Ink" : done ? "InkSoft" : "Muted");
            text.Children.Add(name);
            if (done && Summary(i) is { } summary)
            {
                var line = new TextBlock { Text = summary, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
                line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                text.Children.Add(line);
            }
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 22) };
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
            row.Children.Add(text);
            StepRail.Children.Add(row);
        }
    }

    /// <summary>What a done step chose, under its name.</summary>
    private string? Summary(int step) => step switch
    {
        0 => Languages.Count == 0 ? "без словарей" : string.Join(", ", Languages.Select(LanguageName)),
        1 => ChosenProfile is { } p ? ProfileTile.Title(p) + (EyesWanted ? ", глаза" : "")
            : CheckedModel is null ? ProfileTile.Title(_services.Settings.LocalAi.Profile)
            : "без модели",
        2 => KeyCaps.Display(_services.Settings.Hotkey) + _services.Settings.MouseButton switch
        {
            "x1" => ", кнопка мыши 4",
            "x2" => ", кнопка мыши 5",
            _ => "",
        },
        _ => null,
    };

    // ================= 1. Languages =================

    private ToggleButton[] LanguageTiles => [LangEn, LangJa, LangZh];

    private List<string> Languages => [.. LanguageTiles.Where(t => t.IsChecked == true).Select(t => (string)t.Tag)];

    private static string LanguageName(string code) => code switch
    {
        "ja" => "японский",
        "zh" => "китайский",
        _ => "английский",
    };

    private void FillLanguages()
    {
        foreach (var (tile, note) in new[] { (LangEn, LangEnNote), (LangJa, LangJaNote), (LangZh, LangZhNote) })
        {
            var packs = SetupPlan.Dictionaries([(string)tile.Tag]).Where(i => !i.IsLevels).ToList();
            note.Text = string.Join("\n", packs.Select(i => $"{ShortTitle(i)}, {Megabytes(i.DownloadMb)}{(Installed(i) ? ", уже есть" : "")}"));
            tile.IsChecked = packs.All(Installed); // a language whose dictionaries are here is one the user plays in
        }
        _languagesAtStart = Languages;
        ShowLanguagesNote();
    }

    private void OnLanguage(object sender, RoutedEventArgs e) => ShowLanguagesNote();

    private void ShowLanguagesNote()
    {
        var missing = SetupPlan.Dictionaries(Languages).Where(i => !Installed(i)).ToList();
        LanguagesNote.Text = Languages.Count == 0
            ? "Ничего не выбрано: словари не скачаются, карточку соберёт только модель ИИ. Словари можно скачать и позже: Настройки -> Словари."
            : missing.Count == 0
                ? "Словари для этих языков уже есть."
                : $"После \"Далее\" в фоне скачаются {string.Join(", ", missing.Where(i => !i.IsLevels).Select(ShortTitle))}"
                  + (missing.Any(i => i.IsLevels) ? " и уровни слов (CEFR, JLPT, HSK)" : "")
                  + $", около {Megabytes(missing.Sum(i => i.DownloadMb))}. Ждать не нужно: каждый словарь подключится, как только скачается. "
                  + "Сленг 18+ для японского и китайского - в Настройках -> Словари.";
        Tidy();
    }

    private void ApplyLanguages()
    {
        var languages = Languages;
        var s = _services.Settings;
        // Text of Han characters alone is read as the one of the two the user plays in (opened again and left as it
        // was, the user's own setting stays).
        var changed = !_again || !languages.SequenceEqual(_languagesAtStart);
        if (changed && languages.Contains("ja") != languages.Contains("zh"))
        {
            s.PreferredCjk = languages.Contains("ja") ? "ja" : "zh";
            _services.SaveSettings(s);
        }
        _plan = SetupPlan.Dictionaries(languages);
        if (!DesignPreview) _services.DictionaryDownloads.Want(_plan);
    }

    private static string ShortTitle(CatalogItem item) => item.IsLevels ? "уровни слов" : item.Title.Split(" - ")[0];

    private static bool Installed(CatalogItem item) => DictionaryCatalog.IsInstalled(item, DataPaths.Packs, DataPaths.Levels);

    private static string Megabytes(int mb) =>
        mb >= 1024 ? string.Format(Russian, "{0:0.0} ГБ", mb / 1024.0) : string.Format(Russian, "{0} МБ", mb);

    // ================= 2. The model =================

    private RadioButton[] ModelTiles => [Model26b, Model12b, ModelLight, ModelNone];

    private RadioButton? CheckedModel => ModelTiles.FirstOrDefault(t => t.IsChecked == true);

    private string? ChosenProfile => CheckedModel?.Tag is string { Length: > 0 } p ? p : null;

    /// <summary>The eyes go with the chosen model: offered for one that does not read stylized text itself, ticked.</summary>
    private bool EyesWanted => EyesRow.Visibility == Visibility.Visible && EyesBox.IsChecked == true;

    private void Choose(string? profile) =>
        ModelTiles.First(t => (string)t.Tag == (profile ?? "")).IsChecked = true;

    private void FillModels()
    {
        GpuLine.Text = _gpuName is null || _vramMb < 0
            ? "Видеокарту определить не удалось"
            : string.Format(Russian, "Видеокарта: {0}, {1:0} ГБ видеопамяти", _gpuName, _vramMb / 1024.0);
        AdviceLine.Text = _advice.Profile is { } p
            ? $"Рекомендую {ProfileTile.Title(p)}: {_advice.Reason}."
            : Capital(_advice.Reason) + ".";
        ModelTile(Model26b, "gemma26b", "Лучшая по тесту на 62 репликах (93%), без цензуры. Сама читает узорный текст.", "около 13 ГБ");
        ModelTile(Model12b, "gemma12b", "Та же точность (94%), вдвое меньше видеопамяти, но карточка медленнее.", "около 7 ГБ");
        ModelTile(ModelLight, "light", "Для слабых ПК: переводит проще и чаще ошибается (75%), без цензуры.", "около 3 ГБ");
        ModelNone.Content = Tile("Без модели", _advice.Profile is null,
            "Карточку соберут словари: значения и чтение, без перевода под сцену. Своё API (OpenAI, DeepSeek и другие) можно подключить позже: Настройки -> ИИ и модели.",
            "ничего не скачивается, видеокарта не нужна", ok: null);
        var ai = _services.Settings.LocalAi;
        if (!_again) Choose(_advice.Profile);
        else if (ai.Mode == "off") Choose(null);
        else if (ModelCatalog.For(ai.Profile) is not null) Choose(ai.Profile);
        // One's own GGUF model has no tile: none is ticked, and the step keeps it unless a tile is picked.
        _modelAtStart = CheckedModel;
        EyesTitle.Text = string.Format(Russian, "Скачать и глаза - Qwen3-VL 4B, {0:0.0} ГБ", ModelCatalog.Eyes.TotalSize / 1e9);
        ShowModelChoice();
    }

    private void ModelTile(RadioButton tile, string profile, string note, string vram)
    {
        var entry = ModelCatalog.For(profile)!;
        tile.Content = Tile(ProfileTile.Title(profile), _advice.Profile == profile, note,
            string.Format(Russian, "{0:0.0} ГБ на диске, видеопамять {1}", entry.TotalSize / 1e9, vram),
            _services.Settings.LocalAi.HasModel(profile) ? "уже скачана" : null);
    }

    private static StackPanel Tile(string title, bool recommended, string note, string figures, string? ok)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold });
        if (recommended)
        {
            var label = new TextBlock { Text = "рекомендую", FontSize = 12, FontWeight = FontWeights.SemiBold };
            var badge = new Border { Child = label };
            badge.SetResourceReference(StyleProperty, "Badge");
            head.Children.Add(badge);
        }
        var panel = new StackPanel();
        panel.Children.Add(head);
        var text = new TextBlock { Text = note, Margin = new Thickness(0, 6, 0, 0) };
        text.SetResourceReference(StyleProperty, "TileText");
        panel.Children.Add(text);
        var numbers = new TextBlock { Text = figures, FontSize = 13, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        numbers.SetResourceReference(TextBlock.ForegroundProperty, "InkSoft");
        panel.Children.Add(numbers);
        if (ok is not null)
        {
            var done = new ContentControl { Content = ok, Margin = new Thickness(0, 8, 0, 0), FontSize = 12.5 };
            done.SetResourceReference(StyleProperty, "OkText");
            panel.Children.Add(done);
        }
        return panel;
    }

    private void OnModel(object sender, RoutedEventArgs e) => ShowModelChoice();

    private void OnEyes(object sender, RoutedEventArgs e) => ShowModelChoice();

    /// <summary>The eyes' row, the engine and the folder for the chosen model, and what speaks against it on this PC.</summary>
    private void ShowModelChoice()
    {
        var ai = _services.Settings.LocalAi;
        var profile = ChosenProfile;
        var model = profile is null ? null : ModelCatalog.For(profile);
        EyesRow.Visibility = model is not null && !model.ReadsStylized && !ai.HasEyes() ? Visibility.Visible : Visibility.Collapsed;
        if (model is null)
        {
            EngineNote.Visibility = FolderNote.Visibility = ModelWarn.Visibility = Visibility.Collapsed;
            return;
        }
        EngineNote.Visibility = FolderNote.Visibility = Visibility.Visible;
        var runtimeNeeded = !ai.HasRuntime();
        EngineNote.Text = runtimeNeeded
            ? string.Format(Russian, "Вместе с моделью скачается движок llama.cpp {0}, {1}, {2:0} МБ - он её запускает.", _runtime.Release,
                _runtime.Title, _runtime.Size / 1048576.0)
            : "Движок llama.cpp уже скачан.";
        var total = (ai.HasModel(model.Profile) ? 0 : model.TotalSize) + (EyesWanted ? ModelCatalog.Eyes.TotalSize : 0)
                    + (runtimeNeeded ? _runtime.Size : 0);
        var folder = ai.ModelsFolderResolved();
        var free = FreeBytes(folder);
        FolderNote.Text = string.Format(Russian, "Куда: {0}. Всего {1:0.0} ГБ", folder, total / 1e9)
                          + (free >= 0 ? string.Format(Russian, ", на диске свободно {0:0} ГБ.", free / 1e9) : ".");

        var warnings = new List<string>();
        if (_vramMb >= 0 && Rank(profile) > Rank(_advice.Profile))
            warnings.Add(string.Format(Russian,
                "Видеопамяти {0:0} ГБ - этой модели мало: часть уйдёт на процессор, карточка будет дольше, а игра может притормаживать.",
                _vramMb / 1024.0));
        if (free >= 0 && free < total)
            warnings.Add(string.Format(Russian,
                "На диске не хватает места: нужно {0:0.0} ГБ, свободно {1:0.0} ГБ. Папку можно сменить в Настройках -> ИИ и модели.",
                total / 1e9, free / 1e9));
        ModelWarn.Content = string.Join("\n", warnings);
        ModelWarn.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Tidy();
    }

    private static int Rank(string? profile) => profile switch
    {
        "gemma26b" => 3,
        "gemma12b" => 2,
        "light" => 1,
        _ => 0,
    };

    /// <summary>Free space on the drive of <paramref name="folder"/>; -1 when it cannot be read.</summary>
    private static long FreeBytes(string folder)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(folder)) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : -1;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return -1;
        }
    }

    /// <summary>
    /// The model, its engine and the eyes: the profile and the mode saved, the missing files started. A choice changed on
    /// the way back stops the downloads this wizard started and no longer wants (they resume from where they stopped).
    /// Opened again from the settings, the tile shown at first is the user's own model: left as it was, nothing changes.
    /// </summary>
    private void ApplyModel()
    {
        var s = _services.Settings;
        var ai = s.LocalAi;
        var profile = ChosenProfile;
        var keep = _again && CheckedModel == _modelAtStart;
        if (!keep)
        {
            if (profile is null) ai.Mode = "off";
            else
            {
                ai.Profile = profile;
                if (ai.Mode == "off") ai.Mode = "auto";
            }
            _services.SaveSettings(s);
            _services.NotifySettingsChanged();
        }
        if (DesignPreview) return;

        var downloads = _services.ModelDownloads;
        var want = new HashSet<string>();
        if (profile is not null && ai.Mode != "off")
        {
            if (!ai.HasRuntime()) want.Add(ModelDownloads.Runtime);
            if (!ai.HasModel(profile)) want.Add(profile);
            if (EyesWanted) want.Add(ModelCatalog.EyesKey);
        }
        foreach (var key in _started.Where(k => !want.Contains(k)).ToList())
        {
            _started.Remove(key);
            _restart.Remove(key);
            if (!downloads.IsRunning(key)) continue;
            downloads.Cancel(key);
            _cancelled.Add(key);
        }
        foreach (var key in want)
        {
            _started.Add(key);
            // Stopped a moment ago and wanted again: it starts anew once the stop is through (OnModelDownload).
            if (downloads.IsRunning(key))
            {
                if (_cancelled.Contains(key)) _restart.Add(key);
                continue;
            }
            Start(key);
        }
    }

    private void Start(string key)
    {
        var downloads = _services.ModelDownloads;
        var folder = _services.Settings.LocalAi.ModelsFolderResolved();
        switch (key)
        {
            case ModelDownloads.Runtime: downloads.StartRuntime(_runtime, DataPaths.Runtime); break;
            case ModelCatalog.EyesKey: downloads.Start(ModelCatalog.Eyes, folder); break;
            default: downloads.Start(ModelCatalog.For(key)!, folder); break;
        }
    }

    // ================= 3. The lookup key =================

    private void ShowHotkey() => HotkeyCaps.Content = KeyCaps.Build(_services.Settings.Hotkey, big: true);

    private void ShowHeld()
    {
        var held = _capture.Held;
        if (held.Length > 0)
        {
            HotkeyCaps.Content = KeyCaps.Build(held, big: true);
            return;
        }
        var hint = new TextBlock { Text = "Нажми клавишу или сочетание", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        HotkeyCaps.Content = hint;
    }

    private void OnChangeKey(object sender, RoutedEventArgs e)
    {
        _capture.Start();
        ChangeButton.Content = "Жду нажатия...";
        ChangeButton.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        HotkeyResult.Visibility = Visibility.Collapsed;
        ShowHeld();
    }

    private void OnCancelKey(object sender, RoutedEventArgs e) => _capture.Stop();

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e) => _capture.Mouse(e);

    /// <summary>
    /// Line breaks for every text of the wizard at once (the texts are plain: " - " as a dash, a space after a short word):
    /// <see cref="Glossa.Core.Text.Russian.NoBreaks"/> glues a dash to the word before it and a number or a one- or
    /// two-letter word to the next one, so a row never starts with a dash or ends with "в". WPF keeps no-break spaces
    /// together when it wraps a TextBlock. Run again after the texts change; it leaves a tidied text as it is.
    /// </summary>
    private void Tidy() => Tidy(this);

    private static void Tidy(DependencyObject node)
    {
        switch (node)
        {
            case TextBlock block: TidyInlines(block.Inlines); return;
            case ContentControl { Content: string text } control:
                var tidy = Glossa.Core.Text.Russian.NoBreaks(text);
                if (tidy != text) control.Content = tidy; // only a changed text is written, so a binding is never replaced
                break;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            Tidy(child);
    }

    private static void TidyInlines(InlineCollection inlines)
    {
        foreach (var inline in inlines.ToList()) // setting a run's text while enumerating the collection throws
        {
            if (inline is Run run && run.Text is { Length: > 0 } text && Glossa.Core.Text.Russian.NoBreaks(text) is var tidy && tidy != text) run.Text = tidy;
            else if (inline is Span span) TidyInlines(span.Inlines);
        }
    }

    /// <summary>The same rules as in «Вызов и клавиши»: saved and registered at once, or refused with the reason.</summary>
    private void TakeKey(KeyRecord record)
    {
        var s = _services.Settings;
        if (HotkeyRules.Apply(record, forWindow: false, s.Hotkey, s.WindowHotkey,
                spec => _services.ChangeHotkey?.Invoke(spec) ?? false,
                button =>
                {
                    s.MouseButton = button;
                    _services.SaveSettings(s);
                    _services.NotifySettingsChanged();
                }) is not { } outcome)
            return;
        ShowHotkey();
        Result(outcome.Ok, outcome.Line);
    }

    private void Result(bool ok, string text)
    {
        HotkeyResult.Style = (Style)FindResource(ok ? "OkText" : "WarnText");
        HotkeyResult.Content = text;
        HotkeyResult.Visibility = Visibility.Visible;
        Tidy();
    }

    // ================= 4. The trial =================

    /// <summary>A line of each chosen language on the scene (English when none), the words to try and the key.</summary>
    private void ShowTrial()
    {
        var trials = (Languages.Count > 0 ? Languages : ["en"]).Select(SampleScene.Trial).ToList();
        // The dialogue box and a strip of the land above it: its text as large as the page width allows (OCR reads it).
        TrialScene.Background = new DrawingBrush(SampleScene.Draw([.. trials.Select(t => t.Line)]))
        {
            Viewbox = SampleScene.TrialView, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.UniformToFill,
            AlignmentY = AlignmentY.Bottom,
        };
        var s = _services.Settings;
        TrialLead.Inlines.Clear();
        TrialLead.Inlines.Add(new Run(trials.Count == 1 ? "Наведи курсор на слово " : "Наведи курсор на одно из слов: "));
        for (var i = 0; i < trials.Count; i++)
        {
            if (i > 0) TrialLead.Inlines.Add(new Run(i == trials.Count - 1 ? " или " : ", "));
            TrialLead.Inlines.Add(new Bold(new Run(trials[i].Word)));
        }
        TrialLead.Inlines.Add(new Run(" - и нажми "));
        TrialLead.Inlines.Add(new Bold(new Run(KeyCaps.Display(s.Hotkey))));
        if (s.MouseButton is "x1" or "x2") TrialLead.Inlines.Add(new Run($" или кнопку мыши {(s.MouseButton == "x1" ? 4 : 5)}"));
        TrialLead.Inlines.Add(new Run(". Это проба: слово не попадёт в словарь и не засчитается в серию дней."));
        ShowReadiness();
    }

    /// <summary>What the card can show right now, with the downloads where they are.</summary>
    private void ShowReadiness()
    {
        var ai = _services.Settings.LocalAi;
        var modelOn = ai.Mode != "off";
        var modelReady = modelOn && ai.HasModel(ai.Profile) && ai.HasRuntime();
        var languages = Languages;
        var dictionariesReady = languages.Count > 0
            && languages.All(l => SetupPlan.Dictionaries([l]).Where(i => !i.IsLevels).Any(Installed));
        TrialNote.Text = (modelReady, dictionariesReady) switch
        {
            (true, true) => "Всё скачано: карточка будет полной. Первый поиск дольше остальных - модель загружается в видеопамять.",
            (true, false) when languages.Count == 0 => "Модель готова. Первый поиск дольше остальных - она загружается в видеопамять.",
            (true, false) => "Модель готова, словари ещё качаются: перевод будет, значений из словарей пока нет.",
            (false, true) when !modelOn => "Словари готовы: карточка соберётся из них.",
            (false, true) => "Словари готовы, модель ещё качается: пока карточка без перевода под сцену.",
            _ => "Пока ничего не скачалось - карточка будет почти пустой. Можно попробовать позже или закончить сейчас: загрузка продолжится.",
        };
    }

    // ================= Downloads =================

    private void OnModelDownload(string key)
    {
        if (!_services.ModelDownloads.IsRunning(key))
        {
            _cancelled.Remove(key);
            if (_restart.Remove(key)) Start(key);
        }
        ShowDownloads();
    }

    /// <summary>The block on the left: what is downloading and how far, what is done, what failed.</summary>
    private void ShowDownloads()
    {
        var lines = _previewLines ?? DownloadLines();
        DownloadList.Children.Clear();
        foreach (var (text, warn, full) in lines)
        {
            var line = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5), ToolTip = full };
            line.SetResourceReference(TextBlock.ForegroundProperty, warn ? "Warn" : "InkSoft");
            DownloadList.Children.Add(line);
        }
        DownloadsBlock.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_step == TrialStep) ShowReadiness();
        Tidy();
    }

    private List<(string Text, bool Warn, string? Full)> DownloadLines()
    {
        var lines = new List<(string, bool, string?)>();
        var dictionaries = _services.DictionaryDownloads;
        if (dictionaries.Current is { } current)
            lines.Add((string.Format(Russian, "{0}: {1:0%}", Capital(ShortTitle(current)), dictionaries.Progress?.Fraction ?? 0)
                       + (dictionaries.Waiting.Count > 0 ? $", ещё {dictionaries.Waiting.Count} в очереди" : ""), false, null));
        else if (_plan.Count > 0 && _plan.All(Installed))
            lines.Add(("Словари: готово", false, null));
        foreach (var item in _plan)
            if (dictionaries.ErrorOf(item.Id) is not null)
                lines.Add(($"{Capital(ShortTitle(item))}: не скачался - повтори в Настройках -> Словари", true, null));

        var models = _services.ModelDownloads;
        foreach (var key in _started)
        {
            var title = key switch
            {
                ModelDownloads.Runtime => "Движок llama.cpp",
                ModelCatalog.EyesKey => "Глаза",
                _ => ProfileTile.Title(key),
            };
            if (models.ProgressOf(key) is { } p)
                lines.Add((p.Verifying ? $"{title}: проверка файла" : $"{title}: {Size(p.Done)} из {Size(p.Total)}", false, null));
            else if (models.ErrorOf(key) is { } error)
                lines.Add((DownloadStatus.Failed(title, error), true, error));
            else if (!models.IsRunning(key))
                lines.Add(($"{title}: готово", false, null));
        }
        return lines;
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Russian) + s[1..];

    private static string Size(long bytes) => bytes >= 1_000_000_000
        ? string.Format(Russian, "{0:0.0} ГБ", bytes / 1e9)
        : string.Format(Russian, "{0:0} МБ", bytes / 1048576.0);

    // ================= Snapshots =================

    /// <summary>Design snapshots: a step with these languages chosen and these download lines, nothing downloaded.</summary>
    internal void Preview(int step, string[] languages, IReadOnlyList<(string Text, bool Warn, string? Full)>? downloads = null)
    {
        DesignPreview = true;
        _capture.DesignPreview = true;
        _previewLines = downloads;
        foreach (var tile in LanguageTiles) tile.IsChecked = languages.Contains((string)tile.Tag);
        ShowLanguagesNote();
        ShowStep(0);
        for (var i = 0; i < step; i++)
        {
            Leave(i);
            ShowStep(i + 1);
        }
    }

    /// <summary>Design snapshots: the key step while these keys are held.</summary>
    internal void PreviewRecording(params string[] held)
    {
        OnChangeKey(this, new RoutedEventArgs());
        _capture.Hold(held);
    }

    /// <summary>Design snapshots: the model step with another tile chosen.</summary>
    internal void PreviewModel(string? profile)
    {
        Choose(profile);
        ShowModelChoice();
    }
}
