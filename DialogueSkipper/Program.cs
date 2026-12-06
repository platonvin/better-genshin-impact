// DialogueSkipper: Genshin dialogue F-spammer. ONE file, ZERO packages, ZERO assets.
// Pixel-watch plus simulated input only: no injection, no memory reads, no OCR,
// no templates, no clicks, no hotkeys, no Alt key, no config files.
// Running the exe is the on-switch; closing the window (or Ctrl+C) is the off-switch.
//
// Loop: find game window -> must be foreground -> BitBlt the client area once ->
// read a handful of pixels (hubert's probe points, fraction-based + tolerance) ->
// F while dialogue shows. Loading screens are skipped, not counted as "done".
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static class Program
{
    /// <summary>Beige autoplay indicator = regular dialogue (hubert PLAYING_ICON).</summary>
    private static readonly Probe Playing = new(84.0 / 1920, 46.0 / 1080, 236, 229, 216);

    /// <summary>White loading screen veto (hubert LOADING_SCREEN).</summary>
    private static readonly Probe Loading = new(1200.0 / 1920, 700.0 / 1080, 255, 255, 255);

    /// <summary>White choice-bubble column, several heights: 1080p spots plus hubert's 16:10 statics.</summary>
    private static readonly double OptionX = 1301.0 / 1920;

    private static readonly double[] OptionYs =
    [
        790.0 / 1080, 808.0 / 1080, // 16:9 spots
        1260.0 / 1800, 1370.0 / 1800, // hubert's 16:10 static spots, as fractions
        0.715, 0.762, // gap fillers so aspect drift can't slip between probes
    ];

    /// <summary>Per-channel tolerance: exact RGB equality is brittle (gamma/scaling/HDR).</summary>
    private const int Tolerance = 16;

    /// <summary>White test threshold (bubbles, loading screen).</summary>
    private const int WhiteMin = 240;

    private static readonly Random Jitter = new();

    public static void Main(string[] args)
    {
        Console.Title = "DialogueSkipper";
        Console.WriteLine("DialogueSkipper - spams F while Genshin dialogue is on screen.");
        Console.WriteLine("Run as admin (the game runs elevated, otherwise F is ignored). Close window / Ctrl+C to stop.");
        Console.WriteLine();

        if (args.Any(a => string.Equals(a, "--shot", StringComparison.OrdinalIgnoreCase)))
        {
            Shot();
            Console.WriteLine("Press any key to exit.");
            Console.ReadKey(intercept: true);
            return;
        }

        Run();
    }

    /// <summary>Main loop: quiet unless dialogue is up.</summary>
    private static void Run()
    {
        var hWnd = nint.Zero;
        var lastState = "";
        Console.WriteLine("[skipper] Watching. Open any dialogue in the game.");

        while (true)
        {
            if (hWnd == nint.Zero || !Native.IsWindow(hWnd))
            {
                hWnd = Game.Find();
                if (hWnd == nint.Zero)
                {
                    Say(ref lastState, "no-game", "[skipper] Game not running - waiting.");
                    Thread.Sleep(2000);
                    continue;
                }

                Console.WriteLine("[skipper] Game window found - watching.");
            }

            if (Native.GetForegroundWindow() != hWnd)
            {
                Say(ref lastState, "background", () =>
                {
                    var title = ForegroundTitle();
                    return $"[skipper] Game is not foreground (foreground: \"{title}\") - waiting.";
                });
                Thread.Sleep(500);
                continue;
            }

            if (!Capture.Grab(hWnd, out var shot))
            {
                Say(ref lastState, "capture", "[skipper] Capture failed (minimized? exclusive fullscreen?) - waiting.");
                Thread.Sleep(1000);
                continue;
            }

            using (shot)
            {
                if (IsWhite(shot, Loading))
                {
                    Say(ref lastState, "loading", "[skipper] Loading screen - waiting.");
                    Thread.Sleep(1000);
                    continue;
                }

                if (IsDialogue(shot))
                {
                    Say(ref lastState, "dialogue", "[skipper] Dialogue - spamming F.");
                    Input.PressF();
                }
                else
                {
                    Say(ref lastState, "idle", "[skipper] No dialogue - watching.");
                }
            }

            Thread.Sleep(120 + Jitter.Next(81)); // 120-200 ms human-ish cadence
        }
    }

    /// <summary>Diagnostic: saves what the matcher sees + probe values, then exits.</summary>
    private static void Shot()
    {
        var hWnd = Game.Find();
        if (hWnd == nint.Zero)
        {
            Console.WriteLine("[skipper] Game window not found.");
            return;
        }

        if (!Capture.Grab(hWnd, out var shot))
        {
            Console.WriteLine("[skipper] Capture failed.");
            return;
        }

        using (shot)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "dialogue-shot.bmp");
            shot.Save(path);
            Console.WriteLine($"[skipper] Saved {path} ({shot.Width}x{shot.Height}). Send it to the dev.");
            Console.WriteLine($"[skipper] playing-pixel={shot.Read(Playing.X, Playing.Y)} " +
                              $"loading-pixel={shot.Read(Loading.X, Loading.Y)}");
            var opts = string.Join(" ", OptionYs.Select(y => shot.Read(OptionX, y)));
            Console.WriteLine($"[skipper] option-column={opts}");
            Console.WriteLine($"[skipper] verdict: dialogue={IsDialogue(shot)}");
        }
    }

    /// <summary>Dialogue = beige indicator OR any white bubble pixel.</summary>
    private static bool IsDialogue(Shot shot)
    {
        if (shot.Near(Playing, Tolerance))
        {
            return true;
        }

        return OptionYs.Any(y => shot.IsWhite(OptionX, y, WhiteMin));
    }

    /// <summary>Loading = the veto pixel is white.</summary>
    private static bool IsWhite(Shot shot, Probe probe) => shot.IsWhite(probe.X, probe.Y, WhiteMin);

    /// <summary>Print once per state; Func overload for expensive messages.</summary>
    private static void Say(ref string lastState, string state, string message)
    {
        if (lastState == state)
        {
            return;
        }

        lastState = state;
        Console.WriteLine(message);
    }

    /// <summary>Print once per state; lazy message version.</summary>
    private static void Say(ref string lastState, string state, Func<string> message)
    {
        if (lastState == state)
        {
            return;
        }

        lastState = state;
        Console.WriteLine(message());
    }

    /// <summary>Foreground window title for the "not foreground" diagnostic line.</summary>
    private static string ForegroundTitle()
    {
        var fg = Native.GetForegroundWindow();
        var len = Native.GetWindowTextLength(fg);
        if (len <= 0 || len > 256)
        {
            return "?";
        }

        var sb = new StringBuilder(len + 1);
        return Native.GetWindowText(fg, sb, sb.Capacity) > 0 ? sb.ToString() : "?";
    }
}

