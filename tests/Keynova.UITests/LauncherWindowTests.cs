using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keynova.Application.Search;
using Keynova.Extensions.Abstractions;
using Keynova.Platform.Abstractions;
using Keynova.Presentation.ViewModels;

namespace Keynova.UITests;

[TestClass]
public sealed class LauncherWindowTests
{
    [TestCleanup]
    public void ResetTheme() => HeadlessSetup.Run(() => LauncherUi.UseTheme(ThemeVariant.Dark));

    [TestMethod]
    public void Opening_FocusesTheSearchInput() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();

        Assert.AreSame(ui.Window.SearchBox, ui.Focused);
    });

    [TestMethod]
    public void Typing_FiltersTheResults() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();

        ui.Type("vsc");

        Assert.AreEqual("vsc", ui.ViewModel.Query);
        Assert.AreEqual("Visual Studio Code", ui.ViewModel.SelectedRow!.Title);
        var realized = ui.Window.ResultsList.GetRealizedContainers().Select(c => c.DataContext).OfType<ResultRow>().ToList();
        Assert.AreEqual("Visual Studio Code", realized[0].Title);
    });

    [TestMethod]
    public void DesktopFileComments_AreShownUnderTheName_WithinTheRowHeight() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(index: false);
        ui.Discovery.Apps =
        [
            .. Keynova.Tests.Shared.TestApps.Sample,
            new Keynova.Domain.Applications.AppEntry
            {
                Id = "xdg:org.gnome.Nautilus.desktop",
                DisplayName = "Files",
                LaunchTarget = "/usr/share/applications/org.gnome.Nautilus.desktop",
                Description = "Access and organize files",
                Source = Keynova.Domain.Applications.ApplicationSource.DesktopEntry,
            },
        ];
        ui.Catalog.RefreshAsync().GetAwaiter().GetResult();
        LauncherUi.Pump();

        ui.Type("files");

        var container = ui.Window.ResultsList.GetRealizedContainers().First(c => c.DataContext is ResultRow { Title: "Files" });
        var row = container.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("result-row"));
        var caption = container.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("caption"));
        var title = container.GetVisualDescendants().OfType<Control>().First(t => t.Classes.Contains("title"));
        Assert.IsTrue(caption.IsEffectivelyVisible);
        Assert.AreEqual("Access and organize files", caption.Text);
        Assert.AreEqual(44, row.Bounds.Height, "the row keeps its fixed height");
        var captionTop = caption.TranslatePoint(default, row)!.Value.Y;
        var titleTop = title.TranslatePoint(default, row)!.Value.Y;
        Assert.IsTrue(captionTop > titleTop, "the caption is under the name");
        Assert.IsTrue(captionTop + caption.Bounds.Height <= row.Bounds.Height, "the caption fits inside the row");

        ui.ViewModel.Query = "vsc";
        LauncherUi.Pump();
        var other = ui.Window.ResultsList.GetRealizedContainers().First(c => c.DataContext is ResultRow { Title: "Visual Studio Code" });
        Assert.IsFalse(other.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("caption")).IsEffectivelyVisible);
    });

    [TestMethod]
    public void ArrowKeys_MoveTheSelection() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();

        ui.Press(PhysicalKey.ArrowDown);
        ui.Press(PhysicalKey.ArrowDown);
        ui.Press(PhysicalKey.ArrowUp);

        Assert.AreEqual(1, ui.ViewModel.SelectedIndex);
        Assert.AreSame(ui.Window.SearchBox, ui.Focused, "focus stays in the search box while navigating");
    });

    [TestMethod]
    public void SelectionHighlight_GlidesToTheSelectedRow() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var highlight = ui.Window.FindControl<Border>("ResultsHighlight")!;
        LauncherUi.Pump();

        Assert.IsTrue(ui.ViewModel.AnimationsEnabled);
        Assert.IsTrue(highlight.IsVisible);
        Assert.AreEqual(RowBounds(ui, ui.ViewModel.SelectedRow!.RowIndex), ui.Window.ResultsSelection!.Target);
        Assert.IsNull(highlight.Transitions, "the first placement jumps straight to the row");
        Assert.AreEqual(Brushes.Transparent, Row(ui, ui.ViewModel.SelectedRow.RowIndex).Background, "the row leaves the selection to the highlight");

        ui.Press(PhysicalKey.ArrowDown);
        LauncherUi.Pump();

        var next = RowBounds(ui, ui.ViewModel.SelectedRow!.RowIndex);
        Assert.AreEqual(next, ui.Window.ResultsSelection.Target);
        Assert.IsNotNull(highlight.Transitions, "moving between rows eases instead of jumping");
        Assert.IsInstanceOfType<Avalonia.Animation.Easings.CubicEaseOut>(((Avalonia.Animation.TransformOperationsTransition)highlight.Transitions[0]).Easing);
    });

    [TestMethod]
    public void SelectionHighlight_JumpsWhenTheResultsChange() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var highlight = ui.Window.FindControl<Border>("ResultsHighlight")!;
        ui.Press(PhysicalKey.ArrowDown);
        LauncherUi.Pump();
        Assert.IsNotNull(highlight.Transitions);

        // Typing replaces the results: nothing moved, so the highlight is simply on the new first match.
        ui.Type("rid");
        LauncherUi.Pump();

        Assert.IsNull(highlight.Transitions);
        Assert.AreEqual(RowBounds(ui, ui.ViewModel.SelectedRow!.RowIndex), ui.Window.ResultsSelection!.Target);
    });

    [TestMethod]
    public void SelectionHighlight_StepsAsideWhenMotionIsOff() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Settings.Current.Appearance.EnableAnimations = false;
        ui.ViewModel.OnOpening();
        LauncherUi.Pump();
        LauncherUi.Pump();

        ui.Press(PhysicalKey.ArrowDown);
        LauncherUi.Pump();

        Assert.IsFalse(ui.Window.FindControl<Border>("ResultsHighlight")!.IsVisible);
        Assert.AreNotEqual(Brushes.Transparent, Row(ui, ui.ViewModel.SelectedRow!.RowIndex).Background, "the row shows the selection instantly");
    });

    [TestMethod]
    public void SelectionHighlight_HidesWithoutResults() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();

        ui.Type("zzzzqqqq");
        LauncherUi.Pump();

        Assert.IsNull(ui.ViewModel.SelectedRow);
        Assert.IsFalse(ui.Window.FindControl<Border>("ResultsHighlight")!.IsVisible);
    });

    [TestMethod]
    public void ActionHighlight_FollowsTheSelectedAction() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Type("rider");
        ui.Press(PhysicalKey.K, RawInputModifiers.Control);
        ui.Press(PhysicalKey.ArrowDown);
        LauncherUi.Pump();

        var highlight = ui.Window.FindControl<Border>("ActionsHighlight")!;
        var row = ui.Window.ActionList.ContainerFromIndex(ui.ViewModel.ActionPanel.SelectedIndex)!
            .GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("action-row"));
        Assert.IsTrue(highlight.IsVisible);
        Assert.AreEqual(new Rect(row.TranslatePoint(default, highlight.GetVisualParent()!)!.Value, row.Bounds.Size), ui.Window.ActionsSelection!.Target);
    });

    [TestMethod]
    public void Activating_WithNothingFocused_FocusesTheSearchBox() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        // What a late activation by the window manager looks like: the window was shown, nothing inside has focus.
        ui.Window.Focusable = true;
        ui.Window.Focus();
        LauncherUi.Pump();
        Assert.AreNotSame(ui.Window.SearchBox, ui.Focused);

        ui.Window.Activate();
        LauncherUi.Pump();

        Assert.AreSame(ui.Window.SearchBox, ui.Focused, "typing goes to the search box without clicking it first");
    });

    [TestMethod]
    public void Activating_KeepsFocusAlreadyInTheWindow() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Type("rider");
        ui.Press(PhysicalKey.K, RawInputModifiers.Control);
        Assert.AreSame(ui.Window.ActionFilterBox, ui.Focused);

        ui.Window.Activate();
        LauncherUi.Pump();

        Assert.AreSame(ui.Window.ActionFilterBox, ui.Focused);
    });

    [TestMethod]
    public void Hover_FadesALayerInsteadOfTheRowBackground() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.Pump();
        var selected = ui.ViewModel.SelectedRow!.RowIndex;
        var index = ui.ViewModel.Rows.Select((row, i) => (row, i)).First(p => p.row is ResultRow && p.i != selected).i;
        var row = Row(ui, index);
        var fill = HoverFill(row);
        Assert.AreEqual(0, fill.Opacity);
        Assert.IsTrue(fill.Transitions!.OfType<Avalonia.Animation.DoubleTransition>().Any(t => t.Property == Visual.OpacityProperty));

        ui.Window.MouseMove(row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), ui.Window)!.Value);
        // Transitions follow the wall clock, so wait for the fade to finish rather than for a number of frames.
        Assert.IsTrue(PumpUntil(() =>
        {
            // Fading the background from Transparent (#00FFFFFF) flashed light grey over dark themes.
            Assert.AreEqual(Brushes.Transparent, row.Background, "the row's own background never animates");
            return fill.Opacity >= 1;
        }), $"the hover colour fades in fully (opacity {fill.Opacity})");
        Assert.AreEqual(0, HoverFill(Row(ui, selected)).Opacity, "the selection is never covered by hover");

        ui.Window.MouseMove(new Point(1, 1));
        Assert.IsTrue(PumpUntil(() => fill.Opacity <= 0), $"and fades out when the pointer leaves (opacity {fill.Opacity})");
    });

    [TestMethod]
    public void Hover_DoesNotCoverTheSelectedRow() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        LauncherUi.Pump();
        var row = Row(ui, ui.ViewModel.SelectedRow!.RowIndex);

        ui.Window.MouseMove(row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), ui.Window)!.Value);
        // Longer than the fade would take: it must still be clear.
        Assert.IsFalse(PumpUntil(() => HoverFill(row).Opacity > 0, TimeSpan.FromMilliseconds(400)));

        Assert.AreEqual(0, HoverFill(row).Opacity);
        Assert.IsTrue(ui.Window.FindControl<Border>("ResultsHighlight")!.IsVisible, "the gliding highlight shows the selection");
    });

    /// <summary>Pumps frames until <paramref name="done"/> holds or the time is up (default 2 s); false on timeout.</summary>
    private static bool PumpUntil(Func<bool> done, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(2));
        while (!done())
        {
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            LauncherUi.Pump();
            Thread.Sleep(5);
        }

        return true;
    }

    private static Border HoverFill(Border row) =>
        row.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("hover-fill"));

    private static Border Row(LauncherUi ui, int index) =>
        ui.Window.ResultsList.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("result-row"));

    private static Rect RowBounds(LauncherUi ui, int index)
    {
        var row = Row(ui, index);
        var panel = ui.Window.FindControl<Border>("ResultsHighlight")!.GetVisualParent()!;
        return new Rect(row.TranslatePoint(default, panel)!.Value, row.Bounds.Size);
    }

    [TestMethod]
    public void PageKeys_JumpThroughLongLists() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();

        ui.Press(PhysicalKey.PageDown);

        Assert.AreEqual(Math.Min(LauncherViewModel.PageSize, ui.ViewModel.Results.Count - 1), ui.ViewModel.SelectedIndex);
    });

    [TestMethod]
    public void Enter_LaunchesTheSelection() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Type("firefox");

        ui.Press(PhysicalKey.Enter);

        Assert.AreEqual("Firefox", ui.Launcher.Launches.Single().Entry.DisplayName);
        Assert.AreEqual(1, ui.HideRequests);
    });

    [TestMethod]
    public void CtrlEnter_RunsAsAdministrator() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Type("terminal");

        ui.Press(PhysicalKey.Enter, RawInputModifiers.Control);

        Assert.IsTrue(ui.Launcher.Launches.Single().Elevated);
    });

    [TestMethod]
    public void CtrlD_TogglesTheSelectedResultAsAFavorite() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Type("firefox");
        var mod = RawInputModifiers.Control;

        ui.Press(PhysicalKey.D, mod);
        LauncherUi.Pump();

        CollectionAssert.AreEqual(new[] { "app:test:firefox" }, ui.Settings.Current.Favorites.ToArray());
        Assert.AreEqual("firefox", ui.ViewModel.Query, "the shortcut is not typed into the search box");
        Assert.IsEmpty(ui.Launcher.Launches);

        ui.Press(PhysicalKey.D, mod);
        LauncherUi.Pump();

        Assert.IsEmpty(ui.Settings.Current.Favorites);
    });

    [TestMethod]
    public void AltNumber_RunsTheNumberedResult() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var second = ui.ViewModel.Results[1].Title;

        ui.Press(PhysicalKey.Digit2, RawInputModifiers.Alt);

        Assert.AreEqual(second, ui.Launcher.Launches.Single().Entry.DisplayName);
    });

    [TestMethod]
    public void Clicking_ARowLaunchesIt() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        var row = ui.ViewModel.Results[2];
        var container = ui.Window.ResultsList.ContainerFromIndex(row.RowIndex)!;
        var point = container.TranslatePoint(new Point(40, container.Bounds.Height / 2), ui.Window)!.Value;

        ui.Window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        ui.Window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        LauncherUi.Pump();

        Assert.AreEqual(row.Title, ui.Launcher.Launches.Single().Entry.DisplayName);
    });

    [TestMethod]
    public void ActionPanel_OpensSearchesAndClosesWithTheKeyboard() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Type("rider");
        var mod = RawInputModifiers.Control;

        ui.Press(PhysicalKey.K, mod);
        Assert.IsTrue(ui.Window.ActionPanel.IsVisible);
        Assert.AreSame(ui.Window.ActionFilterBox, ui.Focused);
        Assert.AreEqual("rider", ui.ViewModel.Query, "typing into the panel does not change the search");

        ui.Type("admin");
        ui.Press(PhysicalKey.Enter);
        Assert.IsFalse(ui.Window.ActionPanel.IsVisible);
        Assert.IsTrue(ui.Launcher.Launches.Single().Elevated);
        var hides = ui.HideRequests;

        ui.Press(PhysicalKey.K, mod);
        ui.Press(PhysicalKey.Escape);
        Assert.IsFalse(ui.ViewModel.IsActionPanelOpen);
        Assert.AreSame(ui.Window.SearchBox, ui.Focused);
        Assert.AreEqual(hides, ui.HideRequests, "Escape closes the panel before the launcher");

        ui.Press(PhysicalKey.Escape);
        Assert.AreEqual(hides + 1, ui.HideRequests);
    });

    [TestMethod]
    public void NoMatches_ShowTheEmptyState() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();

        ui.Type("zzqq");

        Assert.IsTrue(ui.Window.EmptyState.IsVisible);
        Assert.IsFalse(ui.Window.LoadingState.IsVisible);
    });

    [TestMethod]
    public void BeforeIndexing_ShowsTheLoadingState() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi(index: false);
        ui.Type("fire");

        Assert.IsTrue(ui.Window.LoadingState.IsVisible);
        Assert.IsFalse(ui.Window.EmptyState.IsVisible);
    });

    [TestMethod]
    public void HotkeyConflicts_AreShownInTheLauncher() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();

        ui.ViewModel.SetHotkeyStatus(new HotkeyRegistration("launcher", Domain.Input.Shortcut.Parse("Alt+Space"),
            HotkeyRegistrationStatus.Conflict, "Alt + Space is already used by Windows or another application."));
        LauncherUi.Pump();

        var notice = ui.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Alt + Space is already", StringComparison.Ordinal) == true);
        Assert.IsTrue(notice.IsEffectivelyVisible);
    });

    [TestMethod]
    public void ThemeSwitching_UpdatesTheWindowLive() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();

        Color ShellColor() => ((ISolidColorBrush)ui.Window.Shell.Background!).Color;

        LauncherUi.UseTheme(ThemeVariant.Dark);
        Assert.AreEqual(Color.Parse("#191A1E"), ShellColor());

        LauncherUi.UseTheme(ThemeVariant.Light);
        Assert.AreEqual(Color.Parse("#F8F8FA"), ShellColor());
    });

    [TestMethod]
    public void Results_AreVirtualized() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Reindex(Enumerable.Range(0, 500).Select(i => Keynova.Tests.Shared.TestApps.Create($"Generated App {i:000}", $"gen{i}.exe")).ToList());

        Assert.IsGreaterThan(500, ui.ViewModel.Rows.Count);
        Assert.IsLessThan(40, ui.Window.ResultsList.GetRealizedContainers().Count(), "only visible rows are realized");
    });

    [TestMethod]
    public void Selection_ScrollsIntoView() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Reindex(Enumerable.Range(0, 100).Select(i => Keynova.Tests.Shared.TestApps.Create($"Generated App {i:000}", $"gen{i}.exe")).ToList());

        for (var i = 0; i < 5; i++)
        {
            ui.Press(PhysicalKey.PageDown);
        }

        var selected = ui.ViewModel.SelectedRow!;
        Assert.IsNotNull(ui.Window.ResultsList.ContainerFromIndex(selected.RowIndex), "the selected row is realized after scrolling");
        Assert.IsGreaterThan(0, ui.Window.ResultsScroller.Offset.Y);
    });

    /// <summary>File names that are found when the test says so, after the instant results are on screen.</summary>
    private sealed class LateFiles : IDeferredResultProvider
    {
        private TaskCompletionSource<IReadOnlyList<ListItem>> _pending = new();

        public string Id => "test.late-files";

        public string Title => "Files";

        public bool IsEnabled => true;

        public Task<IReadOnlyList<ListItem>> SearchAsync(string query, CancellationToken cancellationToken)
        {
            _pending = new TaskCompletionSource<IReadOnlyList<ListItem>>();
            return _pending.Task;
        }

        public void Find(int count) => _pending.SetResult(Enumerable.Range(0, count)
            .Select(i => new ListItem { Id = $"file:{i}", Title = $"File {i}", IconKey = "file", Actions = [] })
            .ToList());

        public void Close()
        {
        }
    }

    /// <summary>Where a row starts, relative to the top of the visible results.</summary>
    private static double TopOf(LauncherUi ui, int rowIndex)
    {
        var container = ui.Window.ResultsList.ContainerFromIndex(rowIndex);
        Assert.IsNotNull(container, $"row {rowIndex} is laid out");
        return container.TranslatePoint(default, ui.Window.ResultsScroller)!.Value.Y;
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    [DataRow(6)]
    public void FirstRow_StaysVisible_WhenLateFilesPushTheSelectionDown(int files) => HeadlessSetup.Run(async () =>
    {
        var late = new LateFiles();
        using var ui = new LauncherUi(builtIns: true, deferred: _ => new DeferredResultService([late]));

        // Only the web search matches, so it's selected; the files are then added above it.
        ui.Type("50000");
        var top = TopOf(ui, 0);
        var rows = ui.ViewModel.Rows.Count;
        late.Find(files);
        for (var i = 0; i < 500 && ui.ViewModel.Rows.Count == rows; i++)
        {
            await Task.Delay(10);
            LauncherUi.Pump();
        }

        Assert.IsGreaterThan(0, ui.ViewModel.SelectedIndex, "the selection is kept");
        Assert.AreEqual(top, TopOf(ui, 0), 0.5, "the first row is not pushed above the top");

        ui.Type("*999");
        Assert.AreEqual(0, ui.ViewModel.SelectedIndex, "the answer comes first");
        Assert.AreEqual(1, ui.ViewModel.SelectedRow!.RowIndex, "under its heading");
        Assert.AreEqual(top, TopOf(ui, 0), 0.5, "the answer is in view");
    });

    [TestMethod]
    public void Reopening_ShowsTheResultsFromTheTop() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Reindex(Enumerable.Range(0, 100).Select(i => Keynova.Tests.Shared.TestApps.Create($"Generated App {i:000}", $"gen{i}.exe")).ToList());
        ui.Press(PhysicalKey.PageDown);
        ui.Press(PhysicalKey.PageDown);
        Assert.IsGreaterThan(0, ui.Window.ResultsScroller.Offset.Y);

        ui.ViewModel.OnHidden();
        ui.Window.Hide();
        LauncherUi.Pump();
        ui.ViewModel.OnOpening();
        ui.Window.Show();
        LauncherUi.Pump();

        Assert.AreEqual(0, ui.ViewModel.SelectedIndex);
        Assert.AreEqual(0, ui.Window.ResultsScroller.Offset.Y, "the first header is in view");
    });
}

