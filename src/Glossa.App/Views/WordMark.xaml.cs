using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Glossa.App.Interop;
using Glossa.App.Theme;
using Glossa.Core.Config;
using Glossa.Core.Ocr;

namespace Glossa.App.Views;

/// <summary>
/// The word the card is about, marked in the game itself (the user's wish, 2026-12-31: "не совсем понятно, какое конкретно
/// слово он переводит"). It lives exactly as long as the card (<see cref="LookupPopup"/>), lies right under it, never takes
/// the focus, and clicks go through it to the game.
/// </summary>
public partial class WordMark : Window
{
    /// <summary>From the word's box to the outer edge of the ring, in window units: 3 of the ring and a little air.</summary>
    private const double PadX = 4.5, PadY = 4;

    /// <summary>How much of the accent lies over the word: seen on black and on white, the letters stay readable.</summary>
    private const byte Fill = 0x46;

    private IntPtr _hwnd;

    public WordMark() => InitializeComponent();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW
            | Native.WS_EX_TOPMOST | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED));
        NoActivate.Keep(this);
    }

    /// <summary>As the card: out of screenshots and recordings, or in them.</summary>
    public void SetHiddenFromCapture(bool hidden) =>
        Native.SetWindowDisplayAffinity(_hwnd, hidden ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE);

    /// <summary>
    /// The card's accent. It lies over the game, not over Glossa: in the light theme too it is the accent's light tone
    /// (the dark one would be lost on a dark dialogue box).
    /// </summary>
    public void ApplyLook(PopupSettings settings, ThemeManager theme)
    {
        var kind = theme.CardKind(settings.Theme);
        var accent = Oklch.Parse(Palettes.Card(kind == ThemeKind.Light ? ThemeKind.Dark : kind, settings)["Accent"]);
        Resources["MarkRing"] = Frozen(accent);
        Resources["MarkFill"] = Frozen(Color.FromArgb(Fill, accent.R, accent.G, accent.B));
    }

    /// <summary>Around a word (screen pixels), right under the card's window.</summary>
    public void ShowAt(PixelRect word, IntPtr card)
    {
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).EnsureHandle();
        // Placed before it shows, and once more after: on a monitor of another scale Windows resizes it as it arrives.
        Place(word, card, Native.SWP_NOACTIVATE);
        if (!IsVisible) Show();
        Place(word, card, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    /// <summary>Glossa.exe --render-card: its size around a word on a picture of scale 1.</summary>
    internal static Rect Around(PixelRect word) => new(word.Left - PadX, word.Top - PadY, word.Width + PadX * 2, word.Height + PadY * 2);

    private void Place(PixelRect word, IntPtr card, uint flags)
    {
        var scale = Native.GetDpiForWindow(_hwnd) / 96.0;
        var (left, top) = ((int)Math.Round(word.Left - PadX * scale), (int)Math.Round(word.Top - PadY * scale));
        var (right, bottom) = ((int)Math.Round(word.Right + PadX * scale), (int)Math.Round(word.Bottom + PadY * scale));
        Native.SetWindowPos(_hwnd, card, left, top, right - left, bottom - top, flags);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
