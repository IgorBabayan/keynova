using Keynova.Application.Settings;
using Keynova.Application.Updates;
using Keynova.Infrastructure.Logging;
using Keynova.Infrastructure.Updates;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.Services;
using Keynova.Presentation.ViewModels;
using Keynova.Tests.Shared;
using Serilog.Events;

namespace Keynova.UnitTests.Appearance;

[TestClass]
public sealed class AppearanceSettingsTests
{
    [TestMethod]
    public void Defaults_KeepTodaysBehaviour()
    {
        var settings = new KeynovaSettings().Normalize();

        Assert.AreEqual(LauncherMonitor.Cursor, settings.Appearance.Monitor);
        Assert.AreEqual(AccentColor.Indigo, settings.Appearance.Accent);
        Assert.AreEqual(InterfaceSize.Default, settings.Appearance.Size);
        Assert.AreEqual(1.0, settings.Appearance.Scale);
        Assert.AreEqual(ResultDensity.Comfortable, settings.Appearance.Density);
        Assert.IsTrue(settings.Appearance.FollowSystemMotion);
        Assert.IsFalse(settings.Appearance.ShowInTaskbar);
        Assert.AreEqual(LoggingLevel.Normal, settings.Diagnostics.LogLevel);
        Assert.IsFalse(settings.Updates.CheckAutomatically, "no network requests unless asked");
    }

    [TestMethod]
    public void UnknownValues_FallBackToDefaults()
    {
        var settings = new KeynovaSettings
        {
            Appearance = new AppearanceSettings { Monitor = (LauncherMonitor)9, Accent = (AccentColor)99, Size = (InterfaceSize)7, Density = (ResultDensity)5, Theme = (ThemeMode)4, Position = (LauncherPosition)8 },
            Diagnostics = new DiagnosticsSettings { LogLevel = (LoggingLevel)42 },
        }.Normalize();

        Assert.AreEqual(new AppearanceSettings().Normalize() with { WindowWidth = settings.Appearance.WindowWidth }, settings.Appearance);
        Assert.AreEqual(LoggingLevel.Normal, settings.Diagnostics.LogLevel);
    }

    [TestMethod]
    [DataRow(InterfaceSize.Small, 0.9)]
    [DataRow(InterfaceSize.Default, 1.0)]
    [DataRow(InterfaceSize.Large, 1.1)]
    [DataRow(InterfaceSize.Larger, 1.25)]
    public void Sizes_AreScales(InterfaceSize size, double scale)
    {
        Assert.AreEqual(scale, new AppearanceSettings { Size = size }.Scale);
    }

    [TestMethod]
    public void NewSettings_SurviveTheSettingsFile()
    {
        var settings = new KeynovaSettings
        {
            Appearance = new AppearanceSettings { Monitor = LauncherMonitor.ActiveWindow, Accent = AccentColor.Teal, Size = InterfaceSize.Large, Density = ResultDensity.Compact, FollowSystemMotion = false, ShowInTaskbar = true },
            Diagnostics = new DiagnosticsSettings { LogLevel = LoggingLevel.Detailed },
            Updates = new UpdateSettings { CheckAutomatically = true },
        };

        var json = SettingsJson.Serialize(settings);
        var read = SettingsJson.Deserialize(json)!;

        StringAssert.Contains(json, "\"accent\": \"Teal\"");
        StringAssert.Contains(json, "\"logLevel\": \"Detailed\"");
        Assert.AreEqual(settings.Appearance, read.Appearance);
        Assert.AreEqual(LoggingLevel.Detailed, read.Diagnostics.LogLevel);
        Assert.IsTrue(read.Updates.CheckAutomatically);
    }

    [TestMethod]
    public void TheMonitor_FollowsTheChoice()
    {
        var cursor = new ScreenPoint(10, 10);
        var active = new ScreenPoint(3000, 500);

        Assert.AreEqual(cursor, LauncherPlacement.ChoosePoint(LauncherMonitor.Cursor, cursor, active));
        Assert.AreEqual(active, LauncherPlacement.ChoosePoint(LauncherMonitor.ActiveWindow, cursor, active));
        Assert.AreEqual(cursor, LauncherPlacement.ChoosePoint(LauncherMonitor.ActiveWindow, cursor, null), "the desktop is in front: use the cursor");
        Assert.IsNull(LauncherPlacement.ChoosePoint(LauncherMonitor.Primary, cursor, active));
    }

    [TestMethod]
    public void Accents_HaveAShadePerTheme()
    {
        foreach (var accent in Enum.GetValues<AccentColor>().Where(a => a != AccentColor.System))
        {
            Assert.AreNotEqual(AccentPalette.For(accent, dark: true), AccentPalette.For(accent, dark: false), accent.ToString());
        }

        var system = Avalonia.Media.Color.Parse("#FF0078D4");
        Assert.AreEqual(system, AccentPalette.For(AccentColor.System, true, system));
        Assert.AreEqual(AccentPalette.For(AccentColor.Indigo, true), AccentPalette.For(AccentColor.System, true), "no OS accent: Keynova's own");
        Assert.AreEqual("System accent colour", AccentPalette.Name(AccentColor.System));
    }

