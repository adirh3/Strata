using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>Event arguments for <see cref="StrataMarkdown.CommentHighlightTapped"/>.</summary>
public sealed class StrataCommentHighlightEventArgs : RoutedEventArgs
{
    public StrataCommentHighlightEventArgs(RoutedEvent routedEvent, StrataCommentHighlight highlight) : base(routedEvent)
        => Highlight = highlight;

    /// <summary>The comment whose marked words were tapped.</summary>
    public StrataCommentHighlight Highlight { get; }
}

/// <summary>
/// Comments on markdown shown on its own, as a phone shows an answer: the host hands its comments to
/// <see cref="CommentHighlights"/>, which are marked over their words as a message marks them, and a tap on a mark
/// (anywhere but a link in it) raises <see cref="CommentHighlightTapped"/>.
/// </summary>
public partial class StrataMarkdown
{
    /// <summary>The excerpts the host holds comments on, marked over the text.</summary>
    public static readonly StyledProperty<IReadOnlyList<StrataCommentHighlight>?> CommentHighlightsProperty =
        AvaloniaProperty.Register<StrataMarkdown, IReadOnlyList<StrataCommentHighlight>?>(nameof(CommentHighlights));

    /// <summary>The highlight lit brighter than the rest, such as the comment being written or changed.</summary>
    public static readonly StyledProperty<StrataCommentHighlight?> ActiveCommentHighlightProperty =
        AvaloniaProperty.Register<StrataMarkdown, StrataCommentHighlight?>(nameof(ActiveCommentHighlight));

    /// <summary>Raised when a tap lands on a marked excerpt, anywhere but on a link in it.</summary>
    public static readonly RoutedEvent<StrataCommentHighlightEventArgs> CommentHighlightTappedEvent =
        RoutedEvent.Register<StrataMarkdown, StrataCommentHighlightEventArgs>(nameof(CommentHighlightTapped), RoutingStrategies.Bubble);

    private StrataCommentMarks? _commentMarks;

    public IReadOnlyList<StrataCommentHighlight>? CommentHighlights
    {
        get => GetValue(CommentHighlightsProperty);
        set => SetValue(CommentHighlightsProperty, value);
    }

    public StrataCommentHighlight? ActiveCommentHighlight
    {
        get => GetValue(ActiveCommentHighlightProperty);
        set => SetValue(ActiveCommentHighlightProperty, value);
    }

    public event EventHandler<StrataCommentHighlightEventArgs>? CommentHighlightTapped
    {
        add => AddHandler(CommentHighlightTappedEvent, value);
        remove => RemoveHandler(CommentHighlightTappedEvent, value);
    }

    /// <summary>The marks' layer while there are comments to mark; for tests.</summary>
    internal StrataCommentHighlightLayer? CommentHighlightLayer => _commentMarks?.Layer;

    private static void InitializeCommentProperties()
    {
        CommentHighlightsProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.OnCommentHighlightsChanged());
        ActiveCommentHighlightProperty.Changed.AddClassHandler<StrataMarkdown>(
            (control, _) => control._commentMarks?.SetActive(control.ActiveCommentHighlight));
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        // A new template replaced the visual children: the comment marks go back on top of it.
        _commentMarks?.Reattach();
    }

    private void OnCommentHighlightsChanged()
    {
        if (_commentMarks is null)
        {
            if (CommentHighlights is not { Count: > 0 })
                return;

            _commentMarks = new StrataCommentMarks(this, AttachCommentLayer, DetachCommentLayer);
            _commentMarks.SetActive(ActiveCommentHighlight);
            AddHandler(TappedEvent, OnCommentTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        }

        _commentMarks.SetHighlights(CommentHighlights);
    }

    private void AttachCommentLayer(Control layer)
    {
        // Logically parented so the layer resolves theme resources and styles.
        if (!LogicalChildren.Contains(layer))
            LogicalChildren.Add(layer);
        if (!VisualChildren.Contains(layer))
            VisualChildren.Add(layer);
    }

    private void DetachCommentLayer(Control layer)
    {
        VisualChildren.Remove(layer);
        LogicalChildren.Remove(layer);
    }

    private void OnCommentTapped(object? sender, TappedEventArgs e)
    {
        if (_commentMarks?.Layer is null
            || (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<SelectableTextBlock>().FirstOrDefault() is not { } block
            || !this.IsVisualAncestorOf(block))
            return;

        var point = e.GetPosition(block);
        // A link in the marked words opens the link only.
        if (GetLinkAtPoint(block, point) is not null || _commentMarks.HitTest(block, point) is not { } mark)
            return;

        e.Handled = true;
        RaiseEvent(new StrataCommentHighlightEventArgs(CommentHighlightTappedEvent, mark.Highlight));
    }
}
