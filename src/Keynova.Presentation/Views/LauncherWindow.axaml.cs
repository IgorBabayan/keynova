using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keynova.Presentation.Controls;
using Keynova.Presentation.ViewModels;

namespace Keynova.Presentation.Views;

public enum ShellMode
{
    /// <summary>Rounded, shadowed shell over a transparent window.</summary>
    Floating,
    /// <summary>Translucent shell over a native backdrop blur.</summary>
    Blurred,
    /// <summary>Square, margin-less shell when transparency is unavailable.</summary>
    Opaque,
}

public partial class LauncherWindow : Window
{
    public LauncherWindow()
    {
        InitializeComponent();
    }

    private readonly SlidingSelection? _resultsSelection;
    private readonly SlidingSelection? _actionsSelection;

    /// <summary>The highlight behind the results (for tests).</summary>
    internal SlidingSelection? ResultsSelection => _resultsSelection;

    /// <summary>The highlight behind the actions (for tests).</summary>
    internal SlidingSelection? ActionsSelection => _actionsSelection;

    public LauncherWindow(LauncherViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
        _resultsSelection = new SlidingSelection(ResultsList, ResultsHighlight, "result-row", () => viewModel.SelectedRow?.RowIndex ?? -1, () => viewModel.AnimationsEnabled);
        _actionsSelection = new SlidingSelection(ActionList, ActionsHighlight, "action-row", () => viewModel.ActionPanel.SelectedIndex, () => viewModel.AnimationsEnabled);
        viewModel.SelectionChanged += (_, _) =>
        {
            ScrollSelectionIntoView();
            _resultsSelection.Refresh();
        };
        viewModel.ActionPanel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ActionPanelViewModel.SelectedIndex) && viewModel.ActionPanel.SelectedIndex >= 0)
            {
                ActionList.ScrollIntoView(viewModel.ActionPanel.SelectedIndex);
                _actionsSelection.Refresh();
            }
        };
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LauncherViewModel.AnimationsEnabled))
            {
                _resultsSelection.Refresh();
                _actionsSelection.Refresh();
            }

            if (e.PropertyName == nameof(LauncherViewModel.IsActionPanelOpen))
            {
                FocusActiveInput();
            }
        };

        viewModel.AliasEditor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AliasEditorViewModel.IsOpen))
            {
                FocusActiveInput();
            }
        };
        viewModel.FocusRequested += (_, _) => FocusActiveInput();
        viewModel.Recorder.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShortcutRecorderViewModel.IsOpen))
            {
                FocusActiveInput();
            }
        };

        // Tunnelling, so navigation keys are seen before the search box consumes them.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnPreviewTextInput, RoutingStrategies.Tunnel);
        ResultsList.AddHandler(PointerReleasedEvent, OnResultPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        ActionList.AddHandler(PointerReleasedEvent, OnActionPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => (DataContext as LauncherViewModel)?.OnDeactivated();
        Activated += (_, _) => OnActivatedFocus();
    }

    /// <summary>
    /// The window can become active after the launcher was shown (the window manager grants focus late), with
    /// nothing inside focused; typing must still reach the search box without a click. Focus the user moved
    /// elsewhere in the window is kept.
    /// </summary>
    private void OnActivatedFocus()
    {
        var focused = FocusManager?.GetFocusedElement();
        if (focused is null || ReferenceEquals(focused, this) || focused is Visual visual && !this.IsVisualAncestorOf(visual))
        {
            FocusActiveInput();
        }
    }

    private LauncherViewModel? ViewModel => DataContext as LauncherViewModel;

    /// <summary>How the window shell is drawn for the transparency the platform actually granted.</summary>
    public static ShellMode ShellModeFor(WindowTransparencyLevel level)
    {
        if (level == WindowTransparencyLevel.AcrylicBlur || level == WindowTransparencyLevel.Mica || level == WindowTransparencyLevel.Blur)
        {
            return ShellMode.Blurred;
        }

        return level == WindowTransparencyLevel.Transparent ? ShellMode.Floating : ShellMode.Opaque;
    }

    /// <summary>
    /// Without a compositor (e.g. bare X11) nothing outside the rounded shell can be transparent, so the
    /// shadow margin and corners are dropped instead of showing a solid frame.
    /// </summary>
    public void UpdateShellMode()
    {
        var mode = ShellModeFor(ActualTransparencyLevel);
        Shell.Classes.Set("opaque", mode == ShellMode.Opaque);
        Shell.Classes.Set("blurred", mode == ShellMode.Blurred);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
        {
            UpdateShellMode();
        }
    }

    /// <summary>Applies Settings → Appearance → Size and Density.</summary>
    public void ApplyLayout(double scale, bool compact)
    {
        Scaler.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? null : new Avalonia.Media.ScaleTransform(scale, scale);
        Shell.Classes.Set("compact", compact);
    }

    public double LayoutScale => Scaler.LayoutTransform is Avalonia.Media.ScaleTransform transform ? transform.ScaleX : 1;

    /// <summary>Puts keyboard focus where typing should go: the action filter or the search box.</summary>
    public void FocusActiveInput()
    {
        if (ViewModel?.Confirmation.IsOpen == true)
        {
            // The prompt takes focus so nothing typed reaches the search box while it is open.
            ConfirmPanel.Focus(NavigationMethod.Pointer);
            return;
        }

        if (ViewModel?.AliasEditor.IsOpen == true)
        {
            AliasBox.Focus(NavigationMethod.Pointer);
            AliasBox.SelectAll();
            return;
        }

        if (ViewModel?.Recorder.IsOpen == true)
        {
            // The recorder takes focus so typed characters never reach the search box.
            RecorderPanel.Focus(NavigationMethod.Pointer);
            return;
        }

        if (ViewModel?.IsActionPanelOpen != true && ViewModel?.Form.IsOpen == true)
        {
            // The first field of the form; its fields are created when the form opens.
            var first = FormFields.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(e => e.Focusable && e.IsEffectivelyVisible && e is TextBox or CheckBox or ComboBox);
            if (first is null)
            {
                // The fields are created on the next layout pass.
                FormPanel.Focus(NavigationMethod.Pointer);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (ViewModel?.Form.IsOpen == true && FormFields.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(e => e.Focusable && e.IsEffectivelyVisible && e is TextBox or CheckBox or ComboBox) is { } field)
                    {
                        field.Focus(NavigationMethod.Tab);
                    }
                }, Avalonia.Threading.DispatcherPriority.Loaded);
                return;
            }

            first.Focus(NavigationMethod.Tab);
            return;
        }

        if (ViewModel?.IsActionPanelOpen != true && ViewModel?.Detail.IsOpen == true)
        {
            DetailPanel.Focus(NavigationMethod.Pointer);
            return;
        }

        Control target = ViewModel?.IsActionPanelOpen == true ? ActionFilterBox : SearchBox;
        target.Focus(NavigationMethod.Pointer);
        if (ReferenceEquals(target, SearchBox))
        {
            SearchBox.CaretIndex = SearchBox.Text?.Length ?? 0;
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (vm.Confirmation.IsOpen)
        {
            // Only Enter confirms; every other key is swallowed so nothing runs by accident.
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                _ = vm.ConfirmAsync();
            }
            else if (e.Key == Key.Escape)
            {
                vm.Escape();
            }

            e.Handled = true;
            return;
        }

        if (vm.AliasEditor.IsOpen)
        {
            // The alias box handles typing; only Enter and Escape are taken here.
            e.Handled = e.Key switch
            {
                Key.Enter => Do(() => _ = vm.SaveAliasAsync()),
                Key.Escape => Do(vm.AliasEditor.Cancel),
                _ => false,
            };
            return;
        }

        if (vm.Recorder.IsOpen)
        {
            HandleRecorderKey(vm, e);
            e.Handled = true;
            return;
        }

        var mod = e.KeyModifiers.HasFlag(LauncherViewModel.ModKey == Domain.Input.ShortcutModifiers.Meta ? KeyModifiers.Meta : KeyModifiers.Control);
        if (mod && e.Key == Key.OemComma)
        {
            vm.OpenSettings();
            e.Handled = true;
            return;
        }

        if (mod && e.Key == Key.K)
        {
            vm.ToggleActionPanel();
            e.Handled = true;
            return;
        }

        if (mod && e.Key == Key.D && !vm.Form.IsOpen && !vm.Detail.IsOpen)
        {
            _ = vm.ToggleFavoriteSelectedAsync();
            e.Handled = true;
            return;
        }

        if (vm.Form.IsOpen && !vm.IsActionPanelOpen)
        {
            // Fields take typing and Tab; Enter submits (Ctrl/Cmd + Enter in a multi-line field), Escape cancels.
            var inMultiline = FocusManager?.GetFocusedElement() is TextBox { AcceptsReturn: true };
            var inOpenDropdown = FocusManager?.GetFocusedElement() is ComboBox { IsDropDownOpen: true };
            e.Handled = e.Key switch
            {
                Key.Escape when !inOpenDropdown => Do(vm.Escape),
                Key.Enter when (mod || (!inMultiline && !inOpenDropdown)) => Do(() => _ = vm.SubmitFormAsync()),
                _ => false,
            };
            return;
        }

        if (vm.IsActionPanelOpen)
        {
            e.Handled = e.Key switch
            {
                Key.Escape => Do(vm.CloseActionPanel),
                Key.Down => Do(() => vm.ActionPanel.Move(1)),
                Key.Up => Do(() => vm.ActionPanel.Move(-1)),
                Key.Enter => Do(() => _ = vm.ExecuteSelectedPanelActionAsync()),
                _ => false,
            };
            return;
        }

        if (vm.Detail.IsOpen)
        {
            e.Handled = e.Key switch
            {
                Key.Escape => Do(vm.Escape),
                Key.Enter => Do(() => _ = vm.ExecuteSelectedAsync(secondary: mod)),
                Key.Back => Do(vm.ClosePage),
                _ => false,
            };
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && e.Key is >= Key.D1 and <= Key.D9)
        {
            _ = vm.ExecuteNumberedAsync(e.Key - Key.D0);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back && vm.IsInList && string.IsNullOrEmpty(vm.Query))
        {
            vm.ExitList();
            e.Handled = true;
            return;
        }

        e.Handled = e.Key switch
        {
            Key.Down => Do(() => vm.MoveSelection(1)),
            Key.Up => Do(() => vm.MoveSelection(-1)),
            Key.PageDown => Do(() => vm.MovePage(1)),
            Key.PageUp => Do(() => vm.MovePage(-1)),
            Key.Enter => Do(() => _ = vm.ExecuteSelectedAsync(secondary: mod)),
            Key.Escape => Do(vm.Escape),
            _ => false,
        };
    }

    private static void HandleRecorderKey(LauncherViewModel vm, KeyEventArgs e)
    {
        var modifiers = KeyNames.ToModifiers(e.KeyModifiers);
        if (KeyNames.IsModifier(e.Key))
        {
            vm.Recorder.ShowModifiers(modifiers | KeyNames.ModifierOf(e.Key));
            return;
        }

        if (modifiers == Domain.Input.ShortcutModifiers.None)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    vm.Recorder.Cancel();
                    return;
                case Key.Enter:
                    _ = vm.SaveRecordingAsync();
                    return;
                case Key.Back or Key.Delete:
                    vm.Recorder.Clear();
                    return;
            }
        }

        if (KeyNames.ToShortcutKey(e.Key) is { } key)
        {
            vm.Recorder.Record(modifiers, key);
        }
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        if (ViewModel is { Recorder.IsOpen: true } vm && KeyNames.IsModifier(e.Key))
        {
            vm.Recorder.ShowModifiers(KeyNames.ToModifiers(e.KeyModifiers) & ~KeyNames.ModifierOf(e.Key));
            e.Handled = true;
        }
    }

    private void OnPreviewTextInput(object? sender, TextInputEventArgs e)
    {
        if (ViewModel?.Recorder.IsOpen == true || ViewModel?.Confirmation.IsOpen == true)
        {
            e.Handled = true;
        }
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => ViewModel?.OpenSettings();

    private static bool Do(Action action)
    {
        action();
        return true;
    }

    private void ScrollSelectionIntoView()
    {
        if (ViewModel?.SelectedRow is { } row)
        {
            // Bring the group header into view too when the first result of a group is selected.
            var index = row.RowIndex > 0 && ViewModel.Rows[row.RowIndex - 1] is GroupHeaderRow ? row.RowIndex - 1 : row.RowIndex;
            ResultsList.ScrollIntoView(index);
            ResultsList.ScrollIntoView(row.RowIndex);
        }
    }

    private void OnResultPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left
            && ViewModel is { } vm
            && FindData<ResultRow>(e.Source) is { } row)
        {
            vm.Select(row);
            _ = vm.ExecuteSelectedAsync();
        }
    }

    private void OnActionPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left
            && ViewModel is { } vm
            && FindData<ActionRow>(e.Source) is { } row)
        {
            _ = vm.ExecuteAsync(row.Action);
        }
    }

    private static T? FindData<T>(object? source)
        where T : class
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is StyledElement { DataContext: T data })
            {
                return data;
            }
        }

        return null;
    }
}
