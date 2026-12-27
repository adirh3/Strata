using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>
/// Long content that opens in place. Content much taller than <see cref="CollapsedHeight"/> shows its
/// beginning, fading out, over a Read more button; anything shorter shows whole, without one.
/// </summary>
/// <remarks>
/// <para><b>XAML usage:</b></para>
/// <code>
/// &lt;controls:StrataReadMore CollapsedHeight="220"&gt;
///     &lt;controls:StrataMarkdown Markdown="{Binding Text}" /&gt;
/// &lt;/controls:StrataReadMore&gt;
/// </code>
/// <para>The content is laid out whole and clipped, so its width never changes as it opens. The button is
/// built only for content that folds, in the same layout pass, so a transcript measures a row once and a short
/// message costs nothing extra.</para>
/// <para><b>Parts:</b> PART_Toggle (Button).</para>
/// <para><b>Pseudo-classes:</b> :expanded.</para>
/// <para><b>Classes:</b> <c>motion-disabled</c> opens and folds at once.</para>
/// </remarks>
public class StrataReadMore : Decorator
{
    private const double OpenDurationMs = 220;
    private const double CloseDurationMs = 170;
    private const double FadeHeight = 56;
    private const double ToggleSpacing = 4;

    // Hiding less than this would trade a line or two for a button.
    private const double MinimumHiddenHeight = 64;
    private static readonly Easing MotionEasing = new CubicEaseOut();

    private LinearGradientBrush? _fade;
    private Button? _toggle;
    private TextBlock? _toggleLabel;
    private double _naturalHeight;
    private double _reveal;
    private bool _isFoldable;
    private bool _isReaderToggle;
    private bool _isMoving;
    private int _motionVersion;
    private long _motionStart;
    private double _motionFrom;
    private double _motionTo;
    private double _motionDurationMs;

    public static readonly StyledProperty<double> CollapsedHeightProperty =
        AvaloniaProperty.Register<StrataReadMore, double>(nameof(CollapsedHeight), 240);

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<StrataReadMore, bool>(
            nameof(IsExpanded), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly DirectProperty<StrataReadMore, bool> IsFoldableProperty =
        AvaloniaProperty.RegisterDirect<StrataReadMore, bool>(nameof(IsFoldable), control => control.IsFoldable);

    static StrataReadMore()
    {
        AffectsMeasure<StrataReadMore>(CollapsedHeightProperty);
        IsExpandedProperty.Changed.AddClassHandler<StrataReadMore>((control, _) => control.OnIsExpandedChanged());
        GotFocusEvent.AddClassHandler<StrataReadMore>((control, e) => control.OnContentGotFocus(e));
    }

    /// <summary>How much of long content shows while it is folded.</summary>
    public double CollapsedHeight { get => GetValue(CollapsedHeightProperty); set => SetValue(CollapsedHeightProperty, value); }

    /// <summary>Whether long content shows whole. Setting it applies at once; only the reader's own click animates.</summary>
    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }

    /// <summary>Whether the content is long enough to fold, and so has its button.</summary>
    public bool IsFoldable
    {
        get => _isFoldable;
        private set => SetAndRaise(IsFoldableProperty, ref _isFoldable, value);
    }

    private double VisibleHeight => CollapsedHeight + (_naturalHeight - CollapsedHeight) * _reveal;

    protected override Size MeasureOverride(Size availableSize)
    {
        var unbounded = availableSize.WithHeight(double.PositiveInfinity);
        var natural = base.MeasureOverride(unbounded);
        _naturalHeight = natural.Height;
        IsFoldable = natural.Height > CollapsedHeight + MinimumHiddenHeight;
        if (!IsFoldable)
        {
            RemoveToggle();
            return natural;
        }

        var toggle = EnsureToggle();
        toggle.Measure(unbounded);
        return new Size(
            Math.Max(natural.Width, toggle.DesiredSize.Width),
            VisibleHeight + ToggleSpacing + toggle.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_toggle is not { } toggle)
        {
            ShowBody(double.PositiveInfinity, finalSize.Width);
            return base.ArrangeOverride(finalSize);
        }

        base.ArrangeOverride(finalSize.WithHeight(Math.Max(finalSize.Height, _naturalHeight)));
        ShowBody(VisibleHeight, finalSize.Width);
        toggle.Arrange(new Rect(
            new Point(0, VisibleHeight + ToggleSpacing),
            new Size(Math.Min(finalSize.Width, toggle.DesiredSize.Width), toggle.DesiredSize.Height)));
        return finalSize;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // Content leaving the screen mid-motion settles at once, so it never returns half open.
        if (_isMoving)
            Settle();
        base.OnDetachedFromVisualTree(e);
    }

    private void ShowBody(double height, double width)
    {
        if (Child is not { } body)
            return;

        if (height >= _naturalHeight)
        {
            body.ClearValue(ClipProperty);
            body.ClearValue(OpacityMaskProperty);
            return;
        }

        // The clip also keeps the pointer off the hidden text.
        body.Clip = new RectangleGeometry(new Rect(0, 0, width, height));
        _fade ??= new LinearGradientBrush { GradientStops = { new(Colors.Black, 0), new(Colors.Transparent, 1) } };
        _fade.StartPoint = new RelativePoint(0, Math.Max(0, height - FadeHeight), RelativeUnit.Absolute);
        _fade.EndPoint = new RelativePoint(0, height, RelativeUnit.Absolute);
        _fade.GradientStops[1].Color = Color.FromArgb((byte)(255 * _reveal), 0, 0, 0);
        body.OpacityMask = _fade;
    }