    private sealed class Motion(bool reduced) : ISystemPreferences
    {
        public bool PrefersReducedMotion => reduced;
    }

    [TestMethod]
    public void Animations_RespectTheSystemWhenAsked()
    {
        var on = new AppearanceSettings { EnableAnimations = true, FollowSystemMotion = true };

        Assert.IsTrue(LauncherViewModel.AnimationsAllowed(on, new Motion(false)));
        Assert.IsFalse(LauncherViewModel.AnimationsAllowed(on, new Motion(true)));
        Assert.IsTrue(LauncherViewModel.AnimationsAllowed(on with { FollowSystemMotion = false }, new Motion(true)));
        Assert.IsFalse(LauncherViewModel.AnimationsAllowed(on with { EnableAnimations = false }, new Motion(false)));
    }

    [TestMethod]
    [DataRow(LoggingLevel.Warnings, LogEventLevel.Warning)]
    [DataRow(LoggingLevel.Normal, LogEventLevel.Information)]
    [DataRow(LoggingLevel.Detailed, LogEventLevel.Debug)]
    public void LogLevels_MapToSerilog(LoggingLevel level, LogEventLevel expected)
    {
        Assert.AreEqual(expected, LoggingSetup.ToSerilog(level));
    }

    [TestMethod]
    public async Task TheLogLevel_FollowsTheSettings()
    {
        var settings = new InMemorySettingsService();
        var sync = new LogLevelSync(settings);
        try
        {
            await sync.StartAsync(CancellationToken.None);
            Assert.AreEqual(LogEventLevel.Information, LoggingSetup.Level.MinimumLevel);

            await settings.UpdateAsync(s => s with { Diagnostics = new DiagnosticsSettings { LogLevel = LoggingLevel.Detailed } });
            Assert.AreEqual(LogEventLevel.Debug, LoggingSetup.Level.MinimumLevel);

            await sync.StopAsync(CancellationToken.None);
            await settings.UpdateAsync(s => s with { Diagnostics = new DiagnosticsSettings { LogLevel = LoggingLevel.Warnings } });
            Assert.AreEqual(LogEventLevel.Debug, LoggingSetup.Level.MinimumLevel, "stopped: no longer follows");
        }
        finally
        {
            LoggingSetup.Level.MinimumLevel = LogEventLevel.Information;
        }
    }
}

[TestClass]
public sealed class UpdateTests
{
    private sealed class Handler(HttpStatusCodeAndLocation response) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (response.Throw is { } ex)
            {
                throw ex;
            }

            var message = new HttpResponseMessage(response.Status);
            if (response.Location is { } location)
            {
                message.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            }

