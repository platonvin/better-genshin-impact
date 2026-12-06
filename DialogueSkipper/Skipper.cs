using Fischless.GameCapture;
using Fischless.WindowsInput;
using OpenCvSharp;

namespace DialogueSkipper;

/// <summary>
/// Capture-decide-act loop: watches the game frame for dialogue UI and
/// advances it with simulated input. Pixel-watch plus simulated input only:
/// no injection, no memory reads, no OCR.
/// Done-signal is combined and language-independent: the talk gate, choice
/// presence (priority mark or bubbles), and the advance triangle. When NONE
/// of the three shows for <see cref="IdleStopTicks"/> consecutive ticks the
/// loop stops by itself, so one stuck-true signal cannot mean SPACE forever.
/// A static-talk-hash no-progress guard backs that up for latched gates.
/// </summary>
internal sealed class Skipper : IDisposable
{
    /// <summary>Loop period, matching the fork trigger throttle (200 ms).</summary>
    private const int TickMs = 200;

    /// <summary>Consecutive signal-free ticks before auto-stop (~2 s).</summary>
    private const int IdleStopTicks = 10;

    /// <summary>Acts with an identical talk-region hash before the no-progress guard fires.</summary>
    private const int NoProgressMaxActs = 150;

    /// <summary>Settle delay after each simulated input; the game samples at ~30 fps.</summary>
    private const int SettleMs = 60;

    /// <summary>Notice throttle so the console is not spammed at 5 Hz.</summary>
    private const int NoticeThrottleMs = 2000;

    /// <summary>Game window the loop is bound to.</summary>
    private nint _hWnd;

    /// <summary>BitBlt frame source bound to the game window.</summary>
    private IGameCapture? _capture;

    /// <summary>Shared simulated-input device (foreground mouse).</summary>
    private readonly InputSimulator _input = new();

    /// <summary>Template and triangle vision.</summary>
    private readonly Vision _vision;

    /// <summary>Guards running-state and counter transitions.</summary>
    private readonly object _stateLock = new();

    /// <summary>Loop worker; null until the first start.</summary>
    private Thread? _loopThread;

    /// <summary>Whether the loop currently acts on frames.</summary>
    private bool _running;

    /// <summary>Consecutive ticks with none of the three done-signals.</summary>
    private int _idleTicks;

    /// <summary>Consecutive acts with an identical talk-region hash.</summary>
    private int _sameHashActs;

    /// <summary>Talk-region hash at the previous act.</summary>
    private ulong _lastTalkHash;

    /// <summary>Whether a previous-act hash exists yet.</summary>
    private bool _hasTalkHash;

    /// <summary>Total input acts sent this session.</summary>
    private long _actsSent;

    /// <summary>Total loop ticks this session.</summary>
    private long _ticks;

    /// <summary>Last throttled notice text.</summary>
    private string? _lastNotice;

    /// <summary>When the last throttled notice was printed.</summary>
    private DateTime _lastNoticeTime = DateTime.MinValue;

    /// <summary>Whether managed resources were released.</summary>
    private bool _disposed;

    /// <summary>Creates the loop; call <see cref="Toggle"/> to arm it.</summary>
    public Skipper()
    {
        _vision = new Vision();
    }

