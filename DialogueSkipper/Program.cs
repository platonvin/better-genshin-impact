using System.Windows.Forms;
using Fischless.HotkeyCapture;
using Vanara.PInvoke;

namespace DialogueSkipper;

/// <summary>
/// Console entry point: banner, global hotkeys (F10 toggle, F12 exit),
/// lifecycle and shutdown summary. The skipper loop itself lives in
/// <see cref="Skipper"/>; this class only wires keys to it.
/// </summary>
internal static class Program
{
    /// <summary>Skipper owned for the whole session.</summary>
    private static Skipper? _skipper;

    /// <summary>Signalled by F12 (or console fallback) to shut down.</summary>
    private static readonly ManualResetEventSlim _exit = new(false);

    /// <summary>Global-hotkey hook; null when registration failed.</summary>
    private static HotkeyHook? _hook;

    /// <summary>Entry point. Never launches or drives the game by itself.</summary>
    public static void Main()
    {
        Console.Title = "DialogueSkipper";
        Console.WriteLine("DialogueSkipper - English Genshin dialogue skipper (pixel-watch + simulated input).");
        Console.WriteLine("Advance regular dialogue, always pick the FIRST choice option, auto-stop when done.");
        Console.WriteLine("Hotkeys: F10 = start/pause, F12 = exit, hold Alt = suspend. Run as admin: the game runs elevated.");
        Console.WriteLine();

        try
        {
            _skipper = new Skipper();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DialogueSkipper] Startup failed: {ex.Message}");
            Console.WriteLine("[DialogueSkipper] Make sure Assets/*.png shipped next to DialogueSkipper.exe.");
            Environment.Exit(1);
            return;
        }

        if (!TryStartGlobalHotkeys())
        {
            Console.WriteLine("[DialogueSkipper] Global hotkeys unavailable - using console keys (console must be focused).");
            RunConsoleFallback();
            Shutdown();
            return;
        }

        Console.WriteLine("[DialogueSkipper] Bring the game to the foreground, start a dialogue, then press F10.");
        _exit.Wait();
        Shutdown();
    }

    /// <summary>
    /// Handles a global hotkey press on the pump thread: F10 toggles the
    /// loop (and re-arms it after an auto-stop), F12 requests shutdown.
    /// </summary>
    /// <param name="sender">Hook source.</param>
    /// <param name="e">Pressed key.</param>
    private static void OnGlobalKey(object? sender, KeyPressedEventArgs e)
    {
        if (e.Key == Keys.F10)
        {
            _skipper?.Toggle();
        }
        else if (e.Key == Keys.F12)
        {
            _exit.Set();
        }
    }

    /// <summary>
    /// Registers F10/F12 globally on a background STA thread with its own
    /// message pump, so the keys work while the game has the focus.
    /// </summary>
    /// <returns>True when both hotkeys registered.</returns>
    private static bool TryStartGlobalHotkeys()
    {
        try
        {
            var ready = new ManualResetEventSlim(false);
            Exception? failure = null;
            var pump = new Thread(() =>
            {
                try
                {
                    _hook = new HotkeyHook();
                    _hook.RegisterHotKey(User32.HotKeyModifiers.MOD_NONE, Keys.F10);
                    _hook.RegisterHotKey(User32.HotKeyModifiers.MOD_NONE, Keys.F12);
                    _hook.KeyPressed += OnGlobalKey;
                    ready.Set();
                    Application.Run();
                }
                catch (Exception ex)
                {
                    failure = ex;
                    ready.Set();
                }
            })
            {
                IsBackground = true,
                Name = "DialogueSkipper hotkeys",
            };
            pump.SetApartmentState(ApartmentState.STA);
            pump.Start();
            ready.Wait();

            if (failure is not null)
            {
                Console.WriteLine($"[DialogueSkipper] Hotkey registration failed: {failure.Message}");
                _hook?.Dispose();
                _hook = null;
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DialogueSkipper] Hotkey thread failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Console-key fallback when global registration fails: F10 toggles,
    /// F12 exits. Only works while this console has the focus.
    /// </summary>
    private static void RunConsoleFallback()
    {
        Console.WriteLine("[DialogueSkipper] Press F10 to start/pause, F12 to exit.");
        while (true)
        {
            var key = Console.ReadKey(intercept: true).Key;
            if (key == ConsoleKey.F10)
            {
                _skipper?.Toggle();
            }
            else if (key == ConsoleKey.F12)
            {
                break;
            }
        }
    }

    /// <summary>Stops input, releases hooks and prints the session summary.</summary>
    private static void Shutdown()
    {
        var acts = _skipper?.ActsSent ?? 0;
        var ticks = _skipper?.Ticks ?? 0;
        _skipper?.Dispose();
        _skipper = null;

        try
        {
            _hook?.Dispose();
        }
        catch
        {
            // Shutdown path: hook release must not fail the exit.
        }

        _hook = null;
        Application.ExitThread();

        Console.WriteLine($"[DialogueSkipper] Bye. Ticks: {ticks}, input acts sent: {acts}.");
    }
}
