using System.Globalization;
using Keynova.Application.Reminders;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Infrastructure.Reminders;
using Keynova.Presentation.ViewModels;
using Keynova.Tests.Shared;

namespace Keynova.UnitTests.Reminders;

[TestClass]
public sealed class ReminderParserTests
{
    // Friday 11 December 2026, 14:00 in Kyiv.
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 14, 0, 0, TimeSpan.FromHours(2));
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    [TestMethod]
    [DataRow("25m", 25 * 60, "25 min timer")]
    [DataRow("25", 25 * 60, "25 min timer")]
    [DataRow("25 min", 25 * 60, "25 min timer")]
    [DataRow("1h30m", 90 * 60, "1 h 30 min timer")]
    [DataRow("1h 30m", 90 * 60, "1 h 30 min timer")]
    [DataRow("1.5h", 90 * 60, "1 h 30 min timer")]
    [DataRow("90s", 90, "1 min 30 s timer")]
    [DataRow("2 hours", 2 * 3600, "2 h timer")]
    [DataRow("10 min tea", 10 * 60, "tea")]
    [DataRow("10m for tea", 10 * 60, "tea")]
    [DataRow("tea 3m", 3 * 60, "tea")]
    [DataRow("1,5 h", 90 * 60, "1 h 30 min timer")]
    public void Timers_AreRead(string text, int seconds, string message)
    {
        Assert.IsTrue(ReminderParser.TryParseTimer(text, Now, out var request), text);

        Assert.AreEqual(Now.AddSeconds(seconds), request.DueAt);
        Assert.AreEqual(message, request.Message);
        Assert.AreEqual(ReminderKind.Timer, request.Kind);
        StringAssert.StartsWith(request.When, "in ");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("tea")]
    [DataRow("0m")]
    [DataRow("40 days")]
    [DataRow("m25")]
    public void NotATimer(string text)
    {
        Assert.IsFalse(ReminderParser.TryParseTimer(text, Now, out _), text);
    }

    [TestMethod]
    [DataRow("15:00 standup", "2026-12-11T15:00", "Standup", "today at 15:00")]
    [DataRow("at 15:00 standup", "2026-12-11T15:00", "Standup", "today at 15:00")]
    [DataRow("me at 3pm to call mom", "2026-12-11T15:00", "Call mom", "today at 15:00")]
    [DataRow("3:30 pm review", "2026-12-11T15:30", "Review", "today at 15:30")]
    [DataRow("9 dentist", "2026-12-12T09:00", "Dentist", "tomorrow at 09:00")]
    [DataRow("me in 10m to call mom", "2026-12-11T14:10", "Call mom", "in 10 min")]
    [DataRow("5 min stretch", "2026-12-11T14:05", "Stretch", "in 5 min")]
    [DataRow("tomorrow at 9am dentist", "2026-12-12T09:00", "Dentist", "tomorrow at 09:00")]
    [DataRow("me to stretch in 1 hour", "2026-12-11T15:00", "Stretch", "in 1 h")]
    [DataRow("me to call mom at 3pm", "2026-12-11T15:00", "Call mom", "today at 15:00")]
    [DataRow("me to buy 2 apples in 10 min", "2026-12-11T14:10", "Buy 2 apples", "in 10 min")]
    [DataRow("12am backup", "2026-12-12T00:00", "Backup", "tomorrow at 00:00")]
    [DataRow("16.45 train", "2026-12-11T16:45", "Train", "today at 16:45")]
    [DataRow("in 2 days renew", "2026-12-13T14:00", "Renew", "in 2 d")]
    [DataRow("15:00", "2026-12-11T15:00", "Reminder", "today at 15:00")]
    public void Reminders_AreRead(string text, string due, string message, string when)
    {
        Assert.IsTrue(ReminderParser.TryParseReminder(text, Now, Culture, out var request), text);

        Assert.AreEqual(new DateTimeOffset(DateTime.Parse(due, CultureInfo.InvariantCulture), Now.Offset), request.DueAt, text);
        Assert.AreEqual(message, request.Message);
        Assert.AreEqual(when, request.When);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("me")]
    [DataRow("standup")]
    [DataRow("25:00 x")]
    [DataRow("13pm x")]
    [DataRow("today at 9 standup")]
    [DataRow("in soon")]
    public void NotAReminder(string text)
    {
        Assert.IsFalse(ReminderParser.TryParseReminder(text, Now, Culture, out _), text);
    }

    [TestMethod]
    public void LaterDays_SayTheDay()
    {
        Assert.AreEqual("Mon 14 Dec at 09:00", ReminderFormat.Moment(new DateTimeOffset(2026, 12, 14, 9, 0, 0, Now.Offset), Now, Culture));
    }

    [TestMethod]
    [DataRow(0, "now")]
    [DataRow(30, "in less than a minute")]
    [DataRow(61, "in 2 min")]
    [DataRow(3900, "in 1 h 5 min")]
    public void TheTimeLeft_ReadsNaturally(int seconds, string expected)
    {
        Assert.AreEqual(expected, ReminderFormat.Remaining(Now.AddSeconds(seconds), Now));
    }
}