            return Task.FromResult(message);
        }
    }

    private sealed record HttpStatusCodeAndLocation(System.Net.HttpStatusCode Status, string? Location = null, Exception? Throw = null);

    private static HttpStatusCodeAndLocation RedirectTo(string tag) =>
        new(System.Net.HttpStatusCode.Found, $"https://github.com/IgorBabayan/keynova/releases/tag/{tag}");

    private static async Task<(UpdateCheckResult Result, Handler Handler)> CheckAsync(string current, HttpStatusCodeAndLocation response)
    {
        var handler = new Handler(response);
        using var checker = new GitHubUpdateChecker(handler, current);
        return (await checker.CheckAsync(CancellationToken.None), handler);
    }

    [TestMethod]
    [DataRow("v1.2.3", "1.2.3")]
    [DataRow("1.2", "1.2.0")]
    [DataRow("V2.0.1-beta.2", "2.0.1")]
    [DataRow("0.1.0+abc123", "0.1.0")]
    public void Versions_AreParsed(string text, string expected)
    {
        Assert.AreEqual(Version.Parse(expected), AppVersion.Parse(text));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(null)]
    [DataRow("latest")]
    public void Nonsense_IsNotAVersion(string? text)
    {
        Assert.IsNull(AppVersion.Parse(text));
    }

    [TestMethod]
    public async Task ANewerRelease_IsReported_FromTheRedirect_WithoutTheApi()
    {
        var (result, handler) = await CheckAsync("0.1.0", RedirectTo("v0.2.0"));

        Assert.AreEqual(UpdateStatus.Available, result.Status);
        Assert.AreEqual("0.2.0", result.LatestVersion);
        Assert.AreEqual("Keynova 0.2.0 is available (you have 0.1.0).", result.Message);
        Assert.AreEqual("https://github.com/IgorBabayan/keynova/releases/tag/v0.2.0", result.DownloadPage!.AbsoluteUri);
        var request = handler.Requests.Single();
        Assert.AreEqual(GitHubUpdateChecker.LatestReleaseUrl, request.RequestUri!.AbsoluteUri);
        Assert.AreEqual(HttpMethod.Head, request.Method);
        StringAssert.StartsWith(request.Headers.UserAgent.ToString(), "Keynova/");
    }

    [TestMethod]
    public async Task TheSameOrOlderRelease_IsUpToDate()
    {
        var (result, handler) = await CheckAsync("0.2.0", RedirectTo("v0.2.0"));

        Assert.AreEqual(UpdateStatus.UpToDate, result.Status);
        Assert.AreEqual("https://github.com/IgorBabayan/keynova/releases/tag/v0.2.0", result.DownloadPage!.AbsoluteUri);
        Assert.AreEqual(1, handler.Requests.Count, "one HEAD request, no API quota");
    }

    [TestMethod]
    [DataRow(System.Net.HttpStatusCode.NotFound, null)]
    [DataRow(System.Net.HttpStatusCode.Found, "https://github.com/IgorBabayan/keynova/releases")]
    [DataRow(System.Net.HttpStatusCode.OK, null)]
    public async Task NoReleases_IsSaidPlainly(System.Net.HttpStatusCode status, string? location)
    {
        var (result, _) = await CheckAsync("0.1.0", new(status, location));

        Assert.AreEqual(UpdateStatus.NoReleases, result.Status);
        Assert.AreEqual("No releases have been published yet.", result.Message);
        Assert.AreEqual(GitHubUpdateChecker.ReleasesPage, result.DownloadPage!.AbsoluteUri.TrimEnd('/'));
    }

    [TestMethod]
    [DataRow(System.Net.HttpStatusCode.Forbidden)]
    [DataRow(System.Net.HttpStatusCode.TooManyRequests)]
    public async Task RateLimiting_IsAReadableFailure(System.Net.HttpStatusCode status)
    {
        var (result, _) = await CheckAsync("0.1.0", new(status));

        Assert.AreEqual(UpdateStatus.Failed, result.Status);
        Assert.AreEqual(GitHubUpdateChecker.RateLimitedMessage, result.Message);
    }

    [TestMethod]
    public async Task ProblemsAreFailures_NotUpdates()
    {
        Assert.AreEqual(UpdateStatus.Failed, (await CheckAsync("0.1.0", new(System.Net.HttpStatusCode.InternalServerError))).Result.Status);
        Assert.AreEqual(UpdateStatus.Failed, (await CheckAsync("0.1.0", RedirectTo("nightly"))).Result.Status);
    }

    [TestMethod]
    [DataRow("https://github.com/IgorBabayan/keynova/releases/tag/v1.2.3", "v1.2.3")]
    [DataRow("https://github.com/IgorBabayan/keynova/releases/tag/v1.2.3/", "v1.2.3")]
    [DataRow("/IgorBabayan/keynova/releases/tag/1.2.3", "1.2.3")]
    [DataRow("https://github.com/IgorBabayan/keynova/releases", null)]
    [DataRow("https://github.com/IgorBabayan/keynova/releases/tag/", null)]
    public void TheTag_IsReadFromTheRedirect(string location, string? expected)
    {
        Assert.AreEqual(expected, GitHubUpdateChecker.ParseReleaseTag(new Uri(location, UriKind.RelativeOrAbsolute)));
    }

    private sealed class SlowChecker : IUpdateChecker
    {
        public TaskCompletionSource<UpdateCheckResult> Next { get; set; } = new();

        public int Calls { get; private set; }

        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Next.Task;
        }
    }

    [TestMethod]
    public async Task OneCheckRunsAtATime_AndFailuresAreResults()
    {
        var checker = new SlowChecker();
        var service = new UpdateService(checker);
        var changes = 0;
        service.Changed += (_, _) => changes++;

        var first = service.CheckNowAsync();
        var second = service.CheckNowAsync();
        Assert.AreSame(first, second);
        Assert.IsTrue(service.IsChecking);
        checker.Next.SetResult(new UpdateCheckResult(UpdateStatus.UpToDate, "ok"));
        await first;
        Assert.AreEqual(1, checker.Calls);
        Assert.AreEqual(1, changes);
        Assert.IsFalse(service.IsChecking);

        checker.Next = new TaskCompletionSource<UpdateCheckResult>();
        checker.Next.SetException(new HttpRequestException("offline"));
        var failed = await service.CheckNowAsync();
        Assert.AreEqual(UpdateStatus.Failed, failed.Status);
        StringAssert.Contains(failed.Message, "offline");
        Assert.AreSame(failed, service.Last);
    }

    [TestMethod]
    public async Task AutomaticChecks_HappenOnlyWhenOnAndAtMostDaily()
    {
        var checker = new SlowChecker();
        checker.Next.SetResult(new UpdateCheckResult(UpdateStatus.UpToDate, "ok"));
        var settings = new InMemorySettingsService();
        var service = new UpdateService(checker);
        using var scheduler = new UpdateScheduler(service, settings);

        Assert.IsFalse(await scheduler.TickAsync(CancellationToken.None), "off by default");
        Assert.AreEqual(0, checker.Calls);

        await settings.UpdateAsync(s => s with { Updates = new UpdateSettings { CheckAutomatically = true } });
        Assert.IsTrue(await scheduler.TickAsync(CancellationToken.None));
        Assert.IsFalse(await scheduler.TickAsync(CancellationToken.None), "checked less than a day ago");
        Assert.AreEqual(1, checker.Calls);
    }
}
