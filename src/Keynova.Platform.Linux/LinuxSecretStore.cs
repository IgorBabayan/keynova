using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Keynova.Platform.Abstractions;

namespace Keynova.Platform.Linux;

/// <summary>
/// The desktop's Secret Service (GNOME Keyring, KWallet, or KeePassXC with Secret Service integration on), through
/// libsecret. The library is loaded on first use only; without it the store reports itself unavailable. Each secret is
/// found by two attributes, application=keynova and name=…, the way seahorse and secret-tool show them.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class LinuxSecretStore : ISecretStore
{
    private const string SchemaName = "org.keynova.Secret";
    private static readonly Lazy<Api?> Library = new(Api.Load);

    public string Name => "the Secret Service (GNOME Keyring, KWallet or KeePassXC)";

    public bool IsSupported => Library.Value is not null;

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var api = Library.Value ?? throw Missing();
        return Task.FromResult(Call(api, name, (schema, attributes, error) =>
        {
            var secret = api.Lookup(schema, attributes, 0, error);
            if (secret == 0)
            {
                return null;
            }

            try
            {
                var length = Strlen((byte*)secret);
                return Encoding.UTF8.GetString((byte*)secret, length);
            }
            finally
            {
                // Overwrites the secret before freeing it.
                api.PasswordFree(secret);
            }
        }, "read"));
    }

    public Task SetAsync(string name, string secret, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var api = Library.Value ?? throw Missing();
        var bytes = Utf8(secret);
        var label = Utf8($"Keynova: {name}");
        try
        {
            Call(api, name, (schema, attributes, error) =>
            {
                fixed (byte* password = bytes)
                fixed (byte* text = label)
                {
                    return api.Store(schema, attributes, null, text, password, 0, error) != 0 ? "ok" : null;
                }
            }, "save");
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
        var api = Library.Value ?? throw Missing();
        var removed = Call(api, name, (schema, attributes, error) => api.Clear(schema, attributes, 0, error) != 0 ? "removed" : null, "remove");
        return Task.FromResult(removed is not null);
    }

    private static SecretStoreException Missing() => new("libsecret isn't installed (install libsecret-1-0 or libsecret).");

    /// <summary>Builds the schema and the attribute table, runs <paramref name="call"/>, and turns a GError into an exception.</summary>
    private delegate string? SecretCall(nint schema, nint attributes, nint* error);

    private static string? Call(Api api, string name, SecretCall call, string verb)
    {
        var schemaName = Utf8(SchemaName);
        var applicationKey = Utf8("application");
        var nameKey = Utf8("name");
        var applicationValue = Utf8("keynova");
        var nameValue = Utf8(name);
        fixed (byte* schemaNamePtr = schemaName)
        fixed (byte* applicationKeyPtr = applicationKey)
        fixed (byte* nameKeyPtr = nameKey)
        fixed (byte* applicationValuePtr = applicationValue)
        fixed (byte* nameValuePtr = nameValue)
        {
            var schema = new SecretSchema { Name = schemaNamePtr, Flags = 0 };
            schema.Attributes[0] = (nint)applicationKeyPtr;
            schema.Attributes[1] = 0; // SECRET_SCHEMA_ATTRIBUTE_STRING
            schema.Attributes[2] = (nint)nameKeyPtr;
            schema.Attributes[3] = 0;
            var table = api.HashTableNew(api.StrHash, api.StrEqual);
            try
            {
                api.HashTableInsert(table, (nint)applicationKeyPtr, (nint)applicationValuePtr);
                api.HashTableInsert(table, (nint)nameKeyPtr, (nint)nameValuePtr);
                nint error = 0;
                var result = call((nint)(&schema), table, &error);
                if (error != 0)
                {
                    var text = ((GError*)error)->Message;
                    var message = text == 0 ? null : Marshal.PtrToStringUTF8(text);
                    api.ErrorFree(error);
                    throw new SecretStoreException($"the Secret Service couldn't {verb} it{(string.IsNullOrEmpty(message) ? "." : $": {message}")}");
                }

                return result;
            }
            finally
            {
                api.HashTableUnref(table);
            }
        }
    }

    private static byte[] Utf8(string text)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
        Encoding.UTF8.GetBytes(text, bytes);
        return bytes;
    }

    private static int Strlen(byte* text)
    {
        var length = 0;
        while (text[length] != 0)
        {
            length++;
        }

        return length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GError
    {
        public uint Domain;
        public int Code;
        public nint Message;
    }

    /// <summary>SecretSchema: a name, flags, 32 (name, type) attribute pairs ended by a null name, and reserved fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SecretSchema
    {
        public byte* Name;
        public int Flags;
        public AttributePairs Attributes;
        public int Reserved;
        public nint Reserved1;
        public nint Reserved2;
        public nint Reserved3;
        public nint Reserved4;
        public nint Reserved5;
        public nint Reserved6;
        public nint Reserved7;
    }

    /// <summary>32 × { const gchar *name; SecretSchemaAttributeType type; } — the type is an int padded to a pointer.</summary>
    [System.Runtime.CompilerServices.InlineArray(64)]
    private struct AttributePairs
    {
        private nint _element;
    }

    /// <summary>The libsecret and GLib functions used, resolved by name so nothing is required at startup.</summary>
    private sealed class Api
    {
        public required delegate* unmanaged<nint, nint, nint, nint*, nint> Lookup { get; init; }

        public required delegate* unmanaged<nint, nint, byte*, byte*, byte*, nint, nint*, int> Store { get; init; }

        public required delegate* unmanaged<nint, nint, nint, nint*, int> Clear { get; init; }

        public required delegate* unmanaged<nint, void> PasswordFree { get; init; }

        public required delegate* unmanaged<nint, nint, nint> HashTableNew { get; init; }

        public required delegate* unmanaged<nint, nint, nint, int> HashTableInsert { get; init; }

        public required delegate* unmanaged<nint, void> HashTableUnref { get; init; }

        public required delegate* unmanaged<nint, void> ErrorFree { get; init; }

        public required nint StrHash { get; init; }

        public required nint StrEqual { get; init; }

        public static Api? Load()
        {
            if (!NativeLibrary.TryLoad("libsecret-1.so.0", out var secret) || !NativeLibrary.TryLoad("libglib-2.0.so.0", out var glib))
            {
                return null;
            }

            try
            {
                return new Api
                {
                    Lookup = (delegate* unmanaged<nint, nint, nint, nint*, nint>)NativeLibrary.GetExport(secret, "secret_password_lookupv_sync"),
                    Store = (delegate* unmanaged<nint, nint, byte*, byte*, byte*, nint, nint*, int>)NativeLibrary.GetExport(secret, "secret_password_storev_sync"),
                    Clear = (delegate* unmanaged<nint, nint, nint, nint*, int>)NativeLibrary.GetExport(secret, "secret_password_clearv_sync"),
                    PasswordFree = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(secret, "secret_password_free"),
                    HashTableNew = (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(glib, "g_hash_table_new"),
                    HashTableInsert = (delegate* unmanaged<nint, nint, nint, int>)NativeLibrary.GetExport(glib, "g_hash_table_insert"),
                    HashTableUnref = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(glib, "g_hash_table_unref"),
                    ErrorFree = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(glib, "g_error_free"),
                    StrHash = NativeLibrary.GetExport(glib, "g_str_hash"),
                    StrEqual = NativeLibrary.GetExport(glib, "g_str_equal"),
                };
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
        }
    }
}
