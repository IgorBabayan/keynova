using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace Keynova.Platform.Windows.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SIZE
{
    public int cx;
    public int cy;
}

[GeneratedComInterface]
[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
internal partial interface IShellItem
{
    [PreserveSig]
    int BindToHandler(nint pbc, in Guid bhid, in Guid riid, out nint ppv);

    [PreserveSig]
    int GetParent(out nint ppsi);

    [PreserveSig]
    int GetDisplayName(uint sigdnName, out nint ppszName);

    [PreserveSig]
    int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);

    [PreserveSig]
    int Compare(nint psi, uint hint, out int piOrder);
}

/// <summary>Only the slots up to GetString are used; the order must match the native vtable.</summary>
[GeneratedComInterface]
[Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93")]
internal partial interface IShellItem2 : IShellItem
{
    [PreserveSig]
    int GetPropertyStore(int flags, in Guid riid, out nint ppv);

    [PreserveSig]
    int GetPropertyStoreWithCreateObject(int flags, nint punkCreateObject, in Guid riid, out nint ppv);

    [PreserveSig]
    int GetPropertyStoreForKeys(nint rgKeys, uint cKeys, int flags, in Guid riid, out nint ppv);

    [PreserveSig]
    int GetPropertyDescriptionList(in PROPERTYKEY keyType, in Guid riid, out nint ppv);

    [PreserveSig]
    int Update(nint pbc);

    [PreserveSig]
    int GetProperty(in PROPERTYKEY key, nint ppropvar);

    [PreserveSig]
    int GetCLSID(in PROPERTYKEY key, out Guid pclsid);

    [PreserveSig]
    int GetFileTime(in PROPERTYKEY key, out long pft);

    [PreserveSig]
    int GetInt32(in PROPERTYKEY key, out int pi);

    [PreserveSig]
    int GetString(in PROPERTYKEY key, out nint ppsz);
}

[GeneratedComInterface]
[Guid("70629033-e363-4a28-a567-0db78006e6d7")]
internal partial interface IEnumShellItems
{
    [PreserveSig]
    int Next(uint celt, out IShellItem2? rgelt, out uint pceltFetched);

    [PreserveSig]
    int Skip(uint celt);

    [PreserveSig]
    int Reset();

    [PreserveSig]
    int Clone(out nint ppenum);
}

[GeneratedComInterface]
[Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
internal partial interface IShellItemImageFactory
{
    [PreserveSig]
    int GetImage(SIZE size, uint flags, out nint phbm);
}

[SupportedOSPlatform("windows")]
internal static partial class ShellNative
{
    public const uint SIGDN_NORMALDISPLAY = 0;
    public const uint SIIGBF_BIGGERSIZEOK = 0x1;
    public const uint SIIGBF_ICONONLY = 0x4;

    public static readonly Guid IID_IShellItem2 = new("7e9fb0d3-919f-4307-ab2e-9b1860310c93");
    public static readonly Guid IID_IEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");
    public static readonly Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");

    /// <summary>System.AppUserModel.ID</summary>
    public static readonly PROPERTYKEY PKEY_AppUserModel_ID = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int SHLoadIndirectString(string pszSource, char* pszOutBuf, uint cchOutBuf, nint ppvReserved);

    /// <summary>The text of "@file.dll,-id" or "@{Package?ms-resource://…}", in the user's language; null when it can't be loaded.</summary>
    public static unsafe string? LoadIndirectString(string source)
    {
        const int Capacity = 1024;
        var buffer = stackalloc char[Capacity];
        buffer[0] = '\0';
        return SHLoadIndirectString(source, buffer, Capacity, 0) < 0 ? null : new string(buffer);
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHCreateItemFromParsingName(string pszPath, nint pbc, in Guid riid, out IShellItem2? ppv);

    /// <summary>Reads and frees a string the shell allocated with CoTaskMemAlloc.</summary>
    public static string? TakeString(nint pointer)
    {
        if (pointer == 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(pointer);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }
}
