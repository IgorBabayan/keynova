using Avalonia;
using Avalonia.Controls;
using Keynova.Application.Reminders;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Services;
using Keynova.Presentation.Views;
using Keynova.Tests.Shared;

namespace Keynova.UITests;

[TestClass]
public sealed class ReminderAlertUiTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void TheCard_AppearsWhileSomethingRings_AndGoesWhenDismissed() => HeadlessSetup.Run(async () =>
    {
        var time = new ManualTimeProvider(Start);
        using var reminders = new ReminderService(new InMemoryReminderStore(), time);
        await reminders.StartAsync();
        using var controller = new ReminderAlertController(reminders, new AvaloniaUiDispatcher(), time);

        controller.Attach();
        LauncherUi.Pump();
        Assert.IsNull(controller.Window, "no window while nothing rings");

        reminders.Add(ReminderKind.Timer, "Tea", Start.AddMinutes(3));
        reminders.Add(ReminderKind.Reminder, "Standup", Start.AddMinutes(3));
        time.Advance(TimeSpan.FromMinutes(3));
        LauncherUi.Pump();

        var window = controller.Window;
        Assert.IsNotNull(window);
        Assert.IsTrue(window.IsVisible);
        Assert.IsTrue(window.Topmost);
        Assert.IsFalse(window.ShowActivated, "never takes focus from what you're typing in");
        Assert.IsFalse(window.ShowInTaskbar);
        Assert.AreEqual(2, window.FindControl<ItemsControl>("AlertList")!.ItemCount);
        Assert.IsTrue(window.FindControl<Button>("DismissAllButton")!.IsVisible);

        reminders.Remove(reminders.Ringing[0].Id);
        LauncherUi.Pump();
        Assert.AreSame(window, controller.Window, "the same card, one item fewer");
        Assert.AreEqual(1, window.FindControl<ItemsControl>("AlertList")!.ItemCount);
        Assert.IsFalse(window.FindControl<Button>("DismissAllButton")!.IsVisible);

        window.FindControl<Button>("DismissAllButton")!.Command!.Execute(null);
        LauncherUi.Pump();
        Assert.IsNull(controller.Window, "closed and released when nothing rings");
        Assert.IsFalse(window.IsVisible);
    });

    [TestMethod]
    public void OnesAlreadyRinging_ShowWhenKeynovaStarts() => HeadlessSetup.Run(async () =>
    {
        var time = new ManualTimeProvider(Start);
        var store = new InMemoryReminderStore { Saved = [new Reminder("m", ReminderKind.Reminder, "Standup", Start.AddHours(-1), Start.AddHours(-2))] };
        using var reminders = new ReminderService(store, time);
        await reminders.StartAsync();
        using var controller = new ReminderAlertController(reminders, new AvaloniaUiDispatcher(), time);

        controller.Attach();
        LauncherUi.Pump();

        Assert.IsNotNull(controller.Window);
        Assert.AreEqual(1, controller.Window.FindControl<ItemsControl>("AlertList")!.ItemCount);
    });

    [TestMethod]
    public void TheSystemSound_PlaysOnceWhenSomethingStartsRinging() => HeadlessSetup.Run(async () =>
    {
        var time = new ManualTimeProvider(Start);
        using var reminders = new ReminderService(new InMemoryReminderStore(), time);
        await reminders.StartAsync();
        var sound = new CountingSound();
        using var controller = new ReminderAlertController(reminders, new AvaloniaUiDispatcher(), time, sound);

        controller.Attach();
        reminders.Add(ReminderKind.Timer, "Tea", Start.AddMinutes(3));
        reminders.Add(ReminderKind.Reminder, "Standup", Start.AddMinutes(3));
        reminders.Add(ReminderKind.Timer, "Pasta", Start.AddMinutes(4));
        LauncherUi.Pump();
        Assert.AreEqual(0, sound.Plays, "silent until something is due");

        time.Advance(TimeSpan.FromMinutes(3));
        LauncherUi.Pump();
        Assert.AreEqual(1, sound.Plays, "two due together ring once");

        reminders.Remove(reminders.Ringing.Single(r => r.Message == "Standup").Id);
        LauncherUi.Pump();
        Assert.AreEqual(1, sound.Plays, "dismissing one doesn't ring again for the rest");

        time.Advance(TimeSpan.FromMinutes(1));
        LauncherUi.Pump();
        Assert.AreEqual(2, sound.Plays, "a new one rings while the card is open");

        reminders.Snooze(reminders.Ringing.Single(r => r.Message == "Tea").Id);
        LauncherUi.Pump();
        Assert.AreEqual(2, sound.Plays);

        time.Advance(ReminderService.SnoozeTime);
        LauncherUi.Pump();
        Assert.AreEqual(3, sound.Plays, "a snoozed one rings again");

        reminders.DismissAll();
        LauncherUi.Pump();
        reminders.Add(ReminderKind.Timer, "Eggs", time.GetUtcNow().AddMinutes(1));
        time.Advance(TimeSpan.FromMinutes(1));
        LauncherUi.Pump();
        Assert.AreEqual(4, sound.Plays, "rings again after everything was dismissed");
    });

    [TestMethod]
    public void TheSystemSound_PlaysOnStart_ForOnesThatRangWhileKeynovaWasClosed() => HeadlessSetup.Run(async () =>
    {
        var time = new ManualTimeProvider(Start);
        var store = new InMemoryReminderStore { Saved = [new Reminder("m", ReminderKind.Reminder, "Standup", Start.AddHours(-1), Start.AddHours(-2))] };
        using var reminders = new ReminderService(store, time);
        await reminders.StartAsync();
        var sound = new CountingSound();
        using var controller = new ReminderAlertController(reminders, new AvaloniaUiDispatcher(), time, sound);

        controller.Attach();
        LauncherUi.Pump();
        LauncherUi.Pump();

        Assert.AreEqual(1, sound.Plays);
    });

    private sealed class CountingSound : IAlertSoundService
    {
        public int Plays { get; private set; }

        public bool IsSupported => true;

        public void Play() => Plays++;
    }

    [TestMethod]
    public void TheCard_SitsInTheCornerAboveTheTaskbar()
    {
        var workingArea = new PixelRect(0, 0, 1920, 1040);

        Assert.AreEqual(new PixelPoint(1920 - 360 - 16, 1040 - 200 - 16), ReminderAlertWindow.CornerPosition(workingArea, new PixelSize(360, 200), 1));
        Assert.AreEqual(new PixelPoint(3840 - 720 - 32, 2080 - 400 - 32), ReminderAlertWindow.CornerPosition(new PixelRect(0, 0, 3840, 2080), new PixelSize(720, 400), 2), "the margin scales");
        Assert.AreEqual(new PixelPoint(100, 50), ReminderAlertWindow.CornerPosition(new PixelRect(100, 50, 300, 100), new PixelSize(360, 200), 1), "never off the screen");
    }
}
