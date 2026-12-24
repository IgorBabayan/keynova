using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keynova.Domain.Text;
using Keynova.Presentation.Controls;
using Keynova.Presentation.ViewModels;

namespace Keynova.Presentation.Views;

public enum ShellMode
{
    /// <summary>Rounded, shadowed shell over a transparent window.</summary>
    Floating,
    /// <summary>Translucent shell over a native backdrop blur.</summary>
    Blurred,
    /// <summary>Square, margin-less shell when transparency is unavailable or the compositor frames the window.</summary>
    Opaque,
}

public partial class LauncherWindow : Window
{
    public LauncherWindow()
    {
        InitializeComponent();
    }

    private readonly SlidingSelection? _resultsSelection;

    /// <summary>Scroll the detail page to the end as its text grows (the user hasn't scrolled away).</summary>
    private bool _followDetail;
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

        // While an answer arrives, keep its end in view unless the user scrolled up to read.
        DetailScroll.ScrollChanged += (_, e) =>
        {
            if (e.OffsetDelta.Y != 0)
            {
                _followDetail = DetailScroll.Offset.Y + DetailScroll.Viewport.Height >= DetailScroll.Extent.Height - 24;
            }
        };
        viewModel.Detail.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DetailViewModel.IsStreaming) && viewModel.Detail.IsStreaming)
            {
                _followDetail = true;
                DetailScroll.Offset = default;
            }
            else if (e.PropertyName == nameof(DetailViewModel.Text) && _followDetail && viewModel.Detail.IsStreaming)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => DetailScroll.ScrollToEnd(), Avalonia.Threading.DispatcherPriority.Loaded);
            }
        };
        viewModel.Preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewViewModel.Rotation))
            {
                // A phone photo is stored on its side with a note saying so.
                var angle = viewModel.Preview.Rotation;
                PreviewRotator.LayoutTransform = angle == 0 ? null : new Avalonia.Media.RotateTransform(angle);
            }
            else if (e.PropertyName == nameof(PreviewViewModel.Text))
            {
                // Another file starts at its first line.
                PreviewScroll.Offset = default;
            }
        };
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
        SearchBox.PastingFromClipboard += OnSearchPasting;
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

    /// <summary>
    /// The desktop's compositor draws its own outline, shadow and rounded corners around every window, even an
    /// undecorated one (most Linux desktops). A transparent shadow margin would then show up as a see-through frame
    /// around the shell, so the shell fills the window and the compositor's frame takes the shadow's place.
    /// </summary>
    public bool CompositorDrawsFrame
    {
        get => _compositorDrawsFrame;
        set
        {
            _compositorDrawsFrame = value;
            UpdateShellMode();
        }
    }

    private bool _compositorDrawsFrame;

    /// <summary>Margin around the shell reserved for its shadow; none when the compositor frames the window.</summary>
    public double ShadowMargin => _compositorDrawsFrame ? 0
        : this.TryFindResource("LauncherShadowMargin", out var value) && value is Thickness t ? t.Left : 18;

    /// <summary>The transparency to ask for: a backdrop blur, or a transparent window only when the shell floats.</summary>
    public static IReadOnlyList<WindowTransparencyLevel> TransparencyHintFor(bool enableBlur, bool compositorDrawsFrame) => enableBlur
        ? [WindowTransparencyLevel.Mica, WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Transparent]
        // An opaque window needs no alpha channel, which spares the compositor blending it.
        : compositorDrawsFrame ? [WindowTransparencyLevel.None] : [WindowTransparencyLevel.Transparent];

    /// <summary>How the window shell is drawn for the transparency the platform actually granted.</summary>
    public static ShellMode ShellModeFor(WindowTransparencyLevel level, bool compositorDrawsFrame = false)
    {
        if (level == WindowTransparencyLevel.AcrylicBlur || level == WindowTransparencyLevel.Mica || level == WindowTransparencyLevel.Blur)
        {
            return ShellMode.Blurred;
        }

        return level == WindowTransparencyLevel.Transparent && !compositorDrawsFrame ? ShellMode.Floating : ShellMode.Opaque;
    }

    /// <summary>
    /// Without a compositor (e.g. bare X11), or when the compositor frames the window itself, nothing outside the
    /// shell should be transparent, so the shadow margin and corners are dropped instead of showing a frame.
    /// </summary>
    public void UpdateShellMode()
    {
        var mode = ShellModeFor(ActualTransparencyLevel, _compositorDrawsFrame);
        Shell.Classes.Set("opaque", mode == ShellMode.Opaque);
        Shell.Classes.Set("blurred", mode == ShellMode.Blurred);
        Shell.Classes.Set("flush", _compositorDrawsFrame);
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

        var mod = e.KeyModifiers.HasFlag(KeyModifiers.Control);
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
            // Fields take typing and Tab; Enter submits (Ctrl + Enter in a multi-line field), Escape cancels.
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
            return;
        }

        if (ReferenceEquals(e.Source, SearchBox) && ViewModel is { IsInList: false } && TryInsertGrouped(e.Text))
        {
            e.Handled = true;
        }
    }

    /// <summary>Number format for digit grouping in the search box (for tests); the current culture's when null.</summary>
    internal NumberFormatInfo? GroupingFormat { get; set; }

    /// <summary>
    /// Inserts typed or pasted text into the search box with the digits of numbers grouped ("1 234 567"). False,
    /// leaving the edit to the text box, when grouping changes nothing — the usual case — so ordinary typing keeps
    /// its native undo and costs one quick scan. Grouped edits set the text once, so the query is searched once.
    /// </summary>
    private bool TryInsertGrouped(string? input)
    {
        if (string.IsNullOrEmpty(input) || SearchBox.IsReadOnly)
        {
            return false;
        }

        // A single-line box keeps the first line of what is pasted, as the text box itself does.
        var lineEnd = input.AsSpan().IndexOfAny("\r\n\u0085\u2028\u2029");
        if (lineEnd >= 0)
        {
            input = input[..lineEnd];
            if (input.Length == 0)
            {
                return false;
            }
        }

        var text = SearchBox.Text ?? string.Empty;
        var start = Math.Clamp(Math.Min(SearchBox.SelectionStart, SearchBox.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(SearchBox.SelectionStart, SearchBox.SelectionEnd), start, text.Length);
        if (start == end)
        {
            start = end = Math.Clamp(SearchBox.CaretIndex, 0, text.Length);
        }

        var edited = string.Concat(text.AsSpan(0, start), input, text.AsSpan(end));
        if (!NumberGrouping.TryGroup(edited, start + input.Length, GroupingFormat ?? NumberFormatInfo.CurrentInfo, out var grouped, out var caret))
        {
            return false;
        }

        SearchBox.Text = grouped;
        SearchBox.ClearSelection();
        SearchBox.CaretIndex = caret;
        return true;
    }

    /// <summary>
    /// Takes over pasting into the search box so a pasted number is grouped like a typed one; anything else is
    /// handed back to the text box as text input, which inserts it as a normal paste would.
    /// </summary>
    private async void OnSearchPasting(object? sender, RoutedEventArgs e)
    {
        if (e is not PastingFromClipboardEventArgs { Clipboard: { } clipboard } || ViewModel is not { IsInList: false })
        {
            return;
        }

        e.Handled = true;
        string? text;
        try
        {
            text = await clipboard.TryGetTextAsync();
        }
        catch (Exception)
        {
            // The clipboard can be busy or hold no text; pasting then does nothing, as in the text box.
            return;
        }

        if (!string.IsNullOrEmpty(text))
        {
            SearchBox.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = text });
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
        if (ViewModel?.SelectedRow is not { } row)
        {
            return;
        }

        // Bring the group header into view too when the first result of a group is selected.
        var index = row.RowIndex > 0 && ViewModel.Rows[row.RowIndex - 1] is GroupHeaderRow ? row.RowIndex - 1 : row.RowIndex;
        if (index == 0)
        {
            // Every keystroke and every opening ends here. The top is a known place, so nothing has to be laid out to
            // find it, and it works while the window is hidden, when ScrollIntoView does nothing.
            ResultsScroller.Offset = default;
            return;
        }

        if (ResultsList.ContainerFromIndex(row.RowIndex) is null)
        {
            // New rows are not laid out yet. ScrollIntoView would place the row by the average row height, and as
            // headers are shorter than results, the first rows could end up above the top, where no scrolling reaches.
            ResultsScroller.UpdateLayout();
        }

        ResultsList.ScrollIntoView(index);
        ResultsList.ScrollIntoView(row.RowIndex);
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
