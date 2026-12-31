using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Glossa.App.Ai;
using Glossa.App.ViewModels;
using Glossa.Core.Config;
using Glossa.Core.Llm;

namespace Glossa.App.Views.Settings;

public partial class AiSection : UserControl
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>What "Другой сервис" can start from: kind, address, a model, how JSON is enforced.</summary>
    private static readonly (string Name, LlmProviderKind Kind, string Url, string Model, StructuredOutputMode Mode)[] Presets =
    [
        ("Anthropic", LlmProviderKind.Anthropic, "https://api.anthropic.com", AnthropicLlmClient.SuggestedModels[0], StructuredOutputMode.JsonSchema),
        ("Gemini", LlmProviderKind.OpenAiCompatible, "https://generativelanguage.googleapis.com/v1beta/openai", "", StructuredOutputMode.JsonSchema),
        ("LM Studio", LlmProviderKind.OpenAiCompatible, "http://127.0.0.1:1234/v1", "", StructuredOutputMode.JsonSchema),
        ("Ollama", LlmProviderKind.OpenAiCompatible, "http://127.0.0.1:11434/v1", "", StructuredOutputMode.JsonSchema),
        ("Свой адрес", LlmProviderKind.OpenAiCompatible, "", "", StructuredOutputMode.JsonSchema),
    ];

    private readonly IReadOnlyList<CloudServiceEditor> _cloud;

    /// <summary>The page shows the services (true) or the local models; who really translates is in the settings.</summary>
    private bool _showsCloud;

    private readonly AppServices _services;
    private readonly SettingsViewModel _model;
    private readonly ObservableCollection<EndpointEditor> _endpoints = [];
    private readonly DispatcherTimer _status = new() { Interval = TimeSpan.FromSeconds(3) };

    public AiSection(AppServices services, SettingsViewModel model)
    {
        InitializeComponent();
        _services = services;
        _model = model;
        DataContext = model;
        _tiles = ProfileTile.For(services);
        Profiles.ItemsSource = _tiles;
        _cloud = CloudServices.All.Select(c => new CloudServiceEditor(c, services, model)).ToList();
        Services.ItemsSource = _cloud;
        foreach (var e in services.Settings.CustomEndpoints.Where(e => _cloud.All(c => c.Endpoint != e))) _endpoints.Add(new EndpointEditor(e, services, model));
        EndpointList.ItemsSource = _endpoints;
        _showsCloud = services.Settings.CardEndpoint() is not null;
        foreach (var (preset, i) in Presets.Select((p, i) => (p, i)))
        {
            var add = new Button { Content = preset.Name, Margin = new Thickness(0, 0, 8, 8), Tag = i };
            add.Click += OnAddEndpoint;
            Providers.Children.Add(add);
        }
        AddFileFields();
        ShowState();
        ShowRuntime();
        ShowEyes();
        RuntimeRow.IsExpanded = !_showsCloud && services.Settings.LocalAi.HasModel(services.Settings.LocalAi.Profile) && !services.Settings.LocalAi.HasRuntime();
        ShowPlace();
        Layout.SizeChanged += (_, e) => Arrange(e.NewSize.Width);

        _status.Tick += (_, _) =>
        {
            ShowState();
            ShowEyes();
        };
        Action<string> downloadChanged = key =>
        {
            if (key == ModelDownloads.Runtime) ShowRuntime();
            else if (key == ModelCatalog.EyesKey) ShowEyes();
            else _tiles.FirstOrDefault(t => t.Key == key)?.Refresh();
        };
        Loaded += (_, _) =>
        {
            ShowState();
            _status.Start();
            _model.PropertyChanged += OnModelChanged;
            _services.ModelDownloads.Changed += downloadChanged;
            foreach (var t in _tiles) t.Refresh();
            ShowRuntime();
            ShowEyes();
            ShowPlace();
        };
        Unloaded += (_, _) =>
        {
            _status.Stop();
            _model.PropertyChanged -= OnModelChanged;
            _services.ModelDownloads.Changed -= downloadChanged;
        };
    }

    private readonly IReadOnlyList<ProfileTile> _tiles;

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.Gemma26bModel) or nameof(SettingsViewModel.Gemma12bModel)
            or nameof(SettingsViewModel.LightModel) or nameof(SettingsViewModel.CustomModel) or nameof(SettingsViewModel.ModelsFolder))
            foreach (var t in _tiles) t.Refresh();
        if (e.PropertyName is nameof(SettingsViewModel.AiProfile)) AddFileFields();
        if (e.PropertyName is nameof(SettingsViewModel.Runtime) or nameof(SettingsViewModel.LlamaServerPath)) ShowRuntime();
        if (e.PropertyName is nameof(SettingsViewModel.EyesDevice) or nameof(SettingsViewModel.AiProfile) or nameof(SettingsViewModel.ModelsFolder))
            ShowEyes();
        if (e.PropertyName is nameof(SettingsViewModel.DictionaryEngine) or nameof(SettingsViewModel.TranslatorEngine)) ShowPlace();
        ShowSummaries();
    }

    // ---- Who translates ----

    /// <summary>The state panel goes under the settings when there is no room for it beside them.</summary>
    private void Arrange(double width)
    {
        var beside = width >= 900;
        Gap.Width = new GridLength(beside ? 56 : 0);
        SideColumn.Width = new GridLength(beside ? 340 : 0);
        Grid.SetColumn(Side, beside ? 2 : 0);
        Grid.SetRow(Side, beside ? 0 : 1);
        Side.Margin = new Thickness(0, beside ? 0 : 28, 0, 0);
    }

    /// <summary>The place, the open service and its state, as the settings have them.</summary>
    private void ShowPlace()
    {
        var used = _services.Settings.CardEndpoint();
        if (used is not null) _showsCloud = true;
        PlaceCloud.IsChecked = _showsCloud;
        PlaceLocal.IsChecked = !_showsCloud;
        CloudPanel.Visibility = _showsCloud ? Visibility.Visible : Visibility.Collapsed;
        LocalPanel.Visibility = MemoryRow.Visibility = RuntimeRow.Visibility = _showsCloud ? Visibility.Collapsed : Visibility.Visible;
        if (used is not null) Open(_cloud.FirstOrDefault(c => c.Endpoint == used));
        else if (_cloud.All(c => !c.IsOpen) && OtherHead.IsChecked != true) Open(_cloud[0]);
        else Open(_cloud.FirstOrDefault(c => c.IsOpen));
        ShowState();
        ShowSummaries();
    }

    /// <summary>Unfolds one service; null is "Другой сервис".</summary>
    private void Open(CloudServiceEditor? service)
    {
        foreach (var c in _cloud) c.IsOpen = c == service;
        var other = service is null;
        OtherHead.IsChecked = other;
        OtherBody.Visibility = other ? Visibility.Visible : Visibility.Collapsed;
        if (other) OtherBox.SetResourceReference(BackgroundProperty, "Surface");
        else OtherBox.ClearValue(BackgroundProperty);
        var ready = _endpoints.Count(e => e.Ready);
        OtherState.Text = ready == 0 ? "не подключён" : string.Join(", ", _endpoints.Where(e => e.Ready).Select(e => e.Name));
        foreach (var e in _endpoints) e.Refresh();
    }

    /// <summary>A place is a choice at once when it can translate; services without a key only show what they need.</summary>
    private void OnPlace(object sender, RoutedEventArgs e)
    {
        _showsCloud = sender == PlaceCloud;
        if (!_showsCloud) _model.UseEngine("local");
        else if (_services.Settings.CardEndpoint() is null
                 && (_cloud.FirstOrDefault(c => c.HasKey)?.Endpoint ?? _endpoints.FirstOrDefault(x => x.Ready)?.Endpoint) is { } ready)
            _model.UseEngine(ready.Name);
        _tested = false;
        ShowPlace();
    }

    private void OnService(object sender, RoutedEventArgs e)
    {
        if (Editor(sender) is not { } service) return;
        if (service.HasKey) _model.UseEngine(service.Endpoint!.Name);
        _tested = false;
        Open(service);
        ShowState();
        ShowSummaries();
    }

    private void OnOther(object sender, RoutedEventArgs e)
    {
        if (_endpoints.Count(x => x.Ready) == 1) _model.UseEngine(_endpoints.First(x => x.Ready).Name);
        _tested = false;
        Open(null);
        ShowState();
        ShowSummaries();
    }

    private void OnUseEndpoint(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not EndpointEditor editor) return;
        _model.UseEngine(editor.Name);
        _tested = false;
        ShowPlace();
    }

    private static CloudServiceEditor? Editor(object sender) => (sender as FrameworkElement)?.DataContext as CloudServiceEditor;

    private void OnServiceKeyTyped(object sender, RoutedEventArgs e)
    {
        if (Editor(sender) is { } service) service.PendingKey = ((PasswordBox)sender).Password;
    }

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (Editor(sender) is not { } service) return;
        await service.ConnectAsync();
        // A key that works is wanted for translating: that is what it was entered for.
        if (service.Warn is null && service.HasKey)
        {
            ClearKeyField(service);
            _model.UseEngine(service.Endpoint!.Name);
        }
        ShowPlace();
    }

    private void OnKeyFieldKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && Editor(sender) is { CanConnect: true }) OnConnect(sender, e);
    }

    private void OnReplaceKey(object sender, RoutedEventArgs e) => AskKey(Editor(sender), true);

    private void OnKeepKey(object sender, RoutedEventArgs e) => AskKey(Editor(sender), false);

    private void AskKey(CloudServiceEditor? service, bool replace)
    {
        if (service is null) return;
        ClearKeyField(service);
        service.AskKey(replace);
    }

    /// <summary>A PasswordBox cannot be bound, so a stored or dropped key has to be wiped from the field by hand.</summary>
    private void ClearKeyField(CloudServiceEditor service)
    {
        if (Services.ItemContainerGenerator.ContainerFromItem(service) is { } row && Find(row) is { } box) box.Password = "";

        static PasswordBox? Find(DependencyObject parent)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if ((child as PasswordBox ?? Find(child)) is { } found) return found;
            }
            return null;
        }
    }

    private void OnForgetKey(object sender, RoutedEventArgs e)
    {
        Editor(sender)?.Forget();
        ShowPlace();
    }

    private void OnKeysPage(object sender, RoutedEventArgs e)
    {
        if (Editor(sender) is { } service) Process.Start(new ProcessStartInfo(service.Service.KeysPage) { UseShellExecute = true });
    }

    private void OnOpenModels(object sender, RoutedEventArgs e) => Editor(sender)?.OpenModels();

    private async void OnAllModels(object sender, RoutedEventArgs e)
    {
        if (Editor(sender) is { } service) await service.ShowAllAsync();
    }

    private void OnModelClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is ModelChoice model) Pick(sender, model);
    }

    private void OnModelKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && sender is ListBox { SelectedItem: ModelChoice model }) Pick(sender, model);
        else if (e.Key == System.Windows.Input.Key.Escape) Editor(sender)?.CloseModels();
        else return;
        e.Handled = true;
    }

    /// <summary>Enter takes the first of the found, or the typed name when there was no list to look in; Esc leaves the model as it was.</summary>
    private void OnSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && Editor(sender) is { } service && (service.Models.FirstOrDefault() ?? service.Typed) is { } first) Pick(sender, first);
        else if (e.Key == System.Windows.Input.Key.Escape) Editor(sender)?.CloseModels();
        else return;
        e.Handled = true;
    }

    private void Pick(object sender, ModelChoice model)
    {
        Editor(sender)?.Pick(model);
        _tested = false;
        ShowState();
        ShowSummaries();
    }

    /// <summary>What each folded row is set to now.</summary>
    private void ShowSummaries()
    {
        var s = _services.Settings;
        var ai = s.LocalAi;
        LineRow.Tag = s.LineEndpoint() == s.CardEndpoint() ? "та же модель, что и карточка" : $"переводит {s.TranslatorEngine}";
        var idle = ai.IdleUnloadMinutes switch { 0 => "без дела не выгружается", 60 => "без дела выгружается через час", var m => $"без дела выгружается через {m} минут" };
        MemoryRow.Tag = ai.Mode switch
        {
            "off" => "ИИ выключен",
            "lowvram" => $"Минимум: модель в основном в оперативной памяти, {idle}",
            _ => string.Format(Russian, "Авто: игре остаётся {0:0.#} ГБ, {1}", ai.VramReserveMb / 1024.0, idle),
        };
        var entry = RuntimeCatalog.For(_model.Runtime) ?? RuntimeCatalog.Items[0];
        RuntimeRow.Tag = ai.LlamaServerPath.Length > 0 ? "свой llama-server"
            : File.Exists(entry.Server(DataPaths.Runtime)) ? $"{entry.Title}, llama.cpp {entry.Release}"
            : "llama.cpp не скачан";
        EyesRow.Tag = s.Performance.VisionReading == "off" ? "выключено в \"Нагрузке на ПК\""
            : s.ReadsInCloud() ? "читает та же модель"
            : s.CardEndpoint() is null && ModelCatalog.For(ai.Profile)?.ReadsStylized == true ? "читает Gemma 4 26B"
            : s.Eyes.Device == "off" ? "выключено"
            : ai.HasEyes() ? "читает Qwen3-VL 4B" : "не настроено: маленькая модель для надписей не скачана";
        FilesRow.Tag = ai.ModelsFolderResolved();
    }

    /// <summary>For the snapshots (--render-main): a service unfolded, its list open, a refused key.</summary>
    internal CloudServiceEditor Preview(string service, bool cloud = true)
    {
        _showsCloud = cloud;
        var editor = _cloud.First(c => c.Name == service);
        ShowPlace();
        Open(editor);
        ShowState();
        ShowSummaries();
        return editor;
    }

    /// <summary>
    /// Глаза: downloaded or not (and how far), where they read now, and a warning when the video card is chosen but the
    /// memory left beside the model will not hold them (the choice stays the user's).
    /// </summary>
    private void ShowEyes()
    {
        var s = _services.Settings;
        var ai = s.LocalAi;
        var downloads = _services.ModelDownloads;
        var running = downloads.IsRunning(ModelCatalog.EyesKey);
        var eyes = ModelCatalog.Eyes;
        string? ok = null, warn = null;
        if (ai.HasEyes())
        {
            var where = _services.Eyes?.Device switch
            {
                "gpu" => "сейчас на видеокарте",
                "cpu" => _services.Eyes!.ForcedToProcessor ? "сейчас на процессоре (на видеокарте не поместились)" : "сейчас на процессоре",
                _ => "загрузятся при первом трудном тексте",
            };
            ok = s.ReadsInCloud() ? $"скачаны; сейчас такой текст читает {s.DictionaryEngine}"
                : s.Eyes.Device == "off" ? "скачаны, выключены"
                : ModelCatalog.For(ai.Profile)?.ReadsStylized == true ? "скачаны; Gemma 4 26B читает такой текст сама, глаза не нужны"
                : "скачаны, " + where;
        }
        else if (!running)
            warn = downloads.ErrorOf(ModelCatalog.EyesKey)
                ?? string.Format(Russian, "не скачаны, {0:0.0} ГБ, {1}", eyes.TotalSize / 1e9, eyes.Page);
        if (warn is null && EyesVramLeft() is var left && EyesPolicy.VramShort(s.Eyes.Device, left))
            warn = string.Format(Russian, "Свободно видеопамяти около {0:0.0} ГБ, глазам нужно около {1:0.0} ГБ. Карточки станут медленнее " +
                "на 20-60%, игра может замирать. Выбор остаётся за тобой.", left / 1024.0, (EyesPolicy.NeedVramMb + EyesPolicy.VramMarginMb) / 1024.0);
        EyesOk.Content = ok;
        EyesOk.Visibility = ok is null ? Visibility.Collapsed : Visibility.Visible;
        EyesWarn.Content = warn;
        EyesWarn.Visibility = warn is null ? Visibility.Collapsed : Visibility.Visible;
        var progress = downloads.ProgressOf(ModelCatalog.EyesKey) is not { } p ? null
            : p.Verifying ? "Проверяю файл..."
            : string.Format(Russian, "Загрузка {0:0.0} из {1:0.0} ГБ, {2:0}%", p.Done / 1e9, p.Total / 1e9, 100.0 * p.Done / Math.Max(1, p.Total));
        EyesProgress.Text = progress ?? "";
        EyesProgress.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
        EyesDownload.Visibility = !running && !ai.HasEyes() ? Visibility.Visible : Visibility.Collapsed;
        EyesCancel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Video memory the eyes would find beside the model, MB (the driver's figure, not CUDA's): what is free now, plus
    /// what the eyes on the card already hold, minus the model's file while it is not loaded yet; -1 when unknown.
    /// </summary>
    private int EyesVramLeft()
    {
        var free = AiRouter.FreeVramMb();
        if (free < 0) return -1;
        if (_services.Eyes?.Device == "gpu") free += EyesPolicy.NeedVramMb;
        var ai = _services.Settings.LocalAi;
        if (_services.Ai.Current is null && ai.SingleModel(ai.Profile) is { Length: > 0 } model && File.Exists(model))
            free -= (int)(new FileInfo(model).Length >> 20);
        return Math.Max(0, free);
    }

    /// <summary>For the snapshots (--render-main): the section scrolled to the eyes' row.</summary>
    internal void ScrollToEyes()
    {
        EyesRow.IsExpanded = true;
        UpdateLayout();
        EyesRow.BringIntoView();
    }

    private void OnDownloadEyes(object sender, RoutedEventArgs e) =>
        _services.ModelDownloads.Start(ModelCatalog.Eyes, _services.Settings.LocalAi.ModelsFolderResolved());

    private void OnCancelEyes(object sender, RoutedEventArgs e) => _services.ModelDownloads.Cancel(ModelCatalog.EyesKey);

    /// <summary>Движок: one's own llama-server, the downloaded build, or what «Скачать» would fetch and how far it got.</summary>
    private void ShowRuntime()
    {
        var ai = _services.Settings.LocalAi;
        var downloads = _services.ModelDownloads;
        var running = downloads.IsRunning(ModelDownloads.Runtime);
        var entry = RuntimeCatalog.For(_model.Runtime) ?? RuntimeCatalog.Items[0];
        var installed = File.Exists(entry.Server(DataPaths.Runtime));
        string? ok = null, warn = null;
        if (ai.LlamaServerPath.Length > 0)
        {
            if (File.Exists(ai.LlamaServerPath)) ok = "работает свой llama-server из \"Файлов\"; очисти поле, чтобы работать на скачанном";
            else warn = $"нет файла {ai.LlamaServerPath} - исправь путь в \"Файлах\" или очисти поле";
        }
        else if (installed) ok = $"llama.cpp {entry.Release}, {entry.Title}, готов";
        else if (!running)
            warn = downloads.ErrorOf(ModelDownloads.Runtime)
                ?? string.Format(Russian, "не скачан, {0:0} МБ, github.com/ggml-org/llama.cpp, релиз {1}", entry.Size / 1048576.0, entry.Release);
        RuntimeOk.Content = ok;
        RuntimeOk.Visibility = ok is null ? Visibility.Collapsed : Visibility.Visible;
        RuntimeWarn.Content = warn;
        RuntimeWarn.Visibility = warn is null ? Visibility.Collapsed : Visibility.Visible;
        var progress = downloads.ProgressOf(ModelDownloads.Runtime) is not { } p ? null
            : p.Verifying ? "Проверяю и распаковываю..."
            : string.Format(Russian, "Загрузка {0:0} из {1:0} МБ, {2:0}%", p.Done / 1048576.0, p.Total / 1048576.0, 100.0 * p.Done / Math.Max(1, p.Total));
        RuntimeProgress.Text = progress ?? "";
        RuntimeProgress.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
        RuntimeDownload.Visibility = !running && !installed ? Visibility.Visible : Visibility.Collapsed;
        RuntimeCancel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDownloadRuntime(object sender, RoutedEventArgs e)
    {
        if (RuntimeCatalog.For(_model.Runtime) is { } entry) _services.ModelDownloads.StartRuntime(entry, DataPaths.Runtime);
    }

    private void OnCancelRuntime(object sender, RoutedEventArgs e) => _services.ModelDownloads.Cancel(ModelDownloads.Runtime);

    private void OnDownload(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ProfileTile { Entry: { } entry }) return;
        // A model already there (maybe under one's own name) gets only its sight, beside it.
        var ai = _services.Settings.LocalAi;
        var model = ai.HasModel(entry.Profile) ? ai.SingleModel(entry.Profile) : null;
        _services.ModelDownloads.Start(entry, model is null ? ai.ModelsFolderResolved() : Path.GetDirectoryName(model)!, model);
    }

    private void OnCancelDownload(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProfileTile tile) _services.ModelDownloads.Cancel(tile.Key);
    }

    /// <summary>«Своя модель»: any GGUF file of the user's.</summary>
    private void OnPickModel(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Модели GGUF (*.gguf)|*.gguf", Title = "Своя модель" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        _model.CustomModel = dialog.FileName;
        _model.AiProfile = "custom";
    }

    /// <summary>The model file of the chosen profile and the download folder, then llama-server.</summary>
    private void AddFileFields()
    {
        while (Files.Children.Count > 2) Files.Children.RemoveAt(0);
        (string Caption, string Property)[] fields = _model.AiProfile switch
        {
            "gemma12b" => [("Gemma 4 12B", nameof(SettingsViewModel.Gemma12bModel))],
            "light" => [("Gemma 4 E4B", nameof(SettingsViewModel.LightModel))],
            "custom" => [("Своя модель (GGUF)", nameof(SettingsViewModel.CustomModel))],
            _ => [("Gemma 4 26B", nameof(SettingsViewModel.Gemma26bModel))],
        };
        fields = [.. fields, ("Папка для скачанных моделей", nameof(SettingsViewModel.ModelsFolder))];
        var at = 0;
        foreach (var (caption, property) in fields)
        {
            Files.Children.Insert(at++, new TextBlock { Text = caption, Style = (Style)FindResource("FieldCaption") });
            var box = new TextBox { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13, Margin = new Thickness(0, 0, 0, 14) };
            box.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(property) { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus });
            Files.Children.Insert(at++, box);
        }
    }

    /// <summary>Who translates now, whether it can, what is known of it, and the video memory.</summary>
    private void ShowState()
    {
        var s = _services.Settings;
        var title = ProfileTile.Title(s.LocalAi.Profile);
        var profile = char.ToUpperInvariant(title[0]) + title[1..];
        var cloud = s.CardEndpoint();
        var facts = new List<(string, string)>();
        string? help = null;
        var ready = true;
        if (cloud is not null)
        {
            StateText.Text = $"Переводит {CloudServiceEditor.Title(cloud)}";
            facts.Add(("Сервис", cloud.Name));
            if (cloud.CheckedUtc is { } at) facts.Add(("Ключ проверен", When(at)));
        }
        else if (s.LocalAi.Mode == "off")
        {
            (StateText.Text, ready, help) = ("ИИ выключен", false, "Слова показывают только справочники.");
        }
        else if (!s.LocalAi.HasModel(s.LocalAi.Profile))
        {
            (StateText.Text, ready, help) = ("Переводить пока нечем", false, "Подключи сервис ключом или скачай локальную модель.");
        }
        else if (!s.LocalAi.HasRuntime())
        {
            (StateText.Text, ready, help) = ("Движок llama.cpp не скачан", false, "Без него локальная модель не запустится: \"Тонкая настройка\", \"Движок\".");
        }
        else
        {
            StateText.Text = _services.Ai.Current?.Dictionary is not null ? $"{profile} загружена" : $"{profile} выгружена";
        }
        StateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, ready ? "Good" : "Warn");
        StateHelp.Text = help ?? "";
        StateHelp.Visibility = help is null ? Visibility.Collapsed : Visibility.Visible;
        if (ready)
            facts.Add(("Последний поиск", _services.RecentLookups.FirstOrDefault(r => r.AiSeconds is not null) is { } last
                ? string.Format(Russian, "{0:0.0} с", last.AiSeconds) : "ещё не было"));
        ShowFacts(facts);
        TestButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!_tested) TestNote.Text = "";
        TestNote.Visibility = ready && TestNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var (free, total) = AiRouter.Vram();
        VramPanel.Visibility = free >= 0 && total > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (free < 0 || total <= 0) return;
        VramUsed.Width = new GridLength(total - free, GridUnitType.Star);
        VramFree.Width = new GridLength(free, GridUnitType.Star);
        VramUsedText.Text = string.Format(Russian, "{0:0.0} ГБ", (total - free) / 1024.0);
        VramFreeText.Text = string.Format(Russian, "{0:0.0} из {1:0} ГБ", free / 1024.0, total / 1024.0);
    }

    private static string When(DateTime utc)
    {
        var at = utc.ToLocalTime();
        var day = at.Date == DateTime.Today ? "сегодня" : at.Date == DateTime.Today.AddDays(-1) ? "вчера" : at.ToString("d MMMM", Russian);
        return $"{day} в {at:HH:mm}";
    }

    private void ShowFacts(IReadOnlyList<(string Name, string Value)> facts)
    {
        Facts.Children.Clear();
        Facts.RowDefinitions.Clear();
        foreach (var ((name, value), row) in facts.Select((f, i) => (f, i)))
        {
            Facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = name, FontSize = 14, Margin = new Thickness(0, 0, 0, 8) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var text = new TextBlock { Text = value, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(label, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 2);
            Facts.Children.Add(label);
            Facts.Children.Add(text);
        }
    }

    /// <summary>The note under the button tells a result, not what the button does.</summary>
    private bool _tested;

    /// <summary>Loads the model the lookups use (or reaches the chosen API) and translates one line, timing it.</summary>
    private async void OnTestModel(object sender, RoutedEventArgs e)
    {
        _model.Flush();
        _tested = true;
        TestButton.IsEnabled = false;
        TestNote.Visibility = Visibility.Visible;
        TestNote.Text = _services.Ai.MustLoad ? "Загружаю модель..." : "Перевожу пробную реплику...";
        var sw = Stopwatch.StartNew();
        try
        {
            using var busy = _services.Ai.Use();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var clients = await _services.Ai.GetAsync(cts.Token);
            if (clients.Dictionary is null)
            {
                TestNote.Text = "ИИ выключен: режим \"Выключен\" или мало видеопамяти.";
                return;
            }
            var loaded = sw.Elapsed;
            var reply = await clients.Dictionary.CompleteAsync(new LlmRequest(
                [new LlmMessage("user", "Translate into Russian, reply with the translation only: You should reconsider your position, mortal.")],
                MaxTokens: 80), cts.Token);
            if (_services.Settings.CardEndpoint() is { } used && reply.Trim().Length > 0) used.CheckedUtc = DateTime.UtcNow;
            TestNote.Text = clients.Dictionary.Endpoint.IsLocal
                ? string.Format(Russian, "\"{0}\" - {1:0.0} с, из них загрузка {2:0.0} с.", reply.Trim(), sw.Elapsed.TotalSeconds, loaded.TotalSeconds)
                : string.Format(Russian, "\"{0}\" - {1:0.0} с.", reply.Trim(), sw.Elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            TestNote.Text = "Не получилось: " + ex.Message;
            _services.Log.Error("AI check", ex);
        }
        finally
        {
            TestButton.IsEnabled = true;
            ShowState();
        }
    }

    private void OnAddEndpoint(object sender, RoutedEventArgs e)
    {
        var p = Presets[(int)((Button)sender).Tag];
        var name = p.Name;
        for (var n = 2; _services.Settings.CustomEndpoints.Any(x => x.Name == name); n++) name = $"{p.Name} {n}";
        var endpoint = new CustomEndpoint { Name = name, Kind = p.Kind, BaseUrl = p.Url, Model = p.Model, Structured = p.Mode };
        _services.Settings.CustomEndpoints.Add(endpoint);
        _endpoints.Add(new EndpointEditor(endpoint, _services, _model));
        _model.EndpointsChanged();
        Open(null);
    }

    private void OnRemoveEndpoint(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not EndpointEditor editor) return;
        _services.Settings.CustomEndpoints.Remove(editor.Endpoint);
        _services.Keys.Set(editor.Endpoint.Name, null);
        _endpoints.Remove(editor);
        _model.EndpointsChanged();
        Open(null);
        ShowState();
    }

    private void OnKeyTyped(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox { DataContext: EndpointEditor editor } box) editor.PendingKey = box.Password;
    }

    /// <summary>The key is stored (encrypted) when the field is left, and the field is emptied again.</summary>
    private void OnKeyDone(object sender, RoutedEventArgs e)
    {
        if (sender is not PasswordBox { DataContext: EndpointEditor editor } box || box.Password.Length == 0) return;
        editor.SaveKey();
        box.Password = "";
        Open(null);
    }

    private async void OnTestEndpoint(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is EndpointEditor editor) await editor.TestAsync();
    }
}

