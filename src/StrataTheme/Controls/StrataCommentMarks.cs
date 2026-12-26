using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>
/// The marks over a control's commented excerpts: finds each highlight's words among the control's text blocks,
/// measures where they are drawn after every layout pass, and draws them on a <see cref="StrataCommentHighlightLayer"/>
/// the control holds as its topmost visual child, so the marks scroll and clip with its text. The layer exists only
/// while there is something to mark.
/// </summary>
internal sealed class StrataCommentMarks
{
    // Text is a plain block's; inlines are a markdown block's, rebuilt whenever its text changes.
    internal readonly record struct Span(
        StrataCommentHighlight Highlight, SelectableTextBlock Block, int Start, int End, string? Text, InlineCollection? Inlines);

    private readonly Control _host;
    private readonly Action<Control> _attach;
    private readonly Action<Control> _detach;
    private StrataCommentHighlightLayer? _layer;
    private IReadOnlyList<StrataCommentHighlight>? _highlights;
    private List<Span>? _spans;
    private List<Span>? _draft;
    private StrataCommentHighlight? _active;

    /// <param name="host">The control whose text is marked.</param>
    /// <param name="attach">Makes the layer the host's topmost visual (and logical) child; called again after a new template.</param>
    /// <param name="detach">Takes the layer away from the host.</param>
    public StrataCommentMarks(Control host, Action<Control> attach, Action<Control> detach)
    {
        _host = host;
        _attach = attach;
        _detach = detach;
    }

    /// <summary>The layer while there are marks.</summary>
    public StrataCommentHighlightLayer? Layer => _layer;

    /// <summary>True while an excerpt is marked as being commented on, or a comment as being changed.</summary>
    public bool HasDraftOrActive => _draft is not null || _active is not null;

    /// <summary>The host's comments; their excerpts are found again.</summary>
    public void SetHighlights(IReadOnlyList<StrataCommentHighlight>? highlights)
    {
        _highlights = highlights;
        _spans = null;
        Update();
    }

    /// <summary>The excerpt a new comment is being written on, marked brighter until the comment is done.</summary>
    public void SetDraft(List<Span>? draft)
    {
        _draft = draft is { Count: > 0 } ? draft : null;
        Update();
    }

    /// <summary>The comment being changed, whose mark is lit brighter than the rest.</summary>
    public void SetActive(StrataCommentHighlight? active)
    {
        if (Equals(_active, active))
            return;

        _active = active;
        Refresh();
    }

    /// <summary>Puts the layer back on top after the host's template replaced its visual children.</summary>
    public void Reattach()
    {
        if (_layer is not null)
            _attach(_layer);
    }

    /// <summary>
    /// Where a new comment's excerpt shows: the selection inside the host it was taken from, else where its words are
    /// found.
    /// </summary>
    public List<Span> LocateDraft(string quote, IReadOnlyList<StrataTextSelection.TextRange> selection)
    {
        var draft = new StrataCommentHighlight(quote);
        var spans = new List<Span>();
        foreach (var range in selection)
        {
            var (start, end) = (Math.Min(range.Start, range.End), Math.Max(range.Start, range.End));
            if (end > start && _host.IsVisualAncestorOf(range.Block))
                spans.Add(new Span(draft, range.Block, start, end, range.Block.Text, range.Block.Inlines));
        }

        return spans.Count > 0 ? spans : Locate([draft]);
    }

    /// <summary>The comment marked at <paramref name="point"/> in <paramref name="block"/>, if any (never the draft).</summary>
    public StrataCommentHighlightLayer.Mark? HitTest(SelectableTextBlock block, Point point)
    {
        if (_layer is null)
            return null;

        foreach (var mark in _layer.Marks)
        {
            if (!mark.IsDraft && ReferenceEquals(mark.Block, block) && mark.BlockRect.Inflate(1).Contains(point))
                return mark;
        }

        return null;
    }