[TestClass]
public sealed class ReminderServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Start);
    private readonly InMemoryReminderStore _store = new();

    private ReminderService Service() => new(_store, _time);

    [TestMethod]
    public async Task ATimer_RingsWhenItsTimeComes()
    {
        using var service = Service();
        await service.StartAsync();
        var changes = 0;
        service.Changed += (_, _) => changes++;

        var tea = service.Add(ReminderKind.Timer, "Tea", Start.AddMinutes(3));
        Assert.AreEqual(1, changes);

        _time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(59));
        Assert.AreEqual(0, service.Ringing.Count, "not a second early");

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(tea.Id, service.Ringing.Single().Id);
        Assert.AreEqual(2, changes);
        await service.WhenSavedAsync();
        Assert.IsTrue(_store.Saved.Single().IsRinging, "still ringing after a restart");
        Assert.AreEqual(0, _time.ActiveTimers, "nothing left to wait for");
    }

    [TestMethod]
    public async Task TheClock_IsCheckedAtLeastEvery30Seconds()
    {
        using var service = Service();
        await service.StartAsync();

        service.Add(ReminderKind.Reminder, "Later", Start.AddHours(2));

        Assert.AreEqual(1, _time.ActiveTimers);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(1, _time.ActiveTimers, "a new short wait after each check, so sleep or a changed clock can't delay it long");
    }

    [TestMethod]
    public async Task Snooze_RingsAgainLater_AndDismiss_RemovesIt()
    {
        using var service = Service();
        await service.StartAsync();
        var timer = service.Add(ReminderKind.Timer, "Tea", Start.AddMinutes(1));
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.IsTrue(service.Snooze(timer.Id));
        Assert.AreEqual(0, service.Ringing.Count);
        Assert.AreEqual(Start.AddMinutes(1) + ReminderService.SnoozeTime, service.All.Single().DueAt);

        _time.Advance(ReminderService.SnoozeTime);
        Assert.AreEqual(1, service.Ringing.Count);

        Assert.IsTrue(service.Remove(timer.Id));
        Assert.AreEqual(0, service.All.Count);
        Assert.IsFalse(service.Remove(timer.Id));
        Assert.IsFalse(service.Snooze(timer.Id));
    }

    [TestMethod]
    public async Task DismissAll_KeepsTheOnesStillComing()
    {
        using var service = Service();
        await service.StartAsync();
        service.Add(ReminderKind.Timer, "A", Start.AddMinutes(1));
        service.Add(ReminderKind.Timer, "B", Start.AddMinutes(1));
        service.Add(ReminderKind.Reminder, "Later", Start.AddHours(1));
        _time.Advance(TimeSpan.FromMinutes(1));

        service.DismissAll();

        Assert.AreEqual("Later", service.All.Single().Message);
    }

    [TestMethod]
    public async Task OnesDueWhileKeynovaWasClosed_RingAtStart()
    {
        _store.Saved =
        [
            new("missed", ReminderKind.Reminder, "Standup", Start.AddHours(-1), Start.AddHours(-2)),
            new("later", ReminderKind.Timer, "Tea", Start.AddMinutes(5), Start.AddMinutes(-5)),
        ];
        using var service = Service();

        await service.StartAsync();

        Assert.AreEqual("missed", service.Ringing.Single().Id);
        Assert.AreEqual(2, service.All.Count);
        Assert.AreEqual("missed", service.All[0].Id, "soonest first");
    }

    [TestMethod]
    public async Task ChangesMadeWhileLoading_AreKept()
    {
        _store.Saved = [new("old", ReminderKind.Reminder, "Old", Start.AddHours(1), Start)];
        using var service = Service();

        service.Add(ReminderKind.Timer, "New", Start.AddMinutes(5));
        service.Remove("old");
        await service.StartAsync();

        Assert.AreEqual("New", service.All.Single().Message, "added stays; removed before it was loaded stays removed");
    }

    [TestMethod]
    public async Task Limits_AreExplained()
    {
        using var service = Service();
        await service.StartAsync();

        Assert.ThrowsExactly<InvalidOperationException>(() => service.Add(ReminderKind.Reminder, "Far", Start.AddDays(40)));
        for (var i = 0; i < ReminderService.MaxReminders; i++)
        {
            service.Add(ReminderKind.Timer, $"T{i}", Start.AddHours(1));
        }

        var error = Assert.ThrowsExactly<InvalidOperationException>(() => service.Add(ReminderKind.Timer, "One more", Start.AddHours(1)));
        StringAssert.Contains(error.Message, "Cancel some");
        using var other = new ReminderService(new InMemoryReminderStore(), _time);
        Assert.AreEqual("Reminder", other.Add(ReminderKind.Reminder, "  ", Start.AddHours(1)).Message, "a reminder always says something");
    }

    [TestMethod]
    public async Task AFailedSave_DoesntStopIt()
    {
        _store.FailSave = new IOException("disk full");
        using var service = Service();
        await service.StartAsync();

        service.Add(ReminderKind.Timer, "Tea", Start.AddMinutes(1));
        await service.WhenSavedAsync();
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.AreEqual(1, service.Ringing.Count);
    }

    [TestMethod]
    public async Task AfterDispose_NothingRings()
    {
        var service = Service();
        await service.StartAsync();
        service.Add(ReminderKind.Timer, "Tea", Start.AddMinutes(1));

        service.Dispose();
        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.AreEqual(0, service.Ringing.Count);
    }
}

