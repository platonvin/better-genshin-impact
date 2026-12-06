using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DialogueSkipper;

/// <summary>
/// Genshin window lookup, foreground checks and Alt state.
/// Pixel-watch plus simulated input only: no injection, no memory reads.
/// (Input itself goes through Fischless.WindowsInput from <see cref="Skipper"/>.)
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
}

/// <summary>Minimal user32 surface owned by this project (no Vanara API guessing).</summary>
internal static class NativeMethods
{
    /// <summary>Alt (menu) virtual-key code.</summary>
    public const int VK_MENU = 0x12;

    /// <summary>Returns the handle of the current foreground window.</summary>
    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    /// <summary>Finds a top-level window by class and caption.</summary>
    /// <param name="lpClassName">Window class, e.g. UnityWndClass.</param>
    /// <param name="lpWindowName">Window caption, or null to match any.</param>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint FindWindow(string? lpClassName, string? lpWindowName);

    /// <summary>Tests whether a key is currently down, system-wide.</summary>
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);
}