/// <summary>
/// A local model as the list shows it, with «Скачать» for the catalog ones and «Выбрать файл» for the user's own.
/// Timings, accuracy and video memory are from the 62-line comparison of 2026-09-29 on an RTX 5060 Ti.
/// </summary>
public sealed class ProfileTile(string key, string name, string note, string speed, string accuracy, string vram, AppServices services) : ObservableObject
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public string Key { get; } = key;
    public string Name { get; } = name;
    public string Note { get; } = note;
    public string Speed { get; } = speed;
    public string Accuracy { get; } = accuracy;
    public string Vram { get; } = vram;
    public ModelEntry? Entry { get; } = ModelCatalog.For(key);

    private string? File => services.Settings.LocalAi.SingleModel(Key);
    private bool Installed => services.Settings.LocalAi.HasModel(Key);
    public bool Downloading => services.ModelDownloads.IsRunning(Key);

    /// <summary>The download in progress: received so far, then the check of the file.</summary>
    public string? Progress => services.ModelDownloads.ProgressOf(Key) is not { } p ? null
        : p.Verifying ? "Проверяю файл..."
        : string.Format(Russian, "Загрузка {0:0.0} из {1:0.0} ГБ, {2:0}%", p.Done / 1e9, p.Total / 1e9, 100.0 * p.Done / Math.Max(1, p.Total));

    public bool HasProgress => Progress is not null;

    /// <summary>What went wrong or is lacking beside the plain "not downloaded yet", which the button says.</summary>
    public string? Trouble
    {
        get
        {
            if (Downloading) return null;
            var lacksVision = services.Settings.LocalAi.LacksVision(Key);
            if (services.ModelDownloads.ErrorOf(Key) is { } error && (!Installed || lacksVision)) return error;
            if (Installed)
                return Entry?.Vision is not null && lacksVision ? "нет файла зрения: без него трудные слова не перечитываются" : null;
            return Key == "custom" && File is { Length: > 0 } f ? $"нет файла {Path.GetFileName(f)}" : null;
        }
    }

    public bool HasTrouble => Trouble is not null;
    public bool Downloaded => Entry is not null && Installed && !CanDownload && !Downloading;

    public string? DownloadLabel => Entry is not { } e ? null
        : string.Format(Russian, "Скачать {0:0.0} ГБ", (Installed ? e.Vision?.Size ?? 0 : e.TotalSize) / 1e9);

    public bool CanDownload => Entry is not null && (!Installed || services.Settings.LocalAi.LacksVision(Key)) && !Downloading;
    public bool IsCustom => Key == "custom";

    public void Refresh() => OnPropertyChanged(string.Empty);

    public static string Title(string key) => key switch
    {
        "gemma12b" => "Gemma 4 12B",
        "light" => "Gemma 4 E4B",
        "custom" => "своя модель",
        _ => "Gemma 4 26B",
    };

    /// <summary>A profile without its model file: «не скачана» for a catalog one, «не выбрана» for the user's own.</summary>
    public static string Absent(string key) => key == "custom" ? "не выбрана" : "не скачана";

    public static IReadOnlyList<ProfileTile> For(AppServices services) =>
    [
        new("gemma26b", "Gemma 4 26B", "по умолчанию, без цензуры", "2,5 с", "93%", "13 ГБ", services),
        new("gemma12b", "Gemma 4 12B heretic", "меньше видеопамяти, без цензуры", "4,0 с", "94%", "7 ГБ", services),
        new("light", "Gemma 4 E4B", "для видеокарт от 4 ГБ, чаще ошибается", "2,1 с", "75%", "3 ГБ", services),
        new("custom", "Своя модель", "любой файл GGUF", "", "", "", services),
    ];
}

