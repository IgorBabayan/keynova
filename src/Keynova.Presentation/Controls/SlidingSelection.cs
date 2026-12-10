using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keynova.Presentation.Controls;

/// <summary>
/// One highlight behind a list that glides to the selected row (eased, ~0.2 s) instead of each row switching its
/// own background. It sits in the same scrolling panel as the rows, so it scrolls with them; it jumps without
/// animating when it first appears, and it's not used at all when motion is turned off (the rows then show the
/// selection themselves, instantly).
/// </summary>
public sealed class SlidingSelection
{
    /// <summary>How long the highlight takes to reach the next row.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(190);

    private readonly ItemsControl _list;
    private readonly Border _highlight;
    private readonly string _rowClass;
    private readonly Func<int> _selectedIndex;
    private readonly Func<bool> _enabled;
    private readonly Transitions _transitions;
    private Rect _target;
    private object? _item;

    public SlidingSelection(ItemsControl list, Border highlight, string rowClass, Func<int> selectedIndex, Func<bool> enabled)
    {
        _list = list;
        _highlight = highlight;
        _rowClass = rowClass;
        _selectedIndex = selectedIndex;
        _enabled = enabled;
        _transitions =
        [
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = Duration, Easing = new CubicEaseOut() },
            new DoubleTransition { Property = Layoutable.HeightProperty, Duration = Duration, Easing = new CubicEaseOut() },
        ];
        _highlight.IsVisible = false;

        // Rows are created and moved by layout (typing, resizing, density); follow them.
        _list.LayoutUpdated += (_, _) => Update(animate: true);
    }

    /// <summary>Where the highlight is heading, relative to the panel it shares with the rows.</summary>
    public Rect Target => _target;

    /// <summary>Moves the highlight to the selected row; after a selection change the row may not exist until the next layout.</summary>
    public void Refresh() => Dispatcher.UIThread.Post(() => Update(animate: true), DispatcherPriority.Loaded);

    public void Update(bool animate)
    {
        var row = _enabled() ? SelectedRow() : null;
        if (row is null || _highlight.GetVisualParent() is not Visual panel || row.TranslatePoint(default, panel) is not { } origin)
        {
            if (_highlight.IsVisible)
            {
                _highlight.IsVisible = false;
            }

            _item = null;
            return;
        }

        var target = new Rect(origin, row.Bounds.Size);
        if (target == _target && _highlight.IsVisible)
        {
            return;
        }

        // It glides only when the selection moves to another item of the same list. Appearing, new results (typing)
        // or the same item laid out elsewhere (resizing) put it straight on the row: nothing moved there.
        var item = row.DataContext;
        var glide = animate && _highlight.IsVisible && !ReferenceEquals(item, _item) && _item is not null && _list.Items.Contains(_item);
        _target = target;
        _item = item;
        _highlight.Transitions = glide ? _transitions : null;
        _highlight.Width = target.Width;
        _highlight.Height = target.Height;
        _highlight.RenderTransform = TransformOperations.Parse(FormattableString.Invariant($"translate({target.X}px, {target.Y}px)"));
        _highlight.IsVisible = true;
    }

    private Border? SelectedRow()
    {
        var index = _selectedIndex();
        return index >= 0 && _list.ContainerFromIndex(index) is { IsEffectivelyVisible: true } container
            ? container.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains(_rowClass))
            : null;
    }
}
