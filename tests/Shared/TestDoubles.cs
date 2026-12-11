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

    public int FocusReturns { get; private set; }

    public void ReturnFocus() => FocusReturns++;

    public List<nint> FocusRequests { get; } = [];

    public void FocusLauncher(nint window) => FocusRequests.Add(window);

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

    public Task<string?> GetTextAsync(CancellationToken cancellationToken) => Task.FromResult(Text);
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

    /// <summary>The active recording capture, if any.</summary>
    public Action<Shortcut>? Capture { get; private set; }

    public int CapturesStarted { get; private set; }

    public IDisposable? CaptureSystemShortcuts(Action<Shortcut> onPressed)
    {
        CapturesStarted++;
        Capture = onPressed;
        return new CaptureScope(this, onPressed);
    }

    public void Dispose()
    {
    }

    private sealed class CaptureScope(FakeHotkeyService owner, Action<Shortcut> onPressed) : IDisposable
    {
        public void Dispose()
        {
            if (owner.Capture == onPressed)
            {
                owner.Capture = null;
            }
        }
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

internal sealed class FakeShell : IShellService
{
    public List<Uri> OpenedUrls { get; } = [];

    public List<string> OpenedPaths { get; } = [];

    public List<string> Revealed { get; } = [];

    public LaunchResult NextResult { get; set; } = LaunchResult.Success;

    public Task<LaunchResult> OpenUrlAsync(Uri url, CancellationToken cancellationToken)
    {
        OpenedUrls.Add(url);
        return Task.FromResult(NextResult);
    }

    public Task<LaunchResult> OpenPathAsync(string path, CancellationToken cancellationToken)
    {
        OpenedPaths.Add(path);
        return Task.FromResult(NextResult);
    }

    public Task<LaunchResult> RevealPathAsync(string path, CancellationToken cancellationToken)
    {
        Revealed.Add(path);
        return Task.FromResult(NextResult);
    }
}

internal sealed class FakePower(params PowerAction[] supported) : ISystemPowerService
{
    public List<PowerAction> Executed { get; } = [];

    public bool IsSupported(PowerAction action) => supported.Contains(action);

    public Task<LaunchResult> ExecuteAsync(PowerAction action, CancellationToken cancellationToken)
    {
        Executed.Add(action);
        return Task.FromResult(LaunchResult.Success);
    }
}

internal sealed class FakeClipboardMonitor(bool supported = true) : IClipboardMonitor
{
    public event EventHandler<ClipboardTextCopied>? TextCopied;

    public bool IsSupported => supported;

    public bool IsRunning { get; private set; }

    public bool RefuseStart { get; set; }

    public int Starts { get; private set; }

    public bool Start()
    {
        Starts++;
        IsRunning = supported && !RefuseStart;
        return IsRunning;
    }

    public void Stop() => IsRunning = false;

    public void Copy(string text, string? source = null) =>
        TextCopied?.Invoke(this, new ClipboardTextCopied(text, source, DateTimeOffset.UtcNow));

    public void Dispose() => Stop();
}

/// <summary>A list command whose results are set by the test; can answer synchronously or later.</summary>
internal sealed class FakeListCommand(string id = "test.list", string title = "Test List") : Keynova.Extensions.Abstractions.IListCommand
{
    public List<string> Queries { get; } = [];

    public int Closed { get; private set; }

    public Func<string, IReadOnlyList<Keynova.Extensions.Abstractions.ListSection>> Results { get; set; } = q =>
    [
        new(q.Length == 0 ? "Everything" : "Matches",
        [
            MakeItem("first", "First " + q),
            MakeItem("second", "Second " + q),
        ]),
    ];

    /// <summary>When set, searches complete only when the test completes this source.</summary>
    public TaskCompletionSource<IReadOnlyList<Keynova.Extensions.Abstractions.ListSection>>? Pending { get; set; }

    public string Id => id;

    public string Title => title;

    public string? Subtitle => "Test";

    public IReadOnlyList<string> Keywords { get; } = [];

    public string IconKey => "file-search";

    public bool HidesLauncher => false;

    public string Placeholder => "Search the test list…";

    public string EmptyMessage => "Nothing in the test list.";

    public List<string> Executed { get; } = [];

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) => Task.FromResult(CommandResult.Done);

    public ValueTask<IReadOnlyList<Keynova.Extensions.Abstractions.ListSection>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return Pending is { } pending
            ? new ValueTask<IReadOnlyList<Keynova.Extensions.Abstractions.ListSection>>(pending.Task.WaitAsync(cancellationToken))
            : ValueTask.FromResult(Results(query));
    }

    public void OnClosed() => Closed++;

    public Keynova.Extensions.Abstractions.ListItem Item(string itemId, string itemTitle, bool hides = false) => new()
    {
        Id = itemId,
        Title = itemTitle,
        IconKey = "file",
        Actions =
        [
            new Keynova.Extensions.Abstractions.ItemAction("run", "Use " + itemTitle, "file", _ =>
            {
                Executed.Add(itemId);
                return Task.FromResult(CommandResult.Done);
            }, hides),
        ],
    };

    private static Keynova.Extensions.Abstractions.ListItem MakeItem(string itemId, string itemTitle) => new()
    {
        Id = itemId,
        Title = itemTitle,
        IconKey = "file",
        Actions = [new Keynova.Extensions.Abstractions.ItemAction("run", "Use " + itemTitle, "file", _ => Task.FromResult(CommandResult.Done), false)],
    };
}