[TestClass]
public sealed class ShellModeTests
{
    [TestMethod]
    public void TransparencyLevels_MapToShellModes()
    {
        Assert.AreEqual(Presentation.Views.ShellMode.Floating, Presentation.Views.LauncherWindow.ShellModeFor(WindowTransparencyLevel.Transparent));
        Assert.AreEqual(Presentation.Views.ShellMode.Blurred, Presentation.Views.LauncherWindow.ShellModeFor(WindowTransparencyLevel.AcrylicBlur));
        Assert.AreEqual(Presentation.Views.ShellMode.Blurred, Presentation.Views.LauncherWindow.ShellModeFor(WindowTransparencyLevel.Mica));
        Assert.AreEqual(Presentation.Views.ShellMode.Opaque, Presentation.Views.LauncherWindow.ShellModeFor(WindowTransparencyLevel.None));
    }

    [TestMethod]
    public void CompositorFramedWindows_NeverFloat()
    {
        Assert.AreEqual(Presentation.Views.ShellMode.Opaque, Presentation.Views.LauncherWindow.ShellModeFor(WindowTransparencyLevel.Transparent, compositorDrawsFrame: true));
        Assert.AreEqual(Presentation.Views.ShellMode.Blurred, Presentation.Views.LauncherWindow.ShellModeFor(WindowTransparencyLevel.Blur, compositorDrawsFrame: true));
        Assert.AreEqual(Presentation.Views.ShellMode.Opaque, Presentation.Views.LauncherWindow.ShellModeFor(WindowTransparencyLevel.None, compositorDrawsFrame: true));
    }

