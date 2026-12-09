using Avalonia;
using Avalonia.Threading;
using Keynova.Application;
using Keynova.Application.Catalog;
using Keynova.Extensions.BuiltIn;
using Keynova.Infrastructure;
using Keynova.Infrastructure.Logging;
using Keynova.Platform.Abstractions;
using Keynova.Presentation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace Keynova.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var paths = AppPaths.CreateDefault();
        Log.Logger = LoggingSetup.CreateLogger(paths);
        RegisterGlobalExceptionHandlers();

        try
        {
            using var host = BuildHost(args, paths);
            host.Start();
            var services = host.Services;
            LogCapabilities(services);

            // Discovery runs on the thread pool while Avalonia initialises.
            _ = StartIndexingAsync(services.GetRequiredService<ApplicationCatalog>());

            App.Services = services;
            Log.Information("Host ready in {Elapsed:F0} ms", System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);

            host.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Keynova terminated unexpectedly");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    // Also used by the Avalonia previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    internal static IHost BuildHost(string[] args, AppPaths paths)
    {
        // The empty builder skips appsettings/env-var configuration providers: faster cold start.
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ApplicationName = "Keynova",
        });

        builder.Services.AddSerilog();
        builder.Services
            .AddKeynovaInfrastructure(paths)
            .AddKeynovaApplication()
            .AddKeynovaBuiltInCommands()
            .AddKeynovaPlatform()
            .AddKeynovaPresentation();
        return builder.Build();
    }

    private static async Task StartIndexingAsync(ApplicationCatalog catalog)
    {
        try
        {
            await catalog.RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Initial application indexing failed");
        }
    }

    private static void LogCapabilities(IServiceProvider services)
    {
        var capabilities = services.GetRequiredService<IPlatformCapabilityService>();
        var logger = services.GetRequiredService<ILogger<App>>();
        foreach (var capability in capabilities.GetCapabilities())
        {
            logger.LogInformation("{Platform} capability {Name}: {Status} {Detail}", capabilities.PlatformName, capability.Name, capability.Status, capability.Detail);
        }
    }

    /// <summary>Centralised handling: everything unexpected is logged; UI-thread errors do not kill the background process.</summary>
    private static void RegisterGlobalExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "Unhandled UI exception");
            e.Handled = true;
        };
    }
}