internal sealed class FakeDetailCommand(DetailView view) : IDetailCommand
{
    public string Id => "test.detail";

    public string Title => "Release Notes";

    public string? Subtitle => "Test";

    public IReadOnlyList<string> Keywords => [];

    public string IconKey => "document";

    public bool HidesLauncher => false;

    public Exception? Failure { get; set; }

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) => Task.FromResult(CommandResult.Done);

    public ValueTask<DetailView> LoadAsync(CancellationToken cancellationToken) =>
        Failure is { } failure ? ValueTask.FromException<DetailView>(failure) : ValueTask.FromResult(view);
}

internal sealed class FakeFormCommand(bool hidesLauncher = false) : IFormCommand
{
    public string Id => "test.form";

    public string Title => "New Note";

    public string? Subtitle => "Test";

    public IReadOnlyList<string> Keywords => [];

    public string IconKey => "document";

    public bool HidesLauncher => hidesLauncher;

    public CommandResult Result { get; set; } = CommandResult.Success("Note saved.");

    public List<IReadOnlyDictionary<string, string>> Submissions { get; } = [];

    public FormView Form { get; } = new("New Note",
    [
        new FormField { Id = "title", Label = "Title", Required = true, Placeholder = "What's it about?" },
        new FormField { Id = "body", Label = "Text", Kind = FormFieldKind.MultilineText },
        new FormField { Id = "priority", Label = "Priority", Kind = FormFieldKind.Dropdown, DefaultValue = "low", Options = [new FormOption("low", "Low"), new FormOption("high", "High")] },
        new FormField { Id = "pinned", Label = "Pin to the top", Kind = FormFieldKind.Checkbox, Info = "Pinned notes come first." },
    ], "Save Note");

    public Task<CommandResult> ExecuteAsync(CancellationToken cancellationToken) => Task.FromResult(CommandResult.Done);

    public Task<CommandResult> SubmitAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        Submissions.Add(values);
        return Task.FromResult(Result);
    }
}

internal sealed class FakeSecretStore(bool supported = true) : ISecretStore
{
    public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

    public int Reads { get; private set; }

    public Exception? Failure { get; set; }

    public string Name => "Test Store";

    public bool IsSupported => supported;

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken)
    {
        Reads++;
        return Failure is { } failure ? Task.FromException<string?>(failure) : Task.FromResult(Secrets.GetValueOrDefault(name));
    }

    public Task SetAsync(string name, string secret, CancellationToken cancellationToken)
    {
        if (Failure is { } failure)
        {
            return Task.FromException(failure);
        }

        Secrets[name] = secret;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Secrets.Remove(name));
}

internal sealed class FakeKeyCommandRunner : Keynova.Application.Ai.IKeyCommandRunner
{
    public List<Keynova.Application.Ai.CommandLine> Runs { get; } = [];

    public Keynova.Application.Ai.CommandOutput Output { get; set; } = new(0, "sk-from-command\n", string.Empty);

    public Exception? Failure { get; set; }

    public Task<Keynova.Application.Ai.CommandOutput> RunAsync(Keynova.Application.Ai.CommandLine command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Runs.Add(command);
        return Failure is { } failure ? Task.FromException<Keynova.Application.Ai.CommandOutput>(failure) : Task.FromResult(Output);
    }
}

internal sealed class FakeKeePassXC : Keynova.Application.Ai.IKeePassXCClient
{
    public Dictionary<string, string> Passwords { get; } = new(StringComparer.Ordinal);

    public List<string> Requests { get; } = [];

    public Exception? Failure { get; set; }

    public KeePassXCAssociation Association { get; set; } = new() { Id = "Keynova laptop", Key = "aWRlbnRpdHk=" };

    public Task<KeePassXCAssociation> AssociateAsync(CancellationToken cancellationToken) =>
        Failure is { } failure ? Task.FromException<KeePassXCAssociation>(failure) : Task.FromResult(Association);

    public Task<string?> GetPasswordAsync(string url, KeePassXCAssociation association, CancellationToken cancellationToken)
    {
        Requests.Add(url);
        return Failure is { } failure ? Task.FromException<string?>(failure) : Task.FromResult(Passwords.GetValueOrDefault(url));
    }
}

/// <summary>Answers with the pieces given, or fails after them; records what was asked and with which key.</summary>
internal sealed class FakeAiClient : Keynova.Application.Ai.IAiClient
{
    public List<(Keynova.Application.Ai.AiRequest Request, string Key)> Requests { get; } = [];

    public IReadOnlyList<string> Pieces { get; set; } = ["Hello", ", ", "world."];

    public Exception? FailAfterPieces { get; set; }

    /// <summary>When set, the stream waits on it after the pieces (to test stopping).</summary>
    public TaskCompletionSource? Hold { get; set; }

    public async IAsyncEnumerable<string> StreamAsync(
        Keynova.Application.Ai.AiRequest request,
        string apiKey,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Requests.Add((request, apiKey));
        foreach (var piece in Pieces)
        {
            await Task.Yield();
            yield return piece;
        }

        if (Hold is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken);
        }

        if (FailAfterPieces is { } failure)
        {
            throw failure;
        }
    }
}
