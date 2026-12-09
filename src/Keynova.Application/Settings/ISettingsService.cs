namespace Keynova.Application.Settings;

public interface ISettingsService
{
    KeynovaSettings Current { get; }

    /// <summary>Raised after a change has been applied (on the thread that made it).</summary>
    event EventHandler<KeynovaSettings>? Changed;

    /// <summary>Applies <paramref name="update"/> immediately and persists it atomically.</summary>
    Task UpdateAsync(Func<KeynovaSettings, KeynovaSettings> update, CancellationToken cancellationToken = default);
}
