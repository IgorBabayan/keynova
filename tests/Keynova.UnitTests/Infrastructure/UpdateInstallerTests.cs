using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Keynova.Application.Launcher;
using Keynova.Application.Updates;
using Keynova.Infrastructure.Updates;
using Keynova.Packaging;
using Keynova.Platform.Abstractions;

namespace Keynova.UnitTests.Infrastructure;

[TestClass]
public sealed class UpdateInstallerTests
{
    private const string Version = "0.3.7";
    private const int ProcessId = 4242;

    private static readonly ECDsa SigningKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly string PublicKey = Convert.ToBase64String(SigningKey.ExportSubjectPublicKeyInfo());

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "keynova-update-tests", Guid.NewGuid().ToString("N"));

        public TempDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class Releases : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, byte[] Body)> Files { get; } = [];

        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            var (status, body) = Files.TryGetValue(request.RequestUri!.AbsoluteUri, out var file) ? file : (HttpStatusCode.NotFound, []);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }

        public void Publish(string asset, byte[] body, string? checksum = null, ECDsa? signedWith = null)
        {
            Files[GitHubUpdateInstaller.AssetUri(Version, asset).AbsoluteUri] = (HttpStatusCode.OK, body);
            var sums = $"{checksum ?? Convert.ToHexStringLower(SHA256.HashData(body))}  {asset}\n{new string('0', 64)}  other.zip\n";
            var bytes = System.Text.Encoding.UTF8.GetBytes(sums);
            Files[GitHubUpdateInstaller.AssetUri(Version, GitHubUpdateInstaller.ChecksumsFile).AbsoluteUri] = (HttpStatusCode.OK, bytes);
            Files[GitHubUpdateInstaller.AssetUri(Version, GitHubUpdateInstaller.SignatureFile).AbsoluteUri] =
                (HttpStatusCode.OK, (signedWith ?? SigningKey).SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        }
    }

    private sealed class Runner : IProcessRunner
    {
        public List<(string Program, IReadOnlyList<string> Arguments)> Started { get; } = [];

        public List<(string Program, IReadOnlyList<string> Arguments)> Ran { get; } = [];

        public Func<string, IReadOnlyList<string>, (int, string)> OnRun { get; set; } = (_, _) => (0, "");

        public void Start(string program, IReadOnlyList<string> arguments, string? workingDirectory) => Started.Add((program, arguments));

        public (int ExitCode, string Output) Run(string program, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            Ran.Add((program, arguments));
            return OnRun(program, arguments);
        }
    }

    private sealed class Percentages : IProgress<int>
    {
        public List<int> Values { get; } = [];

        public void Report(int value) => Values.Add(value);
    }

    private sealed class Installer : IUpdateInstaller
    {
        public bool CanInstall { get; init; } = true;

        public UpdateInstallResult Result { get; init; } = new(true, "Installing.");

        public Exception? Failure { get; init; }

        public List<string> Versions { get; } = [];

        public Task<UpdateInstallResult> InstallAsync(string version, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            Versions.Add(version);
            progress?.Report(50);
            return Failure is null ? Task.FromResult(Result) : Task.FromException<UpdateInstallResult>(Failure);
        }
    }

    private sealed class Lifetime : IAppLifetime
    {
        public int Shutdowns { get; private set; }

        public void Shutdown() => Shutdowns++;
    }

    private sealed class Checker(UpdateStatus status) : IUpdateChecker
    {
        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new UpdateCheckResult(status, "checked", Version));
    }

    private static (GitHubUpdateInstaller Installer, Releases Releases, Runner Runner) Create(TempDirectory temp, UpdateTarget? target)
    {
        var releases = new Releases();
        var runner = new Runner();
        return (new GitHubUpdateInstaller(releases, runner, target, Path.Combine(temp.Path, "downloads"), ProcessId, PublicKey), releases, runner);
    }

    // ── Which install is this ─────────────────────────────────────────────────

    [TestMethod]
    public void Windows_SetupInstallsUpdate_ThePortableZipDoesNot()
    {
        var setup = UpdateTarget.Detect(OSPlatform.Windows, Architecture.Arm64, @"C:\Users\igor\AppData\Local\Programs\Keynova\", _ => null, p => p == @"C:\Users\igor\AppData\Local\Programs\Keynova\unins000.exe");
        var portable = UpdateTarget.Detect(OSPlatform.Windows, Architecture.X64, @"D:\tools\keynova\", _ => null, _ => false);

        Assert.AreEqual(new UpdateTarget(UpdatePackage.WindowsSetup, "arm64", @"C:\Users\igor\AppData\Local\Programs\Keynova"), setup);
        Assert.IsNull(portable);
    }

    [TestMethod]
    public void Linux_TheAppImageWins_ThenThePackageThatOwnsOptKeynova()
    {
        string? NoAppImage(string _) => null;

        Assert.AreEqual(
            new UpdateTarget(UpdatePackage.AppImage, "x64", "/home/igor/Apps/keynova.AppImage"),
            UpdateTarget.Detect(OSPlatform.Linux, Architecture.X64, "/tmp/.mount_keynovXYZ/usr/lib/keynova/", n => n == "APPIMAGE" ? "/home/igor/Apps/keynova.AppImage" : null, _ => true));
        Assert.AreEqual(
            new UpdateTarget(UpdatePackage.Deb, "x64", "/opt/keynova"),
            UpdateTarget.Detect(OSPlatform.Linux, Architecture.X64, "/opt/keynova/", NoAppImage, p => p is UpdateTarget.DpkgFileList or UpdateTarget.RpmProgram));
        Assert.AreEqual(
            new UpdateTarget(UpdatePackage.Rpm, "arm64", "/opt/keynova"),
            UpdateTarget.Detect(OSPlatform.Linux, Architecture.Arm64, "/opt/keynova/", NoAppImage, p => p == UpdateTarget.RpmProgram));
        Assert.IsNull(UpdateTarget.Detect(OSPlatform.Linux, Architecture.X64, "/opt/keynova/", NoAppImage, _ => false), "neither dpkg nor rpm installed it");
        Assert.IsNull(UpdateTarget.Detect(OSPlatform.Linux, Architecture.X64, "/home/igor/src/keynova/bin/Debug/", NoAppImage, _ => true), "a build from source");
    }

    [TestMethod]
    public void MacOS_TheAppBundleIsReplaced()
    {
        Assert.AreEqual(
            new UpdateTarget(UpdatePackage.MacDiskImage, "arm64", "/Applications/Keynova.app"),
            UpdateTarget.Detect(OSPlatform.OSX, Architecture.Arm64, "/Applications/Keynova.app/Contents/MacOS/", _ => null, _ => false));
        Assert.IsNull(UpdateTarget.Detect(OSPlatform.OSX, Architecture.Arm64, "/Users/igor/keynova/bin/", _ => null, _ => false));
    }

    [TestMethod]
    public void UnknownProcessorsAndSystems_AreNotUpdated()
    {
        Assert.IsNull(UpdateTarget.Detect(OSPlatform.Windows, Architecture.X86, @"C:\Keynova\", _ => null, _ => true));
        Assert.IsNull(UpdateTarget.Detect(OSPlatform.FreeBSD, Architecture.X64, "/opt/keynova/", _ => null, _ => true));
    }

    [TestMethod]
    [DataRow("win-x64", UpdatePackage.WindowsSetup, "setup")]
    [DataRow("win-arm64", UpdatePackage.WindowsSetup, "setup")]
    [DataRow("linux-x64", UpdatePackage.AppImage, "appimage")]
    [DataRow("linux-arm64", UpdatePackage.AppImage, "appimage")]
    [DataRow("linux-x64", UpdatePackage.Deb, "deb")]
    [DataRow("linux-arm64", UpdatePackage.Deb, "deb")]
    [DataRow("linux-x64", UpdatePackage.Rpm, "rpm")]
    [DataRow("linux-arm64", UpdatePackage.Rpm, "rpm")]
    [DataRow("osx-x64", UpdatePackage.MacDiskImage, "dmg")]
    [DataRow("osx-arm64", UpdatePackage.MacDiskImage, "dmg")]
    public void AssetNames_MatchWhatTheReleaseWorkflowPublishes(string rid, UpdatePackage package, string artifact)
    {
        var release = new Release(Version, rid);

        Assert.AreEqual(release.Artifacts[artifact], new UpdateTarget(package, release.Architecture, "/x").AssetName(Version));
    }

    [TestMethod]
    public void Checksums_AreReadFromSha256sumOutput()
    {
        var hash = new string('a', 64);
        var sums = $"{new string('b', 64)}  keynova-0.3.7-win-x64.zip\r\n{hash} *keynova-0.3.7-win-x64-setup.exe\nnot a line\n{new string('z', 64)}  bad.exe\n";

        Assert.AreEqual(hash, GitHubUpdateInstaller.FindChecksum(sums, "keynova-0.3.7-win-x64-setup.exe"));
        Assert.IsNull(GitHubUpdateInstaller.FindChecksum(sums, "keynova-0.3.7-win-arm64-setup.exe"));
        Assert.IsNull(GitHubUpdateInstaller.FindChecksum(sums, "bad.exe"), "not a hash");
    }

    // ── Installing ────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Windows_DownloadsVerifiesAndRunsTheSilentSetup()
    {
        using var temp = new TempDirectory();
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "x64", @"C:\Keynova"));
        var body = new byte[300_000];
        Random.Shared.NextBytes(body);
        releases.Publish("keynova-0.3.7-win-x64-setup.exe", body);
        var progress = new Percentages();

        var result = await installer.InstallAsync(Version, progress, CancellationToken.None);

        Assert.IsTrue(result.Succeeded, result.Message);
        StringAssert.Contains(result.Message, "Installing Keynova 0.3.7");
        var (program, arguments) = runner.Started.Single();
        Assert.AreEqual(Path.Combine(temp.Path, "downloads", "keynova-0.3.7-win-x64-setup.exe"), program);
        CollectionAssert.AreEqual(new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/LAUNCH=1" }, arguments.ToArray());
        CollectionAssert.AreEqual(body, await File.ReadAllBytesAsync(program));
        Assert.AreEqual(100, progress.Values[^1]);
        CollectionAssert.AllItemsAreUnique(progress.Values, "each percent is reported once");
        Assert.AreEqual("https://github.com/IgorBabayan/keynova/releases/download/v0.3.7/SHA256SUMS.txt", releases.Requests[0].AbsoluteUri);
    }

    [TestMethod]
    public async Task ADamagedDownload_IsDeleted_AndNeverRun()
    {
        using var temp = new TempDirectory();
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "x64", @"C:\Keynova"));
        releases.Publish("keynova-0.3.7-win-x64-setup.exe", [1, 2, 3], checksum: new string('c', 64));

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "damaged");
        Assert.IsEmpty(runner.Started);
        Assert.IsFalse(File.Exists(Path.Combine(temp.Path, "downloads", "keynova-0.3.7-win-x64-setup.exe")));
    }

    [TestMethod]
    public async Task WithoutAChecksum_NothingIsDownloaded()
    {
        using var temp = new TempDirectory();
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "arm64", @"C:\Keynova"));
        releases.Publish("keynova-0.3.7-win-x64-setup.exe", [1, 2, 3]);

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "no checksum for keynova-0.3.7-win-arm64-setup.exe");
        Assert.HasCount(2, releases.Requests, "only the checksums and their signature");
        Assert.IsEmpty(runner.Started);
    }

    [TestMethod]
    public async Task AReleaseSignedWithAnotherKey_IsNotDownloaded()
    {
        using var temp = new TempDirectory();
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "x64", @"C:\Keynova"));
        releases.Publish("keynova-0.3.7-win-x64-setup.exe", [1, 2, 3], signedWith: otherKey);

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "signature of Keynova 0.3.7 isn't valid");
        Assert.HasCount(2, releases.Requests, "only the checksums and their signature");
        Assert.IsEmpty(runner.Started);
    }

    [TestMethod]
    public async Task ChecksumsChangedAfterSigning_AreRejected()
    {
        using var temp = new TempDirectory();
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "x64", @"C:\Keynova"));
        releases.Publish("keynova-0.3.7-win-x64-setup.exe", [1, 2, 3]);
        var sums = GitHubUpdateInstaller.AssetUri(Version, GitHubUpdateInstaller.ChecksumsFile).AbsoluteUri;
        releases.Files[sums] = (HttpStatusCode.OK, [.. releases.Files[sums].Body, (byte)'\n']);

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "isn't valid");
        Assert.IsEmpty(runner.Started);
    }

    [TestMethod]
    public async Task AnUnsignedRelease_IsNotInstalled()
    {
        using var temp = new TempDirectory();
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "x64", @"C:\Keynova"));
        releases.Publish("keynova-0.3.7-win-x64-setup.exe", [1, 2, 3]);
        releases.Files.Remove(GitHubUpdateInstaller.AssetUri(Version, GitHubUpdateInstaller.SignatureFile).AbsoluteUri);

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "Couldn't download the signature");
        Assert.IsEmpty(runner.Started);
    }

    [TestMethod]
    public void UnreadableSignaturesAndKeys_DoNotVerify()
    {
        Assert.IsFalse(UpdateSignature.Verify([1], [1, 2, 3], PublicKey));
        Assert.IsFalse(UpdateSignature.Verify([1], [1, 2, 3], "not a key"));
        Assert.IsFalse(UpdateSignature.Verify([1], [1, 2, 3], "AAAA"));
    }

    [TestMethod]
    public async Task AMissingRelease_IsAReadableFailure()
    {
        using var temp = new TempDirectory();
        var (installer, _, _) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "x64", @"C:\Keynova"));

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "GitHub answered 404");
    }

    [TestMethod]
    public async Task OldDownloads_AreCleared()
    {
        using var temp = new TempDirectory();
        var (installer, releases, _) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "x64", @"C:\Keynova"));
        var old = Path.Combine(temp.Path, "downloads", "keynova-0.3.6-win-x64-setup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        await File.WriteAllTextAsync(old, "old");
        releases.Publish("keynova-0.3.7-win-x64-setup.exe", [1]);

        Assert.IsTrue((await installer.InstallAsync(Version, null, CancellationToken.None)).Succeeded);
        Assert.IsFalse(File.Exists(old));
    }

    [TestMethod]
    public async Task AppImage_IsReplacedInPlace_AndRestartedAfterKeynovaQuits()
    {
        using var temp = new TempDirectory();
        var appImage = Path.Combine(temp.Path, "keynova.AppImage");
        await File.WriteAllTextAsync(appImage, "old");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(appImage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.AppImage, "x64", appImage));
        releases.Publish("keynova-0.3.7-x86_64.AppImage", "new"u8.ToArray());

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual("new", await File.ReadAllTextAsync(appImage));
        Assert.IsFalse(File.Exists(appImage + ".update"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.IsTrue(File.GetUnixFileMode(appImage).HasFlag(UnixFileMode.UserExecute));
        }

        var (program, arguments) = runner.Started.Single();
        Assert.AreEqual("/bin/sh", program);
        CollectionAssert.AreEqual(new[] { "-c", GitHubUpdateInstaller.RelaunchScript, "keynova-update", "4242", appImage }, arguments.ToArray());
    }

    [TestMethod]
    [DataRow(UpdatePackage.Deb, "keynova_0.3.7_amd64.deb", "apt-get")]
    [DataRow(UpdatePackage.Rpm, "keynova-0.3.7-1.x86_64.rpm", "rpm")]
    public async Task Packages_AreInstalledThroughPkexec_ThenKeynovaRestarts(UpdatePackage package, string asset, string tool)
    {
        using var temp = new TempDirectory();
        var (installer, releases, runner) = Create(temp, new UpdateTarget(package, "x64", "/opt/keynova"));
        releases.Publish(asset, [7, 7]);

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsTrue(result.Succeeded, result.Message);
        var (program, arguments) = runner.Ran.Single();
        Assert.AreEqual("pkexec", program);
        Assert.AreEqual(tool, arguments[0]);
        Assert.AreEqual(Path.Combine(temp.Path, "downloads", asset), arguments[^1]);
        CollectionAssert.AreEqual(new[] { "-c", GitHubUpdateInstaller.RelaunchScript, "keynova-update", "4242", "/opt/keynova/keynova" }, runner.Started.Single().Arguments.ToArray());
    }

    [TestMethod]
    [DataRow(126, "password")]
    [DataRow(100, "E: Unable to locate package")]
    public async Task APackageThatDoesNotInstall_KeepsKeynovaRunning(int exitCode, string expected)
    {
        using var temp = new TempDirectory();
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.Deb, "x64", "/opt/keynova"));
        releases.Publish("keynova_0.3.7_amd64.deb", [1]);
        runner.OnRun = (_, _) => (exitCode, "Reading package lists...\nE: Unable to locate package\n");

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, expected);
        Assert.IsEmpty(runner.Started, "nothing restarts");
    }

    [TestMethod]
    public async Task MacOS_CopiesTheAppFromTheDiskImage_AndSwapsTheBundle()
    {
        using var temp = new TempDirectory();
        var bundle = Path.Combine(temp.Path, "Keynova.app");
        Directory.CreateDirectory(bundle);
        await File.WriteAllTextAsync(Path.Combine(bundle, "version"), "old");
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.MacDiskImage, "arm64", bundle));
        releases.Publish("keynova-0.3.7-macos-arm64.dmg", [9]);
        runner.OnRun = (program, arguments) =>
        {
            if (program == "ditto")
            {
                Directory.CreateDirectory(arguments[1]);
                File.WriteAllText(Path.Combine(arguments[1], "version"), "new");
            }

            return (0, "");
        };

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsTrue(result.Succeeded, result.Message);
        CollectionAssert.AreEqual(new[] { "hdiutil", "ditto", "hdiutil" }, runner.Ran.Select(r => r.Program).ToArray());
        Assert.AreEqual("detach", runner.Ran[2].Arguments[0], "the disk image is always ejected");
        Assert.AreEqual("new", await File.ReadAllTextAsync(Path.Combine(bundle, "version")));
        Assert.AreEqual("old", await File.ReadAllTextAsync(Path.Combine(bundle + ".previous", "version")), "the running app keeps its files until it quits");
        CollectionAssert.AreEqual(
            new[] { "-c", GitHubUpdateInstaller.MacRelaunchScript, "keynova-update", "4242", bundle, bundle + ".previous" },
            runner.Started.Single().Arguments.ToArray());
    }

    [TestMethod]
    public async Task MacOS_AFailedCopy_LeavesTheAppAlone()
    {
        using var temp = new TempDirectory();
        var bundle = Path.Combine(temp.Path, "Keynova.app");
        Directory.CreateDirectory(bundle);
        var (installer, releases, runner) = Create(temp, new UpdateTarget(UpdatePackage.MacDiskImage, "x64", bundle));
        releases.Publish("keynova-0.3.7-macos-x64.dmg", [9]);
        runner.OnRun = (program, _) => program == "ditto" ? (1, "ditto: No space left on device") : (0, "");

        var result = await installer.InstallAsync(Version, null, CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "No space left on device");
        Assert.IsTrue(Directory.Exists(bundle));
        Assert.IsFalse(Directory.Exists(bundle + ".previous"));
        Assert.AreEqual("detach", runner.Ran[^1].Arguments[0]);
        Assert.IsEmpty(runner.Started);
    }

    [TestMethod]
    public async Task NonsenseVersions_AreNotDownloaded()
    {
        using var temp = new TempDirectory();
        var (installer, releases, _) = Create(temp, new UpdateTarget(UpdatePackage.WindowsSetup, "x64", @"C:\Keynova"));

        Assert.IsFalse((await installer.InstallAsync("../../evil", null, CancellationToken.None)).Succeeded);
        Assert.IsEmpty(releases.Requests);
    }

    // ── The update service ────────────────────────────────────────────────────

    [TestMethod]
    public async Task InstallingTheFoundVersion_QuitsKeynova()
    {
        var installer = new Installer();
        var lifetime = new Lifetime();
        var service = new UpdateService(new Checker(UpdateStatus.Available), installer: installer, lifetime: lifetime);
        Assert.IsTrue(service.CanInstall);

        Assert.AreEqual(UpdateService.NothingToInstallMessage, (await service.InstallAsync()).Message, "nothing was checked yet");
        await service.CheckNowAsync();
        var result = await service.InstallAsync();

        Assert.IsTrue(result.Succeeded);
        CollectionAssert.AreEqual(new[] { Version }, installer.Versions);
        Assert.AreEqual(1, lifetime.Shutdowns);
        Assert.IsFalse(service.IsInstalling);
    }

    [TestMethod]
    public async Task AFailedInstall_KeepsKeynovaRunning()
    {
        var lifetime = new Lifetime();
        var failing = new UpdateService(new Checker(UpdateStatus.Available), installer: new Installer { Result = new(false, "nope") }, lifetime: lifetime);
        var throwing = new UpdateService(new Checker(UpdateStatus.Available), installer: new Installer { Failure = new HttpRequestException("offline") }, lifetime: lifetime);
        await failing.CheckNowAsync();
        await throwing.CheckNowAsync();

        Assert.AreEqual("nope", (await failing.InstallAsync()).Message);
        StringAssert.Contains((await throwing.InstallAsync()).Message, "offline");
        Assert.AreEqual(0, lifetime.Shutdowns);
    }

    [TestMethod]
    public async Task UpToDateOrPortableCopies_InstallNothing()
    {
        var upToDate = new UpdateService(new Checker(UpdateStatus.UpToDate), installer: new Installer());
        var portable = new UpdateService(new Checker(UpdateStatus.Available), installer: new Installer { CanInstall = false });
        var none = new UpdateService(new Checker(UpdateStatus.Available));
        await upToDate.CheckNowAsync();
        await portable.CheckNowAsync();

        Assert.AreEqual(UpdateService.NothingToInstallMessage, (await upToDate.InstallAsync()).Message);
        Assert.AreEqual(UpdateService.CanNotInstallMessage, (await portable.InstallAsync()).Message);
        Assert.IsFalse(portable.CanInstall);
        Assert.IsFalse(none.CanInstall);
    }
}