/// <summary>Fractional probe point + expected color.</summary>
/// <param name="X">X as a fraction of client width.</param>
/// <param name="Y">Y as a fraction of client height.</param>
internal readonly record struct Probe(double X, double Y, int R, int G, int B);

/// <summary>Game window lookup (CN + global clients).</summary>
internal static class Game
{
    private static readonly string[] ProcessNames = ["YuanShen", "GenshinImpact"];

    /// <summary>Finds the game window or zero.</summary>
    public static nint Find()
    {
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var name in ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId == session && process.MainWindowHandle != nint.Zero)
                        {
                            return process.MainWindowHandle;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // Exited mid-scan; try the next candidate.
                    }
                }
            }
        }

        var handle = Native.FindWindow("UnityWndClass", "原神");
        return handle != nint.Zero ? handle : Native.FindWindow("UnityWndClass", "Genshin Impact");
    }
}

/// <summary>One BitBlt screenshot of a window's client area, pixels read straight from the DIB.</summary>
internal static class Capture
{
    /// <summary>Grabs the client area; false when there is nothing usable (minimized etc.).</summary>
    public static bool Grab(nint hWnd, out Shot shot)
    {
        shot = Shot.Empty;
        if (!Native.GetClientRect(hWnd, out var client) || client.Width <= 0 || client.Height <= 0)
        {
            return false;
        }

        var origin = new Native.POINT { X = client.Left, Y = client.Top };
        if (!Native.ClientToScreen(hWnd, ref origin))
        {
            return false;
        }

        var w = client.Width;
        var h = client.Height;
        var screenDc = Native.GetDC(nint.Zero);
        if (screenDc == nint.Zero)
        {
            return false;
        }

        try
        {
            var memDc = Native.CreateCompatibleDC(screenDc);
            if (memDc == nint.Zero)
            {
                return false;
            }

            try
            {
                var info = new Native.BITMAPINFO
                {
                    BiSize = (uint)Marshal.SizeOf<Native.BITMAPINFO>(),
                    BiWidth = w,
                    BiHeight = h, // positive = bottom-up DIB, first row is the bottom
                    BiPlanes = 1,
                    BiBitCount = 32,
                };
                var dib = Native.CreateDIBSection(screenDc, ref info, 0, out var bits, nint.Zero, 0);
                if (dib == nint.Zero || bits == nint.Zero)
                {
                    return false;
                }

                try
                {
                    var selected = Native.SelectObject(memDc, dib);
                    try
                    {
                        if (!Native.BitBlt(memDc, 0, 0, w, h, screenDc, origin.X, origin.Y, Native.SRCCOPY))
                        {
                            return false;
                        }

                        var bytes = new byte[w * h * 4];
                        Marshal.Copy(bits, bytes, 0, bytes.Length);
                        shot = new Shot(w, h, bytes);
                        return true;
                    }
                    finally
                    {
                        Native.SelectObject(memDc, selected);
                    }
                }
                finally
                {
                    Native.DeleteObject(dib);
                }
            }
            finally
            {
                Native.DeleteDC(memDc);
            }
        }
        finally
        {
            Native.ReleaseDC(nint.Zero, screenDc);
        }
    }
}

