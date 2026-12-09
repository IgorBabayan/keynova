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

    public static void Run(Func<Task> test) => Session.Dispatch(test, CancellationToken.None).GetAwaiter().GetResult();
}
