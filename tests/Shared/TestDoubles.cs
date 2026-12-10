using Keynova.Application.Settings;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;

namespace Keynova.Tests.Shared;

internal static class TestApps
{
    public static AppEntry Create(string name, string? executable = null, params string[] keywords) => new()
    {
        Id = "test:" + name.ToLowerInvariant().Replace(' ', '-'),
        DisplayName = name,
        LaunchTarget = $@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\{name}.lnk",
        ExecutablePath = executable is null ? null : $@"C:\Apps\{executable}",
        Keywords = keywords,
        Source = ApplicationSource.StartMenu,
    };

    public static IReadOnlyList<AppEntry> Sample { get; } =
    [
        Create("Discord", "Discord.exe"),
        Create("Firefox", "firefox.exe", "browser", "web"),
        Create("JetBrains Rider", "rider64.exe", "JetBrains"),
        Create("Terminal", "wt.exe"),
        Create("Visual Studio", "devenv.exe"),
        Create("Visual Studio Code", "Code.exe", "editor"),
    ];
}

internal sealed class FakeDiscoveryService(IReadOnlyList<AppEntry>? apps = null) : IApplicationDiscoveryService
{
    public event EventHandler? ApplicationsChanged;

    public IReadOnlyList<AppEntry> Apps { get; set; } = apps ?? TestApps.Sample;

    public int Calls { get; private set; }

    public IReadOnlyList<string>? LastDirectories { get; private set; }

    public Task<IReadOnlyList<AppEntry>> DiscoverAsync(IReadOnlyList<string> additionalDirectories, CancellationToken cancellationToken)
    {
        Calls++;
        LastDirectories = additionalDirectories;
        return Task.FromResult(Apps);
    }

    public void RaiseChanged() => ApplicationsChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class FakeLauncher : IApplicationLauncher
{
    public List<(AppEntry Entry, bool Elevated)> Launches { get; } = [];

    public List<AppEntry> Reveals { get; } = [];

    public bool Elevatable { get; set; } = true;

    public bool Revealable { get; set; } = true;

    public LaunchResult NextResult { get; set; } = LaunchResult.Success;

    public bool CanElevate(AppEntry entry) => Elevatable;

    public bool CanRevealLocation(AppEntry entry) => Revealable;

    public Task<LaunchResult> LaunchAsync(AppEntry entry, bool elevated, CancellationToken cancellationToken)
    {
        Launches.Add((entry, elevated));
        return Task.FromResult(NextResult);
    }

    public Task<LaunchResult> RevealLocationAsync(AppEntry entry, CancellationToken cancellationToken)
    {
        Reveals.Add(entry);
        return Task.FromResult(NextResult);
    }
}

internal sealed class FakeActivation : IWindowActivationService
{
    public HashSet<string> Running { get; } = new(StringComparer.Ordinal);

    public List<AppEntry> Activated { get; } = [];

    public bool IsSupported { get; set; } = true;

    public bool TryActivate(AppEntry entry)
    {
        if (!IsSupported || !Running.Contains(entry.Id))
        {
            return false;
        }

        Activated.Add(entry);
        return true;
    }
}

internal sealed class FakeSettingsWindow : Keynova.Application.Launcher.ISettingsWindow
{
    public int Shows { get; private set; }

    public void Show() => Shows++;
}

internal static class TestOpeners
{
    public static Keynova.Application.Applications.ApplicationOpener Create(FakeLauncher launcher, FakeActivation? activation = null) =>
        new(launcher, activation ?? new FakeActivation(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Keynova.Application.Applications.ApplicationOpener>.Instance);
}

internal sealed class FakeClipboard : IClipboardService
{
    public string? Text { get; private set; }

    public Task SetTextAsync(string text, CancellationToken cancellationToken)
    {
        Text = text;
        return Task.CompletedTask;
    }
}

internal sealed class FakeHotkeyService : IGlobalHotkeyService
{
    private readonly Dictionary<string, Action> _callbacks = [];

    public HotkeyRegistrationStatus NextStatus { get; set; } = HotkeyRegistrationStatus.Registered;

    public List<(string Id, Shortcut Shortcut)> Registrations { get; } = [];

    public List<string> Unregistrations { get; } = [];

    public bool IsSupported => true;

    public HotkeyRegistration Register(string id, Shortcut shortcut, Action callback)
    {
        Registrations.Add((id, shortcut));
        if (NextStatus != HotkeyRegistrationStatus.Registered)
        {
            return new HotkeyRegistration(id, shortcut, NextStatus, "Already in use.");
        }

        _callbacks[id] = callback;
        return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Registered);
    }

    public bool Unregister(string id)
    {
        Unregistrations.Add(id);
        return _callbacks.Remove(id);
    }

    public void Press(string id) => _callbacks[id]();

    public void Dispose()
    {
    }
}

internal sealed class InMemorySettingsService(KeynovaSettings? initial = null) : ISettingsService
{
    public event EventHandler<KeynovaSettings>? Changed;

    public KeynovaSettings Current { get; private set; } = (initial ?? new KeynovaSettings()).Normalize();

    public Task UpdateAsync(Func<KeynovaSettings, KeynovaSettings> update, CancellationToken cancellationToken = default)
    {
        Current = update(Current).Normalize();
        Changed?.Invoke(this, Current);
        return Task.CompletedTask;
    }
}

internal sealed class FakeCommand(string id, string title, string iconKey = "command", bool hidesLauncher = true) : IKeynovaCommand
{
    public int Runs { get; private set; }

    public CommandResult Result { get; set; } = CommandResult.Done;

    public string Id => id;

    public string Title => title;

    public string? Subtitle => "Test";

    public IReadOnlyList<string> Keywords { get; init; } = [];

    public string IconKey => iconKey;

    public bool HidesLauncher => hidesLauncher;

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken)
    {
        Runs++;
        return Task.FromResult(Result);
    }
}