[TestClass]
public sealed class JsonReminderStoreTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "keynova-tests", Guid.NewGuid().ToString("N"), JsonReminderStore.FileName);

    [TestMethod]
    public async Task Reminders_RoundTrip()
    {
        var file = TempFile();
        var store = new JsonReminderStore(file);
        Reminder[] reminders =
        [
            new("a", ReminderKind.Timer, "Tea — чай", new DateTimeOffset(2026, 12, 11, 12, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero), IsRinging: true),
            new("b", ReminderKind.Reminder, "Standup", new DateTimeOffset(2026, 12, 12, 7, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero)),
        ];

        Assert.AreEqual(0, (await store.LoadAsync(CancellationToken.None)).Count, "no file yet");
        await store.SaveAsync(reminders, CancellationToken.None);

        CollectionAssert.AreEqual(reminders, (await new JsonReminderStore(file).LoadAsync(CancellationToken.None)).ToArray());
        Assert.IsFalse(File.Exists(file + ".tmp"));
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
    }

    [TestMethod]
    public void BrokenEntries_AreSkipped_AndAnotherFileIsRefused()
    {
        var parsed = JsonReminderStore.Parse("""
            {"reminders":[
              {"id":"ok","kind":"timer","message":"Tea","dueAt":"2026-12-11T12:30:00Z","createdAt":"2026-12-11T12:00:00Z"},
              {"id":"","kind":"timer","message":"No id","dueAt":"2026-12-11T12:30:00Z","createdAt":"2026-12-11T12:00:00Z"},
              {"id":"bad-date","message":"x","dueAt":"soon","createdAt":"2026-12-11T12:00:00Z"},
              42
            ]}
            """u8);

        Assert.AreEqual("ok", parsed.Single().Id);
        Assert.ThrowsExactly<FormatException>(() => JsonReminderStore.Parse("""{"other":1}"""u8));
        Assert.ThrowsExactly<FormatException>(() => JsonReminderStore.Parse("not json"u8));
    }
}