/// <summary>Owned BGRA frame (DIB order: row 0 is the bottom). Fractions address it.</summary>
internal sealed class Shot : IDisposable
{
    public static readonly Shot Empty = new(0, 0, []);

    private byte[] _bytes;
    private bool _disposed;

    public Shot(int width, int height, byte[] bytes)
    {
        Width = width;
        Height = height;
        _bytes = bytes;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Raw (R,G,B) at fractional coords.</summary>
    public (int R, int G, int B) Read(double fx, double fy)
    {
        var x = Math.Clamp((int)(fx * Width), 0, Width - 1);
        var y = Math.Clamp((int)(fy * Height), 0, Height - 1);
        var i = ((Height - 1 - y) * Width) + x; // bottom-up buffer
        return (_bytes[i * 4 + 2], _bytes[i * 4 + 1], _bytes[i * 4]);
    }

    /// <summary>True when the pixel is within tolerance of the probe color.</summary>
    public bool Near(Probe probe, int tolerance)
    {
        var (r, g, b) = Read(probe.X, probe.Y);
        return Math.Abs(r - probe.R) <= tolerance
            && Math.Abs(g - probe.G) <= tolerance
            && Math.Abs(b - probe.B) <= tolerance;
    }

    /// <summary>True when all channels clear the threshold.</summary>
    public bool IsWhite(double fx, double fy, int min)
    {
        var (r, g, b) = Read(fx, fy);
        return r >= min && g >= min && b >= min;
    }

    /// <summary>Saves an uncompressed 32-bit BMP (no imaging libs needed).</summary>
    public void Save(string path)
    {
        var rowBytes = Width * 4;
        var imageSize = rowBytes * Height;
        using var fs = File.Open(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);
        bw.Write((ushort)0x4D42); // "BM"
        bw.Write(54 + imageSize);
        bw.Write(0);
        bw.Write(54);
        bw.Write(40); // BITMAPINFOHEADER
        bw.Write(Width);
        bw.Write(Height); // positive = bottom-up, matches the DIB
        bw.Write((ushort)1);
        bw.Write((ushort)32);
        bw.Write(0); // BI_RGB
        bw.Write(imageSize);
        bw.Write(0);
        bw.Write(0);
        bw.Write(0u);
        bw.Write(0u);
        bw.Write(_bytes);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _bytes = [];
        GC.SuppressFinalize(this);
    }
}

/// <summary>Foreground F press via SendInput.</summary>
internal static class Input
{
    private const int VK_F = 0x46;

    /// <summary>Presses and releases F in whatever window has the focus.</summary>
    public static void PressF()
    {
        var inputs = new Native.INPUT[]
        {
            new() { Type = Native.INPUT_KEYBOARD, U = new Native.InputUnion { Ki = Key(VK_F, 0) } },
            new() { Type = Native.INPUT_KEYBOARD, U = new Native.InputUnion { Ki = Key(VK_F, Native.KEYEVENTF_KEYUP) } },
        };
        Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
    }

    private static Native.KEYBDINPUT Key(int vk, uint flags) =>
        new()
        {
            WVk = (ushort)vk,
            WScan = 0,
            DwFlags = flags,
            Time = 0,
            DwExtraInfo = nuint.Zero,
        };
}

/// <summary>Minimal user32 surface.</summary>
internal static class Native
{
    public const int SRCCOPY = 0x00CC0020;
    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public uint BiSize;
        public int BiWidth;
        public int BiHeight;
        public ushort BiPlanes;
        public ushort BiBitCount;
        public uint BiCompression;
        public uint BiSizeImage;
        public int BiXPelsPerMeter;
        public int BiYPelsPerMeter;
        public uint BiClrUsed;
        public uint BiClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public nuint DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public nuint DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT Mi;
        [FieldOffset(0)]
        public KEYBDINPUT Ki;
        [FieldOffset(0)]
        public HARDWAREINPUT Hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint Type;
        public InputUnion U;
    }

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(nint hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextLength(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClientRect(nint hWnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ClientToScreen(nint hWnd, ref POINT point);

    [DllImport("user32.dll")]
    public static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll")]
    public static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(nint hObject);

    [DllImport("gdi32.dll")]
    public static extern nint SelectObject(nint hdc, nint hgdiobj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(nint hdc, int x, int y, int cx, int cy, nint hdcSrc, int x1, int y1, int rop);

    [DllImport("gdi32.dll")]
    public static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("user32.dll")]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
