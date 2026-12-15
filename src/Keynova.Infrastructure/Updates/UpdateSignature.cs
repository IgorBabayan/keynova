using System.Reflection;
using System.Security.Cryptography;

namespace Keynova.Infrastructure.Updates;

/// <summary>
/// ECDSA P-256 / SHA-256 signature (DER) over the exact bytes of a release's SHA256SUMS.txt. The private key exists
/// only as a GitHub Actions secret; the public key is built into release builds.
/// </summary>
public static class UpdateSignature
{
    private const string PublicKeyMetadata = "UpdatePublicKey";

    /// <summary>The public key of this build (Base64 SubjectPublicKeyInfo), or null when built without one.</summary>
    public static string? BuiltInPublicKey { get; } = typeof(UpdateSignature).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == PublicKeyMetadata)?.Value is { Length: > 0 } key ? key : null;

    /// <summary>False for a wrong signature, and for a signature or key that can't be read.</summary>
    public static bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, string publicKey)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }
}
