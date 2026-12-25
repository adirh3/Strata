using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Animation;

namespace StrataTheme.Controls;

/// <summary>
/// An excerpt of a message the host holds a comment on. The message marks it in its text, and a click on the
/// mark opens the comment to change it. <see cref="Tag"/> is the host's own handle for the comment.
/// </summary>
public sealed record StrataCommentHighlight(string Quote, string? Comment = null, object? Tag = null);

/// <summary>Event arguments for <see cref="StrataChatMessage.CommentRequested"/>.</summary>
public class StrataCommentRequestedEventArgs : RoutedEventArgs
{
    public StrataCommentRequestedEventArgs(
        RoutedEvent routedEvent,
        string text,
        string comment,
        StrataCommentHighlight? highlight = null,
        bool isRemoval = false) : base(routedEvent)
    {
        Text = text;
        Comment = comment;
        Highlight = highlight;
        IsRemoval = isRemoval;
    }

    /// <summary>The excerpt the comment is about.</summary>
    public string Text { get; }

    /// <summary>What the user wrote about the excerpt, trimmed; empty when they only point at it.</summary>
    public string Comment { get; }

    /// <summary>The highlighted comment being changed or removed; null for a new comment.</summary>
    public StrataCommentHighlight? Highlight { get; }

    /// <summary>True when the user removed <see cref="Highlight"/>.</summary>
    public bool IsRemoval { get; }
}

