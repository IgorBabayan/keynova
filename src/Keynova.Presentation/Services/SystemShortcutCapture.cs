using Keynova.Domain.Input;
using Keynova.Platform.Abstractions;

namespace Keynova.Presentation.Services;

/// <summary>
/// Hands combinations the system keeps for itself (Win+Space on Windows) to the shortcut field being recorded,
/// which would otherwise never see them. Used from the UI thread; captured keys arrive there too.
/// </summary>
public sealed class SystemShortcutCapture(IGlobalHotkeyService hotkeys, IUiDispatcher ui) : IDisposable
{
    private IDisposable? _active;
    private int _generation;

    /// <summary>Starts routing captured combinations to <paramref name="onPressed"/>, replacing any earlier recording.</summary>
    public void Begin(Action<Shortcut> onPressed)
    {
        ArgumentNullException.ThrowIfNull(onPressed);
        End();
        var generation = _generation;
        _active = hotkeys.CaptureSystemShortcuts(shortcut => ui.Post(() =>
        {
            // A key captured just before the recording ended must not reach the next one.
            if (generation == _generation)
            {
                onPressed(shortcut);
            }
        }));
    }

    public void End()
    {
        _generation++;
        var active = _active;
        _active = null;
        active?.Dispose();
    }

    public void Dispose() => End();
}
