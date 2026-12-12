using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keynova.Presentation.Controls;
using Keynova.Presentation.ViewModels.Settings;

namespace Keynova.Presentation.Views;

public partial class SettingsWindow : Window, ISettingsShell
{
    private readonly SlidingSelection? _navigationSelection;

    /// <summary>The highlight behind the sidebar sections (for tests).</summary>
    internal SlidingSelection? NavigationSelection => _navigationSelection;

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
        AddHandler(KeyDownEvent, OnNavigationKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        Deactivated += (_, _) => viewModel.ActiveRecorder?.Cancel();

        // The sidebar's selection glides between sections like the launcher's results.
        _navigationSelection = new SlidingSelection(Navigation, NavigationHighlight, "nav-row", () => Navigation.SelectedIndex, () => viewModel.AnimationsEnabled);
        Navigation.SelectionChanged += (_, _) => _navigationSelection.Refresh();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SettingsViewModel.AnimationsEnabled))
            {
                _navigationSelection.Refresh();
            }
        };
        AccessibleLabels.Attach(this);

        // Keyboard users start in the section list.
        // Not marked as keyboard focus (no focus outline) until a key is actually used.
        Opened += (_, _) => Dispatcher.UIThread.Post(() => FocusNavigation(NavigationMethod.Unspecified), DispatcherPriority.Loaded);
    }

    /// <summary>Moves keyboard focus to the selected section in the sidebar.</summary>
    public void FocusNavigation() => FocusNavigation(NavigationMethod.Tab);

    private void FocusNavigation(NavigationMethod method)
    {
        var item = Navigation.ContainerFromIndex(Math.Max(0, Navigation.SelectedIndex));
        (item ?? (Control)Navigation).Focus(method);
    }

    /// <summary>Moves keyboard focus to the first control of the visible section.</summary>
    public void FocusContent()
    {
        var page = ContentScroller.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.Name?.EndsWith("Page", StringComparison.Ordinal) == true && p.IsVisible);
        var first = page?.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(e => e.Focusable && e.IsEffectivelyEnabled && e.IsEffectivelyVisible && e is not ScrollViewer);
        first?.Focus(NavigationMethod.Tab);
    }

    /// <summary>
    /// Ctrl+Tab / Ctrl+Shift+Tab and Ctrl+PageDown / Ctrl+PageUp switch sections from anywhere; F6 moves
    /// between the sidebar and the section. Tunnelling, so text boxes and lists don't swallow them first.
    /// </summary>
    private void OnNavigationKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ViewModel is not { } viewModel || viewModel.ActiveRecorder is not null)
        {
            return;
        }

        var step = (e.Key, e.KeyModifiers) switch
        {
            (Key.Tab, KeyModifiers.Control) or (Key.PageDown, KeyModifiers.Control) => 1,
            (Key.Tab, KeyModifiers.Control | KeyModifiers.Shift) or (Key.PageUp, KeyModifiers.Control) => -1,
            _ => 0,
        };
        if (step != 0)
        {
            var count = viewModel.Sections.Count;
            var index = viewModel.Sections.ToList().IndexOf(viewModel.SelectedSection);
            viewModel.SelectedSection = viewModel.Sections[(index + step + count) % count];
            ContentScroller.Offset = default;
            Dispatcher.UIThread.Post(FocusNavigation, DispatcherPriority.Loaded);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F6 && e.KeyModifiers == KeyModifiers.None)
        {
            var inSidebar = FocusManager?.GetFocusedElement() is Visual focused && (focused == Navigation || Navigation.IsVisualAncestorOf(focused));
            if (inSidebar)
            {
                FocusContent();
            }
            else
            {
                FocusNavigation();
            }

            e.Handled = true;
        }
    }

    /// <summary>Escape closes Settings, unless something open inside (a dropdown, a recorder) used it first.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && ViewModel?.ActiveRecorder is null)
        {
            e.Handled = true;
            Close();
        }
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