    private Button EnsureToggle()
    {
        if (_toggle is { } existing)
            return existing;

        _toggleLabel = new TextBlock();
        _toggle = new Button { Name = "PART_Toggle", Content = _toggleLabel };
        _toggle.Click += OnToggleClick;
        LabelToggle();
        LogicalChildren.Add(_toggle);
        VisualChildren.Add(_toggle);
        return _toggle;
    }

    private void RemoveToggle()
    {
        if (_toggle is not { } toggle)
            return;

        toggle.Click -= OnToggleClick;
        VisualChildren.Remove(toggle);
        LogicalChildren.Remove(toggle);
        _toggle = null;
        _toggleLabel = null;
    }

    private void LabelToggle()
    {
        if (_toggle is null || _toggleLabel is null)
            return;
        var label = InteractiveLabels.Current[IsExpanded ? "cardShowLess" : "cardReadMore"];
        _toggleLabel.Text = label;
        AutomationProperties.SetName(_toggle, label);
    }

    /// <summary>
    /// Opening moves what lies below the message, never the message itself. Folding one whose beginning has
    /// scrolled away brings that beginning back to where the chat is read, rather than leaving the reader
    /// somewhere below it.
    /// </summary>
    private void OnToggleClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var shell = this.FindAncestorOfType<StrataChatShell>();
        shell?.PreserveViewport();
        if (IsExpanded && shell is not null && this.FindAncestorOfType<ScrollViewer>() is { } scroller)
        {
            var start = this.FindAncestorOfType<StrataChatMessage>() ?? (Visual)this;
            if (start.TranslatePoint(default, scroller) is { } top && top.Y < shell.ReadingLineInset)
            {
                SetCurrentValue(IsExpandedProperty, false);
                shell.ScrollToVerticalOffset(scroller.Offset.Y + top.Y - shell.ReadingLineInset);
                return;
            }
        }

        _isReaderToggle = true;
        try
        {
            SetCurrentValue(IsExpandedProperty, !IsExpanded);
        }
        finally
        {
            _isReaderToggle = false;
        }
    }

    /// <summary>
    /// Opens folded content when <paramref name="area"/> of something in it is hidden or fading out, such as a
    /// search hit. Returns whether it opened, which moves what lies below once it is laid out.
    /// </summary>
    public bool Reveal(Visual target, Rect area)
    {
        if (!IsFoldable || IsExpanded || Child is not { } body || body != target && !body.IsVisualAncestorOf(target)
            || target.TranslatePoint(area.BottomLeft, this) is not { } bottom || bottom.Y <= CollapsedHeight - FadeHeight / 2)
        {
            return false;
        }

        SetCurrentValue(IsExpandedProperty, true);
        return true;
    }

    // Tabbing to a link or a button in the hidden part opens it, so keyboard focus is never out of sight.
    private void OnContentGotFocus(FocusChangedEventArgs e)
    {
        if (e.NavigationMethod == NavigationMethod.Tab && e.Source is Visual target)
            Reveal(target, new Rect(target.Bounds.Size));
    }

    private void OnIsExpandedChanged()
    {
        PseudoClasses.Set(":expanded", IsExpanded);
        LabelToggle();
        _motionVersion++;
        _isMoving = false;
        var target = IsExpanded ? 1d : 0d;
        if (!_isReaderToggle
            || Math.Abs(_reveal - target) < 0.001
            || Classes.Contains("motion-disabled")
            || !IsEffectivelyVisible
            || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            Settle();
            return;
        }

        _motionFrom = _reveal;
        _motionTo = target;
        _motionDurationMs = (IsExpanded ? OpenDurationMs : CloseDurationMs) * Math.Max(0.4, Math.Abs(target - _motionFrom));
        _motionStart = Stopwatch.GetTimestamp();
        _isMoving = true;
        var version = _motionVersion;
        topLevel.RequestAnimationFrame(_ => OnMotionFrame(topLevel, version));
    }

    // Each step lands in the frame being composed, and the last one settles in that same frame.
    private void OnMotionFrame(TopLevel topLevel, int version)
    {
        if (version != _motionVersion)
            return;

        var t = Math.Clamp(Stopwatch.GetElapsedTime(_motionStart).TotalMilliseconds / _motionDurationMs, 0, 1);
        if (t >= 1)
        {
            Settle();
            return;
        }

        SetReveal(_motionFrom + (_motionTo - _motionFrom) * MotionEasing.Ease(t));
        topLevel.RequestAnimationFrame(_ => OnMotionFrame(topLevel, version));
    }

    private void Settle()
    {
        _motionVersion++;
        _isMoving = false;
        SetReveal(IsExpanded ? 1 : 0);
    }

    private void SetReveal(double reveal)
    {
        _reveal = Math.Clamp(reveal, 0, 1);
        InvalidateMeasure();
        InvalidateArrange();
    }
}
