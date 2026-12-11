using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Keynova.Platform.Abstractions;

namespace Keynova.Platform.Windows;

/// <summary>
/// Windows Credential Manager (generic credentials of the signed-in user, protected by Windows for that user). Shown in
/// Control Panel → Credential Manager → Windows Credentials under the same name.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsSecretStore : ISecretStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    /// <summary>The most Windows stores in one generic credential.</summary>
    public const int MaxSecretBytes = 2560;

    public string Name => "Windows Credential Manager";

    public bool IsSupported => true;

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CredReadW(name, CredTypeGeneric, 0, out var credential))
        {
            var error = Marshal.GetLastPInvokeError();
            return error == ErrorNotFound
                ? Task.FromResult<string?>(null)
                : Task.FromException<string?>(new SecretStoreException($"Credential Manager couldn't read it (error {error})."));
        }

        try
        {
            var size = (int)credential->CredentialBlobSize;
            return Task.FromResult<string?>(size == 0 ? null : Encoding.UTF8.GetString(credential->CredentialBlob, size));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(new Span<byte>(credential->CredentialBlob, (int)credential->CredentialBlobSize));
            CredFree(credential);
        }
    }

    public Task SetAsync(string name, string secret, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = Encoding.UTF8.GetBytes(secret);
        try
        {
            if (bytes.Length > MaxSecretBytes)
            {
                return Task.FromException(new SecretStoreException("It's too long for Credential Manager."));
            }

            fixed (char* target = name)
            fixed (char* user = "Keynova")
            fixed (byte* blob = bytes)
            {
                var credential = new Credential
                {
                    Type = CredTypeGeneric,
                    TargetName = target,
                    CredentialBlobSize = (uint)bytes.Length,
                    CredentialBlob = blob,
                    Persist = CredPersistLocalMachine,
                    UserName = user,
                };
                if (!CredWriteW(&credential, 0))
                {
                    return Task.FromException(new SecretStoreException($"Credential Manager couldn't save it (error {Marshal.GetLastPInvokeError()})."));
                }
            }

            return Task.CompletedTask;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CredDeleteW(name, CredTypeGeneric, 0))
        {
            return Task.FromResult(true);
        }

        var error = Marshal.GetLastPInvokeError();
        return error == ErrorNotFound
            ? Task.FromResult(false)
            : Task.FromException<bool>(new SecretStoreException($"Credential Manager couldn't remove it (error {error})."));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public uint LastWrittenLow;
        public uint LastWrittenHigh;
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredReadW(string target, uint type, uint flags, out Credential* credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWriteW(Credential* credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDeleteW(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
    private static partial void CredFree(void* buffer);
}