    [TestMethod]
    public void TransparencyHint_SkipsAlphaWhenTheCompositorFramesTheWindow()
    {
        CollectionAssert.AreEqual(new[] { WindowTransparencyLevel.None }, Presentation.Views.LauncherWindow.TransparencyHintFor(enableBlur: false, compositorDrawsFrame: true).ToArray());
        CollectionAssert.AreEqual(new[] { WindowTransparencyLevel.Transparent }, Presentation.Views.LauncherWindow.TransparencyHintFor(enableBlur: false, compositorDrawsFrame: false).ToArray());
        CollectionAssert.Contains(Presentation.Views.LauncherWindow.TransparencyHintFor(enableBlur: true, compositorDrawsFrame: true).ToArray(), WindowTransparencyLevel.AcrylicBlur);
    }

    [TestMethod]
    public void CompositorFramedWindow_FillsTheWindowWithTheShell() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Window.CompositorDrawsFrame = true;
        Presentation.Services.LauncherController.ApplyAppearance(ui.Window, new Keynova.Application.Settings.AppearanceSettings());
        LauncherUi.Pump();

        Assert.IsTrue(ui.Window.Shell.Classes.Contains("flush"));
        Assert.AreEqual(0, ui.Window.ShadowMargin);
        Assert.AreEqual(new Avalonia.Thickness(0), ui.Window.Shell.Margin, "no see-through margin around the shell");
        Assert.AreEqual(new Avalonia.CornerRadius(0), ui.Window.Shell.CornerRadius, "the compositor rounds the corners");
        Assert.AreEqual(760, ui.Window.Width, 1.0, "the window is no larger than the shell");
        CollectionAssert.AreEqual(new[] { WindowTransparencyLevel.None }, ui.Window.TransparencyLevelHint.ToArray());

