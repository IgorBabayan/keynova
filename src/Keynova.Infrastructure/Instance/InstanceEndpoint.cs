using System.Security.Cryptography;
using System.Text;

namespace Keynova.Infrastructure.Instance;

/// <summary>Where the single-instance lock and the request channel live for the current user.</summary>
public sealed record InstanceEndpoint(string LockFilePath, string PipeName, string RuntimeDirectory)
{
    // Unix domain socket paths are limited to ~104–108 bytes.
    private const int MaxSocketPathLength = 100;

    /// <summary>On Unix the channel is a socket file; on Windows a named pipe.</summary>
    public bool IsSocketPath => Path.IsPathRooted(PipeName);

    public static InstanceEndpoint For(AppPaths paths)
    {
        // Distinct per user and per data directory, so portable copies and tests never collide.
        var identity = $"{Environment.UserDomainName}\\{Environment.UserName}|{Path.GetFullPath(paths.DataDirectory)}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
        var name = $"keynova-{hash}";
        var lockFile = Path.Combine(paths.DataDirectory, "instance.lock");
        if (OperatingSystem.IsWindows())
        {
            return new InstanceEndpoint(lockFile, name, paths.RuntimeDirectory);
        }

        var socket = Path.Combine(paths.RuntimeDirectory, name + ".sock");
        return new InstanceEndpoint(lockFile, socket.Length <= MaxSocketPathLength ? socket : name, paths.RuntimeDirectory);
    }
}