/// <summary>One of the user's endpoints, edited in place: fields write straight into the settings entry.</summary>
public sealed class EndpointEditor : ObservableObject
{
    private readonly AppServices _services;
    private readonly SettingsViewModel _model;
    private string? _status;

    public EndpointEditor(CustomEndpoint endpoint, AppServices services, SettingsViewModel model)
    {
        Endpoint = endpoint;
        _services = services;
        _model = model;
    }

    public CustomEndpoint Endpoint { get; }

    /// <summary>Typed but not yet stored.</summary>
    public string PendingKey { get; set; } = "";

    public string Name
    {
        get => Endpoint.Name;
        set
        {
            var name = value.Trim();
            if (name.Length == 0 || name == Endpoint.Name || _services.Settings.CustomEndpoints.Any(e => e.Name == name)) return;
            _services.Keys.Rename(Endpoint.Name, name);
            var s = _services.Settings;
            if (s.DictionaryEngine == Endpoint.Name) s.DictionaryEngine = name;
            if (s.TranslatorEngine == Endpoint.Name) s.TranslatorEngine = name;
            Endpoint.Name = name;
            OnPropertyChanged();
            _model.EndpointsChanged();
        }
    }

    public string KindKey
    {
        get => Endpoint.Kind.ToString();
        set
        {
            if (!Enum.TryParse<LlmProviderKind>(value, out var kind) || kind == Endpoint.Kind) return;
            Endpoint.Kind = kind;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ModelHint));
            _model.EndpointsChanged();
        }
    }

    public string BaseUrl
    {
        get => Endpoint.BaseUrl;
        set
        {
            Endpoint.BaseUrl = value.Trim();
            OnPropertyChanged();
            _model.EndpointsChanged();
        }
    }

    public string Model
    {
        get => Endpoint.Model;
        set
        {
            Endpoint.Model = value.Trim();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Idle));
            _model.EndpointsChanged();
        }
    }

    public string ModelHint => Endpoint.Kind == LlmProviderKind.Anthropic
        ? "например, " + AnthropicLlmClient.SuggestedModels[0]
        : "как в документации сервиса";

    public string StructuredKey
    {
        get => Endpoint.Structured.ToString();
        set
        {
            if (!Enum.TryParse<StructuredOutputMode>(value, out var mode) || mode == Endpoint.Structured) return;
            Endpoint.Structured = mode;
            OnPropertyChanged();
            _model.EndpointsChanged();
        }
    }

    public bool HasKey => _services.Keys.Has(Endpoint.Name);

    /// <summary>It can be asked: an address, a model, and a key unless the server is on this PC.</summary>
    public bool Ready => Endpoint.BaseUrl.Length > 0 && Endpoint.Model.Length > 0 && (HasKey || Endpoint.IsLocal);

    /// <summary>Ready, but somebody else translates.</summary>
    public bool Idle => Ready && _services.Settings.CardEndpoint() != Endpoint;

    public void Refresh() => OnPropertyChanged(nameof(Idle));

    public string? Status { get => _status; private set => SetProperty(ref _status, value); }

    public void SaveKey()
    {
        if (PendingKey.Length == 0) return;
        _services.Keys.Set(Endpoint.Name, PendingKey);
        PendingKey = "";
        OnPropertyChanged(nameof(HasKey));
        _services.Ai.Reset(); // clients made with the old key must not be reused
        Status = "Ключ сохранён.";
    }

    /// <summary>Sends a tiny request and reports the answer or the error.</summary>
    public async Task TestAsync()
    {
        SaveKey();
        var e = Endpoint;
        var ep = new LlmEndpoint(e.Name, e.Kind, e.BaseUrl, e.Model, _services.Keys.Get(e.Name), e.Structured);
        ILlmClient client = e.Kind == LlmProviderKind.Anthropic
            ? new AnthropicLlmClient(ep)
            : new OpenAiCompatibleClient(ep.IsLocal ? _services.LocalHttp : _services.RemoteHttp, ep);
        Status = "Проверяю...";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var sw = Stopwatch.StartNew();
            var reply = await client.CompleteAsync(new LlmRequest(
                [new LlmMessage("user", "Translate into Russian, reply with the translation only: Good morning")], MaxTokens: 50), cts.Token);
            Status = reply.Trim().Length == 0 ? "Ошибка: пришёл пустой ответ."
                : string.Format(CultureInfo.GetCultureInfo("ru-RU"), "Работает: \"{0}\" за {1:0.0} с.", reply.Trim(), sw.Elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            Status = "Ошибка: " + ex.Message;
        }
    }
}
