namespace DialogueSkipper;

/// <summary>
/// Console entry point: banner, start, wait for Ctrl+C or window close.
/// There are deliberately NO hotkeys: global registration can silently fail
/// (key already taken elsewhere) and leave a dead tool behind. Running the
/// exe IS the on-switch; closing the window (or Ctrl+C) IS the off-switch.
/// Failures print and wait for a key instead of flashing past.
/// </summary>
internal static class Program
{
    /// <summary>Entry point. Never launches or drives the game by itself.</summary>
    public static void Main()
    {
        Console.Title = "DialogueSkipper";
        Console.WriteLine("DialogueSkipper - Genshin dialogue F-spammer (pixel-watch + simulated input).");
        Console.WriteLine("While this runs AND the game is in the foreground AND dialogue is on screen, it spams F.");
        Console.WriteLine("Close this window (or Ctrl+C) to stop. Hold Alt (anywhere) to suspend.");
        Console.WriteLine("Run as admin: the game runs elevated, otherwise input is ignored.");
        Console.WriteLine();

        Skipper? skipper = null;
        try
        {
            skipper = new Skipper();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DialogueSkipper] Startup failed: {ex.Message}");
            Console.WriteLine("[DialogueSkipper] Make sure Assets/*.png shipped next to DialogueSkipper.exe.");
            Console.WriteLine("[DialogueSkipper] Press any key to exit.");
            Console.ReadKey(intercept: true);
            return;
        }

        using (skipper)
        {
            skipper.Start();
            using var done = new ManualResetEventSlim(false);
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                done.Set();
            };
            done.Wait();
        }

        Console.WriteLine($"[DialogueSkipper] Bye. Ticks: {skipper.Ticks}, F presses sent: {skipper.ActsSent}.");
    }
}
