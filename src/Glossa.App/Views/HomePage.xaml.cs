using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Glossa.App.Ai;
using Glossa.App.Theme;
using Glossa.App.ViewModels;
using Glossa.Core.Companions;
using Glossa.Core.Games;
using Glossa.Core.Library;
using Glossa.Core.Llm;
using Glossa.Core.Lookup;
using Glossa.Core.Ocr;
using Glossa.Core.Study;
using Highlight = Glossa.Core.Text.Highlight;
using HighlightPart = Glossa.Core.Text.HighlightPart;

namespace Glossa.App.Views;

/// <summary>«Главная»: the last scene and the last translations, the AI, study, the days with Glossa and the companion's place.</summary>
public partial class HomePage : UserControl
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    // The day map's weeks: a year, or as many as leave a day its least width - half a year at the fewest.
    private const int FewestWeeks = 26, MostWeeks = 53;
    private const double LeastWeek = 12.5;

    // The right column and the words beside the big frame, in points; a page that leaves the left part less than
    // LeastMain has one column.
    private const double SideWidth = 420, WordsWidth = 500, LeastMain = 960, SceneGap = 40;

    // The companion's scale (CompanionSprite.MaxScale) where there is room for it.
    private const int FullScale = 2;

    private int _weeks = FewestWeeks;
    private (IReadOnlyList<DayActivity> Activity, ActivityStreak Series, DateOnly Today, int Goal)? _heat;
    private AppServices? _services;

    public HomePage() => InitializeComponent();

    /// <summary>«Все N слов», «Открыть словарь»: the dictionary's words.</summary>
    public event Action? OpenWords;

    /// <summary>«Все N цитат»: the dictionary's quotes.</summary>
    public event Action? OpenQuotes;

    /// <summary>The scene's word or a recent one: the dictionary opens on it (its id).</summary>
    public event Action<string>? OpenWord;

    /// <summary>The scene's line or a recent one: the quotes open on it (its id).</summary>
    public event Action<string>? OpenQuote;

    /// <summary>«Настройки ИИ», «Сменить режим»: a section of Настройки (its key).</summary>
    public event Action<string>? OpenSettings;

    /// <summary>«Начать» beside today's cards.</summary>
    public event Action? OpenStudy;

    /// <summary>Follows the mode and «Статистика на главной» through the settings model Настройки uses.</summary>
    public void Attach(AppServices services, SettingsViewModel model)
    {
        _services = services;
        DataContext = model;
        model.PropertyChanged += OnModelChanged;
        services.ActivityChanged += OnActivity;
        services.Ai.StateChanged += OnAiState;
        IsVisibleChanged += OnShown;
        Sprite.MouseLeftButtonUp += (_, e) =>
        {
            if (_shownMood is not { } mood || _shown is not { } c)
                return;
            // Clicked again and again: the companion's own "enough", whatever was clicked (the user, 2026-10-03).
            if (_pokes.Pester(DateTime.UtcNow) && c.Phrases?.ContainsKey(SpeechEvents.Enough) == true)
            {
                Speak(SpeechEvents.Enough);
                return;
            }
            // A place of its own (a flask, a bow, a sword...); not asleep - the sleep is another pose.
            if (mood != Mood.Asleep && Sprite.PixelAt(e.GetPosition(Sprite)) is { } pixel && c.ZoneAt(pixel.X, pixel.Y) is { } zone
                && c.Phrases?.ContainsKey(SpeechEvents.Poke(zone)) == true)
            {
                Speak(SpeechEvents.Poke(zone));
                return;
            }
            Speak(SpeechEvents.Click(mood));
        };
        // The secret word for the admin menu is typed on this page: the window hears the keys wherever the focus is.
        Loaded += (_, _) =>
        {
            if (_wordHooked || Window.GetWindow(this) is not { } window)
                return;
            _wordHooked = true;
            window.PreviewTextInput += OnTyped;
            window.PreviewKeyDown += OnTypedKey;
        };
        // The page's own size decides the layout, never its content's: a frame sized by the content would grow and shrink
        // with the scroll bar it brings.
        SizeChanged += (_, _) => Fit();
        Tools.SizeChanged += (_, _) => Fit();
        Film.SizeChanged += (_, _) => Fit();
        Lower.SizeChanged += (_, _) => Fit();
        CompanionInfo.SizeChanged += (_, _) => Fit();
        // The bubble follows the head when the window, the card, the line or the name in the corner changes size.
        BubbleLayer.SizeChanged += (_, _) => PlaceBubble();
        CompanionInfo.SizeChanged += (_, _) => PlaceBubble();
        // The name in Press Start 2P, sharp only at whole screen pixels of its 8-pixel grid (SizeName).
        CompanionName.FontFamily = UiFonts.Pixel;
        SizeName();
        Bubble.SizeChanged += (_, _) => PlaceBubble();
        Sprite.SizeChanged += (_, _) => PlaceBubble();
        foreach (var level in Enumerable.Range(0, 5)) Legend.Children.Add(LegendCell(level));
        Refresh();
    }

    public void Detach()
    {
        if (DataContext is SettingsViewModel model) model.PropertyChanged -= OnModelChanged;
        if (_services is { } services)
        {
            services.ActivityChanged -= OnActivity;
            services.Ai.StateChanged -= OnAiState;
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.HomeStats) or nameof(SettingsViewModel.Purpose)
            or nameof(SettingsViewModel.TranslateMode) or nameof(SettingsViewModel.DayGoal) or "") Refresh();
    }

    private int _activityPending;

    /// <summary>
    /// An action counted (any thread, often several at once - a «Весь экран»): the series follows once, and only while
    /// the page is on screen (it refreshes whenever it is shown anyway).
    /// </summary>
    private void OnActivity()
    {
        if (Interlocked.Exchange(ref _activityPending, 1) == 1) return;
        Dispatcher.BeginInvoke(() =>
        {
            Volatile.Write(ref _activityPending, 0);
            if (IsVisible) Refresh();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Everything from the dictionary and the AI as it is now (the page is shown, a word was saved).</summary>
    public void Refresh()
    {
        if (_services is not { } services) return;
        var now = DateTime.UtcNow;
        RefreshAi();

        // «Только перевод» has no study; the last translations and the figures are the same in every mode.
        var translate = services.Settings.Purpose == "translate";
        FillCall(translate);
        StudyPanel.Visibility = Shown(!translate);
        ToolLines();

        // One series for every mode (decided 2026-09-30): words looked up, study answers and lines translated all count.
        var day = LibraryStats.Day(now);
        var activity = services.Library.ActivityDays(DateOnly.MinValue);
        var goal = Math.Max(1, services.Settings.DayGoal);
        var series = ActivityStreak.Of(activity, day, goal);
        _streakDays = series.Days;
        _todayPoints = series.TodayPoints;
        RefreshCompanion(now, goal, activity);
        Lower.Visibility = Shown(services.Settings.HomeStats && activity.Count > 0);
        Streak.Text = series.Days > 0 ? $"{Days(series.Days)} подряд" : "Дни с Glossa";
        Streak.ToolTip = TodayNote(series, goal);
        TodayDone.Text = series.TodayFull ? "полный день" : $"{series.TodayPoints} из {goal}";
        Best.Text = Math.Max(series.Best, series.Days).ToString("N0", Russian);
        Freezes.Text = series.Freezes.ToString(Russian);
        FillHeat(activity, series, day, goal);

        _used.Clear();
        var words = services.Library.List();
        var quotes = services.Library.ListQuotes();
        var stats = LibraryStats.Of(words, now, GameName);
        TotalLookups.Text = stats.Lookups.ToString("N0", Russian);
        TotalLines.Text = activity.Sum(d => d.Translations).ToString("N0", Russian);
        var languages = stats.Languages.Concat(quotes.GroupBy(q => q.Language).Select(g => (Language: g.Key, Count: g.Count())))
            .GroupBy(l => l.Language).Select(g => (Name: LanguageName(g.Key), Count: g.Sum(l => l.Count)))
            .OrderByDescending(l => l.Count).ToList();
        AllWords.Content = words.Count == 1 ? "Открыть словарь" : $"Все {words.Count.ToString("N0", Russian)} {Plural(words.Count, "слово", "слова", "слов")}";
        AllWords.ToolTip = stats.AddedThisWeek > 0 ? $"+{stats.AddedThisWeek} за неделю" : "за неделю новых нет";
        AllWords.Visibility = Shown(words.Count > 0);
        AllQuotes.Content = quotes.Count == 1 ? "Открыть цитаты" : $"Все {quotes.Count.ToString("N0", Russian)} {Plural(quotes.Count, "цитата", "цитаты", "цитат")}";
        AllQuotes.Visibility = Shown(quotes.Count > 0);
        FillRecent(words, quotes, translate);
        LanguagesPanel.Visibility = Shown(languages.Count > 0);
        Bars(Languages, languages);
        foreach (var old in _frames.Keys.Where(k => !_used.Contains(k)).ToList()) _frames.Remove(old);
        Fit();
    }

    private string? GameName(string? exe, string? title) => GameProfiles.DisplayName(_services!.Settings.Games, exe, title);

    private Mood? _devMood;
    private bool _devFilling;
    private Companion? _shown;
    private Mood? _shownMood;
    private Mood? _realMood;
    private string? _lastLine;
    private int _streakDays;
    private int _todayPoints;
    private DateTime _greetedUtc = DateTime.MinValue;
    private readonly Random _rng = new();
    private System.Windows.Threading.DispatcherTimer? _bubbleTimer;

    /// <summary>
    /// The companion speaks: a line of its own for the moment (<see cref="SpeechEvents"/>) in the bubble, 4-9 s by its
    /// length, then it fades. Nothing when the character has no line for it.
    /// </summary>
    /// <param name="always">Snapshots: the page is drawn without being shown.</param>
    private void Speak(string moment, bool always = false)
    {
        if (!IsVisible && !always) return; // a line nobody sees is not said
        if (_shown is not { } c || CompanionSpeech.Say(c, moment, _rng, _lastLine, CardsToday() ?? 0, _streakDays) is not { } line)
            return;
        _lastLine = line;
        ++_bubbleLine;
        Bubble.Text = line;
        Bubble.Visibility = Visibility.Visible;
        PlaceBubble();
        Bubble.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        if (_bubbleTimer is null)
        {
            _bubbleTimer = new System.Windows.Threading.DispatcherTimer();
            _bubbleTimer.Tick += (_, _) =>
            {
                _bubbleTimer.Stop();
                var fading = _bubbleLine;
                var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400));
                // A new line during the fade keeps the bubble.
                fade.Completed += (_, _) =>
                {
                    if (fading == _bubbleLine) Bubble.Visibility = Visibility.Collapsed;
                };
                Bubble.BeginAnimation(OpacityProperty, fade);
            };
        }
        _bubbleTimer.Stop();
        _bubbleTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(2500 + line.Length * 60, 4000, 9000));
        _bubbleTimer.Start();
    }

    /// <summary>
    /// The bubble over the companion's head: the tail's tip a hair over the head, the oval centred on it as far as the
    /// column allows. The sprite keeps the room above the head (<see cref="SpeechBubble.Room"/>).
    /// </summary>
    private void PlaceBubble()
    {
        if (Bubble.Visibility != Visibility.Visible || Sprite.HeadTop is not { } head || BubbleLayer.ActualWidth <= 0)
            return;
        const double Edge = 8;
        var tip = Sprite.TranslatePoint(head, BubbleLayer);
        tip.Y -= 4;
        double from = Edge, to = BubbleLayer.ActualWidth - Edge;
        Bubble.MaxTextWidth = Math.Clamp((to - from) * 0.75, 160, 300);
        Bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Low windows bring the head up to the words on the left: the bubble stays right of them when it fits there.
        var words = CompanionInfo.TranslatePoint(new Point(CompanionInfo.ActualWidth, CompanionInfo.ActualHeight), BubbleLayer);
        if (words.Y > tip.Y - Bubble.DesiredSize.Height && to - words.X - 12 >= Bubble.MinTextWidth + 60)
            from = words.X + 12;
        // Too wide for the room: narrower lines, more of them.
        while (Bubble.DesiredSize.Width > to - from && Bubble.MaxTextWidth - 20 >= Bubble.MinTextWidth)
        {
            Bubble.MaxTextWidth -= 20;
            Bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        var size = Bubble.DesiredSize;
        var left = Math.Round(Math.Clamp(tip.X - size.Width / 2, from, Math.Max(from, to - size.Width)));
        Canvas.SetLeft(Bubble, left);
        Canvas.SetTop(Bubble, Math.Round(Math.Max(0, tip.Y - size.Height)));
        Bubble.TailX = tip.X - left;
    }

    /// <summary>Snapshots (--render-main): the companion says a line at once, no fade.</summary>
    internal void Say(string moment)
    {
        Speak(moment, always: true);
        Bubble.BeginAnimation(OpacityProperty, null);
        Bubble.Opacity = 1;
    }

    /// <summary>The page shown: a greeting or a reminder (the series in danger, the cards due), once in 10 minutes.</summary>
    private void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _shown is null || DateTime.UtcNow - _greetedUtc < TimeSpan.FromMinutes(10)) return;
        _greetedUtc = DateTime.UtcNow;
        Speak(CompanionSpeech.OnOpen(DateTime.Now, _todayPoints, _streakDays, CardsToday() ?? 0,
            _services?.Settings.Purpose == "translate", _services?.Settings.Notifications != false));
    }
    private string? _missingLogged;
    private int? _cardsLeft;
    private DateOnly _cardsDay;
    private int _bubbleLine;

    /// <summary>Today's cards left, as «Учёба» counted them; null before it did, or when its count is yesterday's.</summary>
    private int? CardsToday() => _cardsDay == LibraryStats.Day(DateTime.UtcNow) ? _cardsLeft : null;

    /// <summary>
    /// The companion: met on the first visit, with today's mood (and why) and the days together. In every mode and
    /// with the statistics off - it lives on the series of days.
    /// </summary>
    private void RefreshCompanion(DateTime now, int goal, IReadOnlyList<DayActivity> activity)
    {
        // The day's study done (the dictionary mode): no cards left and answers given today - happy before a full day.
        var day = LibraryStats.Day(now);
        var studyDone = _cardsDay == day && _cardsLeft == 0 && _services?.Settings.Purpose != "translate"
                        && activity.Where(d => d.Day == day).Sum(d => d.Answers) > 0;
        if (_services?.Companions is { } away && away.Away(now) is { } gone)
        {
            ShowAway(away, gone);
            return;
        }
        if (_services?.Companions is not { } keeper || keeper.View(now, goal, activity, studyDone) is not { } view)
        {
            if (_services?.Companions?.MissingArt() is { } missing && missing != _missingLogged)
                _services.Log.Warn($"Companion {missing}: its art is not beside the program, the card is hidden (the companion is kept)");
            _missingLogged = _services?.Companions?.MissingArt();
            CompanionPanel.Visibility = Visibility.Collapsed;
            return;
        }
        if (!AdminOn) _devMood = null; // the menu closed, the preview goes with it
        var c = view.Companion;
        var feel = _devMood is { } preview ? new MoodNow(preview, MoodReason.None) : new MoodNow(view.Mood, view.Reason);
        try
        {
            Sprite.Silhouette = false;
            Sprite.Show(c, feel.Mood, keeper.Catalog.TallestHeight);
        }
        catch (InvalidOperationException ex)
        {
            _services.Log.Warn(ex.Message);
            CompanionPanel.Visibility = Visibility.Collapsed;
            return;
        }
        CompanionPanel.Visibility = Visibility.Visible;
        // The mood changed while the page was open: the companion says so (waking up has its own line). The real mood
        // only: the owner's preview coming and going is no change.
        var changed = _shown?.Id == c.Id && _devMood is null ? CompanionSpeech.OnMoodChange(_realMood, view.Mood) : null;
        _shown = c;
        _shownMood = feel.Mood;
        _realMood = view.Mood;
        if (changed is not null) Speak(changed);
        CompanionName.Text = c.Name;
        CompanionWho.Text = c.Game; // the rarity is not shown (user, 2026-10-03): only the owner's test strip names it
        CompanionMood.Text = CompanionLabels.Mood(feel, c.Gender);
        CompanionDays.Text = CompanionLabels.Together(view.DaysTogether);
        RefreshDev(keeper, c);
    }

    /// <summary>
    /// The companion away for its week, caught forged (the user, 2026-10-03): its grey silhouette stays, its last words
    /// the minute it left, and the day it comes back - "это ещё не конец, а только начало".
    /// </summary>
    private void ShowAway(CompanionKeeper keeper, CompanionAway away)
    {
        var c = away.Companion;
        try
        {
            Sprite.Silhouette = true;
            Sprite.Show(c, Mood.Sad, keeper.Catalog.TallestHeight);
        }
        catch (InvalidOperationException ex)
        {
            _services!.Log.Warn(ex.Message);
            CompanionPanel.Visibility = Visibility.Collapsed;
            return;
        }
        CompanionPanel.Visibility = Visibility.Visible;
        _shown = c;
        _shownMood = null; // no clicks, no moods while it is away
        _realMood = null;
        if (away.JustLeft && !_saidGoodbye)
        {
            _saidGoodbye = true;
            Speak(SpeechEvents.Leave);
        }
        CompanionName.Text = c.Name;
        CompanionWho.Text = c.Game;
        CompanionMood.Text = CompanionLabels.Left(c.Gender);
        CompanionDays.Text = CompanionLabels.ComesBack(away.DaysLeft);
        RefreshDev(keeper, c);
    }

    private bool _saidGoodbye;
    private readonly CompanionPokes _pokes = new();
    private bool _wordHooked;

    /// <summary>
    /// The admin menu (the owner's strip: any companion, a test roll, a mood preview, the roll log): opened for this
    /// session by the secret word typed on this page (<see cref="OnTypedKey"/>); in a debug build also by
    /// <c>companions.dev</c> in the data folder.
    /// </summary>
    private bool AdminOn =>
        _adminOpen
