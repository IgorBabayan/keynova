using Avalonia;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace Keynova.Presentation.Controls;

/// <summary>
/// Draws an icon geometry scaled to fit its box, like a <see cref="Path"/> with <c>Stretch="Uniform"</c>,
/// but centred: a uniform stretch anchors the drawing at the top-left, so icons narrower than they are tall
/// (calculator, file, clipboard…) sat off-centre in their tiles. The stroke keeps its thickness.
/// </summary>
public sealed class IconPath : Shape
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<IconPath, Geometry?>(nameof(Data));

    private Size _arranged;

    static IconPath() => AffectsGeometry<IconPath>(DataProperty);

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>The scale and offset that fit <paramref name="bounds"/> into <paramref name="box"/>, centred.</summary>
    public static Matrix Fit(Rect bounds, Size box)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || box.Width <= 0 || box.Height <= 0)
        {
            return Matrix.Identity;
        }

        var scale = Math.Min(box.Width / bounds.Width, box.Height / bounds.Height);
        var dx = ((box.Width - (bounds.Width * scale)) / 2) - (bounds.X * scale);
        var dy = ((box.Height - (bounds.Height * scale)) / 2) - (bounds.Y * scale);
        return new Matrix(scale, 0, 0, scale, dx, dy);
    }

    protected override Geometry? CreateDefiningGeometry()
    {
        if (Data is not { } data)
        {
            return null;
        }

        var box = _arranged.Width > 0 ? _arranged : new Size(double.IsNaN(Width) ? 0 : Width, double.IsNaN(Height) ? 0 : Height);
        var fitted = data.Clone();
        fitted.Transform = new MatrixTransform(Fit(data.Bounds, box));
        return fitted;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsNaN(Width) ? 16 : Width, double.IsNaN(Height) ? 16 : Height);

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (finalSize != _arranged)
        {
            _arranged = finalSize;
            InvalidateGeometry();
        }

        return finalSize;
    }
}
