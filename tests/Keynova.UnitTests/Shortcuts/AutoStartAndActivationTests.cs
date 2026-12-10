using Keynova.Domain.Applications;
using Keynova.Extensions.Abstractions;
using Keynova.Extensions.BuiltIn;
using Keynova.Platform.Abstractions;
using Keynova.Platform.Abstractions.Fallback;
using Keynova.Platform.Windows;

namespace Keynova.UnitTests.Shortcuts;

[TestClass]
public sealed class WindowsAutoStartTests
{
    private sealed class InMemoryStartupRegistry : IStartupRegistry
    {
        public Dictionary<string, string> Commands { get; } = [];

        public Dictionary<string, byte[]> Approvals { get; } = [];

        public string? GetCommand(string name) => Commands.GetValueOrDefault(name);

        public void SetCommand(string name, string command) => Commands[name] = command;

        public void DeleteCommand(string name) => Commands.Remove(name);

        public byte[]? GetApproval(string name) => Approvals.GetValueOrDefault(name);

        public void SetApproval(string name, byte[] value) => Approvals[name] = value;
    }

    private const string Command = "\"C:\\Program Files\\Keynova\\keynova.exe\" --hide";
    private readonly InMemoryStartupRegistry _registry = new();

    private WindowsAutoStartService Service() => new(_registry, Command);

    [TestMethod]
    public void Enabling_WritesOneHiddenStartEntry()
    {
        Service().SetEnabled(true);
        Service().SetEnabled(true);

        Assert.AreEqual(Command, _registry.Commands.Single().Value);
        Assert.AreEqual(WindowsAutoStartService.EntryName, _registry.Commands.Single().Key);
        Assert.IsTrue(Service().IsEnabled());
    }

    [TestMethod]
    public void Disabling_RemovesTheEntry()
    {
        Service().SetEnabled(true);

        Service().SetEnabled(false);

        Assert.IsEmpty(_registry.Commands);
        Assert.IsFalse(Service().IsEnabled());
    }

    [TestMethod]
    public void TaskManagerDisabled_IsReportedAndReEnabledOnRequest()
    {
        Service().SetEnabled(true);
        _registry.Approvals[WindowsAutoStartService.EntryName] = [0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        Assert.IsFalse(Service().IsEnabled(), "Task Manager's choice is the actual state");

        Service().SetEnabled(true);
        Assert.IsTrue(Service().IsEnabled());
        Assert.AreEqual(0x02, _registry.Approvals[WindowsAutoStartService.EntryName][0]);
    }

    [TestMethod]
    public void EntryForAnotherLocation_CountsAsDisabledAndIsReplaced()
    {
        _registry.Commands[WindowsAutoStartService.EntryName] = "\"D:\\Old\\keynova.exe\" --hide";

        Assert.IsFalse(Service().IsEnabled());
        Service().SetEnabled(true);

        Assert.AreEqual(Command, _registry.Commands[WindowsAutoStartService.EntryName]);
    }

    [TestMethod]
    public void Command_StartsTheCurrentExecutableHidden()
    {
        Assert.AreEqual("\"C:\\Apps\\keynova.exe\" --hide", WindowsAutoStartService.BuildCommand(@"C:\Apps\keynova.exe", @"C:\Apps\keynova.dll"));
        Assert.AreEqual("\"C:\\Program Files\\dotnet\\dotnet.exe\" \"C:\\src\\keynova.dll\" --hide",
            WindowsAutoStartService.BuildCommand(@"C:\Program Files\dotnet\dotnet.exe", @"C:\src\keynova.dll"));
    }
}

[TestClass]
public sealed class ToggleLaunchAtLoginCommandTests
{
    private sealed class FakeAutoStart : IAutoStartService
    {
        public bool Enabled { get; set; }

        public bool IsSupported { get; set; } = true;

        public bool Stuck { get; set; }

        public bool IsEnabled() => Enabled;

        public void SetEnabled(bool enabled)
        {
            if (!Stuck)
            {
                Enabled = enabled;
            }
        }
    }

    [TestMethod]
    public async Task Toggling_SwitchesAndExplains()
    {
        var autoStart = new FakeAutoStart();
        var command = new ToggleLaunchAtLoginCommand(autoStart);

        var on = await command.ExecuteAsync(CancellationToken.None);
        Assert.IsTrue(autoStart.Enabled);
        StringAssert.Contains(on.Message, "will start");

        var off = await command.ExecuteAsync(CancellationToken.None);
        Assert.IsFalse(autoStart.Enabled);
        StringAssert.Contains(off.Message, "no longer");
    }

    [TestMethod]
    public async Task ChangesThatDoNotStick_AreReportedAsFailures()
    {
        var result = await new ToggleLaunchAtLoginCommand(new FakeAutoStart { Stuck = true }).ExecuteAsync(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Failed, result.Status);
    }

    [TestMethod]
    public async Task UnsupportedPlatforms_SaySo()
    {
        var result = await new ToggleLaunchAtLoginCommand(new FallbackAutoStartService()).ExecuteAsync(CancellationToken.None);

        Assert.AreEqual(CommandStatus.Failed, result.Status);
        StringAssert.Contains(result.Message, "not available");
    }
}

[TestClass]
public sealed class WindowMatcherTests
{
    private static readonly AppEntry Code = new() { Id = "code", DisplayName = "Code", LaunchTarget = "Code.lnk", ExecutablePath = @"C:\Apps\Code.exe" };

    private static TopLevelWindow Window(nint handle, string? path, bool visible = true, bool owned = false, bool tool = false, bool cloaked = false, bool title = true) =>
        new(handle, path, visible, owned, tool, cloaked, title);

    [TestMethod]
    public void TheTopmostMatchingWindow_IsChosen()
    {
        var handle = WindowMatcher.Choose([Window(1, @"C:\Other\x.exe"), Window(2, @"c:\apps\code.exe"), Window(3, @"C:\Apps\Code.exe")], Code);

        Assert.AreEqual((nint)2, handle);
    }

    [TestMethod]
    public void HelperWindows_AreIgnored()
    {
        TopLevelWindow[] windows =
        [
            Window(1, Code.ExecutablePath, visible: false),
            Window(2, Code.ExecutablePath, owned: true),
            Window(3, Code.ExecutablePath, tool: true),
            Window(4, Code.ExecutablePath, cloaked: true),
            Window(5, Code.ExecutablePath, title: false),
        ];

        Assert.IsNull(WindowMatcher.Choose(windows, Code));
    }

    [TestMethod]
    public void ApplicationsWithoutAKnownExecutable_CannotBeMatched()
    {
        Assert.IsNull(WindowMatcher.Choose([Window(1, null)], Code with { ExecutablePath = null }));
    }

    [TestMethod]
    public void FallbackActivation_IsUnsupported()
    {
        var fallback = new FallbackWindowActivationService();

        Assert.IsFalse(fallback.IsSupported);
        Assert.IsFalse(fallback.TryActivate(Code));
    }
}
