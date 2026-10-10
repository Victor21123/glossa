using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Glossa.App.Views.Settings;
using Glossa.Core.Input;

namespace Glossa.App.Views;

/// <summary>
/// The recording of a key combination, shared by «Вызов и клавиши» and the first-run wizard: a 1x1 focusable element
/// takes the keys (Alt and IME keys unwrapped), the program's own hotkeys are let go meanwhile (RegisterHotKey would
/// swallow them), and a side mouse button counts as one. The view draws the caps and the buttons; this keeps the state.
/// </summary>
public sealed class HotkeyCapture
{
    private readonly UIElement _recorder;
    private readonly AppServices _services;
    private KeyRecorder _keys = new();
    private bool _suspended;

    public HotkeyCapture(UIElement recorder, AppServices services)
    {
        _recorder = recorder;
        _services = services;
        recorder.PreviewKeyDown += OnDown;
        recorder.PreviewKeyUp += OnUp;
        recorder.LostKeyboardFocus += (_, _) =>
        {
            if (Capturing) Stop(); // the keyboard went elsewhere (Alt+Tab, a click)
        };
    }

    /// <summary>True while waiting for the combination (the window leaves its own shortcuts alone).</summary>
    public bool Capturing { get; private set; }

    /// <summary>Design snapshots only: an off-screen window never gets the keyboard, which is no failed start.</summary>
    public bool DesignPreview { get; set; }

    /// <summary>What is held right now ("Ctrl+Alt"), for the caps while recording.</summary>
    public string Held => _keys.Held;

    /// <summary>The held keys changed.</summary>
    public event Action? HeldChanged;

    /// <summary>The recording ended with this (it has stopped already).</summary>
    public event Action<KeyRecord>? Taken;

    /// <summary>The recording stopped: taken, cancelled or the keyboard gone; true when it was running.</summary>
    public event Action<bool>? Ended;

    /// <summary>The keyboard did not come to the recorder: nothing would be heard.</summary>
    public event Action? FailedToStart;

    public void Start()
    {
        Stop();
        _keys = new KeyRecorder();
        Capturing = true;
        if (_services.SuspendHotkeys is { } suspend)
        {
            suspend(true);
            _suspended = true;
        }
        // The clicked button is disabled now: the keyboard moves once the click is through.
        _recorder.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!Capturing || DesignPreview) return;
            Keyboard.Focus(_recorder);
            if (_recorder.IsKeyboardFocused) return;
            Stop(); // do not leave the hotkeys let go
            FailedToStart?.Invoke();
        });
    }

    public void Stop()
    {
        var was = Capturing;
        Capturing = false;
        if (_suspended)
        {
            _suspended = false;
            _services.SuspendHotkeys?.Invoke(false);
        }
        Ended?.Invoke(was);
    }

    /// <summary>Design snapshots: these keys held.</summary>
    internal void Hold(params string[] keys)
    {
        foreach (var key in keys) _keys.Down(key);
        HeldChanged?.Invoke();
    }

    /// <summary>A side mouse button while recording binds the mouse button (the view passes its PreviewMouseDown).</summary>
    public void Mouse(MouseButtonEventArgs e)
    {
        if (!Capturing) return;
        var button = e.ChangedButton switch { MouseButton.XButton1 => "x1", MouseButton.XButton2 => "x2", _ => "" };
        if (_keys.Mouse(button) is not { } record) return;
        e.Handled = true;
        Finish(record);
    }

    /// <summary>The WPF key behind a key event: Alt and IME or dead keys arrive wrapped.</summary>
    private static string? KeyName(KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key,
        };
        return key == Key.None ? null : key.ToString();
    }

    private void OnDown(object sender, KeyEventArgs e)
    {
        if (!Capturing) return;
        e.Handled = true;
        // A repeat can be the Enter that clicked "Изменить", still held: only a real press counts.
        if (e.IsRepeat || KeyName(e) is not { } key) return;
        _keys.Down(key);
        HeldChanged?.Invoke();
    }

    /// <summary>
    /// The key-up ends the recording once everything is released. It is handled too: an Alt release nobody handled puts
    /// the window into the menu mode of Windows and knocks the recording off.
    /// </summary>
    private void OnUp(object sender, KeyEventArgs e)
    {
        if (!Capturing) return;
        e.Handled = true;
        if (KeyName(e) is not { } key) return;
        if (_keys.Up(key) is { } record) Finish(record);
        else HeldChanged?.Invoke();
    }

    private void Finish(KeyRecord record)
    {
        Stop();
        Taken?.Invoke(record);
    }
}

/// <summary>
/// What a recording means for the lookup key or «Открыть Glossa»: saved (or the mouse button bound) and the line to
/// show, or refused and why. Shared by «Вызов и клавиши» and the first-run wizard.
/// </summary>
public static class HotkeyRules
{
    /// <returns>Null when the recording was cancelled; else whether it went through (a warning style when not) and the line.</returns>
    public static (bool Ok, string Line)? Apply(KeyRecord record, bool forWindow, string lookupHotkey, string windowHotkey,
        Func<string, bool> save, Action<string> bindMouse)
    {
        switch (record.Kind)
        {
            case KeyRecordKind.Cancelled:
                return null;
            case KeyRecordKind.Mouse:
                if (forWindow)
                    return (false, "Кнопка мыши открывает только поиск слова: здесь нужна клавиша.");
                bindMouse(record.MouseButton!);
                return (true, $"Готово: кнопка мыши {(record.MouseButton == "x1" ? "4" : "5")} тоже ищет слово. Клавиша осталась {KeyCaps.Display(lookupHotkey)}.");
            case KeyRecordKind.Refused:
                return (false, record.Refusal == RecordRefusal.ModifiersOnly
                    ? "Одной Ctrl, Alt, Shift или Win мало: нажми клавишу, одну или вместе с ними."
                    : "Две обычные клавиши сразу пока нельзя: нажми одну клавишу, одну или вместе с Ctrl, Alt, Shift или Win.");
        }

        var spec = record.Spec!.Format();
        var shown = KeyCaps.Display(spec);
        if (record.Verdict == KeyVerdict.CardKey)
            return (false, $"{shown} занята карточкой слова: добавь Ctrl или Alt, либо выбери другую клавишу.");
        var other = forWindow ? lookupHotkey : windowHotkey;
        if (KeySpec.Parse(other) == record.Spec) // parsed: a hand-edited "alt+q" or "Control+G" matches too
            return (false, $"{shown} уже занято другим действием Glossa.");
        if (!save(spec))
            return (false, forWindow
                ? $"{shown} занято другой программой."
                : $"{shown} занято другой программой - осталось {KeyCaps.Display(lookupHotkey)}.");
        var done = forWindow ? $"Готово: {shown} открывает Glossa." : $"Готово: теперь поиск по {shown}.";
        // A bare typing key is saved and works, but nowhere else: said in the warning style, with what avoids it.
        return record.Verdict == KeyVerdict.Typing ? (false, TypingNote(done, shown)) : (true, done);
    }

    public static string TypingNote(string done, string shown)
        => $"{done} Пока Glossa работает, {shown} не печатается ни в одной программе. Если это мешает, запиши с Ctrl или Alt.";
}
