using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Keynova.Domain.Applications;
using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keynova.Platform.Linux.X11;

/// <summary>Reads /proc for the window owners X reports (_NET_WM_PID).</summary>
internal static class Processes
{
    public static string? ExecutablePath(uint pid)
    {
        try
        {
            return File.ResolveLinkTarget($"/proc/{pid}/exe", returnFinalTarget: true)?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string? Name(uint pid)
    {
        try
        {
            return ExecutablePath(pid) is { } exe ? Path.GetFileName(exe) : File.ReadAllText($"/proc/{pid}/comm").Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The final target of a path (e.g. /usr/bin/firefox → /usr/lib/firefox/firefox).</summary>
    public static string Canonical(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }
}

/// <summary>A shared X connection for questions about the desktop (pointer, active window, windows).</summary>
[SupportedOSPlatform("linux")]
internal sealed class X11Desktop : IDisposable
{
    private readonly Lazy<XcbConnection?> _connection;

    public X11Desktop(LinuxSession session) =>
        _connection = new Lazy<XcbConnection?>(() => session.IsX11 ? XcbConnection.Open() : null);

    public XcbConnection? Connection => _connection.Value is { HasError: false } connection ? connection : null;

    public uint? ActiveWindow(bool excludeOwn = true)
    {
        if (Connection is not { } x || x.GetWindow(x.Root, "_NET_ACTIVE_WINDOW") is not { } window || window == 0)
        {
            return null;
        }

        return excludeOwn && x.GetCardinal(window, "_NET_WM_PID") == (uint)Environment.ProcessId ? null : window;
    }

    public void Dispose()
    {
        if (_connection.IsValueCreated)
        {
            _connection.Value?.Dispose();
        }
    }
}

[SupportedOSPlatform("linux")]
public sealed class X11WindowPlacementService : IWindowPlacementService, IDisposable
{
    private readonly X11Desktop _desktop;

    public X11WindowPlacementService(LinuxSession? session = null) => _desktop = new X11Desktop(session ?? LinuxSession.Current);

    public ScreenPoint? GetCursorPosition() =>
        _desktop.Connection?.Pointer() is { } pointer ? new ScreenPoint(pointer.X, pointer.Y) : null;

    public ScreenPoint? GetActiveWindowCenter()
    {
        if (_desktop.ActiveWindow() is not { } window || _desktop.Connection?.Geometry(window) is not { } geometry)
        {
            return null;
        }

        return new ScreenPoint(geometry.X + (geometry.Width / 2), geometry.Y + (geometry.Height / 2));
    }

    public void Dispose() => _desktop.Dispose();
}

/// <summary>
/// The X server time of the user's last action that Keynova saw (the global shortcut's key press). Window managers
/// compare activation requests against it, so a request carrying it is treated as the user's own action.
/// </summary>
public sealed class X11UserTime
{
    private uint _last;

    /// <summary>The server time of the last recorded action; 0 (CurrentTime) when there was none.</summary>
    public uint Last => Volatile.Read(ref _last);

    public void Record(uint serverTime)
    {
        if (serverTime != 0)
        {
            Volatile.Write(ref _last, serverTime);
        }
    }
}

/// <summary>Waits (off the UI thread) for the window manager to map a window, then runs a request against it.</summary>
[SupportedOSPlatform("linux")]
internal static class X11FocusRequest
{
    /// <param name="connection">The connection to use; null once the request is superseded or the connection is gone.</param>
    public static Task WhenMappedAsync(Func<XcbConnection?> connection, uint window, Action<XcbConnection> request, TimeSpan timeout, TimeSpan poll) =>
        Task.Run(async () =>
        {
            try
            {
                var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                while (connection() is { } x)
                {
                    if (x.IsViewable(window))
                    {
                        request(x);
                        return;
                    }

                    if (Environment.TickCount64 >= deadline)
                    {
                        return;
                    }

                    await Task.Delay(poll).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Best effort: the window may be gone, or the X connection closed on shutdown.
            }
        });
}

/// <summary>Brings an application's window forward through the window manager (_NET_ACTIVE_WINDOW), on X11.</summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class X11WindowActivationService : IWindowActivationService, IDisposable
{
    /// <summary>How long to wait for the window manager to map a just-shown launcher before asking to focus it.</summary>
    internal static readonly TimeSpan MapTimeout = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan MapPoll = TimeSpan.FromMilliseconds(4);

    private readonly X11Desktop _desktop;
    private readonly X11UserTime _userTime;
    private readonly Lock _focusGate = new();
    private int _focusGeneration;
    private bool _disposed;

    /// <summary>The focus requests that may still be running against the connection.</summary>
    private Task _focusing = Task.CompletedTask;

    public X11WindowActivationService(LinuxSession? session = null, X11UserTime? userTime = null)
    {
        _desktop = new X11Desktop(session ?? LinuxSession.Current);
        _userTime = userTime ?? new X11UserTime();
    }

    public bool IsSupported => _desktop.Connection is not null;

    /// <summary>
    /// Avalonia asks for activation as an application (source 1) with the time of the last click in its own window,
    /// which focus-stealing prevention (KWin, Mutter, Xfwm, …) refuses: the launcher appears without keyboard focus.
    /// Once the window manager has mapped it, ask again as a user action (source 2) carrying the shortcut's key press time.
    /// Runs off the UI thread; a newer call supersedes one still waiting.
    /// </summary>
    public void FocusLauncher(nint window)
    {
        if (window == 0)
        {
            return;
        }

        lock (_focusGate)
        {
            if (_disposed || _desktop.Connection is null)
            {
                return;
            }

            var generation = Interlocked.Increment(ref _focusGeneration);
            var handle = (uint)window;
            var request = X11FocusRequest.WhenMappedAsync(
                () => Volatile.Read(ref _focusGeneration) == generation ? _desktop.Connection : null,
                handle,
                x => RequestFocus(x, handle, _userTime.Last),
                MapTimeout,
                MapPoll);
            _focusing = _focusing.IsCompleted ? request : Task.WhenAll(_focusing, request);
        }
    }

    /// <summary>Records the user time on the window (or its user-time window) and asks the window manager to activate it.</summary>
    internal static void RequestFocus(XcbConnection x, uint window, uint userTime)
    {
        if (userTime != 0)
        {
            var target = x.GetWindow(window, "_NET_WM_USER_TIME_WINDOW") is { } timeWindow and not 0 ? timeWindow : window;
            XcbNative.xcb_change_property(x.Handle, 0, target, x.Atom("_NET_WM_USER_TIME"), XcbConnection.AtomCardinal, 32, 1, &userTime);
        }

        Activate(x, window, userTime);
    }

    public bool TryActivate(AppEntry entry)
    {
        if (_desktop.Connection is not { } x || string.IsNullOrEmpty(entry.ExecutablePath))
        {
            return false;
        }

        var wanted = Processes.Canonical(entry.ExecutablePath);
        var skipTaskbar = x.Atom("_NET_WM_STATE_SKIP_TASKBAR");

        // Stacking order is bottom to top: the most recently used window is last.
        foreach (var window in x.GetWindows(x.Root, "_NET_CLIENT_LIST_STACKING").Reverse())
        {
            if (x.GetCardinal(window, "_NET_WM_PID") is not { } pid
                || pid == (uint)Environment.ProcessId
                || !string.Equals(Processes.ExecutablePath(pid), wanted, StringComparison.Ordinal))
            {
                continue;
            }

            if (x.GetProperty(window, x.Atom("_NET_WM_STATE")) is { } state && Contains(state.Value, skipTaskbar))
            {
                continue;
            }

            Activate(x, window);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Stops the focus requests, and closes the connection only once none is inside an X call: closing it under one
    /// is a use after free that corrupts the heap.
    /// </summary>
    public void Dispose()
    {
        Task focusing;
        lock (_focusGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            // A request stops at its next check (within one poll); it never faults.
            Interlocked.Increment(ref _focusGeneration);
            focusing = _focusing;
        }

        if (focusing.Wait(TimeSpan.FromSeconds(1)))
        {
            _desktop.Dispose();
        }

        // Otherwise the X server stopped answering: leaving the connection open is safe, closing it is not.
    }

    internal static void Activate(XcbConnection x, uint window, uint userTime = 0)
    {
        // ClientMessage: type 33, format 32, window, message type, then data[0] = 2 ("pager": a user action),
        // data[1] = the time of that action (0 = CurrentTime).
        var message = stackalloc byte[32];
        new Span<byte>(message, 32).Clear();
        message[0] = 33;
        message[1] = 32;
        *(uint*)(message + 4) = window;
        *(uint*)(message + 8) = x.Atom("_NET_ACTIVE_WINDOW");
        *(uint*)(message + 12) = 2;
        *(uint*)(message + 16) = userTime;
        const uint substructure = (1 << 19) | (1 << 20);
        XcbNative.xcb_send_event(x.Handle, 0, x.Root, substructure, message);
        x.Flush();
    }

    private static bool Contains(byte[] atoms, uint atom)
    {
        for (var i = 0; i + 4 <= atoms.Length; i += 4)
        {
            if (BitConverter.ToUInt32(atoms, i) == atom)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// System-wide shortcuts on X11 with XGrabKey on the root window. Only the grabbed combinations are delivered
/// to Keynova; no other input is seen.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class X11HotkeyService : IGlobalHotkeyService
{
    private const byte BadAccess = 10;
    private static readonly TimeSpan RepeatGuard = TimeSpan.FromMilliseconds(350);

    private readonly ILogger _logger;
    private readonly X11UserTime? _userTime;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Grab> _grabs = new(StringComparer.Ordinal);
    private readonly XcbConnection? _x;
    private readonly Thread? _thread;
    private readonly bool _isX11;
    private volatile bool _stopping;

    public X11HotkeyService(ILogger<X11HotkeyService>? logger = null, LinuxSession? session = null, string? display = null, X11UserTime? userTime = null)
    {
        _logger = logger ?? NullLogger<X11HotkeyService>.Instance;
        _userTime = userTime;
        _isX11 = (session ?? LinuxSession.Current).IsX11 || display is not null;
        if (_isX11)
        {
            _x = XcbConnection.Open(display);
            if (_x is null)
            {
                _logger.LogWarning("Couldn't connect to the X server for global shortcuts");
            }
        }

        if (_x is not null)
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Keynova X11 hotkeys" };
            _thread.Start();
        }
    }

    public bool IsSupported => _x is not null;

    public HotkeyRegistration Register(string id, Shortcut shortcut, Action callback)
    {
        if (_x is null)
        {
            // Only Wayland is "unsupported"; an X11 session we couldn't reach is a failure to report as one.
            return _isX11
                ? new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Failed, $"{Label(shortcut)} couldn't be registered: Keynova couldn't connect to the X server.")
                : new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Unsupported, WaylandMessage(shortcut));
        }

        Unregister(id);
        if (X11Keys.Keysym(shortcut.Key) is not { } keysym)
        {
            return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Invalid, $"The key {shortcut.Key} can't be used for a global shortcut.");
        }

        var keycode = _x.Keycode(keysym);
        if (keycode == 0)
        {
            return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Invalid, $"The keyboard layout has no {shortcut.Key} key.");
        }

        var modifiers = X11Keys.Modifiers(shortcut.Modifiers);
        var grabbed = new List<ushort>();
        foreach (var extra in X11Keys.IgnoredCombinations)
        {
            var mask = (ushort)(modifiers | extra);
            var error = XcbNative.xcb_request_check(_x.Handle, XcbNative.xcb_grab_key_checked(_x.Handle, 1, _x.Root, mask, keycode, 1, 1));
            if (error != null)
            {
                var code = error[1];
                XcbNative.free(error);
                foreach (var done in grabbed)
                {
                    XcbNative.xcb_ungrab_key(_x.Handle, keycode, _x.Root, done);
                }

                _x.Flush();
                return code == BadAccess
                    ? new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Conflict, $"{Label(shortcut)} is already used by another application.")
                    : new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Failed, $"The X server refused {Label(shortcut)} (error {code}).");
            }

            grabbed.Add(mask);
        }

        _x.Flush();
        lock (_gate)
        {
            _grabs[id] = new Grab(keycode, modifiers, callback);
        }

        return new HotkeyRegistration(id, shortcut, HotkeyRegistrationStatus.Registered);
    }

    public bool Unregister(string id)
    {
        Grab? grab;
        lock (_gate)
        {
            if (!_grabs.Remove(id, out grab))
            {
                return false;
            }
        }

        if (_x is not null)
        {
            foreach (var extra in X11Keys.IgnoredCombinations)
            {
                XcbNative.xcb_ungrab_key(_x.Handle, grab.Keycode, _x.Root, (ushort)(grab.Modifiers | extra));
            }

            _x.Flush();
        }

        return true;
    }

    public void Dispose()
    {
        _stopping = true;
        _thread?.Join(TimeSpan.FromSeconds(1));
        foreach (var id in _grabs.Keys.ToArray())
        {
            Unregister(id);
        }

        _x?.Dispose();
    }

    /// <summary>Wayland lets the desktop own global shortcuts: the user binds one to "keynova --toggle".</summary>
    public static string WaylandMessage(Shortcut shortcut) =>
        $"Wayland doesn't let apps register shortcuts themselves. In your desktop's keyboard settings, bind {Label(shortcut)} to: keynova --toggle";

    /// <summary>The combination as Linux users know it (Super + Space, not Meta+Space).</summary>
    private static string Label(Shortcut shortcut) => shortcut.ToDisplayString(KeyLabelPlatform.Linux);

    private void Loop()
    {
        while (!_stopping && _x is { HasError: false })
        {
            _x.Pump(200, OnEvent);
        }
    }

    private void OnEvent(nint evt)
    {
        var bytes = (byte*)evt;
        if ((bytes[0] & 0x7f) != XcbConnection.KeyPress)
        {
            return;
        }

        var keycode = bytes[1];
        var time = *(uint*)(bytes + 4);
        var state = (ushort)(*(ushort*)(bytes + 28) & X11Keys.RelevantMask);
        Action? callback = null;
        lock (_gate)
        {
            foreach (var grab in _grabs.Values)
            {
                if (grab.Keycode == keycode && grab.Modifiers == state && Environment.TickCount64 - grab.LastFired > RepeatGuard.TotalMilliseconds)
                {
                    grab.LastFired = Environment.TickCount64;
                    callback = grab.Callback;
                    // Before the callback, so the launcher it shows can claim focus as this key press.
                    _userTime?.Record(time);
                    break;
                }
            }
        }

        try
        {
            callback?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A global shortcut handler failed");
        }
    }

    private sealed class Grab(byte keycode, ushort modifiers, Action callback)
    {
        public byte Keycode { get; } = keycode;

        public ushort Modifiers { get; } = modifiers;

        public Action Callback { get; } = callback;

        public long LastFired { get; set; } = long.MinValue / 2;
    }
}

/// <summary>
/// Clipboard history on X11: XFixes reports a new CLIPBOARD owner, then the text is read as UTF8_STRING.
/// Copies marked as secrets by password managers (x-kde-passwordManagerHint) are never read.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class X11ClipboardMonitor : IClipboardMonitor
{
    public const int MaxTextLength = 100_000;

    private readonly ILogger _logger;
    private readonly LinuxSession _session;
    private readonly string? _display;
    private readonly Lock _gate = new();
    private Thread? _thread;
    private volatile bool _stopping;

    public X11ClipboardMonitor(ILogger<X11ClipboardMonitor>? logger = null, LinuxSession? session = null, string? display = null)
    {
        _logger = logger ?? NullLogger<X11ClipboardMonitor>.Instance;
        _session = session ?? LinuxSession.Current;
        _display = display;
    }

    public event EventHandler<ClipboardTextCopied>? TextCopied;

    public bool IsSupported => _session.IsX11 || _display is not null;

    public bool IsRunning { get; private set; }

    public bool Start()
    {
        lock (_gate)
        {
            if (IsRunning)
            {
                return true;
            }

            if (!IsSupported)
            {
                return false;
            }

            using var ready = new ManualResetEventSlim();
            var started = false;
            _stopping = false;
            _thread = new Thread(() => Run(ready, ok => started = ok)) { IsBackground = true, Name = "Keynova X11 clipboard" };
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            IsRunning = started;
            return started;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!IsRunning)
            {
                return;
            }

            _stopping = true;
            _thread?.Join(TimeSpan.FromSeconds(2));
            _thread = null;
            IsRunning = false;
        }
    }

    public void Dispose() => Stop();

    private void Run(ManualResetEventSlim ready, Action<bool> report)
    {
        using var x = XcbConnection.Open(_display);
        if (x is null || Setup(x) is not { } setup)
        {
            _logger.LogWarning("Clipboard history needs an X11 session with the XFixes extension");
            report(false);
            ready.Set();
            return;
        }

        report(true);
        ready.Set();
        _logger.LogInformation("Clipboard history is recording");
        while (!_stopping && !x.HasError)
        {
            x.Pump(200, evt =>
            {
                if ((((byte*)evt)[0] & 0x7f) == setup.FirstEvent)
                {
                    OnOwnerChanged(x, setup.Window, *(uint*)((byte*)evt + 8));
                }
            });
        }

        XcbNative.xcb_destroy_window(x.Handle, setup.Window);
        x.Flush();
        _logger.LogInformation("Clipboard history stopped recording");
    }

    private static (uint Window, byte FirstEvent)? Setup(XcbConnection x)
    {
        try
        {
            var name = "XFIXES"u8;
            byte firstEvent;
            fixed (byte* pointer = name)
            {
                var extension = XcbNative.xcb_query_extension_reply(x.Handle, XcbNative.xcb_query_extension(x.Handle, (ushort)name.Length, pointer), null);
                if (extension == null)
                {
                    return null;
                }

                var present = extension[8] != 0;
                firstEvent = extension[10];
                XcbNative.free(extension);
                if (!present)
                {
                    return null;
                }
            }

            var version = XcbNative.xcb_xfixes_query_version_reply(x.Handle, XcbNative.xcb_xfixes_query_version(x.Handle, 5, 0), null);
            if (version == null)
            {
                return null;
            }

            XcbNative.free(version);
            var window = XcbNative.xcb_generate_id(x.Handle);
            XcbNative.xcb_create_window(x.Handle, 0, window, x.Root, 0, 0, 1, 1, 0, 2 /* InputOnly */, 0, 0, null);
            var error = XcbNative.xcb_request_check(x.Handle, XcbNative.xcb_xfixes_select_selection_input_checked(x.Handle, window, x.Atom("CLIPBOARD"), 1));
            if (error != null)
            {
                XcbNative.free(error);
                return null;
            }

            x.Flush();
            return (window, firstEvent);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private void OnOwnerChanged(XcbConnection x, uint window, uint owner)
    {
        if (owner == 0 || owner == window)
        {
            return;
        }

        try
        {
            var targets = Convert(x, window, "TARGETS");
            if (targets is { } list && IsSecret(x, list.Value))
            {
                return;
            }

            if (Convert(x, window, "UTF8_STRING") is not { } text || text.Type == x.Atom("INCR") || text.Value.Length is 0 or > MaxTextLength * 4)
            {
                return;
            }

            var value = Encoding.UTF8.GetString(text.Value).TrimEnd('\0');
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxTextLength)
            {
                return;
            }

            var source = x.GetCardinal(owner, "_NET_WM_PID") is { } pid ? Processes.Name(pid) : null;
            TextCopied?.Invoke(this, new ClipboardTextCopied(value, source, DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            // Never log the text itself.
            _logger.LogWarning(ex, "Reading the clipboard failed");
        }
    }

    private static bool IsSecret(XcbConnection x, byte[] atoms)
    {
        var hint = x.Atom("x-kde-passwordManagerHint");
        for (var i = 0; i + 4 <= atoms.Length; i += 4)
        {
            if (BitConverter.ToUInt32(atoms, i) == hint)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Asks the clipboard owner for <paramref name="target"/> and reads the answer from our window.</summary>
    private static (uint Type, byte[] Value)? Convert(XcbConnection x, uint window, string target)
    {
        var property = x.Atom("KEYNOVA_CLIPBOARD");
        XcbNative.xcb_convert_selection(x.Handle, window, x.Atom("CLIPBOARD"), x.Atom(target), property, 0);
        x.Flush();
        var answered = false;
        var success = false;
        x.WaitFor(evt =>
        {
            var bytes = (byte*)evt;
            if ((bytes[0] & 0x7f) != XcbConnection.SelectionNotify || *(uint*)(bytes + 8) != window)
            {
                return false;
            }

            answered = true;
            success = *(uint*)(bytes + 20) != 0;
            return true;
        }, TimeSpan.FromMilliseconds(500));
        return answered && success ? x.GetProperty(window, property, delete: true, maxBytes: (uint)(MaxTextLength * 4) + 4) : null;
    }
}

/// <summary>Pastes into the app that was in front by sending Ctrl+V with XTest once it is active again (X11).</summary>
[SupportedOSPlatform("linux")]
public sealed partial class X11PasteService : IPasteService, IDisposable
{
    public static TimeSpan WaitForTarget { get; set; } = TimeSpan.FromSeconds(1);

    private readonly X11Desktop _desktop;
    private readonly Lock _gate = new();
    private nint _display;

    public X11PasteService(LinuxSession? session = null) => _desktop = new X11Desktop(session ?? LinuxSession.Current);

    public bool IsSupported => _desktop.Connection is not null;

    public async Task<LaunchResult> PasteAsync(CancellationToken cancellationToken)
    {
        if (!IsSupported)
        {
            return LaunchResult.Failed("Pasting into other apps needs an X11 session.");
        }

        var started = Environment.TickCount64;
        while (_desktop.ActiveWindow() is null)
        {
            if (Environment.TickCount64 - started > WaitForTarget.TotalMilliseconds)
            {
                return LaunchResult.Failed("The app to paste into didn't come back to the front. The text is on the clipboard.");
            }

            await Task.Delay(15, cancellationToken).ConfigureAwait(false);
        }

        await Task.Delay(40, cancellationToken).ConfigureAwait(false);
        return SendPaste() ? LaunchResult.Success : LaunchResult.Failed("The X server doesn't support XTest, so Keynova can't paste. The text is on the clipboard.");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_display != 0)
            {
                XCloseDisplay(_display);
                _display = 0;
            }
        }

        _desktop.Dispose();
    }

    private bool SendPaste()
    {
        lock (_gate)
        {
            try
            {
                if (_display == 0)
                {
                    _display = XOpenDisplay(null);
                    if (_display == 0 || !XTestQueryExtension(_display, out _, out _, out _, out _))
                    {
                        return false;
                    }
                }

                var control = XKeysymToKeycode(_display, 0xffe3);
                var v = XKeysymToKeycode(_display, 0x0076);
                XTestFakeKeyEvent(_display, control, true, 0);
                XTestFakeKeyEvent(_display, v, true, 0);
                XTestFakeKeyEvent(_display, v, false, 0);
                XTestFakeKeyEvent(_display, control, false, 0);
                XFlush(_display);
                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }
    }

    [LibraryImport("libX11.so.6", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XOpenDisplay(string? name);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial byte XKeysymToKeycode(nint display, nuint keysym);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(nint display);

    [LibraryImport("libXtst.so.6")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool XTestQueryExtension(nint display, out int eventBase, out int errorBase, out int major, out int minor);

    [LibraryImport("libXtst.so.6")]
    private static partial int XTestFakeKeyEvent(nint display, uint keycode, [MarshalAs(UnmanagedType.Bool)] bool isPress, nuint delay);
}
