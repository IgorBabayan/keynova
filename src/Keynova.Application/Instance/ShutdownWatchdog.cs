namespace Keynova.Application.Instance;

/// <summary>
/// Ends the process when quitting takes too long. A Keynova stuck half-way through its shutdown has no tray icon and
/// no shortcuts but still holds the single-instance lock, so no other Keynova could start until it is ended by hand.
/// Costs nothing until it is armed.
/// </summary>
public sealed class ShutdownWatchdog(TimeSpan limit, Action terminate)
{
    /// <summary>
    /// Longer than saving pending data may take (5 s), and short enough that Keynova and then its administrator helper
    /// are gone before the Windows setup stops waiting for them (WindowsPackaging.QuitWaitSteps).
    /// </summary>
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(6);

    private int _armed;

    /// <summary>Starts the countdown; only the first call counts. A normal exit simply ends it with the process.</summary>
    public void Arm()
    {
        if (Interlocked.Exchange(ref _armed, 1) != 0)
        {
            return;
        }

        // Its own thread: a shutdown can be stuck because the thread pool is.
        new Thread(() =>
        {
            Thread.Sleep(limit);
            terminate();
        })
        {
            IsBackground = true,
            Name = "Keynova shutdown watchdog",
        }.Start();
    }
}
