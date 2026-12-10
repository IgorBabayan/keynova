using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Keynova.Platform.Linux.X11;

/// <summary>
/// The parts of libxcb Keynova uses. XCB reports errors per request (instead of Xlib's process-wide error
/// handler, which Avalonia also relies on), and every connection here is Keynova's own.
/// </summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class XcbNative
{
    private const string Lib = "libxcb.so.1";
    private const string XFixes = "libxcb-xfixes.so.0";

    [StructLayout(LayoutKind.Sequential)]
    public struct ScreenIterator
    {
        public byte* data;
        public int rem;
        public int index;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint xcb_connect(string? displayname, out int screen);

    [LibraryImport(Lib)]
    public static partial int xcb_connection_has_error(nint c);

    [LibraryImport(Lib)]
    public static partial void xcb_disconnect(nint c);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_setup(nint c);

    [LibraryImport(Lib)]
    public static partial ScreenIterator xcb_setup_roots_iterator(byte* setup);

    [LibraryImport(Lib)]
    public static partial int xcb_flush(nint c);

    [LibraryImport(Lib)]
    public static partial uint xcb_generate_id(nint c);

    [LibraryImport(Lib)]
    public static partial int xcb_get_file_descriptor(nint c);

    [LibraryImport(Lib)]
    public static partial byte* xcb_poll_for_event(nint c);

    [LibraryImport(Lib)]
    public static partial uint xcb_grab_key_checked(nint c, byte ownerEvents, uint grabWindow, ushort modifiers, byte key, byte pointerMode, byte keyboardMode);

    [LibraryImport(Lib)]
    public static partial uint xcb_ungrab_key(nint c, byte key, uint grabWindow, ushort modifiers);

    [LibraryImport(Lib)]
    public static partial byte* xcb_request_check(nint c, uint cookie);

    [LibraryImport(Lib)]
    public static partial uint xcb_intern_atom(nint c, byte onlyIfExists, ushort nameLength, byte* name);

    [LibraryImport(Lib)]
    public static partial byte* xcb_intern_atom_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial uint xcb_get_atom_name(nint c, uint atom);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_atom_name_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_atom_name_name(byte* reply);

    [LibraryImport(Lib)]
    public static partial int xcb_get_atom_name_name_length(byte* reply);

    [LibraryImport(Lib)]
    public static partial uint xcb_get_property(nint c, byte delete, uint window, uint property, uint type, uint longOffset, uint longLength);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_property_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_property_value(byte* reply);

    [LibraryImport(Lib)]
    public static partial int xcb_get_property_value_length(byte* reply);

    [LibraryImport(Lib)]
    public static partial uint xcb_query_pointer(nint c, uint window);

    [LibraryImport(Lib)]
    public static partial byte* xcb_query_pointer_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial uint xcb_get_geometry(nint c, uint drawable);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_geometry_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial uint xcb_translate_coordinates(nint c, uint source, uint destination, short x, short y);

    [LibraryImport(Lib)]
    public static partial byte* xcb_translate_coordinates_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial uint xcb_get_window_attributes(nint c, uint window);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_window_attributes_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial uint xcb_send_event(nint c, byte propagate, uint destination, uint eventMask, byte* evt);

    [LibraryImport(Lib)]
    public static partial uint xcb_create_window(nint c, byte depth, uint wid, uint parent, short x, short y, ushort width, ushort height, ushort borderWidth, ushort windowClass, uint visual, uint valueMask, uint* valueList);

    [LibraryImport(Lib)]
    public static partial uint xcb_destroy_window(nint c, uint window);

    [LibraryImport(Lib)]
    public static partial uint xcb_convert_selection(nint c, uint requestor, uint selection, uint target, uint property, uint time);

    [LibraryImport(Lib)]
    public static partial uint xcb_set_selection_owner(nint c, uint owner, uint selection, uint time);

    [LibraryImport(Lib)]
    public static partial uint xcb_change_property(nint c, byte mode, uint window, uint property, uint type, byte format, uint dataLength, void* data);

    [LibraryImport(Lib)]
    public static partial uint xcb_get_selection_owner(nint c, uint selection);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_selection_owner_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial uint xcb_get_keyboard_mapping(nint c, byte firstKeycode, byte count);

    [LibraryImport(Lib)]
    public static partial byte* xcb_get_keyboard_mapping_reply(nint c, uint cookie, byte** error);

    [LibraryImport(Lib)]
    public static partial uint xcb_query_extension(nint c, ushort nameLength, byte* name);

    [LibraryImport(Lib)]
    public static partial byte* xcb_query_extension_reply(nint c, uint cookie, byte** error);

    [LibraryImport(XFixes)]
    public static partial uint xcb_xfixes_query_version(nint c, uint major, uint minor);

    [LibraryImport(XFixes)]
    public static partial byte* xcb_xfixes_query_version_reply(nint c, uint cookie, byte** error);

    [LibraryImport(XFixes)]
    public static partial uint xcb_xfixes_select_selection_input_checked(nint c, uint window, uint selection, uint eventMask);

    [LibraryImport("libc.so.6")]
    public static partial void free(void* pointer);

    [LibraryImport("libc.so.6", EntryPoint = "poll")]
    public static partial int Poll(PollFd* fds, nuint count, int timeout);
}

/// <summary>A private X connection: atoms, window properties and an event loop on its own thread.</summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class XcbConnection : IDisposable
{
    public const byte KeyPress = 2;
    public const byte KeyRelease = 3;
    public const byte SelectionNotify = 31;
    public const uint AtomNone = 0;
    public const uint AtomCardinal = 6;
    public const uint AtomWindow = 33;
    public const uint AtomAtom = 4;

    private readonly Dictionary<string, uint> _atoms = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private nint _connection;

    private XcbConnection(nint connection, uint root, byte minKeycode, byte maxKeycode)
    {
        _connection = connection;
        Root = root;
        MinKeycode = minKeycode;
        MaxKeycode = maxKeycode;
    }

    public nint Handle => _connection;

    public uint Root { get; }

    public byte MinKeycode { get; }

    public byte MaxKeycode { get; }

    /// <summary>Opens a connection to $DISPLAY; null when there is no X server (or no libxcb).</summary>
    public static XcbConnection? Open(string? display = null)
    {
        try
        {
            var connection = XcbNative.xcb_connect(display, out _);
            if (connection == 0 || XcbNative.xcb_connection_has_error(connection) != 0)
            {
                if (connection != 0)
                {
                    XcbNative.xcb_disconnect(connection);
                }

                return null;
            }

            var setup = XcbNative.xcb_get_setup(connection);
            // Monitors share one X screen today (RandR), so the first root is the desktop.
            var iterator = XcbNative.xcb_setup_roots_iterator(setup);

            // xcb_screen_t starts with the root window id; the setup has min/max keycode at bytes 34/35.
            var root = *(uint*)iterator.data;
            return new XcbConnection(connection, root, setup[34], setup[35]);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public uint Atom(string name)
    {
        lock (_gate)
        {
            if (_atoms.TryGetValue(name, out var cached))
            {
                return cached;
            }
        }

        var bytes = Encoding.ASCII.GetBytes(name);
        uint atom = 0;
        fixed (byte* pointer = bytes)
        {
            var reply = XcbNative.xcb_intern_atom_reply(_connection, XcbNative.xcb_intern_atom(_connection, 0, (ushort)bytes.Length, pointer), null);
            if (reply != null)
            {
                atom = *(uint*)(reply + 8);
                XcbNative.free(reply);
            }
        }

        lock (_gate)
        {
            _atoms[name] = atom;
        }

        return atom;
    }

    public string? AtomName(uint atom)
    {
        var reply = XcbNative.xcb_get_atom_name_reply(_connection, XcbNative.xcb_get_atom_name(_connection, atom), null);
        if (reply == null)
        {
            return null;
        }

        try
        {
            return Encoding.ASCII.GetString(XcbNative.xcb_get_atom_name_name(reply), XcbNative.xcb_get_atom_name_name_length(reply));
        }
        finally
        {
            XcbNative.free(reply);
        }
    }

    /// <summary>Reads a property; returns its type and raw bytes, or null when the window or property is missing.</summary>
    public (uint Type, byte[] Value)? GetProperty(uint window, uint property, bool delete = false, uint maxBytes = 1 << 20)
    {
        var reply = XcbNative.xcb_get_property_reply(_connection, XcbNative.xcb_get_property(_connection, delete ? (byte)1 : (byte)0, window, property, 0, 0, maxBytes / 4), null);
        if (reply == null)
        {
            return null;
        }

        try
        {
            var type = *(uint*)(reply + 8);
            if (type == AtomNone)
            {
                return null;
            }

            var length = XcbNative.xcb_get_property_value_length(reply);
            return (type, new ReadOnlySpan<byte>(XcbNative.xcb_get_property_value(reply), length).ToArray());
        }
        finally
        {
            XcbNative.free(reply);
        }
    }

    public uint? GetCardinal(uint window, string property) =>
        GetProperty(window, Atom(property)) is { Value.Length: >= 4 } value ? BitConverter.ToUInt32(value.Value, 0) : null;

    public uint? GetWindow(uint window, string property) => GetCardinal(window, property);

    public IReadOnlyList<uint> GetWindows(uint window, string property)
    {
        if (GetProperty(window, Atom(property)) is not { } value)
        {
            return [];
        }

        var result = new uint[value.Value.Length / 4];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = BitConverter.ToUInt32(value.Value, i * 4);
        }

        return result;
    }

    /// <summary>True once the window and all its ancestors are mapped, i.e. the window manager has taken it on.</summary>
    public bool IsViewable(uint window)
    {
        var reply = XcbNative.xcb_get_window_attributes_reply(_connection, XcbNative.xcb_get_window_attributes(_connection, window), null);
        if (reply == null)
        {
            return false;
        }

        // map_state: 0 unmapped, 1 unviewable, 2 viewable.
        var viewable = reply[26] == 2;
        XcbNative.free(reply);
        return viewable;
    }

    /// <summary>Window position and size in root coordinates.</summary>
    public (int X, int Y, int Width, int Height)? Geometry(uint window)
    {
        var geometry = XcbNative.xcb_get_geometry_reply(_connection, XcbNative.xcb_get_geometry(_connection, window), null);
        if (geometry == null)
        {
            return null;
        }

        int width = *(ushort*)(geometry + 16), height = *(ushort*)(geometry + 18);
        XcbNative.free(geometry);
        var translated = XcbNative.xcb_translate_coordinates_reply(_connection, XcbNative.xcb_translate_coordinates(_connection, window, Root, 0, 0), null);
        if (translated == null)
        {
            return null;
        }

        int x = *(short*)(translated + 12), y = *(short*)(translated + 14);
        XcbNative.free(translated);
        return (x, y, width, height);
    }

    public (int X, int Y)? Pointer()
    {
        var reply = XcbNative.xcb_query_pointer_reply(_connection, XcbNative.xcb_query_pointer(_connection, Root), null);
        if (reply == null)
        {
            return null;
        }

        try
        {
            return (*(short*)(reply + 16), *(short*)(reply + 18));
        }
        finally
        {
            XcbNative.free(reply);
        }
    }

    /// <summary>The keycode that produces <paramref name="keysym"/> on the current keyboard layout, or 0.</summary>
    public byte Keycode(uint keysym)
    {
        var count = (byte)(MaxKeycode - MinKeycode + 1);
        var reply = XcbNative.xcb_get_keyboard_mapping_reply(_connection, XcbNative.xcb_get_keyboard_mapping(_connection, MinKeycode, count), null);
        if (reply == null)
        {
            return 0;
        }

        try
        {
            var perKeycode = reply[1];
            var symbols = (uint*)(reply + 32);
            for (var code = 0; code < count; code++)
            {
                for (var column = 0; column < perKeycode; column++)
                {
                    if (symbols[(code * perKeycode) + column] == keysym)
                    {
                        return (byte)(MinKeycode + code);
                    }
                }
            }

            return 0;
        }
        finally
        {
            XcbNative.free(reply);
        }
    }

    public void Flush() => XcbNative.xcb_flush(_connection);

    /// <summary>Waits up to <paramref name="timeoutMs"/> for events and hands each one to <paramref name="handle"/>.</summary>
    public void Pump(int timeoutMs, Action<nint> handle)
    {
        var fd = new XcbNative.PollFd { fd = XcbNative.xcb_get_file_descriptor(_connection), events = 1 };
        XcbNative.Poll(&fd, 1, timeoutMs);
        while (true)
        {
            var evt = XcbNative.xcb_poll_for_event(_connection);
            if (evt == null)
            {
                return;
            }

            try
            {
                handle((nint)evt);
            }
            finally
            {
                XcbNative.free(evt);
            }
        }
    }

    /// <summary>Waits for one event matching <paramref name="match"/>, up to <paramref name="timeout"/>.</summary>
    public bool WaitFor(Func<nint, bool> match, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        var found = false;
        while (!found && Environment.TickCount64 < deadline)
        {
            Pump((int)Math.Max(1, deadline - Environment.TickCount64), evt => found |= match(evt));
        }

        return found;
    }

    public bool HasError => _connection == 0 || XcbNative.xcb_connection_has_error(_connection) != 0;

    public void Dispose()
    {
        var connection = Interlocked.Exchange(ref _connection, 0);
        if (connection != 0)
        {
            XcbNative.xcb_disconnect(connection);
        }
    }
}

/// <summary>X keysyms for Keynova's key names (keysymdef.h).</summary>
public static class X11Keys
{
    private static readonly Dictionary<string, uint> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x0020, ["Enter"] = 0xff0d, ["Tab"] = 0xff09, ["Escape"] = 0xff1b, ["Backspace"] = 0xff08,
        ["Delete"] = 0xffff, ["Insert"] = 0xff63, ["Home"] = 0xff50, ["End"] = 0xff57,
        ["PageUp"] = 0xff55, ["PageDown"] = 0xff56,
        ["Left"] = 0xff51, ["Up"] = 0xff52, ["Right"] = 0xff53, ["Down"] = 0xff54,
        ["Semicolon"] = 0x003b, ["Equals"] = 0x003d, ["Plus"] = 0x003d, ["Comma"] = 0x002c, ["Minus"] = 0x002d,
        ["Period"] = 0x002e, ["Slash"] = 0x002f, ["Backtick"] = 0x0060, ["BracketLeft"] = 0x005b,
        ["Backslash"] = 0x005c, ["BracketRight"] = 0x005d, ["Quote"] = 0x0027,
    };

    public const ushort ShiftMask = 1;
    public const ushort LockMask = 2;
    public const ushort ControlMask = 4;
    public const ushort Mod1Mask = 8;
    public const ushort Mod2Mask = 16;
    public const ushort Mod4Mask = 64;

    /// <summary>Caps Lock and Num Lock must not stop a shortcut from working.</summary>
    public static readonly ushort[] IgnoredCombinations = [0, LockMask, Mod2Mask, LockMask | Mod2Mask];

    public const ushort RelevantMask = ShiftMask | ControlMask | Mod1Mask | Mod4Mask;

    public static uint? Keysym(string key)
    {
        if (Named.TryGetValue(key, out var named))
        {
            return named;
        }

        if (key.Length == 1 && char.IsAsciiLetter(key[0]))
        {
            return char.ToLowerInvariant(key[0]);
        }

        if (key.Length == 1 && char.IsAsciiDigit(key[0]))
        {
            return key[0];
        }

        if (key.Length is 2 or 3 && key[0] is 'F' or 'f' && int.TryParse(key.AsSpan(1), out var number) && number is >= 1 and <= 24)
        {
            return (uint)(0xffbe + number - 1);
        }

        return null;
    }

    public static ushort Modifiers(Keynova.Domain.Input.ShortcutModifiers modifiers)
    {
        ushort mask = 0;
        if (modifiers.HasFlag(Keynova.Domain.Input.ShortcutModifiers.Shift))
        {
            mask |= ShiftMask;
        }

        if (modifiers.HasFlag(Keynova.Domain.Input.ShortcutModifiers.Control))
        {
            mask |= ControlMask;
        }

        if (modifiers.HasFlag(Keynova.Domain.Input.ShortcutModifiers.Alt))
        {
            mask |= Mod1Mask;
        }

        if (modifiers.HasFlag(Keynova.Domain.Input.ShortcutModifiers.Meta))
        {
            mask |= Mod4Mask;
        }

        return mask;
    }
}
