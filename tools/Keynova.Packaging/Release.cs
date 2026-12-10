using System.Text.RegularExpressions;

namespace Keynova.Packaging;

public enum TargetOs
{
    Windows,
    Linux,
    MacOS,
}

/// <summary>One package build: a version and a .NET runtime identifier (win-x64, linux-arm64, osx-arm64, ...).</summary>
public sealed partial record Release
{
    public const string Name = "Keynova";
    public const string PackageName = "keynova";
    public const string Executable = "keynova";
    public const string Summary = "Keyboard-first launcher for applications, commands and files";
    public const string Homepage = "https://github.com/IgorBabayan/keynova";
    public const string Publisher = "Keynova contributors";

    /// <summary>Same as the macOS login item's label, so the system sees one app.</summary>
    public const string BundleIdentifier = "io.github.igorbabayan.keynova";

    public Release(string version, string runtimeIdentifier)
    {
        // Plain numbers only: RPM forbids '-', Windows file versions need numbers, and tags are v<version>.
        if (!VersionPattern().IsMatch(version))
        {
            throw new ArgumentException($"Version '{version}' must look like 1.2.3.", nameof(version));
        }

        (Os, Architecture) = runtimeIdentifier switch
        {
            "win-x64" => (TargetOs.Windows, "x64"),
            "win-arm64" => (TargetOs.Windows, "arm64"),
            "linux-x64" => (TargetOs.Linux, "x64"),
            "linux-arm64" => (TargetOs.Linux, "arm64"),
            "osx-x64" => (TargetOs.MacOS, "x64"),
            "osx-arm64" => (TargetOs.MacOS, "arm64"),
            _ => throw new ArgumentException($"Unsupported runtime identifier '{runtimeIdentifier}'.", nameof(runtimeIdentifier)),
        };
        Version = version;
        RuntimeIdentifier = runtimeIdentifier;
    }

    public string Version { get; }

    public string RuntimeIdentifier { get; }

    public TargetOs Os { get; }

    /// <summary>x64 or arm64.</summary>
    public string Architecture { get; }

    public string Tag => "v" + Version;

    /// <summary>Architecture names as each Linux format spells them.</summary>
    public string DebianArchitecture => Architecture == "x64" ? "amd64" : "arm64";

    public string RpmArchitecture => Architecture == "x64" ? "x86_64" : "aarch64";

    public string AppImageArchitecture => RpmArchitecture;

    /// <summary>The files this build produces, by the name the workflow refers to them.</summary>
    public IReadOnlyDictionary<string, string> Artifacts => Os switch
    {
        TargetOs.Windows => new Dictionary<string, string>
        {
            ["setup"] = $"keynova-{Version}-win-{Architecture}-setup.exe",
            ["zip"] = $"keynova-{Version}-win-{Architecture}.zip",
        },
        TargetOs.Linux => new Dictionary<string, string>
        {
            ["appimage"] = $"keynova-{Version}-{AppImageArchitecture}.AppImage",
            ["deb"] = $"keynova_{Version}_{DebianArchitecture}.deb",
            ["rpm"] = $"keynova-{Version}-1.{RpmArchitecture}.rpm",
        },
        _ => new Dictionary<string, string>
        {
            ["dmg"] = $"keynova-{Version}-macos-{Architecture}.dmg",
        },
    };

    [GeneratedRegex(@"\A\d+\.\d+\.\d+\z")]
    private static partial Regex VersionPattern();
}
