using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Keynova.Platform.Abstractions;

namespace Keynova.Platform.MacOS;

/// <summary>
/// The login keychain: a generic password per name, shown in Keychain Access under the same name. macOS asks the user
/// when another app (or a new Keynova build) reads it.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class MacSecretStore : ISecretStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ErrItemNotFound = -25300;
    private const int ErrDuplicateItem = -25299;
    private const int ErrUserCanceled = -128;
    private static readonly byte[] Account = "Keynova"u8.ToArray();

    public string Name => "the macOS Keychain";

    public bool IsSupported => true;

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var service = Encoding.UTF8.GetBytes(name);
        uint length;
        void* data;
        int status;
        fixed (byte* s = service)
        fixed (byte* a = Account)
        {
            status = SecKeychainFindGenericPassword(0, (uint)service.Length, s, (uint)Account.Length, a, &length, &data, null);
        }

        if (status == ErrItemNotFound)
        {
            return Task.FromResult<string?>(null);
        }

        if (status != 0)
        {
            return Task.FromException<string?>(Failure("read", status));
        }

        try
        {
            return Task.FromResult<string?>(length == 0 ? null : Encoding.UTF8.GetString((byte*)data, (int)length));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(new Span<byte>(data, (int)length));
            SecKeychainItemFreeContent(null, data);
        }
    }

    public Task SetAsync(string name, string secret, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var service = Encoding.UTF8.GetBytes(name);
        var bytes = Encoding.UTF8.GetBytes(secret);
        try
        {
            fixed (byte* s = service)
            fixed (byte* a = Account)
            fixed (byte* p = bytes)
            {
                var status = SecKeychainAddGenericPassword(0, (uint)service.Length, s, (uint)Account.Length, a, (uint)bytes.Length, p, null);
                if (status == ErrDuplicateItem)
                {
                    nint item;
                    status = SecKeychainFindGenericPassword(0, (uint)service.Length, s, (uint)Account.Length, a, null, null, &item);
                    if (status == 0)
                    {
                        status = SecKeychainItemModifyAttributesAndData(item, null, (uint)bytes.Length, p);
                        CFRelease(item);
                    }
                }

                return status == 0 ? Task.CompletedTask : Task.FromException(Failure("save", status));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var service = Encoding.UTF8.GetBytes(name);
        fixed (byte* s = service)
        fixed (byte* a = Account)
        {
            nint item;
            var status = SecKeychainFindGenericPassword(0, (uint)service.Length, s, (uint)Account.Length, a, null, null, &item);
            if (status == ErrItemNotFound)
            {
                return Task.FromResult(false);
            }

            if (status == 0)
            {
                status = SecKeychainItemDelete(item);
                CFRelease(item);
            }

            return status == 0 ? Task.FromResult(true) : Task.FromException<bool>(Failure("remove", status));
        }
    }

    private static SecretStoreException Failure(string verb, int status) => status == ErrUserCanceled
        ? new SecretStoreException("access to the keychain was denied.")
        : new SecretStoreException($"the keychain couldn't {verb} it (error {status}).");

    [LibraryImport(Security)]
    private static partial int SecKeychainFindGenericPassword(
        nint keychainOrArray, uint serviceNameLength, byte* serviceName, uint accountNameLength, byte* accountName, uint* passwordLength, void** passwordData, nint* itemRef);

    [LibraryImport(Security)]
    private static partial int SecKeychainAddGenericPassword(
        nint keychain, uint serviceNameLength, byte* serviceName, uint accountNameLength, byte* accountName, uint passwordLength, void* passwordData, nint* itemRef);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemModifyAttributesAndData(nint itemRef, void* attrList, uint length, void* data);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemFreeContent(void* attrList, void* data);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemDelete(nint itemRef);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint value);
}
