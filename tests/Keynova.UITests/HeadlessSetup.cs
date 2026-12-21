using Avalonia;
using Avalonia.Headless;
using Keynova.Presentation;

[assembly: DoNotParallelize]

namespace Keynova.UITests;

public static class TestAppBuilder
{
    // Skia rendering (not the null renderer) so frames can be captured for visual regression tests.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
}

[TestClass]
public static class HeadlessSetup
{
    private static HeadlessUnitTestSession? _session;

    public static HeadlessUnitTestSession Session => _session ?? throw new InvalidOperationException("Headless session not started.");

    [AssemblyInitialize]
    public static void Start(TestContext context) => _session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));

    [AssemblyCleanup]
    public static void Stop() => _session?.Dispose();

    /// <summary>Runs <paramref name="test"/> on the Avalonia UI thread.</summary>
    public static void Run(Action test) => Session.Dispatch(test, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>
    /// Runs an asynchronous <paramref name="test"/> on the Avalonia UI thread and waits for all of it. The session
    /// only waits for a test that returns a <see cref="Task{TResult}"/>: handed a plain <see cref="Task"/> it returns
    /// at the first await, and everything after it (assertions included) would never count.
    /// </summary>
    public static void Run(Func<Task> test) => Session.Dispatch(
        async () =>
        {
            await test();
            return true;
        },
        CancellationToken.None).GetAwaiter().GetResult();
}
