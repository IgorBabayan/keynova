using System.Runtime.Versioning;
using System.Text;
using Keynova.Platform.Abstractions;

namespace Keynova.Platform.Linux.X11;

/// <summary>
/// Lists the windows an EWMH window manager shows in its taskbar (_NET_CLIENT_LIST_STACKING), most recently used
/// first, and switches to (_NET_ACTIVE_WINDOW) or closes (_NET_CLOSE_WINDOW) one. The X connection opens on first use.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class X11WindowSwitcherService : IWindowSwitcherService, IDisposable
{
    private const uint AtomString = 31;
    private const uint AtomWmName = 39;
    private const uint AtomWmClass = 67;

    private readonly LinuxSession _session;
    private readonly X11Desktop _desktop;
    private readonly Lock _gate = new();
    private bool _disposed;

    public X11WindowSwitcherService(LinuxSession? session = null)
    {
        _session = session ?? LinuxSession.Current;
        _desktop = new X11Desktop(_session);
    }

    public bool IsSupported => _session.IsX11;

    public IReadOnlyList<OpenWindow> GetWindows()
    {
        lock (_gate)
        {
            if (_disposed || _desktop.Connection is not { } x)
            {
                return [];
            }

            var atoms = new SwitchAtoms(
                x.Atom("_NET_WM_WINDOW_TYPE_NORMAL"),
                x.Atom("_NET_WM_WINDOW_TYPE_DIALOG"),
                x.Atom("_NET_WM_STATE_SKIP_TASKBAR"),
                x.Atom("_NET_WM_STATE_HIDDEN"));
            var typeAtom = x.Atom("_NET_WM_WINDOW_TYPE");
            var stateAtom = x.Atom("_NET_WM_STATE");
            var nameAtom = x.Atom("_NET_WM_NAME");
            var own = (uint)Environment.ProcessId;
            var paths = new Dictionary<uint, string?>();
            var result = new List<OpenWindow>();

            // Stacking order is bottom to top: the most recently used window is last.
            var stacking = x.GetWindows(x.Root, "_NET_CLIENT_LIST_STACKING");
            for (var i = stacking.Count - 1; i >= 0; i--)
            {
                var window = stacking[i];
                var pid = x.GetCardinal(window, "_NET_WM_PID") ?? 0;
                if (pid == own)
                {
                    continue;
                }

                var types = x.GetProperty(window, typeAtom)?.Value;
                var states = x.GetProperty(window, stateAtom)?.Value;
                if (!IsSwitchable(types, states, atoms))
                {
                    continue;
                }

                var title = x.GetProperty(window, nameAtom) is { } utf8
                    ? DecodeText(utf8.Value, latin1: false)
                    : x.GetProperty(window, AtomWmName) is { } legacy ? DecodeText(legacy.Value, latin1: legacy.Type == AtomString) : null;
                if (string.IsNullOrEmpty(title))
                {
                    continue;
                }

                string? path = null;
                if (pid != 0 && !paths.TryGetValue(pid, out path))
                {
                    path = Processes.ExecutablePath(pid);
                    paths[pid] = path;
                }

                var className = x.GetProperty(window, AtomWmClass) is { } wmClass ? WindowClass(wmClass.Value) : null;
                result.Add(new OpenWindow(
                    (nint)window,
                    title,
                    (int)pid,
                    path,
                    className ?? (path is null ? null : Path.GetFileName(path)),
                    IsMinimized: Contains(states, atoms.Hidden)));
            }

            return result;
        }
    }

    public bool Activate(OpenWindow window)
    {
        lock (_gate)
        {
            if (_disposed || _desktop.Connection is not { } x || !IsManaged(x, (uint)window.Handle))
            {
                return false;
            }

            X11WindowActivationService.Activate(x, (uint)window.Handle);
            return true;
        }
    }

    public bool Close(OpenWindow window)
    {
        lock (_gate)
        {
            if (_disposed || _desktop.Connection is not { } x || !IsManaged(x, (uint)window.Handle))
            {
                return false;
            }

            // ClientMessage: type 33, format 32, window, message type, then data[0] = time (CurrentTime),
            // data[1] = 2 ("pager": a user action).
            var message = stackalloc byte[32];
            new Span<byte>(message, 32).Clear();
            message[0] = 33;
            message[1] = 32;
            *(uint*)(message + 4) = (uint)window.Handle;
            *(uint*)(message + 8) = x.Atom("_NET_CLOSE_WINDOW");
            *(uint*)(message + 16) = 2;
            const uint substructure = (1 << 19) | (1 << 20);
            XcbNative.xcb_send_event(x.Handle, 0, x.Root, substructure, message);
            x.Flush();
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _desktop.Dispose();
        }
    }

    internal readonly record struct SwitchAtoms(uint Normal, uint Dialog, uint SkipTaskbar, uint Hidden);

    /// <summary>
    /// A window a taskbar would list: a normal window or dialog (a window without a type counts as normal) that
    /// doesn't ask to be left out of the taskbar. Docks, desktops, menus, tooltips and notifications are not.
    /// </summary>
    internal static bool IsSwitchable(byte[]? windowTypes, byte[]? states, SwitchAtoms atoms)
    {
        if (Contains(states, atoms.SkipTaskbar))
        {
            return false;
        }

        if (windowTypes is null || windowTypes.Length < 4)
        {
            return true;
        }

        // The first type the window manager understands wins; these are listed in order of preference.
        var first = BitConverter.ToUInt32(windowTypes, 0);
        return first == atoms.Normal || first == atoms.Dialog;
    }

    /// <summary>Text of a window name property, without the terminating NULs some clients add.</summary>
    internal static string? DecodeText(byte[] value, bool latin1)
    {
        var length = value.Length;
        while (length > 0 && value[length - 1] == 0)
        {
            length--;
        }

        if (length == 0)
        {
            return null;
        }

        var text = (latin1 ? Encoding.Latin1 : Encoding.UTF8).GetString(value, 0, length).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>The class part of WM_CLASS ("instance\0Class\0"), which names the application ("firefox", "Code").</summary>
    internal static string? WindowClass(byte[] value)
    {
        var span = value.AsSpan();
        var split = span.IndexOf((byte)0);
        if (split < 0)
        {
            return DecodeText(value, latin1: true);
        }

        var rest = span[(split + 1)..];
        var end = rest.IndexOf((byte)0);
        var className = end < 0 ? rest : rest[..end];
        return className.IsEmpty ? DecodeText(span[..split].ToArray(), latin1: true) : DecodeText(className.ToArray(), latin1: true);
    }

    private static bool IsManaged(XcbConnection x, uint window)
    {
        var clients = x.GetWindows(x.Root, "_NET_CLIENT_LIST");
        for (var i = 0; i < clients.Count; i++)
        {
            if (clients[i] == window)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Contains(byte[]? atoms, uint atom)
    {
        if (atoms is null || atom == 0)
        {
            return false;
        }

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
