using Keynova.Domain.Input;
using Keynova.Presentation.Services;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Presentation;

[TestClass]
public sealed class SystemShortcutCaptureTests
{
    [TestMethod]
    public void CapturedCombinations_ReachTheRecordingOnTheUiThread()
    {
        var hotkeys = new FakeHotkeyService();
        var ui = new QueuedUiDispatcher();
        using var capture = new SystemShortcutCapture(hotkeys, ui);
        var recorded = new List<Shortcut>();

        capture.Begin(recorded.Add);
        hotkeys.Capture!(Shortcut.Parse("Win+Space"));

        Assert.IsEmpty(recorded, "nothing runs on the hook thread");
        ui.RunAll();
        Assert.AreEqual(Shortcut.Parse("Win+Space"), recorded.Single());
    }

    [TestMethod]
    public void EndingTheRecording_StopsCapturing_AndDropsLateKeys()
    {
        var hotkeys = new FakeHotkeyService();
        var ui = new QueuedUiDispatcher();
        using var capture = new SystemShortcutCapture(hotkeys, ui);
        var recorded = new List<Shortcut>();

        capture.Begin(recorded.Add);
        var hook = hotkeys.Capture!;
        hook(Shortcut.Parse("Win+Space"));
        capture.End();
        ui.RunAll();

        Assert.IsNull(hotkeys.Capture);
        Assert.IsEmpty(recorded, "a key pressed as the recording ended belongs to no recording");
    }

    [TestMethod]
    public void ANewRecording_ReplacesTheOldOne()
    {
        var hotkeys = new FakeHotkeyService();
        var ui = new QueuedUiDispatcher();
        using var capture = new SystemShortcutCapture(hotkeys, ui);
        var first = new List<Shortcut>();
        var second = new List<Shortcut>();

        capture.Begin(first.Add);
        capture.Begin(second.Add);
        hotkeys.Capture!(Shortcut.Parse("Win+K"));
        ui.RunAll();

        Assert.AreEqual(2, hotkeys.CapturesStarted);
        Assert.IsEmpty(first);
        Assert.AreEqual(Shortcut.Parse("Win+K"), second.Single());
    }

    [TestMethod]
    public void PlatformsWithoutCapture_AreANoOp()
    {
        using var hotkeys = new Keynova.Platform.Abstractions.Fallback.FallbackHotkeyService();
        using var capture = new SystemShortcutCapture(hotkeys, new ImmediateUiDispatcher());

        capture.Begin(_ => Assert.Fail("nothing is captured"));
        capture.End();
        capture.End();
    }

    private sealed class QueuedUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();

        public bool CheckAccess() => true;

        public void Post(Action action) => _queue.Enqueue(action);

        public void RunAll()
        {
            while (_queue.TryDequeue(out var action))
            {
                action();
            }
        }
    }
}
