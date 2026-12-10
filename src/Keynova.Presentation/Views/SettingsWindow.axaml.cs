using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Keynova.Presentation.Controls;
using Keynova.Presentation.ViewModels.Settings;

namespace Keynova.Presentation.Views;

public partial class SettingsWindow : Window, ISettingsShell
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    public SettingsWindow(SettingsViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
        viewModel.Shell = this;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Keynova.Presentation/Assets/keynova.ico")));

        // Tunnelling, so a recording shortcut field sees every key before buttons or text boxes do.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnPreviewTextInput, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => viewModel.ActiveRecorder?.Cancel();
    }

    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    /// <summary>The picker acts as a command: choosing an application starts recording, then it resets.</summary>
    private void OnAddApplicationSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (AddApplicationBox.SelectedItem is ApplicationChoice choice)
        {
            AddApplicationBox.SelectedItem = null;
            ViewModel?.AddApplicationShortcut(choice);
        }
    }

    public async Task OpenFolderAsync(string path) => await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));

    public async Task OpenUriAsync(Uri uri) => await Launcher.LaunchUriAsync(uri);

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Keynova settings",
            SuggestedFileName = suggestedName,
            DefaultExtension = "json",
            FileTypeChoices = [JsonFiles],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickOpenFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Keynova settings",
            AllowMultiple = false,
            FileTypeFilter = [JsonFiles],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private static FilePickerFileType JsonFiles { get; } = new("Keynova settings") { Patterns = ["*.json"] };

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        ViewModel?.Dispose();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.ActiveRecorder is not { } recorder)
        {
            return;
        }

        e.Handled = true;
        var modifiers = KeyNames.ToModifiers(e.KeyModifiers);
        if (KeyNames.IsModifier(e.Key))
        {
            recorder.ShowModifiers(modifiers | KeyNames.ModifierOf(e.Key));
            return;
        }

        if (modifiers == Domain.Input.ShortcutModifiers.None && e.Key == Key.Escape)
        {
            recorder.Cancel();
            return;
        }

        if (KeyNames.ToShortcutKey(e.Key) is { } key)
        {
            _ = recorder.RecordAsync(modifiers, key);
        }
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.ActiveRecorder is { } recorder && KeyNames.IsModifier(e.Key))
        {
            recorder.ShowModifiers(KeyNames.ToModifiers(e.KeyModifiers) & ~KeyNames.ModifierOf(e.Key));
            e.Handled = true;
        }
    }

    private void OnPreviewTextInput(object? sender, TextInputEventArgs e)
    {
        if (ViewModel?.ActiveRecorder is not null)
        {
            e.Handled = true;
        }
    }
}
