using Fischless.GameCapture;
using Fischless.WindowsInput;
using OpenCvSharp;
using Vanara.PInvoke;

namespace DialogueSkipper;

/// <summary>
/// Capture-decide-act loop: watches the game frame for dialogue UI and spams
/// F while any of it is visible. Pixel-watch plus simulated input only:
/// no injection, no memory reads, no OCR, no clicks.
/// Done = NONE of the three done-signals visible: the talk gate, choice
/// presence (priority mark or bubbles), or the advance triangle. The end of
/// one dialogue just quiets the loop until the next one starts; a frozen
/// talk region (150 acts, identical hash) stops it as broken.
/// </summary>
internal sealed class Skipper : IDisposable
{
    /// <summary>Loop period, matching the fork trigger throttle (200 ms).</summary>
    private const int TickMs = 200;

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

    /// <summary>Shared simulated-input device (foreground keyboard).</summary>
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

    /// <summary>Whether a dialogue was on screen at the previous tick.</summary>
    private bool _inDialogue;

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
    /// Starts watching: resolves the game window, binds capture and starts
    /// the loop. If the game is not running yet it keeps waiting for it.
    /// There is no pause key: closing the console (or Ctrl+C) stops everything.
    /// </summary>
    public void Start()
    {
        lock (_stateLock)
        {
            _idleTicks = 0;
            _sameHashActs = 0;
            _hasTalkHash = false;
            _inDialogue = false;
            _running = true;
            EnsureLoopThread();
        }

        Console.WriteLine("[DialogueSkipper] Watching. Start or resume any dialogue in the game.");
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

        // Bind (or rebind) the game window lazily so the tool can be started
        // before the game. Throttled notice instead of spam.
        if (_hWnd == nint.Zero)
        {
            var found = GameWindow.FindGameWindow();
            if (found == nint.Zero)
            {
                Notice("Game window not found (YuanShen / GenshinImpact) - waiting for the game.");
                return;
            }

            _hWnd = found;
            RestartCapture();
            Notice("Game window found - watching.");
        }

        // Foreground discipline: never blind-press. F goes to the focused
        // window, so a tick without game foreground must not act at all.
        if (!GameWindow.IsForeground(_hWnd))
        {
            Notice("Game is not in the foreground - tick skipped (no blind presses).");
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
        // No auto-stop here on purpose: the tool watches all session, so the
        // end of one dialogue just quiets it until the next one starts.
        if (!inTalk && !hasPriority && options.Count == 0 && !hasTriangle)
        {
            lock (_stateLock)
            {
                if (_inDialogue)
                {
                    _inDialogue = false;
                    Console.WriteLine("[DialogueSkipper] Dialogue done - watching for the next one.");
                }

                _idleTicks = 0;
                _sameHashActs = 0;
                _hasTalkHash = false;
            }

            return;
        }

        lock (_stateLock)
        {
            _idleTicks = 0;
            if (!_inDialogue)
            {
                _inDialogue = true;
                Console.WriteLine("[DialogueSkipper] Dialogue detected - spamming F.");
            }
        }

        // Dumb by design: one F press per tick advances lines and confirms
        // the default-highlighted choice. No clicks, no reading.
        _input.Keyboard.KeyPress(User32.VK.VK_F);
        AfterAct(gray, "F");

        Thread.Sleep(SettleMs);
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
                StopRunning($"No progress after {NoProgressMaxActs} F presses (talk region frozen) - stopped as broken. Restart the tool to try again.");
                return;
            }
        }

        Console.WriteLine($"[DialogueSkipper] {what}");
    }

    /// <summary>
    /// Diagnostic: captures one frame through the real pipeline and saves it.
    /// </summary>
    /// <param name="path">Destination PNG path.</param>
    /// <returns>True when a non-empty frame was saved.</returns>
    public bool TrySaveShot(string path)
    {
        var hWnd = GameWindow.FindGameWindow();
        if (hWnd == nint.Zero)
        {
            Console.WriteLine("[DialogueSkipper] Game window not found (YuanShen / GenshinImpact).");
            return false;
        }

        _hWnd = hWnd;
        RestartCapture();
        using var frame = _capture?.Capture();
        if (frame is null || frame.Frame.Empty())
        {
            Console.WriteLine("[DialogueSkipper] Capture returned no usable frame.");
            return false;
        }

        Console.WriteLine($"[DialogueSkipper] Frame: {frame.Frame.Width}x{frame.Frame.Height}.");
        Cv2.ImWrite(path, frame.Frame);
        return true;
    }

    /// <summary>Stops the loop with a reason; restart the tool to run again.</summary>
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
