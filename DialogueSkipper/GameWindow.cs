using System.Diagnostics;
using System.Runtime.InteropServices;
using Fischless.WindowsInput;

namespace DialogueSkipper;

/// <summary>
/// Genshin window lookup, foreground checks and raw Win32 input helpers.
/// Pixel-watch plus simulated input only: no injection, no memory reads.
/// </summary>
internal static class GameWindow
{
    /// <summary>Candidate game process names for the CN and global clients.</summary>
    private static readonly string[] _processNames = ["YuanShen", "GenshinImpact"];

    /// <summary>
    /// Finds the game window, mirroring SystemControl's lookup: same-session
    /// process scan first, Unity window-class fallback second.
    /// </summary>
    /// <returns>The window handle, or zero when the game is not running.</returns>
    public static nint FindGameWindow()
    {
        var sessionId = Process.GetCurrentProcess().SessionId;
        foreach (var name in _processNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId == sessionId && process.MainWindowHandle != nint.Zero)
                        {
                            return process.MainWindowHandle;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // Process exited mid-scan; try the next candidate.
                    }
                }
            }
        }

        var handle = NativeMethods.FindWindow("UnityWndClass", "原神");
        if (handle != nint.Zero)
        {
            return handle;
        }

        return NativeMethods.FindWindow("UnityWndClass", "Genshin Impact");
    }

    /// <summary>Whether the game window currently owns the foreground.</summary>
    /// <param name="hWnd">Game window handle.</param>
    public static bool IsForeground(nint hWnd)
    {
        return hWnd != nint.Zero && NativeMethods.GetForegroundWindow() == hWnd;
    }

    /// <summary>Whether either Alt key is physically held down (global suspend switch).</summary>
    public static bool IsAltHeld()
    {
        return (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
    }

    /// <summary>
    /// Sends SPACE through the background channel (PostMessage WM_KEYDOWN /
    /// WM_CHAR / WM_KEYUP), the same path BetterGI uses for dialogue advance.
    /// Works whether or not the game is in the foreground.
    /// </summary>
    /// <param name="hWnd">Game window handle.</param>
    public static void PostBackgroundSpace(nint hWnd)
    {
        // The game only honors background keys after an activate notice.
        NativeMethods.PostMessage(hWnd, NativeMethods.WM_ACTIVATE, 1, 0);
        var down = MakeKeyLParam(NativeMethods.VK_SPACE, false);
        var up = MakeKeyLParam(NativeMethods.VK_SPACE, true);
        NativeMethods.PostMessage(hWnd, NativeMethods.WM_KEYDOWN, NativeMethods.VK_SPACE, down);
        NativeMethods.PostMessage(hWnd, NativeMethods.WM_CHAR, NativeMethods.VK_SPACE, down);
        NativeMethods.PostMessage(hWnd, NativeMethods.WM_KEYUP, NativeMethods.VK_SPACE, up);
    }

    /// <summary>
    /// Moves the cursor to a screen point and foreground-clicks it.
    /// Callers must verify <see cref="IsForeground"/> first; never blind-click.
    /// </summary>
    /// <param name="x">Screen X in physical pixels.</param>
    /// <param name="y">Screen Y in physical pixels.</param>
    /// <param name="input">Shared simulated-input device.</param>
    public static void ForegroundClick(int x, int y, InputSimulator input)
    {
        NativeMethods.SetCursorPos(x, y);
        // Let the cursor settle; the game samples input at ~30 fps.
        Thread.Sleep(30);
        input.Mouse.LeftButtonClick();
    }

    /// <summary>
    /// Builds a WM_KEYDOWN/WM_KEYUP lParam: repeat count 1, scan code from the
    /// virtual key, previous-state plus transition bits on release.
    /// </summary>
    /// <param name="vk">Virtual-key code.</param>
    /// <param name="keyUp">True for the release message.</param>
    private static nint MakeKeyLParam(int vk, bool keyUp)
    {
        var scan = NativeMethods.MapVirtualKey((uint)vk, 0) & 0xFFu;
        var lParam = 1u | (scan << 16);
        if (keyUp)
        {
            lParam |= 0xC0000000u;
        }

        return (nint)lParam;
    }
}

/// <summary>Minimal user32 surface owned by this project (no Vanara API guessing).</summary>
internal static class NativeMethods
{
    /// <summary>SPACE virtual-key code.</summary>
    public const int VK_SPACE = 0x20;

    /// <summary>Alt (menu) virtual-key code.</summary>
    public const int VK_MENU = 0x12;

    /// <summary>Window-activate message.</summary>
    public const uint WM_ACTIVATE = 0x0006;

    /// <summary>Key-down message.</summary>
    public const uint WM_KEYDOWN = 0x0100;

    /// <summary>Key-up message.</summary>
    public const uint WM_KEYUP = 0x0101;

    /// <summary>Character message.</summary>
    public const uint WM_CHAR = 0x0102;

    /// <summary>Returns the handle of the current foreground window.</summary>
    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    /// <summary>Finds a top-level window by class and caption.</summary>
    /// <param name="lpClassName">Window class, e.g. UnityWndClass.</param>
    /// <param name="lpWindowName">Window caption, or null to match any.</param>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint FindWindow(string? lpClassName, string? lpWindowName);

    /// <summary>Moves the cursor to a screen point.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetCursorPos(int x, int y);

    /// <summary>Posts a message to a window without waiting.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    /// <summary>Translates a virtual-key code into a scan code.</summary>
    [DllImport("user32.dll")]
    public static extern uint MapVirtualKey(uint uCode, uint uMapType);

    /// <summary>Tests whether a key is currently down, system-wide.</summary>
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);
}