        ui.Window.CompositorDrawsFrame = false;
        Assert.IsFalse(ui.Window.Shell.Classes.Contains("flush"));
        Assert.IsGreaterThan(0, ui.Window.ShadowMargin);
    });

    [TestMethod]
    public void HeadlessWindow_UsesTheFloatingShell() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Window.UpdateShellMode();

        Assert.IsFalse(ui.Window.Shell.Classes.Contains("opaque"));
        Assert.IsFalse(ui.Window.Shell.Classes.Contains("blurred"));
        Assert.IsFalse(ui.Window.Shell.Classes.Contains("flush"), "only the controller marks a compositor-framed window");
    });
}

[TestClass]
public sealed class ActionPanelLayoutTests
{
    [TestMethod]
    public void EveryAction_FitsOrScrollsIntoView() => HeadlessSetup.Run(() =>
    {
        using var ui = new LauncherUi();
        ui.Type("rider");
        ui.ViewModel.OpenActionPanel();
        LauncherUi.Pump();

        var count = ui.ViewModel.ActionPanel.Rows.Count;
        for (var i = 1; i < count; i++)
        {
            ui.Press(PhysicalKey.ArrowDown);
        }

        var last = ui.Window.ActionList.ContainerFromIndex(count - 1)!;
        var panel = ui.Window.ActionPanel;
        var bottom = last.TranslatePoint(new Point(0, last.Bounds.Height), panel)!.Value.Y;
        var filterTop = ui.Window.ActionFilterBox.TranslatePoint(new Point(0, 0), panel)!.Value.Y;
        Assert.IsLessThanOrEqualTo(filterTop, bottom, "the selected last action is fully visible above the filter box");
    });
}
