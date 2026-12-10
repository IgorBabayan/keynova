using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Keynova.Platform.MacOS.Native;

/// <summary>
/// The Objective-C runtime and the few Core Foundation calls Keynova needs, without a binding library:
/// each message send is one P/Invoke to objc_msgSend with the matching signature.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint objc_getClass(string name);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint sel_registerName(string name);

    [LibraryImport(Lib)]
    public static partial nint objc_autoreleasePoolPush();

    [LibraryImport(Lib)]
    public static partial void objc_autoreleasePoolPop(nint pool);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint Send(nint receiver, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint Send(nint receiver, nint selector, nint a);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint Send(nint receiver, nint selector, nint a, nint b);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint Send(nint receiver, nint selector, nint a, nint b, nint c);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendUInt(nint receiver, nint selector, nuint a);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendSize(nint receiver, nint selector, CGSize size);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendBytes(nint receiver, nint selector, byte* bytes, nuint length, nuint encoding);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool SendBool(nint receiver, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool SendBool(nint receiver, nint selector, nint a);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool SendBool(nint receiver, nint selector, nint a, nint b);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool SendBoolUInt(nint receiver, nint selector, nuint a);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial long SendLong(nint receiver, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial int SendInt(nint receiver, nint selector);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nuint SendNUInt(nint receiver, nint selector);

    [LibraryImport(CoreFoundation)]
    public static partial void CFRelease(nint value);

    [LibraryImport(CoreFoundation)]
    public static partial nint CFArrayGetCount(nint array);

    [LibraryImport(CoreFoundation)]
    public static partial nint CFArrayGetValueAtIndex(nint array, nint index);

    [LibraryImport(CoreFoundation)]
    public static partial nint CFDictionaryGetValue(nint dictionary, nint key);

    [LibraryImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CFNumberGetValue(nint number, nint type, void* value);

    [LibraryImport(CoreFoundation)]
    public static partial nint CFDictionaryCreate(nint allocator, nint* keys, nint* values, nint count, nint keyCallbacks, nint valueCallbacks);

    private const nuint Utf8Encoding = 4;

    /// <summary>An autoreleased NSString; only valid inside an <see cref="AutoreleasePool"/>.</summary>
    public static nint String(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        fixed (byte* pointer = bytes)
        {
            var alloc = Send(objc_getClass("NSString"), Sel.Alloc);
            var instance = SendBytes(alloc, Sel.InitWithBytes, pointer, (nuint)bytes.Length, Utf8Encoding);
            return Send(instance, Sel.Autorelease);
        }
    }

    public static string? ToManaged(nint nsString)
    {
        if (nsString == 0)
        {
            return null;
        }

        var utf8 = Send(nsString, Sel.Utf8String);
        return utf8 == 0 ? null : Marshal.PtrToStringUTF8(utf8);
    }

    /// <summary>Scopes Objective-C autoreleased objects to a block of managed code on any thread.</summary>
    public readonly struct AutoreleasePool : IDisposable
    {
        private readonly nint _pool;

        public AutoreleasePool() => _pool = objc_autoreleasePoolPush();

        public void Dispose() => objc_autoreleasePoolPop(_pool);
    }

    /// <summary>Selectors are interned by the runtime; looking them up once keeps message sends cheap.</summary>
    internal static class Sel
    {
        public static readonly nint Alloc = sel_registerName("alloc");
        public static readonly nint Autorelease = sel_registerName("autorelease");
        public static readonly nint InitWithBytes = sel_registerName("initWithBytes:length:encoding:");
        public static readonly nint Utf8String = sel_registerName("UTF8String");
        public static readonly nint Count = sel_registerName("count");
        public static readonly nint ObjectAtIndex = sel_registerName("objectAtIndex:");
        public static readonly nint IsEqualToString = sel_registerName("isEqualToString:");
        public static readonly nint SharedWorkspace = sel_registerName("sharedWorkspace");
        public static readonly nint SharedApplication = sel_registerName("sharedApplication");
        public static readonly nint FrontmostApplication = sel_registerName("frontmostApplication");
        public static readonly nint ProcessIdentifier = sel_registerName("processIdentifier");
        public static readonly nint LocalizedName = sel_registerName("localizedName");
        public static readonly nint BundleIdentifier = sel_registerName("bundleIdentifier");
        public static readonly nint GeneralPasteboard = sel_registerName("generalPasteboard");
        public static readonly nint ChangeCount = sel_registerName("changeCount");
        public static readonly nint Types = sel_registerName("types");
        public static readonly nint StringForType = sel_registerName("stringForType:");
    }

    public static nint Class(string name) => objc_getClass(name);

    /// <summary>The NSRunningApplication in front, or 0.</summary>
    public static nint FrontmostApplication() =>
        Send(Send(Class("NSWorkspace"), Sel.SharedWorkspace), Sel.FrontmostApplication);

    public static int FrontmostProcessId() => FrontmostApplication() is var app and not 0 ? SendInt(app, Sel.ProcessIdentifier) : 0;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGPoint
{
    public double X;
    public double Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize
{
    public double Width;
    public double Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGRect
{
    public CGPoint Origin;
    public CGSize Size;
}

/// <summary>Core Graphics: synthetic key events, the pointer, windows and displays.</summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class CoreGraphics
{
    private const string Lib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [LibraryImport(Lib)]
    public static partial nint CGEventCreate(nint source);

    [LibraryImport(Lib)]
    public static partial CGPoint CGEventGetLocation(nint eventRef);

    [LibraryImport(Lib)]
    public static partial nint CGEventSourceCreate(int stateId);

    [LibraryImport(Lib)]
    public static partial nint CGEventCreateKeyboardEvent(nint source, ushort virtualKey, [MarshalAs(UnmanagedType.U1)] bool keyDown);

    [LibraryImport(Lib)]
    public static partial void CGEventSetFlags(nint eventRef, ulong flags);

    [LibraryImport(Lib)]
    public static partial void CGEventPost(int tap, nint eventRef);

    [LibraryImport(Lib)]
    public static partial nint CGWindowListCopyWindowInfo(uint option, uint relativeToWindow);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool CGRectMakeWithDictionaryRepresentation(nint dictionary, out CGRect rect);

    public const ulong CommandFlag = 0x100000;
    public const int HidEventTap = 0;
    public const int CombinedSessionState = 0;
}

/// <summary>Accessibility trust: the permission needed to send keystrokes to other apps.</summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class Accessibility
{
    private const string Lib = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool AXIsProcessTrusted();

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool AXIsProcessTrustedWithOptions(nint options);

    /// <summary>Shows the system prompt that sends the user to Privacy &amp; Security → Accessibility.</summary>
    public static bool RequestTrust()
    {
        using var pool = new ObjC.AutoreleasePool();
        var key = ObjC.String("AXTrustedCheckOptionPrompt");
        var yes = ObjC.Send(ObjC.Class("NSNumber"), ObjC.sel_registerName("numberWithBool:"), 1);
        var dictionary = ObjC.Send(ObjC.Class("NSDictionary"), ObjC.sel_registerName("dictionaryWithObject:forKey:"), yes, key);
        return AXIsProcessTrustedWithOptions(dictionary);
    }
}

/// <summary>Running work on the main thread, where AppKit and Carbon expect to be called.</summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class MainThread
{
    private const string System = "/usr/lib/libSystem.B.dylib";

    [LibraryImport(System)]
    private static partial int pthread_main_np();

    [LibraryImport(System)]
    private static partial void dispatch_async_f(nint queue, nint context, delegate* unmanaged<nint, void> work);

    [LibraryImport(System, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint dlsym(nint handle, string symbol);

    private static readonly nint MainQueue = dlsym(-2 /* RTLD_DEFAULT */, "_dispatch_main_q");

    public static bool IsCurrent => pthread_main_np() != 0;

    /// <summary>
    /// Runs <paramref name="work"/> on the main thread and waits for it, up to <paramref name="timeout"/>.
    /// Never blocks forever: if the main thread is busy, the work is abandoned (it checks <c>abandoned</c>).
    /// </summary>
    public static bool Invoke(Action<Func<bool>> work, TimeSpan timeout)
    {
        if (IsCurrent)
        {
            work(static () => false);
            return true;
        }

        var job = new Job(work);
        var handle = GCHandle.Alloc(job);
        dispatch_async_f(MainQueue, GCHandle.ToIntPtr(handle), &Run);
        if (job.Done.Wait(timeout))
        {
            return true;
        }

        job.Abandoned = true;
        return false;
    }

    private sealed class Job(Action<Func<bool>> work)
    {
        public ManualResetEventSlim Done { get; } = new();

        public volatile bool Abandoned;

        public void Execute()
        {
            try
            {
                work(() => Abandoned);
            }
            finally
            {
                Done.Set();
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void Run(nint context)
    {
        var handle = GCHandle.FromIntPtr(context);
        var job = (Job)handle.Target!;
        handle.Free();
        try
        {
            job.Execute();
        }
        catch (Exception)
        {
            // Exceptions must not cross into libdispatch; the caller sees a timeout or the work's own result.
        }
    }
}