[TestClass]
public sealed class ReminderLauncherTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Start);
    private readonly ReminderService _service;

    public ReminderLauncherTests()
    {
        _service = new ReminderService(new InMemoryReminderStore(), _time);
        _service.StartAsync().GetAwaiter().GetResult();
    }

    private ReminderProvider Provider() => new(_service, _time, CultureInfo.InvariantCulture);

    [TestMethod]
    public async Task TypingATimer_OffersToStartIt()
    {
        var row = Provider().GetResults("timer 25m").Single();

        Assert.AreEqual(InlinePlacement.Top, row.Placement);
        Assert.AreEqual("Start a 25 min timer", row.Item.Title);
        Assert.AreEqual("Rings today at 12:25", row.Item.Subtitle);
        Assert.AreEqual(0, _service.All.Count, "nothing is set until it's chosen");

        var result = await row.Item.Actions.Single().Execute(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Success, result.Status);
        StringAssert.Contains(result.Message, "12:25");
        Assert.AreEqual(Start.AddMinutes(25), _service.All.Single().DueAt);
    }

    [TestMethod]
    public void LabelledTimersAndReminders_ReadWell()
    {
        Assert.AreEqual("Start a 10 min timer: tea", Provider().GetResults("Timer 10 min tea").Single().Item.Title);
        var reminder = Provider().GetResults("remind me at 3pm to call mom").Single().Item;
        Assert.AreEqual("Remind me: Call mom", reminder.Title);
        Assert.AreEqual("Today at 15:00", reminder.Subtitle);
        Assert.AreEqual("Remind me: Standup", Provider().GetResults("reminder 15:00 standup").Single().Item.Title);
    }

    [TestMethod]
    [DataRow("timer")]
    [DataRow("timer tea")]
    [DataRow("remind")]
    [DataRow("remind me something")]
    public void HalfTyped_GetsAHintBelowTheResults(string query)
    {
        var hint = Provider().GetResults(query).Single();

        Assert.AreEqual(InlinePlacement.Fallback, hint.Placement, "the search may be for an app called Timer");
        Assert.AreEqual(0, hint.Item.Actions.Count);
    }

    [TestMethod]
    [DataRow("timers")]
    [DataRow("firefox")]
    [DataRow("reminders app")]
    [DataRow("")]
    public void OtherText_GetsNothing(string query)
    {
        Assert.AreEqual(0, Provider().GetResults(query).Count, query);
    }

    [TestMethod]
    public void OrdinaryTyping_CostsNothing()
    {
        var provider = Provider();
        string[] queries = ["firefox", "timers", "reminders app", "visual studio code", "12 * 4"];
        foreach (var query in queries)
        {
            provider.GetResults(query);
        }

        var best = long.MaxValue;
        for (var round = 0; round < 5 && best > 0; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                foreach (var query in queries)
                {
                    provider.GetResults(query);
                }
            }

            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.AreEqual(0, best);
    }

    [TestMethod]
    public async Task TheList_ShowsRingingFirst_WithTheRightActions()
    {
        var command = new TimersCommand(_service, _time, CultureInfo.InvariantCulture);
        StringAssert.Contains(command.EmptyMessage, "timer 25m");
        _service.Add(ReminderKind.Timer, "Tea", Start.AddMinutes(1));
        _service.Add(ReminderKind.Reminder, "Standup", Start.AddHours(3));
        _time.Advance(TimeSpan.FromMinutes(1));

        var sections = await command.SearchAsync(string.Empty, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "Ringing", "Coming Up" }, sections.Select(s => s.Title).ToArray());
        var tea = sections[0].Items.Single();
        var standup = sections[1].Items.Single();
        CollectionAssert.AreEqual(new[] { "dismiss", "snooze" }, tea.Actions.Select(a => a.Id).ToArray());
        Assert.AreEqual("Snooze 5 min", tea.Actions[1].Title);
        Assert.AreEqual("Reminder · rings today at 15:00", standup.Subtitle);
        Assert.AreEqual("in 2 h 59 min", standup.Accessory);
        Assert.AreEqual("cancel", standup.Actions.Single().Id);

        await standup.Actions.Single().Execute(CancellationToken.None);
        await tea.Actions[1].Execute(CancellationToken.None);
        Assert.AreEqual(0, _service.Ringing.Count);
        Assert.AreEqual("Tea", _service.All.Single().Message);
        Assert.AreEqual(CommandStatus.Failed, (await standup.Actions.Single().Execute(CancellationToken.None)).Status, "already gone");
        Assert.AreEqual(0, (await command.SearchAsync("zzz", CancellationToken.None)).Count);
        Assert.AreEqual("None match.", command.EmptyMessage);
    }

    [TestMethod]
    public void TheAlertCard_SaysWhatIsDue_AndActsOnIt()
    {
        _service.Add(ReminderKind.Timer, "Tea", Start.AddMinutes(1));
        _service.Add(ReminderKind.Reminder, "Standup", Start.AddMinutes(1));
        _time.Advance(TimeSpan.FromMinutes(1));
        var card = new ReminderAlertsViewModel(_service, _time, CultureInfo.InvariantCulture);

        card.Sync(_service.Ringing);

        Assert.AreEqual(2, card.Items.Count);
        Assert.IsTrue(card.HasSeveral);
        Assert.AreEqual("Timer · 12:01", card.Items.Single(i => i.Title == "Tea").Detail);
        Assert.AreEqual("2 timers and reminders are due", card.Announcement);
        Assert.AreEqual("Snooze 5 min", card.SnoozeLabel);

        card.SnoozeCommand.Execute(card.Items[0]);
        card.DismissCommand.Execute(card.Items[1]);
        Assert.AreEqual(0, _service.Ringing.Count);
        Assert.AreEqual(1, _service.All.Count, "the snoozed one comes back later");
    }

    [TestMethod]
    public void OnesThatRangWhileKeynovaWasClosed_SaySo()
    {
        var missed = new Reminder("m", ReminderKind.Reminder, "Standup", Start.AddHours(-3), Start.AddHours(-4), IsRinging: true);

        Assert.AreEqual("Reminder · was due today at 09:00", ReminderAlertsViewModel.Detail(missed, Start, CultureInfo.InvariantCulture));
    }
}