    /// <summary>Whether the loop currently acts on frames.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
            {
                return _running;
            }
        }
    }

    /// <summary>Total input acts sent this session.</summary>
    public long ActsSent
    {
        get
        {
            lock (_stateLock)
            {
                return _actsSent;
            }
        }
    }

    /// <summary>Total loop ticks this session.</summary>
    public long Ticks
    {
        get
        {
            lock (_stateLock)
            {
                return _ticks;
            }
        }
    }

    /// <summary>
    /// Toggles between skipping and paused. Re-arming re-resolves the game
    /// window, rebinds capture and resets both stop guards.
    /// </summary>
    public void Toggle()
    {
        lock (_stateLock)
        {
            if (_running)
            {
                _running = false;
                Console.WriteLine("[DialogueSkipper] Paused. Press F10 to resume, F12 to exit.");
                return;
            }

            var hWnd = GameWindow.FindGameWindow();
            if (hWnd == nint.Zero)
            {
                Console.WriteLine("[DialogueSkipper] Game window not found (YuanShen / GenshinImpact). Start the game first.");
                return;
            }

            _hWnd = hWnd;
            RestartCapture();
            _idleTicks = 0;
            _sameHashActs = 0;
            _hasTalkHash = false;
            _running = true;
            EnsureLoopThread();
            Console.WriteLine("[DialogueSkipper] Skipping. First choice option is always picked.");
        }
    }

    /// <summary>Stops the loop and releases capture and vision.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_stateLock)
        {
            _running = false;
        }

        _capture?.Stop();
        _capture?.Dispose();
        _capture = null;
        _vision.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Rebinds BitBlt capture to the current game window.</summary>
    private void RestartCapture()
    {
        _capture?.Stop();
        _capture?.Dispose();
        _capture = GameCaptureFactory.Create(CaptureModes.BitBlt);

        // The key must exist or BitBltCapture.Start returns without binding;
        // false keeps it from touching the Win11 registry value.
        _capture.Start(_hWnd, new Dictionary<string, object> { ["autoFixWin11BitBlt"] = false });
    }

    /// <summary>Starts the worker thread once; it idles while paused.</summary>
    private void EnsureLoopThread()
    {
        if (_loopThread is not null)
        {
            return;
        }

        _loopThread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "DialogueSkipper loop",
        };
        _loopThread.Start();
    }

    /// <summary>Worker: one capture-decide-act pass per <see cref="TickMs"/>.</summary>
    private void Loop()
    {
        while (!_disposed)
        {
            try
            {
                bool running;
                lock (_stateLock)
                {
                    running = _running;
                }

                if (running)
                {
                    Tick();
                }
            }
            catch (Exception ex)
            {
                Notice($"Loop error (continuing): {ex.Message}");
            }

            // Humanizer jitter (borrowed from 1hubert/genshin-dialogue-autoskip):
            // a fixed 200ms period is machine-perfect; ±40ms is not.
            Thread.Sleep(TickMs + Random.Shared.Next(-40, 41));
        }
    }

    /// <summary>
    /// One pass: foreground check, capture, combined done-signal, then at
    /// most one input act. Priority first, topmost bubble second, background
    /// SPACE for plain dialogue lines.
    /// </summary>
    private void Tick()
    {
        lock (_stateLock)
        {
            _ticks++;
        }

        // Hold Alt anywhere to suspend without pausing the loop.
        if (GameWindow.IsAltHeld())
        {
            Notice("Suspended while Alt is held.");
            return;
        }

        if (_hWnd == nint.Zero)
        {
            StopRunning("Game window handle was lost. Press F10 to re-arm.");
            return;
        }

        // Foreground discipline: never blind-click. Background SPACE would
        // still land, but a tick that cannot click must not act at all.
        if (!GameWindow.IsForeground(_hWnd))
        {
            Notice("Game is not in the foreground - tick skipped (no blind clicks).");
            return;
        }

        using var frame = _capture?.Capture();
        if (frame is null || frame.Frame.Empty())
        {
            Notice("Capture returned no frame - retrying.");
            return;
        }

        // Loading screens are blank white: wait them out without touching the
        // idle counter, so a load between scenes never reads as "dialogue done".
        if (Vision.IsLoadingScreen(frame.Frame))
        {
            Notice("Loading screen - waiting (idle counter held).");
            return;
        }

        using var gray = frame.Frame.CvtColor(ColorConversionCodes.BGR2GRAY);
        var inTalk = _vision.TryFindTalkGate(gray, out _);
        var hasPriority = _vision.TryFindPriority(gray, out var priorityRect);
        var options = _vision.FindOptions(gray);
        var hasTriangle = _vision.TryFindAdvanceTriangle(frame.Frame);

        // Combined done-signal: any one of the three means dialogue is on screen.
        if (!inTalk && !hasPriority && options.Count == 0 && !hasTriangle)
        {
            lock (_stateLock)
            {
                _idleTicks++;
                if (_idleTicks >= IdleStopTicks)
                {
                    StopRunning("No dialogue UI for ~2s - dialogue is done. Press F10 to re-arm.");
                    return;
                }
            }

            return;
        }

        lock (_stateLock)
        {
            _idleTicks = 0;
        }

        if (hasPriority)
        {
            ClickRect(frame, priorityRect, "priority mark");
        }
        else if (options.Count > 0)
        {
            ClickRect(frame, options[0], "first option");
        }
        else
        {
            GameWindow.PostBackgroundSpace(_hWnd);
            AfterAct(gray, "advance (SPACE)");
        }

        Thread.Sleep(SettleMs);
    }

    /// <summary>Foreground-clicks a frame rect mapped to screen coordinates.</summary>
    /// <param name="frame">Capture carrying the screen origin.</param>
    /// <param name="rect">Target rect in frame coordinates.</param>
    /// <param name="what">Short log label.</param>
    private void ClickRect(GameCaptureFrame frame, Rect rect, string what)
    {
        var origin = frame.CaptureRect;
        if (origin is null)
        {
            Notice("Capture origin unknown - click skipped (no blind clicks).");
            return;
        }

        var x = origin.Value.Left + rect.X + rect.Width / 2;
        var y = origin.Value.Top + rect.Y + rect.Height / 2;
        GameWindow.ForegroundClick(x, y, _input);

        using var gray = frame.Frame.CvtColor(ColorConversionCodes.BGR2GRAY);
        AfterAct(gray, $"click {what} @({x},{y})");
    }

    /// <summary>
    /// Books one input act: resets the idle counter, advances the
    /// static-hash no-progress guard, and stops on a latched gate.
    /// </summary>
    /// <param name="gray">Grayscale capture taken with the act.</param>
    /// <param name="what">Short log label.</param>
    private void AfterAct(Mat gray, string what)
    {
        var hash = _vision.HashTalkRegion(gray);
        lock (_stateLock)
        {
            _actsSent++;
            if (_hasTalkHash && hash == _lastTalkHash)
            {
                _sameHashActs++;
            }
            else
            {
                _sameHashActs = 0;
            }

            _lastTalkHash = hash;
            _hasTalkHash = true;
            if (_sameHashActs >= NoProgressMaxActs)
            {
                StopRunning($"No progress after {NoProgressMaxActs} acts (talk region frozen) - stopped. Press F10 to re-arm.");
                return;
            }
        }

        Console.WriteLine($"[DialogueSkipper] {what}");
    }

    /// <summary>Stops the loop with a reason; re-arm with F10.</summary>
    /// <param name="reason">Message printed to the console.</param>
    private void StopRunning(string reason)
    {
        lock (_stateLock)
        {
            _running = false;
        }

        Console.WriteLine($"[DialogueSkipper] {reason}");
    }

    /// <summary>Prints a notice at most once per throttle window.</summary>
    /// <param name="message">Notice text.</param>
    private void Notice(string message)
    {
        var now = DateTime.Now;
        lock (_stateLock)
        {
            if (string.Equals(message, _lastNotice, StringComparison.Ordinal)
                && (now - _lastNoticeTime).TotalMilliseconds < NoticeThrottleMs)
            {
                return;
            }

            _lastNotice = message;
            _lastNoticeTime = now;
        }

        Console.WriteLine($"[DialogueSkipper] {message}");
    }
}
