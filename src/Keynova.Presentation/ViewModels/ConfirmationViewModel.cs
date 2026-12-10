using CommunityToolkit.Mvvm.ComponentModel;
using Keynova.Extensions.Abstractions;

namespace Keynova.Presentation.ViewModels;

/// <summary>"Shut down the computer?" — Enter confirms, Escape cancels. Nothing runs until confirmed.</summary>
public sealed partial class ConfirmationViewModel : ObservableObject
{
    private Func<Task>? _onConfirm;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Message { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmLabel { get; private set; } = string.Empty;

    public void Ask(CommandConfirmation confirmation, Func<Task> onConfirm)
    {
        Title = confirmation.Title;
        Message = confirmation.Message;
        ConfirmLabel = confirmation.ConfirmLabel;
        _onConfirm = onConfirm;
        IsOpen = true;
    }

    public Task ConfirmAsync()
    {
        var action = _onConfirm;
        Cancel();
        return action?.Invoke() ?? Task.CompletedTask;
    }

    public void Cancel()
    {
        _onConfirm = null;
        IsOpen = false;
    }
}
