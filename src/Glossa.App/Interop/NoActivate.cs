using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Glossa.App.Interop;

/// <summary>
/// Windows shown over a game (the card, the mark on its word, the live subtitle) must not take its focus, and
/// WS_EX_NOACTIVATE is not enough: a window that arrives on a monitor of another scale is moved once more by WPF itself
/// (HwndTarget.OnDpiChanged) without SWP_NOACTIVATE, and becomes the active one (2026-12-31). Windows asks a CBT hook
/// before it activates a window; this one, of Glossa's own UI thread only, refuses for these windows.
/// </summary>
public static class NoActivate
{
    private const int WH_CBT = 5, HCBT_ACTIVATE = 5;

    private static readonly Dictionary<IntPtr, Func<bool>?> Kept = [];
    private static readonly HookProc Proc = OnCbt; // held here: Windows keeps only the pointer
    private static IntPtr _hook;

    /// <summary>From the UI thread, once the window has its handle.</summary>
    /// <param name="window">Forgotten when it closes: Windows gives its handle to another window later.</param>
    /// <param name="unless">While true the window may be activated (the card, when its word is being typed in).</param>
    public static void Keep(Window window, Func<bool>? unless = null)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        Kept[hwnd] = unless;
        window.Closed += (_, _) => Kept.Remove(hwnd);
        if (_hook == IntPtr.Zero) _hook = SetWindowsHookEx(WH_CBT, Proc, IntPtr.Zero, Native.GetCurrentThreadId());
    }

    private static IntPtr OnCbt(int code, IntPtr wParam, IntPtr lParam) =>
        code == HCBT_ACTIVATE && Kept.TryGetValue(wParam, out var unless) && unless?.Invoke() != true
            ? new IntPtr(1)
            : CallNextHookEx(_hook, code, wParam, lParam);

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
}