#if DEBUG
        || File.Exists(Glossa.Core.Config.DataPaths.CompanionsDev)
#endif
        ;

    private bool _adminOpen;
    private readonly System.Text.StringBuilder _typed = new();
    private DateTime _typedUtc;
    private int _wrongWords;
    private DateTime _wordsLockedUtc;

    /// <summary>
    /// The letters typed on this page: kept only a few seconds, never written anywhere. A text field's typing is
    /// left alone.
    /// </summary>
    private void OnTyped(object sender, TextCompositionEventArgs e)
    {
        if (!IsVisible || Glossa.Core.Companions.CompanionSecrets.Word is null || e.OriginalSource is TextBox or PasswordBox)
            return;
        if (DateTime.UtcNow - _typedUtc > TimeSpan.FromSeconds(5))
            _typed.Clear();
        _typedUtc = DateTime.UtcNow;
        if (_typed.Length < 128)
            _typed.Append(e.Text);
    }

    /// <summary>
    /// Enter after typing on this page: the letters are checked against the secret word (a slow hash, off the UI
    /// thread). The right word opens the admin menu; a wrong one shows nothing, and five wrong in a row rest the check
    /// for a minute. The word itself is in no file, no log and no build - only its hash (glossa-cli secrets word).
    /// </summary>
    private async void OnTypedKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !IsVisible || _typed.Length == 0 || Glossa.Core.Companions.CompanionSecrets.Word is not { } word)
            return;
        if (DateTime.UtcNow - _typedUtc > TimeSpan.FromSeconds(5))
        {
            _typed.Clear(); // letters from long ago are no word, and this Enter is the button's
            return;
        }
        e.Handled = true; // the letters were for the word: Enter does not press a focused button
        var typed = _typed.ToString();
        _typed.Clear();
        if (DateTime.UtcNow < _wordsLockedUtc || _checkingWord)
            return; // one check at a time: Enter held down does not run hashes side by side
        _checkingWord = true;
        try
        {
            if (!await Task.Run(() => word.Matches(typed)))
            {
                if (++_wrongWords >= 5)
                {
                    _wrongWords = 0;
                    _wordsLockedUtc = DateTime.UtcNow.AddMinutes(1);
                }
                return;
            }
            _wrongWords = 0;
            _adminOpen = true;
            _services?.Log.Info("Companions: the admin menu is open for this session");
            Refresh();
        }
        catch (Exception ex)
        {
            _services?.Log.Error("Companions: the secret word check", ex);
        }
        finally
        {
            _checkingWord = false;
        }
    }

    private bool _checkingWord;

    /// <summary>The admin menu's strip, only while it is open (<see cref="AdminOn"/>).</summary>
    private void RefreshDev(CompanionKeeper keeper, Companion current)
    {
        var on = AdminOn;
        CompanionDev.Visibility = Shown(on);
        if (!on) return;
        _devFilling = true;
        if (DevCompanion.Items.Count == 0)
        {
            foreach (var c in keeper.Catalog.All)
                DevCompanion.Items.Add(new ComboBoxItem { Content = $"{c.Name} - {CompanionLabels.Rarity(c.Rarity, c.Gender)}", Tag = c.Id });
            DevMood.Items.Add(new ComboBoxItem { Content = "Настроение: как есть", Tag = null });
            foreach (var (m, name) in new[] { (Mood.Calm, "Спокойствие"), (Mood.Happy, "Радость"), (Mood.Sad, "Грусть"),
                         (Mood.Tired, "Усталость"), (Mood.Asleep, "Сон") })
                DevMood.Items.Add(new ComboBoxItem { Content = name, Tag = m });
            DevMood.SelectedIndex = 0;
        }
        DevCompanion.SelectedItem = DevCompanion.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current.Id);
        DevLog.Text = string.Join("\n", _services!.Library.RollLog(5).Select(r =>
            $"{r.RolledUtc.ToLocalTime():dd.MM HH:mm} {r.Reason}: {r.CompanionId}, {r.Rarity} ({r.RarityRoll.ToString("0.000", Russian)})"));
        _devFilling = false;
    }

    private void OnDevMood(object sender, SelectionChangedEventArgs e)
    {
        if (_devFilling || !AdminOn) return;
        var before = _shownMood;
        _devMood = (DevMood.SelectedItem as ComboBoxItem)?.Tag as Mood?;
        Refresh();
        // The preview speaks as a real change would, to hear the line.
        if (_devMood is { } preview && CompanionSpeech.OnMoodChange(before, preview) is { } moment) Speak(moment);
    }

    private void OnDevPick(object sender, RoutedEventArgs e)
    {
        // The strip only hides without the word; its buttons check it too (an inspector can show a hidden panel).
        if (!AdminOn || _services?.Companions is not { } keeper || (DevCompanion.SelectedItem as ComboBoxItem)?.Tag is not string id) return;
        keeper.Pick(id, DateTime.UtcNow);
        Refresh();
    }

