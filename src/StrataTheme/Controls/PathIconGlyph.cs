using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>
/// All there is inside a <see cref="PathIcon"/>: its background and its shape, placed exactly where Avalonia's own
/// template puts them with a border, a view box, the box's container and a path. A screen has dozens of icons, and every
/// part of one is built, styled and laid out.
/// </summary>
internal sealed class PathIconGlyph : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = PathIcon.DataProperty.AddOwner<PathIconGlyph>();

    public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<PathIconGlyph>();

    /// <summary>Inherited from the icon.</summary>
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<PathIconGlyph>();

    /// <summary>How the shape gets to its place, and what is seen of it there.</summary>
    private (Matrix Fit, Rect Seen, bool IsCut) _place;

    private Geometry? _watched;

    static PathIconGlyph()
    {
        AffectsMeasure<PathIconGlyph>(DataProperty);
        AffectsRender<PathIconGlyph>(DataProperty, BackgroundProperty, ForegroundProperty);
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty && this.IsAttachedToVisualTree())
            Watch(Data);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Watch(Data);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Watch(null);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>A shape can change in place. Most live as long as the app, so an icon off the page listens to none.</summary>
    private void Watch(Geometry? shape)
    {
        if (_watched is not null)
            _watched.Changed -= OnShapeChanged;
        _watched = shape;
        if (shape is not null)
            shape.Changed += OnShapeChanged;
    }

    private void OnShapeChanged(object? sender, EventArgs e) => InvalidateMeasure();

    protected override Size MeasureOverride(Size availableSize) =>
        Stretch.Uniform.CalculateSize(availableSize, ShapeSize());

    protected override Size ArrangeOverride(Size finalSize)
    {
        var place = Place(finalSize);
        if (place != _place)
        {
            _place = place;
            InvalidateVisual();
        }

        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        if (Background is { } background)
            context.FillRectangle(background, new Rect(Bounds.Size));

        if (Data is not { } data || GetValue(ForegroundProperty) is not { } brush || _place.Seen.Width <= 0)
            return;

        using (_place.IsCut ? context.PushClip(_place.Seen) : default)
        using (context.PushTransform(_place.Fit))
            context.DrawGeometry(brush, null, data);
    }

    /// <summary>The shape's own size, which layout rounds up to whole pixels.</summary>
    private Size ShapeSize()
    {
        var size = Data?.Bounds.Size ?? default;
        return UseLayoutRounding ? LayoutHelper.RoundLayoutSizeUp(size, LayoutHelper.GetLayoutScale(this)) : size;
    }

    private (Matrix Fit, Rect Seen, bool IsCut) Place(Size room)
    {
        var bounds = Data?.Bounds ?? default;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return default;

        var shape = ShapeSize();
        var scale = Stretch.Uniform.CalculateScaling(room, shape).X;
        var size = (shape * scale).Constrain(room);
        var origin = new Point((room.Width - size.Width) / 2, (room.Height - size.Height) / 2);
        var seen = size;
        if (UseLayoutRounding)
        {
            var layoutScale = LayoutHelper.GetLayoutScale(this);
            origin = LayoutHelper.RoundLayoutPoint(origin, layoutScale);
            seen = new Size(WholePixels(size.Width), WholePixels(size.Height));

            // A view box is cut at whole pixels, which takes away the faint last row of a shape that ends early in one.
            double WholePixels(double length) => Math.Floor(length * layoutScale + 0.5001) / layoutScale;
        }

        // The shape fills its rounded size before the two are scaled together.
        scale *= Math.Min(shape.Width / bounds.Width, shape.Height / bounds.Height);
        return (Matrix.CreateTranslation(-bounds.X, -bounds.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y),
            new Rect(origin, seen), seen.Width < size.Width || seen.Height < size.Height);
    }
}