/// <summary>
/// Comments: with <see cref="CanComment"/>, the pill over selected text offers Comment beside Reply, which turns the
/// pill into a small editor right at the selection. Each comment raises <see cref="CommentRequested"/>; the host keeps
/// them and hands back <see cref="CommentHighlights"/>, which the message marks in its text. A click on a mark opens
/// that comment in the same editor.
/// </summary>
public partial class StrataChatMessage
{
    /// <summary>Whether text selected in the message can be commented on. Off by default.</summary>
    public static readonly StyledProperty<bool> CanCommentProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(CanComment));

    /// <summary>Label of the selection pill's Comment action and the editor's submit button.</summary>
    public static readonly StyledProperty<string> CommentLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CommentLabel), "Comment");

    /// <summary>Context-menu label for commenting on the selected text.</summary>
    public static readonly StyledProperty<string> CommentSelectionLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CommentSelectionLabel), "Comment on selection");

    /// <summary>Placeholder of the comment editor.</summary>
    public static readonly StyledProperty<string> CommentPlaceholderProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CommentPlaceholder), "Add a comment\u2026");

    /// <summary>Label of the editor's action that removes a comment being changed.</summary>
    public static readonly StyledProperty<string> CommentRemoveLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CommentRemoveLabel), "Remove");

    /// <summary>The excerpts the host holds comments on, marked in the message's text.</summary>
    public static readonly StyledProperty<IReadOnlyList<StrataCommentHighlight>?> CommentHighlightsProperty =
        AvaloniaProperty.Register<StrataChatMessage, IReadOnlyList<StrataCommentHighlight>?>(nameof(CommentHighlights));

    /// <summary>Raised when the user comments on selected text, or changes or removes a highlighted comment.</summary>
    public static readonly RoutedEvent<StrataCommentRequestedEventArgs> CommentRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, StrataCommentRequestedEventArgs>(nameof(CommentRequested), RoutingStrategies.Bubble);

    public event EventHandler<StrataCommentRequestedEventArgs>? CommentRequested
    { add => AddHandler(CommentRequestedEvent, value); remove => RemoveHandler(CommentRequestedEvent, value); }

    public bool CanComment { get => GetValue(CanCommentProperty); set => SetValue(CanCommentProperty, value); }
    public string CommentLabel { get => GetValue(CommentLabelProperty); set => SetValue(CommentLabelProperty, value); }
    public string CommentSelectionLabel { get => GetValue(CommentSelectionLabelProperty); set => SetValue(CommentSelectionLabelProperty, value); }
    public string CommentPlaceholder { get => GetValue(CommentPlaceholderProperty); set => SetValue(CommentPlaceholderProperty, value); }
    public string CommentRemoveLabel { get => GetValue(CommentRemoveLabelProperty); set => SetValue(CommentRemoveLabelProperty, value); }
    public IReadOnlyList<StrataCommentHighlight>? CommentHighlights { get => GetValue(CommentHighlightsProperty); set => SetValue(CommentHighlightsProperty, value); }

    private const double CommentEditorGap = 8;

    // The editor takes the pill's place in the same popup, so it opens where the pill was. Built on first use.
    private Border? _commentEditor;
    private TextBox? _commentBox;
    private Button? _commentSubmitButton;
    private Button? _commentCancelButton;
    private Button? _commentRemoveButton;
    private CommentDraft? _commentDraft;

    // The marks over commented text, and over the excerpt a new comment is being written on: the selection itself gives
    // way once the editor takes the keyboard. Created on first use.
    private StrataCommentMarks? _marks;

    private sealed record CommentDraft(string Quote, StrataCommentHighlight? Highlight);

    private StrataCommentMarks Marks => _marks ??= new StrataCommentMarks(this, AttachMarksLayer, DetachMarksLayer);

    private void AttachMarksLayer(Control layer)
    {
        // Logically parented so the layer resolves theme resources and styles.
        if (!LogicalChildren.Contains(layer))
            LogicalChildren.Add(layer);
        // A new template clears the visual children; the marks go back on top of it.
        if (!VisualChildren.Contains(layer))
            VisualChildren.Add(layer);
    }

    private void DetachMarksLayer(Control layer)
    {
        VisualChildren.Remove(layer);
        LogicalChildren.Remove(layer);
    }

    /// <summary>True while the comment editor is open over the message.</summary>
    internal bool IsCommentEditorOpen => _commentDraft is not null && _selectionReplyPopup?.IsOpen == true;

    /// <summary>The comment editor's text box, once built.</summary>
    internal TextBox? CommentEditorBox => _commentBox;

    // ── Editor ───────────────────────────────────────────

    private void OnSelectionCommentClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_selectionReplyText is not { } quote
            || _selectionReplySource is not { } anchor
            || _selectionReplyPopup?.PlacementRect is not { } anchorRect)
            return;

        OpenCommentEditor(anchor, anchorRect, quote, highlight: null);
    }

    /// <summary>
    /// Opens the editor below <paramref name="anchorRect"/> in <paramref name="anchor"/>: empty for a new comment on
    /// <paramref name="quote"/>, or holding <paramref name="highlight"/>'s comment to change it.
    /// </summary>
    private void OpenCommentEditor(SelectableTextBlock anchor, Rect anchorRect, string quote, StrataCommentHighlight? highlight)
    {
        if (!CanComment || IsEditing || !_isAttachedToVisualTree || !anchor.IsAttachedToVisualTree())
            return;

        var popup = EnsureSelectionReplyPopup();
        var editor = EnsureCommentEditor();

        // The pill's job is done: a commit-on-close of an earlier draft must not reach this one.
        _commentDraft = null;
        _selectionReplyText = null;
        _commentBox!.Text = highlight?.Comment ?? "";
        _commentSubmitButton!.Content = highlight is null ? CommentLabel : InteractiveLabels.Current["save"];
        _commentCancelButton!.Content = InteractiveLabels.Current["cancelInput"];
        _commentRemoveButton!.IsVisible = highlight is not null;
        _commentDraft = new CommentDraft(quote, highlight);
        // A new comment's words stay marked while it is written; a comment being changed has its mark lit.
        Marks.SetActive(highlight);
        Marks.SetDraft(highlight is null ? Marks.LocateDraft(quote, StrataTextSelection.GetSelection(this)) : null);

        popup.PlacementTarget = anchor;
        popup.PlacementRect = anchorRect;
        popup.PlacementAnchor = PopupAnchor.Bottom;
        popup.PlacementGravity = PopupGravity.Bottom;
        popup.HorizontalOffset = 0;
        popup.VerticalOffset = CommentEditorGap - SelectionPopupShadowRoom;
        var turnsFromPill = popup.IsOpen && _selectionPopupContent!.Child is { } shown && !ReferenceEquals(shown, editor);
        _selectionPopupContent!.Child = editor;
        TrackSelectionReplySource(anchor, followSelection: false);
        popup.IsOpen = true;
        // The pill turns into the editor where it stood; a popup that opens plays its own entrance.
        if (turnsFromPill)
            SlideFadeEntrance.PlayComposited(editor, offsetY: -6, duration: TimeSpan.FromMilliseconds(220),
                fromScale: 0.96, scaleOrigin: new Point(0.5, 0));

        Dispatcher.UIThread.Post(() =>
        {
            if (_commentDraft is null || _commentBox is not { } box || !box.IsAttachedToVisualTree())
                return;
            box.Focus();
            box.CaretIndex = box.Text?.Length ?? 0;
        }, DispatcherPriority.Loaded);
    }

    private Border EnsureCommentEditor()
    {
        if (_commentEditor is not null)
            return _commentEditor;

        var box = new TextBox
        {
            Name = "PART_CommentBox",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            [!TextBox.PlaceholderTextProperty] = this[!CommentPlaceholderProperty],
            [!AutomationProperties.NameProperty] = this[!CommentPlaceholderProperty],
        };
        box.Classes.Add("strata-comment-input");
        box.AddHandler(KeyDownEvent, OnCommentBoxKeyDown, RoutingStrategies.Tunnel);

        var remove = new Button { Name = "PART_CommentRemoveButton", [!ContentControl.ContentProperty] = this[!CommentRemoveLabelProperty] };
        remove.Classes.Add("subtle");
        remove.Classes.Add("strata-comment-action");
        remove.Classes.Add("strata-comment-remove");
        remove.Click += (_, args) =>
        {
            args.Handled = true;
            SubmitComment(removal: true);
        };

        var cancel = new Button { Name = "PART_CommentCancelButton" };
        cancel.Classes.Add("subtle");
        cancel.Classes.Add("strata-comment-action");
        cancel.Click += (_, args) =>
        {
            args.Handled = true;
            CancelComment();
        };

        var submit = new Button { Name = "PART_CommentSubmitButton" };
        submit.Classes.Add("accent");
        submit.Classes.Add("strata-comment-action");
        submit.Click += (_, args) =>
        {
            args.Handled = true;
            SubmitComment();
        };

        Grid.SetColumn(cancel, 2);
        Grid.SetColumn(submit, 3);
        var actions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 6,
            Children = { remove, cancel, submit }
        };

        var frost = new Border
        {
            IsHitTestVisible = false,
            ClipToBounds = true,
            Child = new StrataBackdropBlur { BlurRadius = 22, Saturation = 1.4, CornerRadius = new CornerRadius(13) }
        };
        frost.Classes.Add("strata-comment-editor-frost");
        var tint = new Border { IsHitTestVisible = false };
        tint.Classes.Add("strata-comment-editor-tint");

        var editor = new Border
        {
            Name = "PART_CommentEditor",
            Child = new Panel
            {
                Children =
                {
                    frost,
                    tint,
                    new StackPanel { Spacing = 8, Margin = new Thickness(10), Children = { box, actions } }
                }
            }
        };
        editor.Classes.Add("strata-comment-editor");
        TextOptions.SetTextRenderingMode(editor, TextRenderingMode.Antialias);

        _commentBox = box;
        _commentSubmitButton = submit;
        _commentCancelButton = cancel;
        _commentRemoveButton = remove;
        _commentEditor = editor;
        return editor;
    }

    private void OnCommentBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelComment();
        }
        else if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            SubmitComment();
        }
    }

    /// <summary>Raises the comment the editor holds and closes it. A new comment's excerpt is deselected, so its mark shows.</summary>
    private void SubmitComment(bool removal = false)
    {
        if (_commentDraft is not { } draft)
            return;

        var comment = (_commentBox?.Text ?? "").Trim();
        _commentDraft = null;
        CloseSelectionPopup();
        if (draft.Highlight is null)
            StrataTextSelection.ClearSelection(this);
        RaiseEvent(new StrataCommentRequestedEventArgs(CommentRequestedEvent, draft.Quote, comment, draft.Highlight, removal));
        // After the host has marked the comment, so its words never go unmarked in between.
        ClearDraftMark();
    }

    private void CancelComment()
    {
        _commentDraft = null;
        CloseSelectionPopup();
        ClearDraftMark();
    }

    /// <summary>
    /// The editor closed without Comment or Cancel: a click elsewhere, the text scrolled away, or another selection.
    /// What the user wrote is kept rather than lost, unless they wrote nothing new.
    /// </summary>
    private void CommitCommentDraftOnDismiss()
    {
        if (_commentDraft is not { } draft)
            return;

        _commentDraft = null;
        var comment = (_commentBox?.Text ?? "").Trim();
        var changed = draft.Highlight is null
            ? comment.Length > 0
            : comment.Length > 0 && !string.Equals(comment, draft.Highlight.Comment?.Trim(), StringComparison.Ordinal);
        if (changed)
            RaiseEvent(new StrataCommentRequestedEventArgs(CommentRequestedEvent, draft.Quote, comment, draft.Highlight));
        ClearDraftMark();
    }

    private void CloseSelectionPopup()
    {
        _selectionReplyText = null;
        StopTrackingSelectionReplySource();
        if (_selectionReplyPopup is { IsOpen: true } popup)
            popup.Close();
    }

    /// <summary>
    /// Keeps the open editor beside its text while the transcript scrolls. A popup follows its target only when the
    /// target's size changes, so it is placed again; once the text has scrolled out of view the editor closes.
    /// </summary>
    private void FollowCommentAnchor()
    {
        if (_selectionReplyPopup is not { IsOpen: true } popup
            || _selectionReplySource is not { } anchor
            || popup.PlacementRect is not { } anchorRect)
            return;

        foreach (var scrollViewer in _selectionReplyScrollOwners)
        {
            if (anchor.TransformToVisual(scrollViewer) is not { } transform
                || !new Rect(scrollViewer.Bounds.Size).Intersects(anchorRect.TransformToAABB(transform)))
            {
                HideSelectionReply();
                return;
            }
        }

        popup.HorizontalOffset = popup.HorizontalOffset == 0 ? 0.01 : 0;
    }

    private void RequestCommentFromContextMenu()
    {
        var quote = _contextMenuSelectionText;
        if (string.IsNullOrEmpty(quote))
            quote = ChatContentExtractor.ExtractSelectedText(Content);
        var block = _contextMenuSelectionSource;
        if (string.IsNullOrWhiteSpace(quote) || block is null)
            return;

        var end = Math.Max(_contextMenuSelectionStart, _contextMenuSelectionEnd);
        // Opened once the menu has closed and handed focus back, so the editor keeps it.
        Dispatcher.UIThread.Post(() =>
        {
            if (!block.IsAttachedToVisualTree())
                return;
            var length = StrataTextSelection.GetSelectableText(block).Length;
            var caret = block.TextLayout.HitTestTextPosition(Math.Clamp(end, 0, length));
            var anchorRect = new Rect(caret.X + block.Padding.Left, caret.Y + block.Padding.Top, 1, Math.Max(1, caret.Height));
            OpenCommentEditor(block, anchorRect, quote, highlight: null);
        }, DispatcherPriority.Background);
    }

    private void OnCanCommentChanged()
    {
        InvalidateContextMenu();
        if (!CanComment && _commentDraft is not null)
            CancelComment();
    }

    // ── Highlights ───────────────────────────────────────

    private void OnCommentHighlightsChanged()
    {
        if (_marks is null && CommentHighlights is not { Count: > 0 })
            return;

        Marks.SetHighlights(CommentHighlights);
    }

    /// <summary>Drops the draft's mark, and the light on a comment being changed, once the editor is done with them.</summary>
    private void ClearDraftMark()
    {
        if (_marks is not { } marks)
            return;

        marks.SetDraft(null);
        marks.SetActive(null);
    }

    /// <summary>Opens the comment marked at <paramref name="point"/> in <paramref name="block"/>, if any.</summary>
    private bool TryOpenHighlightedComment(SelectableTextBlock block, Point point)
    {
        if (!CanComment || IsEditing || _marks?.Layer is null)
            return false;
        // A link in the marked words opens the link only.
        if (block.FindAncestorOfType<StrataMarkdown>()?.GetLinkAtPoint(block, point) is not null)
            return false;
        if (_marks.HitTest(block, point) is not { } mark)
            return false;

        var anchor = new Rect(Math.Clamp(point.X, mark.BlockRect.Left, mark.BlockRect.Right), mark.BlockRect.Top, 1, mark.BlockRect.Height);
        OpenCommentEditor(block, anchor, mark.Highlight.Quote, mark.Highlight);
        return true;
    }
}
/// <summary>
/// Marks the excerpts a message holds comments on: a soft wash in the highlight colour with a line under each line of
/// text. Drawn above the text, so it shows over code and tables too, and never takes the pointer.
/// </summary>
internal sealed class StrataCommentHighlightLayer : Control
{
    public static readonly StyledProperty<IBrush?> HighlightBrushProperty =
        AvaloniaProperty.Register<StrataCommentHighlightLayer, IBrush?>(nameof(HighlightBrush));