    /// <summary>Shows the layer while there is anything to mark, the host's comments or the one being written.</summary>
    private void Update()
    {
        if (_highlights is { Count: > 0 } || _draft is { Count: > 0 })
        {
            if (_layer is null)
            {
                _layer = new StrataCommentHighlightLayer();
                _host.LayoutUpdated += OnLayoutUpdated;
            }

            _attach(_layer);
            Refresh();
        }
        else if (_layer is { } layer)
        {
            _host.LayoutUpdated -= OnLayoutUpdated;
            _detach(layer);
            _layer = null;
            _spans = null;
        }
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => Refresh();

    /// <summary>Measures where each excerpt is drawn now, finding the excerpts again when the text changed.</summary>
    public void Refresh()
    {
        if (_layer is not { } layer || !_host.IsAttachedToVisualTree())
            return;

        if (_highlights is not { Count: > 0 } highlights)
            _spans = null;
        else if (_spans is null || _spans.Any(span => !IsCurrent(span)))
            _spans = Locate(highlights);
        // The text a draft was marked in has been rebuilt: the selection it came from is gone with it.
        if (_draft is not null && _draft.Any(span => !IsCurrent(span)))
            _draft = null;

        var marks = new List<StrataCommentHighlightLayer.Mark>();
        AddMarks(_spans, isDraft: false);
        AddMarks(_draft, isDraft: true);
        layer.SetMarks(marks);

        void AddMarks(List<Span>? spans, bool isDraft)
        {
            foreach (var span in spans ?? [])
            {
                if (!span.Block.IsEffectivelyVisible || span.Block.TransformToVisual(layer) is not { } transform)
                    continue;

                var isActive = isDraft || (_active is not null && span.Highlight.Equals(_active));
                var clip = ClipOf(span.Block, layer);
                var origin = new Vector(span.Block.Padding.Left, span.Block.Padding.Top);
                foreach (var rect in span.Block.TextLayout.HitTestTextRange(span.Start, span.End - span.Start))
                {
                    if (rect.Width <= 0 || rect.Height <= 0)
                        continue;
                    var blockRect = rect.Translate(origin);
                    var layerRect = blockRect.TransformToAABB(transform);
                    if (clip is { } bounds)
                        layerRect = layerRect.Intersect(bounds);
                    if (layerRect.Width > 0 && layerRect.Height > 0)
                        marks.Add(new StrataCommentHighlightLayer.Mark(span.Highlight, span.Block, blockRect, layerRect, isDraft, isActive));
                }
            }
        }
    }

    private bool IsCurrent(Span span)
        => span.Block.IsAttachedToVisualTree()
           && ReferenceEquals(span.Block.Text, span.Text)
           && ReferenceEquals(span.Block.Inlines, span.Inlines)
           && _host.IsVisualAncestorOf(span.Block);

    private List<Span> Locate(IReadOnlyList<StrataCommentHighlight> highlights)
    {
        var content = StrataTextSelection.TextAndFormulasIn(_host);
        var spans = new List<Span>();
        foreach (var highlight in highlights)
        {
            foreach (var found in StrataExcerptLocator.Locate(content, highlight.Quote))
                spans.Add(new Span(highlight, found.Block, found.Start, found.End, found.Block.Text, found.Block.Inlines));
        }

        return spans;
    }

    /// <summary>The part of the layer where <paramref name="block"/> shows, inside any scroller or clip between them.</summary>
    private Rect? ClipOf(SelectableTextBlock block, Visual layer)
    {
        Rect? clip = null;
        foreach (var ancestor in block.GetVisualAncestors())
        {
            if (ReferenceEquals(ancestor, _host))
                break;
            if (!ancestor.ClipToBounds || ancestor.TransformToVisual(layer) is not { } transform)
                continue;
            var bounds = new Rect(ancestor.Bounds.Size).TransformToAABB(transform);
            clip = clip is { } current ? current.Intersect(bounds) : bounds;
        }

        return clip;
    }
}
