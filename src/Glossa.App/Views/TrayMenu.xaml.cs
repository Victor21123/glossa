using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Glossa.App.Interop;

namespace Glossa.App.Views;

/// <summary>What the tray menu shows when it opens.</summary>
/// <param name="Status">Who answers, beside the name.</param>
/// <param name="Action">What the lookup keys do (<see cref="Glossa.Core.Config.AppSettings.LookupAction"/>).</param>
/// <param name="Language">Language of the text on screen: auto, en, ja, zh or ru.</param>
/// <param name="Model">The local model, ready to load or loaded; null when something else answers.</param>
/// <param name="UpdateItem">The text of the item that opens the release page while a newer version waits; null - no item.</param>
public sealed record TrayState(string Status, string Hotkey, bool LookupOn, string Action, string Language, TrayModel? Model = null,
    string? UpdateItem = null);

/// <param name="Busy">Loading, or about to leave after a lookup.</param>
/// <param name="LowVram">Mostly in RAM.</param>
public sealed record TrayModel(string Name, bool Loaded, bool Busy, bool LowVram);

/// <summary>The tray icon's menu, drawn like the rest of Glossa; it closes as soon as it loses focus.</summary>
public partial class TrayMenu : Window
{
    /// <summary>Transparent margin around the panel that holds its shadow (Panel's margin).</summary>
    private const double ShadowRight = 18, ShadowBottom = 24;

    private bool _lookupOn, _lowVram;

    /// <summary>The menu is being filled: the choices it shows are not the user's clicks.</summary>
    private bool _filling;

    public event Action? OpenRequested;
    public event Action? SettingsRequested;
    public event Action? UpdateRequested;
    public event Action? ExitRequested;
    public event Action<bool>? LookupToggled;

    /// <summary>word, zone, screen or live.</summary>
    public event Action<string>? ActionChanged;
    public event Action<string>? LanguageChanged;
    public event Action<bool>? LowVramToggled;

    /// <summary>Load the local model into the background, or let it go.</summary>
    public event Action? ModelToggled;

    public TrayMenu()
    {
        InitializeComponent();
        Deactivated += (_, _) => Hide();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Hide();
            e.Handled = true;
        };
    }

    /// <summary>Opens with the panel's bottom-right corner at the click (physical pixels), kept inside the work area.</summary>
    public void ShowAt(int x, int y, TrayState state)
    {
        Fill(state);
        Show();
        Activate();
        UpdateLayout();
        var hwnd = new WindowInteropHelper(this).Handle;
        var scale = Native.GetDpiForWindow(hwnd) / 96.0;
        var w = (int)Math.Ceiling(ActualWidth * scale);
        var h = (int)Math.Ceiling(ActualHeight * scale);
        var work = Native.WorkAreaAt(new Native.POINT { X = x, Y = y });
        var right = (int)(ShadowRight * scale);
        var bottom = (int)(ShadowBottom * scale);
        var left = Math.Clamp(x - w + right, work.Left - right, Math.Max(work.Left - right, work.Right - w + right));
        var top = Math.Clamp(y - h + bottom, work.Top, Math.Max(work.Top, work.Bottom - h + bottom));
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, left, top, 0, 0, Native.SWP_NOSIZE | Native.SWP_SHOWWINDOW);
        Activate();
    }

    internal void Fill(TrayState state)
    {
        _filling = true;
        StateText.Text = state.Status;
        UpdateItem.Content = state.UpdateItem;
        UpdateItem.Visibility = state.UpdateItem is null ? Visibility.Collapsed : Visibility.Visible;
        LookupText.Text = Settings.KeyCaps.Display(state.Hotkey);
        ShowLookup(state.LookupOn);
        foreach (var choice in Actions.Children.OfType<RadioButton>()) choice.IsChecked = choice.Tag as string == state.Action;
        LanguageChoice.SelectedValue = state.Language;
        ModelRows.Visibility = state.Model is null ? Visibility.Collapsed : Visibility.Visible;
        if (state.Model is { } model)
        {
            ModelName.Text = model.Name;
            ModelStatus.Text = model.Busy ? (model.Loaded ? "выгрузится после поиска" : "загружается...") : model.Loaded ? "загружена" : "не загружена";
            ModelButton.Content = model.Loaded ? "Выгрузить" : "Загрузить";
            ModelButton.Visibility = model.Busy ? Visibility.Collapsed : Visibility.Visible;
            LowVramSwitch.IsChecked = _lowVram = model.LowVram;
        }
        _filling = false;
    }

    /// <summary>Paused, the keys do none of the four things: the list says so.</summary>
    private void ShowLookup(bool on)
    {
        LookupSwitch.IsChecked = _lookupOn = on;
        Actions.IsEnabled = on;
        Actions.Opacity = on ? 1 : 0.45;
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenRequested?.Invoke();
    }

    private void OnUpdate(object sender, RoutedEventArgs e)
    {
        Hide();
        UpdateRequested?.Invoke();
    }

    private void OnModel(object sender, RoutedEventArgs e)
    {
        Hide();
        ModelToggled?.Invoke();
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        Hide();
        SettingsRequested?.Invoke();
    }

    private void OnExit(object sender, RoutedEventArgs e)
    {
        Hide();
        ExitRequested?.Invoke();
    }

    /// <summary>A choice applies at once; the menu stays open so it is seen.</summary>
    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string action }) ActionChanged?.Invoke(action);
    }

    private void OnLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && LanguageChoice.SelectedValue is string language) LanguageChanged?.Invoke(language);
    }

    private void OnToggleLowVram(object sender, RoutedEventArgs e)
    {
        LowVramSwitch.IsChecked = _lowVram = !_lowVram;
        LowVramToggled?.Invoke(_lowVram);
    }

    private void OnToggleLookup(object sender, RoutedEventArgs e)
    {
        ShowLookup(!_lookupOn);
        LookupToggled?.Invoke(_lookupOn);
    }
}
