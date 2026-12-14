using Avalonia.Threading;
using Keynova.Presentation.Services;

namespace Keynova.UITests;

[TestClass]
public sealed class UiDispatcherTests
{
    [TestMethod]
    public void WorkPostedFromABackgroundThread_RunsOnTheUiThread() => HeadlessSetup.Run(() =>
    {
        var ui = new AvaloniaUiDispatcher();
        var uiThread = Environment.CurrentManagedThreadId;
        int? ranOn = null;

        // A dedicated thread: a waited-on Task.Run can be inlined on the UI thread.
        var accessFromBackground = true;
        var background = new Thread(() =>
        {
            accessFromBackground = ui.CheckAccess();
            ui.Post(() => ranOn = Environment.CurrentManagedThreadId);
        });
        background.Start();
        background.Join();
        LauncherUi.Pump();

        Assert.IsTrue(ui.CheckAccess());
        Assert.IsFalse(accessFromBackground);
        Assert.AreEqual(uiThread, ranOn);
    });

    [TestMethod]
    public void LateWorkAfterItsUiThreadIsGone_DoesNotClaimAnotherThreadAsTheUiThread()
    {
        AvaloniaUiDispatcher? ui = null;
        HeadlessSetup.Run(() => ui = new AvaloniaUiDispatcher());

        // Between tests the headless session has no UI thread; work that finishes late must not make its own thread one.
        Assert.IsFalse(ui!.CheckAccess());
        ui.Post(() => Assert.Fail("posted to a UI thread that no longer exists"));

        HeadlessSetup.Run(() => Assert.IsTrue(new AvaloniaUiDispatcher().CheckAccess()));
    }

    [TestMethod]
    public void CreatingItOffTheUiThread_DoesNotMakeThatThreadAUiThread()
    {
        // As when the host's services are resolved without a UI: a dispatcher made here would never be pumped.
        HeadlessSetup.Run(() => { });
        Dispatcher? created = null;
        var background = new Thread(() =>
        {
            _ = new AvaloniaUiDispatcher();
            created = Dispatcher.FromThread(Thread.CurrentThread);
        });
        background.Start();
        background.Join();

        Assert.IsNull(created);
    }
}