    static StrataCommentHighlightLayer()
    {
        AffectsRender<StrataCommentHighlightLayer>(HighlightBrushProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<StrataCommentHighlightLayer>(false);
    }

    public IBrush? HighlightBrush { get => GetValue(HighlightBrushProperty); set => SetValue(HighlightBrushProperty, value); }

    internal readonly record struct Mark(
        StrataCommentHighlight Highlight, SelectableTextBlock Block, Rect BlockRect, Rect LayerRect, bool IsDraft = false, bool IsActive = false);

    internal IReadOnlyList<Mark> Marks { get; private set; } = [];

    internal void SetMarks(List<Mark> marks)
    {
        if (marks.Count == Marks.Count
            && marks.Select(static mark => (mark.LayerRect, mark.IsActive)).SequenceEqual(Marks.Select(static mark => (mark.LayerRect, mark.IsActive))))
        {
            Marks = marks;
            return;
        }

        Marks = marks;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Marks.Count == 0 || HighlightBrush is not { } brush)
            return;

        // The comment being written or changed is lit a little brighter than the rest.
        var dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        var color = (brush as ISolidColorBrush)?.Color;
        foreach (var mark in Marks)
        {
            var (wash, line) = color is { } accent
                ? ((IBrush)new Avalonia.Media.Immutable.ImmutableSolidColorBrush(accent, (dark, mark.IsActive) switch
                    {
                        (true, true) => 0.4,
                        (true, false) => 0.26,
                        (false, true) => 0.28,
                        _ => 0.16,
                    }),
                    (IBrush)new Avalonia.Media.Immutable.ImmutableSolidColorBrush(accent, dark || mark.IsActive ? 0.9 : 0.75))
                : (brush, brush);
            var rect = mark.LayerRect;
            context.DrawRectangle(wash, null, new RoundedRect(rect, 3));
            context.DrawRectangle(line, null, new Rect(rect.Left, rect.Bottom - 1.5, rect.Width, 1.5));
        }
    }
}

