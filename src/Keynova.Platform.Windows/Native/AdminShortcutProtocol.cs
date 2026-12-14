using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Keynova.Domain.Input;

namespace Keynova.Platform.Windows.Native;

/// <summary>A Win shortcut the administrator helper watches for on Keynova's behalf.</summary>
internal readonly record struct AdminShortcut(byte VirtualKey, ShortcutModifiers Modifiers, int NativeId);

/// <summary>
/// The channel between Keynova and its administrator helper. Windows hides keys typed into apps running as
/// administrator from Keynova's keyboard hook; the helper runs elevated, sees them, and reports the Win
/// shortcuts it was given.
/// <para>
/// Fixed-size binary frames, so neither side allocates per key press:
/// Keynova → helper: <c>[1][count][count × (virtual key, modifiers, id int32 LE)]</c>, the whole set each time;
/// helper → Keynova: <c>[2][id int32 LE]</c> when a shortcut was pressed;
/// Keynova → helper: <c>[3][0][window int64 LE]</c> when Windows refused Keynova the foreground for its window.
/// </para>
/// </summary>
internal static class AdminShortcutProtocol
{
    public const byte ShortcutsMessage = 1;
    public const byte FiredMessage = 2;
    public const byte FocusMessage = 3;
    public const int MaxShortcuts = byte.MaxValue;
    public const int EntrySize = 6;
    public const int FiredSize = 5;

    /// <summary>Two header bytes (as every Keynova → helper frame has) and the window handle.</summary>
    public const int FocusSize = 10;

    /// <summary>
    /// How the helper opens the channel. Not <see cref="PipeOptions.CurrentUserOnly"/>: .NET checks it by comparing
    /// the pipe's owner with the caller's default owner, which is the Administrators group in an elevated
    /// process, so the helper was refused by every Keynova running without administrator rights. The helper
    /// checks the other end itself with <see cref="IsTrustedServer"/>.
    /// </summary>
    public static readonly PipeOptions HelperPipeOptions = PipeOptions.Asynchronous;

    /// <summary>Per user and per Keynova executable, so a portable copy never talks to another copy's helper.</summary>
    public static string PipeName(string userSid, string executablePath)
    {
        var identity = $"{userSid}|{executablePath.ToUpperInvariant()}";
        return "keynova-admin-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
    }

    /// <summary>
    /// Whether the process at the other end of the channel is this Keynova executable running as the same user,
    /// whatever its elevation. Anything else that took the name is never talked to.
    /// </summary>
    public static bool IsTrustedServer(string? serverPath, string? serverUserSid, string executablePath, string userSid) =>
        !string.IsNullOrEmpty(serverPath)
        && string.Equals(serverUserSid, userSid, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetFullPath(serverPath), Path.GetFullPath(executablePath), StringComparison.OrdinalIgnoreCase);

    public static byte[] EncodeShortcuts(IReadOnlyCollection<AdminShortcut> shortcuts)
    {
        var count = Math.Min(shortcuts.Count, MaxShortcuts);
        var frame = new byte[2 + (count * EntrySize)];
        frame[0] = ShortcutsMessage;
        frame[1] = (byte)count;
        var offset = 2;
        foreach (var shortcut in shortcuts.Take(count))
        {
            frame[offset] = shortcut.VirtualKey;
            frame[offset + 1] = (byte)shortcut.Modifiers;
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(offset + 2), shortcut.NativeId);
            offset += EntrySize;
        }

        return frame;
    }

    /// <summary>
    /// Decodes the entries after the two-byte header. Entries without the Win key or on a modifier key are
    /// dropped: the helper must never report ordinary typing from administrator windows.
    /// </summary>
    public static AdminShortcut[] DecodeShortcuts(ReadOnlySpan<byte> entries)
    {
        var result = new List<AdminShortcut>(entries.Length / EntrySize);
        for (var offset = 0; offset + EntrySize <= entries.Length; offset += EntrySize)
        {
            var virtualKey = entries[offset];
            var modifiers = (ShortcutModifiers)entries[offset + 1];
            if ((modifiers & ShortcutModifiers.Meta) == 0 || WindowsVirtualKeys.IsModifier(virtualKey))
            {
                continue;
            }

            result.Add(new AdminShortcut(virtualKey, modifiers, BinaryPrimitives.ReadInt32LittleEndian(entries[(offset + 2)..])));
        }

        return [.. result];
    }

    public static void EncodeFired(int nativeId, Span<byte> frame)
    {
        frame[0] = FiredMessage;
        BinaryPrimitives.WriteInt32LittleEndian(frame[1..], nativeId);
    }

    public static bool TryDecodeFired(ReadOnlySpan<byte> frame, out int nativeId)
    {
        nativeId = 0;
        if (frame.Length < FiredSize || frame[0] != FiredMessage)
        {
            return false;
        }

        nativeId = BinaryPrimitives.ReadInt32LittleEndian(frame[1..]);
        return true;
    }

    public static void EncodeFocus(nint window, Span<byte> frame)
    {
        frame[0] = FocusMessage;
        frame[1] = 0;
        BinaryPrimitives.WriteInt64LittleEndian(frame[2..], window);
    }

    /// <summary>Reads the window handle that follows a focus frame's two-byte header.</summary>
    public static bool TryDecodeFocus(ReadOnlySpan<byte> payload, out nint window)
    {
        window = 0;
        if (payload.Length < FocusSize - 2)
        {
            return false;
        }

        window = (nint)BinaryPrimitives.ReadInt64LittleEndian(payload);
        return window != 0;
    }

    /// <summary>
    /// Whether the helper may bring a window owned by <paramref name="windowProcessId"/> to the front: only one of
    /// the Keynova it is connected to, never another app's window.
    /// </summary>
    public static bool MayFocus(uint windowProcessId, uint keynovaProcessId) =>
        keynovaProcessId != 0 && windowProcessId == keynovaProcessId;
}