#if DEBUG
    /// <summary>Snapshots (--render-main): the admin menu open or closed without the word.</summary>
    internal void ShowAdmin(bool open)
    {
        _adminOpen = open;
        Refresh();
    }

    /// <summary>Snapshots (--render-main): this companion, drawn for a monitor at this scale.</summary>
    internal void PreviewCompanion(string id, double scale)
    {
        Sprite.Dpi = scale;
        SizeName();
        _services?.Companions?.Pick(id, DateTime.UtcNow.AddDays(-84));
        Refresh();
    }
#endif

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        SizeName(); // another monitor: whole pixels again
        Fit(); // the companion's width and height in points change with the monitor's scale
    }

    /// <summary>The monitor's scale; snapshots set the companion's own (<see cref="CompanionSprite.Dpi"/>).</summary>
    private double Scale => Sprite.Dpi ?? VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>
    /// The pixel name's size in whole screen pixels of its grid: 24 (32 from 150%). Lines a half apart: the font has no
    /// leading.
    /// </summary>
    private void SizeName()
    {
        var pixels = Scale >= 1.5 ? 32 : 24;
        CompanionName.FontSize = pixels / Scale;
        CompanionName.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        CompanionName.LineHeight = Math.Round(pixels * 1.5) / Scale;
    }

    /// <summary>"Закрыть": the admin menu hides until the word is typed again (the user, 2026-10-03).</summary>
    private void OnDevClose(object sender, RoutedEventArgs e)
    {
        _adminOpen = false;
        _devMood = null;
        _devFilling = true;
        DevMood.SelectedIndex = 0;
        _devFilling = false;
        Refresh();
    }

    private void OnDevRoll(object sender, RoutedEventArgs e)
    {
        if (!AdminOn || _services?.Companions is not { } keeper) return;
        keeper.Roll(CompanionKeeper.Dev, DateTime.UtcNow);
        Refresh();
    }

    /// <summary>The tip on the series: how today goes, and the freezes held.</summary>
    private static string TodayNote(ActivityStreak series, int goal)
    {
        var today = series.TodayFull ? "сегодня полный день"
            : series.TodayPoints > 0 ? $"сегодня {series.TodayPoints} из {goal}"
            : series.Days > 0 ? "сегодня пока ничего - серия ждёт"
            : "поиск слова, учёба или перевод начнут серию";
        return series.Freezes > 0 ? $"{today}, заморозок: {series.Freezes}" : today;
    }

    /// <summary>The AI's state and what it runs on (also every few seconds while the window is open).</summary>
    public void RefreshAi()
    {
        if (_services is not { } services || DataContext is not SettingsViewModel model) return;
        var s = services.Settings;
        var ai = s.LocalAi;
        var loaded = services.Ai.Current?.Dictionary is not null;
        var modelComing = Setup.DownloadStatus.Of(services, ai.Profile);
        var engineComing = Setup.DownloadStatus.Of(services, Ai.ModelDownloads.Runtime);
        var api = s.CardEndpoint();
        var title = Settings.ProfileTile.Title(ai.Profile);
        var name = ai.Profile == "custom" && ai.CustomModel.Length > 0 ? System.IO.Path.GetFileName(ai.CustomModel)
            : char.ToUpper(title[0], Russian) + title[1..];
        // The local model can answer: chosen, downloaded, with its engine.
        var ready = s.DictionaryEngine == "local" && ai.Mode != "off" && (loaded || ai.HasModel(ai.Profile) && ai.HasRuntime());
        AiState.Text = api is not null ? $"Переводит {ModelName(api)}"
            : s.DictionaryEngine != "local" ? $"Переводит {s.DictionaryEngine}"
            : ai.Mode == "off" ? "Выключен - только справочники"
            : ready ? $"Переводит {name}"
            : !ai.HasModel(ai.Profile) ? $"Модель {modelComing ?? Settings.ProfileTile.Absent(ai.Profile)}"
            : $"Движок {engineComing ?? "не скачан"}";
        AiState.ToolTip = api is not null ? api.Model : ai.SingleModel(ai.Profile);
        // Nothing to ask for while it is already on its way.
        string? missing = s.DictionaryEngine != "local" || ai.Mode == "off" ? null
            : !ai.HasModel(ai.Profile) ? (modelComing is not null ? null
                : ai.Profile == "custom" ? "Выбери файл модели в \"Настройках ИИ\"." : "Скачай модель в \"Настройках ИИ\".")
            : !ai.HasRuntime() ? (engineComing is not null ? null : "Скачай движок в \"Настройках ИИ\".")
            : null;
        var downloads = Setup.DownloadStatus.Running(services);
        AiDownloadLines.Text = string.Join("\n", downloads);
        AiDownloads.Visibility = Shown(downloads.Count > 0);
        AiMissing.Content = missing ?? _aiError;
        AiMissing.Visibility = Shown(missing is not null || _aiError is not null);
        var router = services.Ai;
        AiLinkLabel.Text = api is not null || ready ? "Подключение" : "Модель";
        AiLink.Text = api is not null ? $"{api.Name}, {(api.IsLocal ? "свой сервер" : "через API")}"
            : !ready ? name
            : loaded && router.UnloadPending ? "на этом ПК, выгрузится, как только закончит поиск"
            : loaded && router.Pinned ? "на этом ПК, держится в фоне"
            : router.Loading ? "на этом ПК, загружается..."
            : loaded ? "на этом ПК, загружена и готова"
            : "на этом ПК, загрузится при поиске";
        var runtime = RuntimeCatalog.For(model.Runtime);
        AiLink.ToolTip = api is not null ? api.BaseUrl
            : (ai.Mode == "lowvram" ? "Минимум видеопамяти, " : "") + (ai.LlamaServerPath.Length > 0 ? "свой llama-server"
                : $"llama.cpp {runtime?.Release}, {(runtime?.Id == "vulkan" ? "Vulkan" : "CUDA")}{(ai.HasRuntime() ? "" : ", не скачан")}");
        AiLoad.Visibility = Shown(missing is null && s.DictionaryEngine == "local" && ai.Mode != "off");
        AiLoad.IsEnabled = !router.Loading && !router.UnloadPending;
        AiLoad.Content = router.Loading ? "Загружается..." : loaded ? "Выгрузить" : "Загрузить в фон";
        AiDot.SetResourceReference(Shape.FillProperty, loaded || api is not null ? "Good" : "Side");
        AiDot.SetResourceReference(Shape.StrokeProperty, loaded || api is not null ? "Good" : "Muted");

        var last = services.RecentLookups.FirstOrDefault();
        AiLast.Text = last is null ? "ещё не было"
            : (last.AiSeconds is { } seconds ? string.Format(Russian, "{0:0.0} с, ", seconds) : last.Ok ? "" : "не вышел, ") + When(last.At);
        AiLast.ToolTip = last?.Result;
        var (free, total) = AiRouter.Vram();
        AiVram.Text = free >= 0 ? string.Format(Russian, "свободно {0:0.0} из {1:0} ГБ", free / 1024.0, total / 1024.0) : "нет данных";
    }

    /// <summary>"GPT-6 Luna" for a model Glossa knows, else its name without the maker.</summary>
    private static string ModelName(Glossa.Core.Config.CustomEndpoint api) =>
        CloudServices.Of(api.BaseUrl)?.Models.FirstOrDefault(m => m.Id == api.Model)?.Title
        ?? (api.Model.Length == 0 ? api.Name : api.Model[(api.Model.LastIndexOf('/') + 1)..]);

    private string? _aiError;

    /// <summary>"Загрузить в фон" or, once loaded, "Выгрузить".</summary>
    private async void OnAiLoad(object sender, RoutedEventArgs e)
    {
        if (_services is not { } services || services.Ai.Loading) return;
        _aiError = null;
        var unload = services.Ai.Current?.Dictionary is not null;
        try
        {
            if (unload) services.Ai.UnloadNow(); // busy with a lookup: it leaves after it (UnloadPending)
            else await services.Ai.PreloadAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // A lookup would say the same: the model or the engine is missing, the server did not start.
            services.Log.Warn($"AI: {(unload ? "unload" : "load")} by hand failed: {ex.Message}");
            _aiError = ex is LlmException ? ex.Message
                : unload ? "Модель не выгрузилась - подробности в журнале." : "Модель не загрузилась - подробности в журнале.";
        }
        try
        {
            RefreshAi();
        }
        catch (Exception ex)
        {
            services.Log.Error("AI state", ex);
        }
    }

    private void OnAiState() => Dispatcher.BeginInvoke(RefreshAi);

    private static string TranslateModeName(string mode) => mode switch
    {
        "screen" => "Весь экран", "live" => "Живой перевод", _ => "Выделение",
    };

    /// <summary>The user's own keys and what they do; in «Только перевод» also the way back to the words.</summary>
    private void FillCall(bool translate)
    {
        var s = _services!.Settings;
        Keys.Content = Settings.KeyCaps.Build(s.Hotkey, big: false);
        ChangeMode.Visibility = Shown(translate);
        CallTitle.Text = translate ? TranslateModeName(s.TranslateMode) : "Слово под курсором";
        CallNote.Text = !translate
            ? s.AutoSaveWords ? "Наведи на слово в игре и нажми. Слово, реплика и кадр сохранятся в словаре."
                : "Наведи на слово в игре и нажми - появится карточка с переводом."
            : s.TranslateMode switch
            {
                "screen" => "Кадр остановится, и поверх каждого абзаца ляжет его перевод.",
                "live" => "Нажми в игре: каждая новая реплика получит перевод субтитром. Ещё раз - выключить.",
                _ => "Обведи место на экране - переведу только его.",
            };
        CallNote.ToolTip = translate ? (DataContext as SettingsViewModel)?.TranslateModeNote : null;
    }

    // ---- The last scene and the last translations ----

    private string? _sceneId;
    private string? _scenePath;
    private bool _sceneIsQuote;
    private (string Text, string Language)? _speak;
    private IReadOnlyList<Func<Button>> _film = [];

    /// <summary>What the user clicked in the row, on view instead of the newest until something newer comes.</summary>
    private string? _chosen;
    private string? _newest;
    private bool _framed;
    private bool _reading;
    private int _columns;

    /// <summary>
    /// The scene is the one clicked, else the newest with a frame, else the newest. The row under it holds the last ones, the
    /// scene among them and marked, and stays as it is while the user goes through it.
    /// </summary>
    private RecentScene? PickScene(IReadOnlyList<RecentScene> recent)
    {
        var newest = recent.Count > 0 ? recent[0].Id : null;
        if (newest != _newest) (_newest, _chosen) = (newest, null);
        _framed = recent.Take(FilmLength).Any(x => File.Exists(x.ShotPath));
        return recent.Take(FilmLength).FirstOrDefault(x => x.Id == _chosen)
               ?? recent.FirstOrDefault(x => File.Exists(x.ShotPath)) ?? recent.FirstOrDefault();
    }

    /// <summary>One of the last translations on the page: a word or a line.</summary>
    private sealed record RecentScene(string Id, WordEntry? Word, QuoteEntry? Line)
    {
        public string? ShotPath => Word is { } w ? w.ShotPath : Line?.ShotPath;
    }

    private const int FilmLength = 6;

    /// <summary>A click in the row: that scene comes on view here; the dictionary opens from the scene or by "Все ...".</summary>
    private void Choose(string id)
    {
        if (id == _sceneId) return;
        _chosen = id;
        var focused = Recent.Children.OfType<Button>().ToList().FindIndex(b => b.IsKeyboardFocused);
        Refresh();
        if (focused >= 0 && focused < Recent.Children.Count) Recent.Children[focused].Focus(); // the row was built anew
    }

    /// <summary>The scene and the row: words and lines together, the same whatever Alt+Q does now.</summary>
    private void FillRecent(IReadOnlyList<SavedWord> words, IReadOnlyList<Quote> quotes, bool translate)
    {
        var recent = RecentTranslation.Of(words, quotes).Select(r => r.Word is { } w
            ? new RecentScene(r.Id, new WordEntry(w, GameName), null)
            : new RecentScene(r.Id, null, new QuoteEntry(r.Quote!, GameName(r.Quote!.AppExe, r.Quote.WindowTitle)))).ToList();
        var scene = PickScene(recent);
        _sceneId = scene?.Id;
        _sceneIsQuote = scene?.Line is not null;
        foreach (var panel in new[] { WordPanel, QuotePanel, EmptyPanel })
            panel.Visibility = Shown(panel == (scene is null ? EmptyPanel : _sceneIsQuote ? QuotePanel : WordPanel));
        Film.Visibility = Shown(scene is not null);
        _film = recent.Take(FilmLength).Select(r => (Func<Button>)(() => r.Word is { } w ? WordShot(w) : QuoteShot(r.Line!))).ToList();
        FillFilm();
        if (scene?.Word is { } word) ShowWord(word);
        else if (scene?.Line is { } line) ShowLine(line);
        else
        {
            var key = Settings.KeyCaps.Display(_services!.Settings.Hotkey);
            EmptyNote.Text = !translate ? $"Наведи курсор на слово в игре и нажми {key} - слово попадёт сюда."
                : _services.Settings.Quotes.Save ? $"Нажми {key} в игре - переведённые реплики попадут сюда."
                : "Реплики не сохраняются: это выключено в настройках \"Словарь и Anki\".";
            ShowScene(null, null, "");
        }
    }

    private void ShowWord(WordEntry scene)
    {
        var fonts = UiFonts.For(scene.Word.Language);
        WordWhere.Text = Where(scene.Game, scene.Word.LastSeenUtc);
        SceneWord.Text = scene.Headword;
        SceneReading.Text = scene.Reading == scene.Headword ? null : scene.Reading;
        SceneWord.FontFamily = SceneReading.FontFamily = SceneLine.FontFamily = fonts;
        SceneReading.Visibility = Shown(!string.IsNullOrEmpty(SceneReading.Text));
        SceneMeta.Text = scene.Meta;
        var translation = scene.HereTranslation ?? scene.Translation;
        SceneTranslation.Text = translation;
        SceneTranslation.Visibility = Shown(!string.IsNullOrWhiteSpace(translation));
        Mark(SceneLine, scene.ContextText, scene.ContextOffset, scene.SurfaceLength);
        SceneLine.Visibility = Shown(!string.IsNullOrWhiteSpace(scene.ContextText));
        Underline(SceneLineTranslation, scene.ContextTranslation,
            LineMatch.Find(translation, scene.ContextTranslation) ?? LineMatch.Find(scene.Translation, scene.ContextTranslation));
        SceneLineTranslation.Visibility = Shown(!string.IsNullOrWhiteSpace(scene.ContextTranslation));
        SceneNote.Text = scene.UsageNote;
        SceneNote.Visibility = SceneNoteLabel.Visibility = Shown(!string.IsNullOrWhiteSpace(scene.UsageNote));
        SceneMeaning.Text = scene.Definition ?? scene.DefinitionTranslation;
        SceneMeaning.Visibility = SceneMeaningLabel.Visibility = Shown(!string.IsNullOrWhiteSpace(SceneMeaning.Text));
        var word = (scene.Headword, scene.Word.Language);
        if (_speak != word) SpeakNote.Visibility = Visibility.Collapsed;
        _speak = word;
        ShowScene(scene.ShotPath, scene.WordBox, scene.Word.Word);
    }

    private void ShowLine(QuoteEntry scene)
    {
        QuoteWhere.Text = Where(scene.Game, scene.Quote.SeenUtc);
        QuoteTranslation.Text = scene.Translation;
        QuoteTranslation.Visibility = Shown(!string.IsNullOrWhiteSpace(scene.Translation));
        QuoteText.Text = scene.Text;
        QuoteText.FontFamily = scene.TextFont;
        PlateText.Text = scene.Translation;
        ShowScene(scene.ShotPath, scene.Box, scene.Text);
    }

    /// <summary>
    /// The big frame. Without one its place stays while others in the row have theirs, so that the page does not jump from
    /// click to click; with no frames at all the words take the whole width.
    /// </summary>
    private void ShowScene(string? path, PixelRect? box, string text)
    {
        _scenePath = File.Exists(path) ? path : null;
        _framed = _sceneId is not null && (_framed || _scenePath is not null);
        ShotBox.Visibility = Shown(_framed);
        NoShot.Visibility = Shown(_scenePath is null);
        _reading = false;
        if (_scenePath is null) Shot.Show(null, null, false);
        else ShowFrame(Shot, _scenePath, BigFrame, box, ring: !_sceneIsQuote, text);
        PlacePlate();
    }

    /// <summary>The row of the last translations: as many as the width shows, no more pictures are read.</summary>
    private void FillFilm()
    {
        if (_columns == 0) return; // before the first layout: Fit fills it
        Recent.Children.Clear();
        Recent.Columns = _columns;
        foreach (var item in _film.Take(_columns)) Recent.Children.Add(item());
        if (_film.Count == 0) Recent.Visibility = FilmTitle.Visibility = Visibility.Collapsed;
        else Recent.Visibility = FilmTitle.Visibility = Visibility.Visible;
    }

    private Button WordShot(WordEntry w)
    {
        var font = UiFonts.For(w.Word.Language);
        var head = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        head.Inlines.Add(new Run(w.Headword) { FontSize = 16, FontWeight = FontWeights.SemiBold, FontFamily = font });
        if (!string.IsNullOrEmpty(w.Reading) && w.Reading != w.Headword)
        {
            var reading = new Run("  " + w.Reading) { FontSize = 13, FontFamily = font };
            reading.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            head.Inlines.Add(reading);
        }
        var line = Small(font);
        // The word stays in the two lines shown, however long the replica before it is.
        var (text, offset) = Highlight.Near(w.ContextText ?? "", w.ContextOffset, w.SurfaceLength, w.Word.Language is "ja" or "zh" or "ko" ? 28 : 56);
        Mark(line, text, offset, w.SurfaceLength);
        var id = w.Word.Id;
        return ShotButton(id, w.ShotPath, w.WordBox, w.Game, w.Headword,
            head, new TextBlock { Text = w.HereTranslation ?? w.Translation, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis }, line);
    }

    private Button QuoteShot(QuoteEntry q)
    {
        var line = Small(q.TextFont);
        line.Text = q.Text;
        var id = q.Quote.Id;
        return ShotButton(id, q.ShotPath, q.Box, q.Game, q.Translation ?? q.Text,
            new TextBlock
            {
                Text = q.Translation, FontWeight = FontWeights.Medium, LineHeight = 20, MaxHeight = 40, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }, line);
    }

    /// <summary>The original line under a small frame: two lines, muted.</summary>
    private static TextBlock Small(FontFamily font)
    {
        var line = new TextBlock
        {
            FontSize = 13, LineHeight = 20, MaxHeight = 40, FontFamily = font, Margin = new Thickness(0, 5, 0, 0),
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return line;
    }

    /// <summary>A small frame, closer to the word than the whole screen, and what stands under it; the game's name in place of a missing frame.</summary>
    private Button ShotButton(string id, string? path, PixelRect? box, string? game, string name, params TextBlock[] texts)
    {
        var shot = new GameShot { Zoom = 1.35, Radius = 6, Thumbnail = true };
        shot.SetResourceReference(GameShot.BlankProperty, "Well");
        var picture = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        picture.Children.Add(shot);
        if (File.Exists(path)) ShowFrame(shot, path, 480, box, ring: false);
        else
        {
            var note = new TextBlock
            {
                Text = game ?? "Кадра нет", FontSize = 13, Margin = new Thickness(14), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            picture.Children.Add(note);
        }
        if (id == _sceneId)
        {
            var mark = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), Margin = new Thickness(-4), IsHitTestVisible = false };
            mark.SetResourceReference(Border.BorderBrushProperty, "Ink");
            picture.Children.Add(mark);
        }
        var stack = new StackPanel();
        stack.Children.Add(picture);
        foreach (var text in texts.Where(t => t.Inlines.Count > 0)) stack.Children.Add(text);
        var button = new Button { Style = (Style)FindResource("ShotButton"), Margin = new Thickness(0, 0, 20, 0), Content = stack };
        System.Windows.Automation.AutomationProperties.SetName(button, id == _sceneId ? name + ", показано" : name);
        button.Click += (_, _) => Choose(id);
        return button;
    }

    // The frames on the page, read off the UI thread and kept while they are shown: a refresh does not read them again.
    private readonly Dictionary<(string Path, int Width), Task<GameFrame?>> _frames = [];
    private readonly HashSet<(string Path, int Width)> _used = [];

    /// <summary>The big frame is read as it was saved, up to a 4K screen: close to a small word fewer pixels would be a blur.</summary>
    private const int BigFrame = 3840;

    private async void ShowFrame(GameShot shot, string path, int width, PixelRect? box, bool ring, string? text = null)
    {
        var key = (path, width);
        _used.Add(key);
        if (!_frames.TryGetValue(key, out var reading))
            _frames[key] = reading = Task.Run(() => ImageFiles.Frame(path, width));
        try
        {
            // The big frame keeps the scene before until the next one is read: an empty place would flash at every click.
            if (!reading.IsCompleted && shot == Shot) _reading = true;
            else if (!reading.IsCompleted) shot.Show(null, null, false);
            var frame = await reading;
            if (shot == Shot && _scenePath != path) return; // another scene meanwhile
            if (shot == Shot) _reading = false;
            shot.Show(frame, box, ring, text);
            if (shot == Shot) PlacePlate();
        }
        catch (Exception ex)
        {
            _frames.Remove(key);
            if (shot != Shot || _scenePath == path) shot.Show(null, null, false);
            _services?.Log.Error("Home page: a frame", ex);
        }
    }

    /// <summary>Snapshots: waits for the frames being read; the next layout pass shows them.</summary>
    internal void FinishFrames() => Task.WaitAll([.. _frames.Values]);

    private void OnShotSized(object sender, SizeChangedEventArgs e) => PlacePlate();

    /// <summary>A line on view: the translation's plate under its line, over it at the bottom edge; no plate where it would hide the line.</summary>
    private void PlacePlate()
    {
        Plate.Visibility = Visibility.Collapsed;
        if (!_sceneIsQuote || _reading || string.IsNullOrWhiteSpace(PlateText.Text) || Shot.ActualWidth <= 0 || Shot.BoxPlace() is not { } line) return;
        const double Edge = 12, Gap = 6;
        double w = Shot.ActualWidth, h = Shot.ActualHeight;
        Plate.MaxWidth = Math.Min(Math.Max(line.Width + 28, 360), w - 2 * Edge);
        Plate.Visibility = Visibility.Hidden; // a collapsed element measures as nothing
        Plate.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = Plate.DesiredSize;
        var top = line.Bottom + Gap + size.Height <= h - Gap ? line.Bottom + Gap : line.Top - Gap - size.Height;
        if (top < Gap)
        {
            Plate.Visibility = Visibility.Collapsed;
            return;
        }
        Canvas.SetLeft(Plate, Math.Round(Math.Clamp(line.Left - 14, Edge, Math.Max(Edge, w - Edge - size.Width))));
        Canvas.SetTop(Plate, Math.Round(top));
        Plate.Visibility = Visibility.Visible;
    }

    /// <summary>"Hades II, сегодня в 05:41".</summary>
    private static string Where(string? game, DateTime utc) => string.IsNullOrEmpty(game) ? When(utc.ToLocalTime()) : $"{game}, {When(utc.ToLocalTime())}";

    private static string When(DateTime at) =>
        (at.Date == DateTime.Today ? "сегодня" : at.Date == DateTime.Today.AddDays(-1) ? "вчера"
            : at.ToString(at.Year == DateTime.Today.Year ? "d MMMM" : "d MMMM yyyy", Russian)) + at.ToString(" в HH:mm", Russian);

    /// <summary>The line with the word highlighted, as on the card.</summary>
    private static void Mark(TextBlock target, string? text, int offset, int length)
    {
        target.Inlines.Clear();
        foreach (var part in Highlight.Split(text, offset, length))
        {
            // Narrow no-break spaces keep the plate's edges off the letters.
            var run = new Run(part.IsWord ? $"\u202F{part.Text}\u202F" : part.Text);
            if (part.IsWord)
            {
                run.FontWeight = FontWeights.SemiBold;
                run.SetResourceReference(TextElement.BackgroundProperty, "MarkBg");
                run.SetResourceReference(TextElement.ForegroundProperty, "MarkInk");
            }
            target.Inlines.Add(run);
        }
    }

    /// <summary>The translated line with the word's translation underlined, where it is found (as on the card).</summary>
    private static void Underline(TextBlock target, string? line, (int Start, int Length)? word)
    {
        target.Inlines.Clear();
        if (string.IsNullOrEmpty(line)) return;
        foreach (var part in word is var (start, length) ? Highlight.Split(line, start, length) : [new HighlightPart(line, false)])
        {
            var run = new Run(part.Text);
            if (part.IsWord)
                run.TextDecorations =
                [
                    new TextDecoration
                    {
                        Location = TextDecorationLocation.Underline, PenOffset = 2.5, PenOffsetUnit = TextDecorationUnit.Pixel,
                        PenThicknessUnit = TextDecorationUnit.Pixel, Pen = new Pen { Thickness = 1.5 },
                    },
                ];
            target.Inlines.Add(run);
        }
        foreach (var run in target.Inlines.OfType<Run>().Where(r => r.TextDecorations is { Count: > 0 }))
            System.Windows.Data.BindingOperations.SetBinding(run.TextDecorations[0].Pen, Pen.BrushProperty,
                new System.Windows.Data.Binding(nameof(TextBlock.Foreground)) { Source = target });
    }

    private void OnOpenScene(object sender, RoutedEventArgs e)
    {
        if (_sceneId is not { } id) return;
        if (_sceneIsQuote) OpenQuote?.Invoke(id);
        else OpenWord?.Invoke(id);
    }

    private async void OnSpeak(object sender, RoutedEventArgs e)
    {
        if (_services is not { } services || _speak is not { } word) return;
        try
        {
            var said = await services.Speech.SpeakAsync(word.Text, word.Language);
            SpeakNote.Text = $"Нет голоса для языка \"{LanguageName(word.Language)}\" - Параметры -> Время и язык -> Речь.";
            SpeakNote.Visibility = Shown(!said && _speak == word);
        }
        catch (Exception ex)
        {
            services.Log.Error("Home page: speech", ex);
        }
    }

    // ---- The layout by the window ----

    private bool? _narrow;

    /// <summary>
    /// Everything that follows the page's size: one column or two, the big frame (all of the first screen but the room for
    /// the last words), the weeks on the day map, the companion's scale.
    /// </summary>
    private void Fit()
    {
        if (ActualWidth <= 0) return;
        var catalog = _services?.Companions?.Catalog;
        var sprite = (catalog?.All.Select(c => c.Width).DefaultIfEmpty(0).Max() ?? 0) * FullScale / Scale;
        var side = Math.Max(SideWidth, Math.Ceiling(sprite) + 2); // the widest companion at its full scale, and the edge
        var narrow = ActualWidth - side < LeastMain;
        Arrange(narrow);
        if (!narrow) Side.Width = side;

        var inner = ActualWidth - Main.Margin.Left - Main.Margin.Right - (narrow ? 0 : side);
        var gap = narrow ? 28 : SceneGap;
        var framed = _framed;
        // The rest of the page stays in sight when the frame gives up a little of its height for it.
        var rest = narrow ? 0 : Main.Margin.Top + Main.Margin.Bottom + Room(Film) + Room(Lower);
        var tall = Math.Clamp(ActualHeight - rest, ActualHeight * 0.44, ActualHeight * 0.56);
        var shot = framed ? Math.Floor(Math.Min(inner - gap - Math.Clamp(inner * 0.36, 340, WordsWidth), Math.Max(260, tall) * 16 / 9)) : 0;
        ShotColumn.Width = new GridLength(shot);
        ShotGap.Width = new GridLength(framed ? gap : 0);
        var beside = framed ? inner - gap - shot : inner;
        WordPanel.MaxWidth = QuotePanel.MaxWidth = framed ? double.PositiveInfinity : 760;
        WordPanel.HorizontalAlignment = QuotePanel.HorizontalAlignment = framed ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        var big = beside >= 450;
        SceneWord.FontSize = big ? 46 : 36;
        SceneTranslation.FontSize = big ? 30 : 24;
        // The first screen of a small window keeps the scene and the last words; the rest of the word is in the dictionary.
        SceneDetails.Visibility = Shown(!narrow || !framed);

        var columns = narrow ? 4 : 6;
        if (columns != _columns)
        {
            _columns = columns;
            FillFilm();
        }
        var map = narrow ? inner : inner - 230 - 260 - 2 * 48;
        var weeks = Math.Clamp((int)(map / LeastWeek), FewestWeeks, MostWeeks);
        if (weeks != _weeks)
        {
            _weeks = weeks;
            if (_heat is { } h) FillHeat(h.Activity, h.Series, h.Today, h.Goal);
        }

        // One scale for every companion, from the tallest: the full one, or half where the feet would leave the window.
        var figure = (catalog?.TallestHeight ?? 0) / Scale;
        var scale = FullScale;
        if (narrow)
        {
            SideGrid.MinHeight = CompanionPanel.MinHeight = 0;
            CompanionPanel.Width = Math.Min(inner, NarrowInfo - 60 + Math.Ceiling(sprite));
        }
        else
        {
            var info = CompanionInfo.Margin.Top + CompanionInfo.ActualHeight;
            var dev = CompanionDev.IsVisible ? CompanionDev.ActualHeight + CompanionDev.Margin.Top : 0;
            var room = ActualHeight - Tools.ActualHeight - Tools.Margin.Top - Math.Max(info - dev, SpeechBubble.Room);
            if (room < figure * FullScale) scale = 1;
            SideGrid.MinHeight = ActualHeight;
            CompanionPanel.Width = double.NaN;
            CompanionPanel.MinHeight = Math.Ceiling(Math.Max(info, SpeechBubble.Room) + figure * scale);
        }
        if (Sprite.MaxScale != scale)
        {
            Sprite.MaxScale = scale;
            Sprite.InvalidateMeasure();
            Sprite.InvalidateVisual();
        }
        PlaceBubble();
    }

    private const double NarrowInfo = 230;

    /// <summary>The height a block of the page takes with its margin; it never depends on the frame's.</summary>
    private static double Room(FrameworkElement block) =>
        block.Visibility == Visibility.Visible ? block.ActualHeight + block.Margin.Top + block.Margin.Bottom : 0;

    /// <summary>The blocks of the right column stand there, or in a narrow window under the last words, the companion at the end.</summary>
    private void Arrange(bool narrow)
    {
        if (_narrow == narrow) return;
        _narrow = narrow;
        foreach (var panel in new Panel[] { SideGrid, Main })
        {
            panel.Children.Remove(Tools);
            panel.Children.Remove(CompanionPanel);
        }
        if (narrow)
        {
            Main.Children.Insert(Main.Children.IndexOf(Film) + 1, Tools);
            Main.Children.Add(CompanionPanel);
        }
        else
        {
            SideGrid.Children.Add(Tools);
            SideGrid.Children.Add(CompanionPanel);
        }
        Side.Visibility = Shown(!narrow);
        Main.Margin = narrow ? new Thickness(32, 22, 32, 0) : new Thickness(40, 30, 44, 16);

        var star = new GridLength(1, GridUnitType.Star);
        ToolsGap.Width = new GridLength(narrow ? 44 : 0);
        ToolsSecond.Width = narrow ? star : new GridLength(0);
        Grid.SetRow(AiBlock, narrow ? 0 : 1);
        Grid.SetRowSpan(AiBlock, narrow ? 2 : 1);
        Grid.SetColumn(AiBlock, narrow ? 2 : 0);
        Grid.SetRow(StudyPanel, narrow ? 1 : 2);
        Tools.Margin = narrow ? new Thickness(0, 28, 0, 0) : new Thickness(36, 30, 40, 0);
        ToolLines();

        NumbersColumn.Width = narrow ? star : new GridLength(230);
        LanguagesGap.Width = new GridLength(narrow ? 0 : 48);
        LanguagesColumn.Width = new GridLength(narrow ? 0 : 260);
        Grid.SetColumnSpan(DaysBlock, narrow ? 5 : 1);
        Grid.SetRow(Numbers, narrow ? 1 : 0);
        Grid.SetColumn(Numbers, narrow ? 0 : 2);
        Grid.SetRow(LanguagesPanel, narrow ? 1 : 0);
        Grid.SetColumn(LanguagesPanel, narrow ? 2 : 4);
        Lower.Margin = new Thickness(0, narrow ? 28 : 26, 0, 0);
        Numbers.Margin = LanguagesPanel.Margin = new Thickness(0, narrow ? 24 : 0, 0, 0);

        CompanionInfo.Margin = narrow ? new Thickness(0, 30, 0, 0) : new Thickness(36, 22, 40, 0);
        CompanionInfo.MaxWidth = narrow ? NarrowInfo : double.PositiveInfinity;
        Sprite.Margin = new Thickness(0, narrow ? 30 : 0, 0, 0);
        Sprite.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Center;
    }

    /// <summary>The right column's blocks are parted by lines; under the words they stand apart as they are.</summary>
    private void ToolLines()
    {
        var narrow = _narrow == true;
        CallBlock.Margin = new Thickness(0, 0, 0, narrow ? 0 : 22);
        AiBlock.BorderThickness = narrow ? new Thickness(0) : new Thickness(0, 1, 0, StudyPanel.Visibility == Visibility.Visible ? 0 : 1);
        AiBlock.Padding = narrow ? new Thickness(0) : new Thickness(0, 20, 0, 22);
        StudyPanel.BorderThickness = narrow ? new Thickness(0) : new Thickness(0, 1, 0, 1);
        StudyPanel.Padding = narrow ? new Thickness(0, 24, 0, 0) : new Thickness(0, 14, 0, 14);
    }

    /// <summary>
    /// Days with Glossa - half a year to a year as the window allows - a column a week from Monday (ink, not the
    /// accent): darker for more actions, the darkest a full day; a missed day a freeze covered is outlined.
    /// </summary>
    private void FillHeat(IReadOnlyList<DayActivity> activity, ActivityStreak series, DateOnly today, int goal)
    {
        _heat = (activity, series, today, goal);
        var weeks = _weeks;
        Heat.Columns = weeks;
        Heat.Children.Clear();
        var byDay = activity.ToDictionary(d => d.Day);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var start = monday.AddDays(-7 * (weeks - 1));
        for (var row = 0; row < 7; row++)
            for (var week = 0; week < weeks; week++)
            {
                var day = start.AddDays(week * 7 + row);
                var date = day.ToString("d MMMM", Russian);
                if (day > today) Heat.Children.Add(new Border { Height = 11, Margin = new Thickness(0, 0, 4, 4) });
                else if (series.Frozen.Contains(day)) Heat.Children.Add(Frozen($"{date}: заморозка - серия не прервалась"));
                else
                {
                    var a = byDay.GetValueOrDefault(day);
                    var points = a?.Points ?? 0;
                    Heat.Children.Add(Cell(Level(points, goal), points == 0 ? $"{date}: ничего"
                        : $"{date}: {(points >= goal ? "полный день" : $"{points} из {goal}")} ({What(a!)})"));
                }
            }
        HeatNote.Text = $"больше, полный день - {goal} {Plural(goal, "действие", "действия", "действий")}";
    }

    /// <summary>Paler below a full day: a third, two thirds, nearly there; full days are the darkest.</summary>
    private static int Level(int points, int goal) =>
        points <= 0 ? 0 : points >= goal ? 4 : points * 3 < goal ? 1 : points * 3 < goal * 2 ? 2 : 3;

    /// <summary>"8 переводов, 3 поиска, 1 ответ в учёбе".</summary>
    private static string What(DayActivity a)
    {
        var parts = new List<string>();
        if (a.Translations > 0) parts.Add($"{a.Translations} {Plural(a.Translations, "перевод", "перевода", "переводов")}");
        if (a.Lookups > 0) parts.Add($"{a.Lookups} {Plural(a.Lookups, "поиск", "поиска", "поисков")}");
        if (a.Answers > 0) parts.Add($"{a.Answers} {Plural(a.Answers, "ответ", "ответа", "ответов")} в учёбе");
        return string.Join(", ", parts);
    }

    private static Border Frozen(string tip)
    {
        var cell = new Border { Height = 11, Margin = new Thickness(0, 0, 4, 4), CornerRadius = new CornerRadius(2), ToolTip = tip, BorderThickness = new Thickness(1.5) };
        cell.SetResourceReference(Border.BorderBrushProperty, "Ink");
        return cell;
    }

    private static Border Cell(int level, string? tip)
    {
        var cell = new Border { Height = 11, Margin = new Thickness(0, 0, 4, 4), CornerRadius = new CornerRadius(2), ToolTip = tip };
        if (level == 0) cell.SetResourceReference(Border.BackgroundProperty, "Well");
        else
        {
            cell.SetResourceReference(Border.BackgroundProperty, "Ink");
            cell.Opacity = level switch { 1 => 0.25, 2 => 0.45, 3 => 0.7, _ => 1 };
        }
        return cell;
    }

    private static Border LegendCell(int level)
    {
        var cell = Cell(level, null);
        cell.Width = cell.Height = 12;
        cell.Margin = new Thickness(0, 0, 6, 0);
        return cell;
    }

    /// <summary>A label, a bar against the biggest, the count.</summary>
    private static void Bars(StackPanel target, IReadOnlyList<(string Name, int Count)> rows)
    {
        target.Children.Clear();
        var max = rows.Count == 0 ? 1 : rows.Max(r => r.Count);
        foreach (var (name, count) in rows)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var width in new[] { new GridLength(92), new GridLength(count, GridUnitType.Star), new GridLength(max - count, GridUnitType.Star), new GridLength(40) })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            var label = new TextBlock { Text = name, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis };
            var track = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Center };
            track.SetResourceReference(Border.BackgroundProperty, "Well");
            var bar = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Center };
            bar.SetResourceReference(Border.BackgroundProperty, "Ink");
            var number = new TextBlock { Text = count.ToString("N0", Russian), FontSize = 13.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(track, 1);
            Grid.SetColumnSpan(track, 2);
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(number, 3);
            row.Children.Add(label);
            row.Children.Add(track);
            row.Children.Add(bar);
            row.Children.Add(number);
            target.Children.Add(row);
        }
    }

    private static string LanguageName(string code) => code switch
    {
        "en" => "Английский", "ja" => "Японский", "zh" => "Китайский", "ko" => "Корейский", "ru" => "Русский", _ => code,
    };

    private static string Days(int n) => $"{n} {Plural(n, "день", "дня", "дней")}";

    private static string Plural(int n, string one, string few, string many) => (n % 10, n % 100) switch
    {
        (1, not 11) => one,
        (2 or 3 or 4, not (12 or 13 or 14)) => few,
        _ => many,
    };

    private static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void OnOpenWords(object sender, RoutedEventArgs e) => OpenWords?.Invoke();

    private void OnOpenQuotes(object sender, RoutedEventArgs e) => OpenQuotes?.Invoke();

    private void OnOpenStudy(object sender, RoutedEventArgs e) => OpenStudy?.Invoke();

    /// <summary>Today's session as «Учёба» would start it, and the days in a row with answers.</summary>
    public void ShowStudy(StudyPlan session, StudyStats stats)
    {
        var n = session.Cards.Count;
        var minutes = Math.Max(1, (int)Math.Ceiling(n * stats.SecondsPerCard / 60.0));
        var parts = new List<string>();
        if (session.Pinned.Count > 0) parts.Add($"{session.Pinned.Count} не могу запомнить");
        if (session.Due.Count > 0) parts.Add($"{session.Due.Count} по расписанию");
        if (session.New.Count > 0) parts.Add($"{session.New.Count} {Plural(session.New.Count, "новое", "новых", "новых")}");
        if (stats.Streak > 0) parts.Add($"{StudyLabels.Days(stats.Streak)} подряд с учёбой");
        StudyLine.Text = n > 0 ? $"Учёба: {n} {Plural(n, "карточка", "карточки", "карточек")}, {minutes} мин"
            : parts.Count > 0 ? "Учёба: на сегодня всё" : "Учёба: слова появятся после поиска в игре";
        StudyLine.ToolTip = parts.Count > 0 ? string.Join(", ", parts) : null;
        StudyButton.Content = n > 0 ? "Начать" : "Открыть";
        var today = LibraryStats.Day(DateTime.UtcNow);
        if (_cardsLeft != n || _cardsDay != today)
        {
            _cardsLeft = n;
            _cardsDay = today;
            if (IsVisible) Refresh(); // the companion is glad when the day's cards are done; a hidden page refreshes on show
        }
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string section }) OpenSettings?.Invoke(section);
    }
}
