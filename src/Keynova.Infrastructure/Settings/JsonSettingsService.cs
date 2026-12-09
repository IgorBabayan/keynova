using System.Text.Encodings.Web;
using System.Text.Json;
using Keynova.Application.Settings;
using Microsoft.Extensions.Logging;

namespace Keynova.Infrastructure.Settings;

/// <summary>
/// JSON settings store. Writes go to a temporary file that atomically replaces the original,
/// so a crash never leaves a half-written file. A corrupted file is kept aside and defaults are used.
/// </summary>
public sealed class JsonSettingsService : ISettingsService, IDisposable
{
    // Relaxed escaping keeps the file readable ("Alt+Space", not "Alt\u002BSpace"); it is never embedded in HTML.
    private static readonly SettingsJsonContext Context = new(new System.Text.Json.JsonSerializerOptions(SettingsJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private readonly string _path;
    private readonly ILogger<JsonSettingsService> _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private KeynovaSettings _current;

    public JsonSettingsService(AppPaths paths, ILogger<JsonSettingsService> logger)
        : this(paths.SettingsFile, logger)
    {
    }

    public JsonSettingsService(string path, ILogger<JsonSettingsService> logger)
    {
        _path = path;
        _logger = logger;
        _current = Load();
    }

    public event EventHandler<KeynovaSettings>? Changed;

    public KeynovaSettings Current => Volatile.Read(ref _current);

    public string FilePath => _path;

    public static string Serialize(KeynovaSettings settings) =>
        JsonSerializer.Serialize(settings, Context.KeynovaSettings);

    /// <summary>Parses settings JSON; returns null when the content is not valid settings.</summary>
    public static KeynovaSettings? Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, Context.KeynovaSettings)?.Normalize();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task UpdateAsync(Func<KeynovaSettings, KeynovaSettings> update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        KeynovaSettings updated;
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            updated = update(Current).Normalize();
            Volatile.Write(ref _current, updated);
            await WriteAtomicallyAsync(updated, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }

        Changed?.Invoke(this, updated);
    }

    public void Dispose() => _writeLock.Dispose();

    private KeynovaSettings Load()
    {
        if (!File.Exists(_path))
        {
            return new KeynovaSettings().Normalize();
        }

        try
        {
            var json = File.ReadAllText(_path);
            if (Deserialize(json) is { } settings)
            {
                if (settings.SchemaVersion < KeynovaSettings.CurrentSchemaVersion)
                {
                    _logger.LogInformation("Migrated settings to schema version {Version}", KeynovaSettings.CurrentSchemaVersion);
                }

                return settings;
            }
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Could not read settings from {Path}; using defaults", _path);
            return new KeynovaSettings().Normalize();
        }

        var backup = $"{_path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}";
        try
        {
            File.Move(_path, backup, overwrite: true);
            _logger.LogWarning("Settings file was corrupted; moved it to {Backup} and restored defaults", backup);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Settings file was corrupted and could not be moved aside");
        }

        return new KeynovaSettings().Normalize();
    }

    private async Task WriteAtomicallyAsync(KeynovaSettings settings, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(_path)}.{Environment.ProcessId}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, settings, Context.KeynovaSettings, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