/// <summary>Finds an excerpt captured from a selection in the rendered text it came from.</summary>
internal static class StrataExcerptLocator
{
    internal readonly record struct Span(SelectableTextBlock Block, int Start, int End);

    /// <summary>
    /// Where <paramref name="excerpt"/> sits in <paramref name="content"/> (text blocks and display formulas in reading
    /// order), one span for each block it reaches. Positions are in each block's selectable text; a display formula has
    /// none, so it gets no span. Words in the text win over the same ones inside a formula, where a selection can't
    /// start or end. Empty when the excerpt is not there.
    /// </summary>
    public static List<Span> Locate(IReadOnlyList<Control> content, string? excerpt)
    {
        var needle = Normalize(excerpt).Text.TrimEnd('\u2026').Trim();
        if (needle.Length == 0)
            return [];

        // One text, as a selection across the content reads: the parts with words in them, a blank line apart.
        // The excerpt can't be split at its blank lines instead: a block of paragraphs or code has some of its own.
        var text = new System.Text.StringBuilder();
        var positions = new List<int>();
        var parts = new List<(SelectableTextBlock? Block, int Start, int End)>(content.Count);
        foreach (var piece in content)
        {
            var block = piece as SelectableTextBlock;
            var words = block is null
                ? Normalize((piece as StrataMath)?.SourceMarkdown)
                : Normalize(StrataTextSelection.GetSelectableText(block), block.Inlines);
            if (words.Text.Length == 0)
                continue;
            if (text.Length > 0)
            {
                text.Append("\n\n");
                positions.AddRange([-1, -1]);
            }
            parts.Add((block, text.Length, text.Length + words.Text.Length));
            text.Append(words.Text);
            positions.AddRange(block is null ? Enumerable.Repeat(0, words.Text.Length) : words.Positions);
        }

        var haystack = text.ToString();
        var start = haystack.IndexOf(needle, StringComparison.Ordinal);
        for (var match = start; match >= 0; match = haystack.IndexOf(needle, match + 1, StringComparison.Ordinal))
        {
            if (IsInsideFormula(match) || IsInsideFormula(match + needle.Length))
                continue;
            start = match;
            break;
        }
        if (start < 0)
            return [];

        var spans = new List<Span>();
        foreach (var part in parts)
        {
            var first = Math.Max(start, part.Start);
            var last = Math.Min(start + needle.Length, part.End) - 1;
            if (part.Block is not null && first <= last)
                spans.Add(new Span(part.Block, positions[first], positions[last] + 1));
        }

        return spans;

        // The characters of a formula share its one position.
        bool IsInsideFormula(int boundary)
            => boundary > 0 && boundary < positions.Count && positions[boundary - 1] == positions[boundary];
    }

    /// <summary>
    /// Text without the characters that exist only in rendering, with each kept character's position in the original.
    /// A formula among <paramref name="inlines"/> is one such character, and reads as its LaTeX.
    /// </summary>
    private static (string Text, List<int> Positions) Normalize(string? raw, InlineCollection? inlines = null)
    {
        raw ??= "";
        var builder = new System.Text.StringBuilder(raw.Length);
        var positions = new List<int>(raw.Length);
        for (var index = 0; index < raw.Length; index++)
        {
            if (raw[index] == '\uFFFC' && inlines is not null)
            {
                var latex = StrataMarkdown.GetSelectedInlineText(inlines, index, index + 1);
                builder.Append(latex);
                positions.AddRange(Enumerable.Repeat(index, latex.Length));
                continue;
            }
            if (raw[index] is '\u2005' or '\u2060' or '\uFFFC' or '\r' or '\u2066' or '\u2067' or '\u2068' or '\u2069')
                continue;
            builder.Append(raw[index]);
            positions.Add(index);
        }

        return (builder.ToString(), positions);
    }
}
