using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>An action the touch selection bar offers between Copy and Select all, such as Reply.</summary>
public sealed class StrataTextSelectionAction
{
    /// <param name="label">What the bar's button says.</param>
    /// <param name="icon">The button's line icon (a <see cref="StrataIcons"/> geometry), or null for a label alone.</param>
    /// <param name="command">
    /// Run with a <see cref="StrataTextSelectionRequest"/>. The bar offers the action only while the command can run
    /// for the selection, and the selection ends before it runs.
    /// </param>
    public StrataTextSelectionAction(string label, Geometry? icon, ICommand command)
    {
        Label = label;
        Icon = icon;
        Command = command;
    }

    public string Label { get; }
    public Geometry? Icon { get; }
    public ICommand Command { get; }
}

/// <summary>What a touch selection action acts on.</summary>
public sealed class StrataTextSelectionRequest
{
    internal StrataTextSelectionRequest(string text, Control root)
    {
        Text = text;
        Root = root;
    }

    /// <summary>The selected words as a selection reads them: parts from different blocks are joined by a blank line.</summary>
    public string Text { get; }

    /// <summary>The message or document the selection was made in.</summary>
    public Control Root { get; }

    /// <summary>The root's data, which tells a host which message the words came from.</summary>
    public object? DataContext => Root.DataContext;
}

/// <remarks>
/// <para><b>Touch selection.</b> With <see cref="IsLongPressSelectionEnabledProperty"/>, text is selected as on a phone:
/// a long press selects the word under the finger in place (a double tap does too), and keeping the finger down grows
/// the selection word by word. Handles at either end move each end, a bar of actions floats over the selection (Copy,
/// the host's <see cref="TouchActionsProperty"/>, Select all), and a tap anywhere else, Back or Escape lets it go.
/// Scrolling keeps the selection; the bar steps aside until the page settles. A selection stays within one message or
/// document (a <see cref="TouchDocumentTextProperty"/> document shown in parts, else the outermost
/// <see cref="StrataMarkdown"/> holding the text, else its nearest selection scope). Copy gives rendered Markdown as
/// readable plain text, and text shown as it is written exactly as it is.</para>
/// </remarks>
public sealed partial class StrataTextSelection
{
    // A long press waits at least this long, so a finger resting before a scroll does not select.
    private static readonly TimeSpan MinimumHoldDelay = TimeSpan.FromMilliseconds(400);

    // How far a finger may wander before a press stops being a long press or a tap.
    private const double HoldSlop = 8;

    /// <summary>
    /// Lets a long press (or a double tap) on the text below select words in place, with handles and a bar of actions.
    /// Inherited; off by default. Turning it on also keeps a finger from drag-selecting, so swipes scroll.
    /// </summary>
    public static readonly AttachedProperty<bool> IsLongPressSelectionEnabledProperty =
        AvaloniaProperty.RegisterAttached<StrataTextSelection, StyledElement, bool>(
            "IsLongPressSelectionEnabled", false, inherits: true);

    /// <summary>The host's actions on a touch selection, offered after Copy. Inherited.</summary>
    public static readonly AttachedProperty<IReadOnlyList<StrataTextSelectionAction>?> TouchActionsProperty =
        AvaloniaProperty.RegisterAttached<StrataTextSelection, StyledElement, IReadOnlyList<StrataTextSelectionAction>?>(
            "TouchActions", inherits: true);

    /// <summary>
    /// On the element holding a document shown in parts (a long file in sections, each built as it nears the screen):
    /// the document's whole text. A touch selection then runs across the parts as through one text, in the order of
    /// their items when the element is an <see cref="ItemsControl"/>, and Select all copies the whole document, also
    /// the parts not built yet: as it is, or as readable plain text when the parts are <see cref="StrataMarkdown"/>.
    /// </summary>
    public static readonly AttachedProperty<string?> TouchDocumentTextProperty =
        AvaloniaProperty.RegisterAttached<StrataTextSelection, Control, string?>("TouchDocumentText");

    /// <summary>
    /// Raised on the selection's root when a long press or double tap selects words, so a host can answer the press
    /// with the platform's haptic tick. Not raised by <see cref="SelectAllForTouch"/>.
    /// </summary>
    public static readonly RoutedEvent<RoutedEventArgs> TouchSelectionStartedEvent =
        RoutedEvent.Register<StrataTextSelection, RoutedEventArgs>("TouchSelectionStarted", RoutingStrategies.Bubble);

    /// <summary>For tests: how long a press rests before it selects, instead of the platform's hold time.</summary>
    internal static TimeSpan? LongPressDelayOverride { get; set; }

    public static bool GetIsLongPressSelectionEnabled(StyledElement element) =>
        element.GetValue(IsLongPressSelectionEnabledProperty);

    public static void SetIsLongPressSelectionEnabled(StyledElement element, bool value) =>
        element.SetValue(IsLongPressSelectionEnabledProperty, value);

    public static IReadOnlyList<StrataTextSelectionAction>? GetTouchActions(StyledElement element) =>
        element.GetValue(TouchActionsProperty);

    public static void SetTouchActions(StyledElement element, IReadOnlyList<StrataTextSelectionAction>? value) =>
        element.SetValue(TouchActionsProperty, value);

    public static string? GetTouchDocumentText(Control element) => element.GetValue(TouchDocumentTextProperty);

    public static void SetTouchDocumentText(Control element, string? value) => element.SetValue(TouchDocumentTextProperty, value);

    /// <summary>
    /// Selects all of <paramref name="root"/>'s text for touch, with handles to narrow it and the bar of actions: what a
    /// message menu's Select text does. False when there is no text to select.
    /// </summary>
    public static bool SelectAllForTouch(Control root) => TouchSession.BeginAll(root);

    /// <summary>Lets go of the touch selection, or only of one inside <paramref name="scope"/>. True when one was showing.</summary>
    public static bool ClearTouchSelection(Control? scope = null)
    {
        if (TouchSession.Active is not { } session || scope is not null && !session.IsWithin(scope))
            return false;

        session.End();
        return true;
    }

    /// <summary>True while a touch selection shows, or one inside <paramref name="scope"/>.</summary>
    public static bool HasTouchSelection(Control? scope = null) =>
        TouchSession.Active is { } session && (scope is null || session.IsWithin(scope));

    /// <summary>The words a touch selection holds now; null without one. For tests.</summary>
    internal static string? GetTouchSelectionText() => TouchSession.Active?.SelectedText;

    /// <summary>The touch selection's handles and bar while one shows. For tests.</summary>
    internal static StrataTouchSelectionLayer? GetTouchSelectionLayer() => TouchSession.Active?.Overlay;

    internal static bool BeginHandleDrag(StrataTouchSelectionHandle handle, PointerPressedEventArgs e) =>
        TouchSession.Active is { } session && session.BeginHandleDrag(handle, e);

    private static void RegisterTouchSelectionDismissal()
    {
        // Class handlers run before the host's own navigation handlers, so Back lets go of a selection first.
        TopLevel.BackRequestedEvent.AddClassHandler<TopLevel>(static (topLevel, e) =>
        {
            if (!e.Handled && TouchSession.Active is { } session && session.IsIn(topLevel))
            {
                session.End();
                e.Handled = true;
            }
        });
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>(static (topLevel, e) =>
        {
            if (!e.Handled && e.Key == Key.Escape && TouchSession.Active is { } session && session.IsIn(topLevel))
            {
                session.End();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// The message or document a selection in <paramref name="block"/> belongs to: a document shown in parts that holds
    /// it, else the outermost markdown holding it (so a card's text joins its answer), else the nearest selection scope,
    /// else the block alone.
    /// </summary>
    internal static Control ResolveTouchRoot(SelectableTextBlock block)
    {
        Control? markdown = null;
        Control? scope = null;
        foreach (var ancestor in block.GetSelfAndVisualAncestors())
        {
            if (ancestor is TopLevel)
                break;
            if (ancestor is Control document && GetTouchDocumentText(document) is not null)
                return document;
            if (ancestor is StrataMarkdown found)
                markdown = found;
            else if (scope is null && ancestor is Control control && GetIsSelectionScope(control))
                scope = control;
        }

        return markdown ?? scope ?? block;
    }

    /// <summary>The word around <paramref name="index"/>: letters and digits, with the marks and apostrophes inside a word.</summary>
    internal static (int Start, int End) WordAt(string text, int index)
    {
        if (text.Length == 0)
            return (0, 0);

        index = Math.Clamp(index, 0, text.Length - 1);
        if (!IsWordCharacter(text, index))
        {
            // Between words: the word just before (a press past the end of a line), else the character itself.
            if (index > 0 && IsWordCharacter(text, index - 1))
                index--;
            else if (char.IsWhiteSpace(text[index]) || char.IsControl(text[index]) || char.GetUnicodeCategory(text[index]) == UnicodeCategory.Format)
                return (index, index);
            else
                return (index, index + (char.IsHighSurrogate(text[index]) && index + 1 < text.Length ? 2 : 1));
        }

        // Chinese and Japanese leave no space between words, so a run of their letters is a phrase or a whole sentence:
        // a Han character or kana stands alone, and only katakana, which spells one word at a time, runs on.
        var script = CjkScriptAt(text, index);
        if (script == CjkScript.Single)
        {
            if (char.IsLowSurrogate(text[index]) && index > 0 && char.IsHighSurrogate(text[index - 1]))
                index--;
            return (index, index + (char.IsHighSurrogate(text[index]) && index + 1 < text.Length ? 2 : 1));
        }

        var start = index;
        while (start > 0 && IsWordCharacter(text, start - 1) && CjkScriptAt(text, start - 1) == script)
            start--;
        var end = index + 1;
        while (end < text.Length && IsWordCharacter(text, end) && CjkScriptAt(text, end) == script)
            end++;
        return (start, end);
    }

    private enum CjkScript { None, Katakana, Single }

    private static CjkScript CjkScriptAt(string text, int index)
    {
        int code = text[index];
        if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            code = char.ConvertToUtf32(text[index], text[index + 1]);
        else if (char.IsLowSurrogate(text[index]) && index > 0 && char.IsHighSurrogate(text[index - 1]))
            code = char.ConvertToUtf32(text[index - 1], text[index]);

        return code switch
        {
            >= 0x30A0 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0xFF66 and <= 0xFF9F => CjkScript.Katakana,
            >= 0x3040 and <= 0x309F // hiragana
                or >= 0x3400 and <= 0x4DBF // CJK extension A
                or >= 0x4E00 and <= 0x9FFF // CJK unified ideographs
                or >= 0xF900 and <= 0xFAFF // CJK compatibility ideographs
                or >= 0x20000 and <= 0x323AF => CjkScript.Single, // CJK extensions B onward
            _ => CjkScript.None
        };
    }

    private static bool IsWordCharacter(string text, int index)
    {
        var character = text[index];
        if (char.IsLetterOrDigit(character) || character == '_')
            return true;
        if (char.IsHighSurrogate(character) && index + 1 < text.Length)
            return char.IsLetterOrDigit(text, index);
        if (char.IsLowSurrogate(character) && index > 0 && char.IsHighSurrogate(text[index - 1]))
            return char.IsLetterOrDigit(text, index - 1);
        switch (CharUnicodeInfo.GetUnicodeCategory(character))
        {
            case UnicodeCategory.NonSpacingMark:
            case UnicodeCategory.SpacingCombiningMark:
            case UnicodeCategory.EnclosingMark:
                return index > 0 && IsWordCharacter(text, index - 1);
        }

        // An apostrophe between letters keeps "don't" one word.
        return character is '\'' or '\u2019'
               && index > 0 && index + 1 < text.Length
               && char.IsLetter(text[index - 1]) && char.IsLetter(text[index + 1]);
    }

    private static int TouchTextLength(SelectableTextBlock block) =>
        block.Inlines is { Count: > 0 } inlines ? inlines.Text?.Length ?? 0 : block.Text?.Length ?? 0;

    /// <summary>The character under <paramref name="point"/>, in the block's coordinates.</summary>
    private static int CharacterAt(SelectableTextBlock block, Point point)
    {
        var hit = block.TextLayout.HitTestPoint(point - new Vector(block.Padding.Left, block.Padding.Top));
        return Math.Clamp(hit.CharacterHit.FirstCharacterIndex, 0, Math.Max(0, TouchTextLength(block) - 1));
    }

    /// <summary>The caret position nearest <paramref name="point"/>, in the block's coordinates.</summary>
    private static int CaretAt(SelectableTextBlock block, Point point)
    {
        var hit = block.TextLayout.HitTestPoint(point - new Vector(block.Padding.Left, block.Padding.Top));
        return Math.Clamp(hit.TextPosition, 0, TouchTextLength(block));
    }

    private readonly record struct TextPoint(int Block, int Offset) : IComparable<TextPoint>
    {
        public int CompareTo(TextPoint other) => Block != other.Block
            ? Block.CompareTo(other.Block)
            : Offset.CompareTo(other.Offset);

        public static bool operator <(TextPoint left, TextPoint right) => left.CompareTo(right) < 0;
        public static bool operator >(TextPoint left, TextPoint right) => left.CompareTo(right) > 0;
        public static bool operator <=(TextPoint left, TextPoint right) => left.CompareTo(right) <= 0;
        public static bool operator >=(TextPoint left, TextPoint right) => left.CompareTo(right) >= 0;
    }

    /// <summary>Where one end of the selection shows, in the layer: its edge's line and which way its drop hangs.</summary>
    private readonly record struct Edge(Point Top, Point Bottom, bool HangsLeft)
    {
        public double LineHeight => Math.Max(1, Bottom.Y - Top.Y);
    }

    private enum TouchDrag
    {
        None,
        Words,
        FirstHandle,
        SecondHandle
    }

    /// <summary>
    /// One touch selection: the words it holds (painted through each block's own selection), its handles and bar on the
    /// window's adorner layer, and the gestures that change or end it. At most one is alive.
    /// </summary>
    private sealed class TouchSession
    {
        private const double AutoScrollEdge = 36;
        private static readonly TimeSpan BarSettleDelay = TimeSpan.FromMilliseconds(260);
        private static readonly TimeSpan CopiedShowTime = TimeSpan.FromMilliseconds(900);

        private readonly Control _root;
        private readonly TopLevel _topLevel;
        private readonly AdornerLayer _layer;
        private readonly object? _dataContext;
        private readonly List<Control> _content;
        private readonly List<SelectableTextBlock> _blocks;
        private readonly Dictionary<SelectableTextBlock, (string? Text, InlineCollection? Inlines)> _painted = new();
        private readonly StrataTouchSelectionLayer _overlay;

        // The two ends, in either order: the selection runs between them. The first handle shows the first end.
        private TextPoint _first;
        private TextPoint _second;
        private Edge? _firstEdge;
        private Edge? _secondEdge;

        private TouchDrag _drag;
        private IPointer? _dragPointer;
        private InputElement? _dragCapture;
        private TextPoint _wordStart;
        private TextPoint _wordEnd;
        private Vector _grab;
        private double _grabLift;
        private Point _dragPoint;
        private DispatcherTimer? _autoScroll;
        private ScrollViewer? _autoScrollOwner;

        // A touch somewhere else: a tap ends the selection, a scroll keeps it.
        private IPointer? _otherPointer;
        private Point _otherOrigin;
        private bool _otherMoved;
        private bool _otherOnSelection;
        private bool _scrolledDuringTouch;

        private bool _barHidden;
        private IDisposable? _barReveal;
        private bool _copying;
        private IDisposable? _copiedEnd;
        private bool _ended;

        // What Select all took, so the formulas around the words come along and a document shown in parts copies whole;
        // moving an end lets that go.
        private List<Control>? _all;

        public static TouchSession? Active { get; private set; }

        private TouchSession(Control root, TopLevel topLevel, AdornerLayer layer, List<Control> content)
        {
            _root = root;
            _topLevel = topLevel;
            _layer = layer;
            _content = content;
            _blocks = content.OfType<SelectableTextBlock>().ToList();
            _dataContext = root.DataContext;
            _overlay = new StrataTouchSelectionLayer();
        }

        public StrataTouchSelectionLayer Overlay => _overlay;

        public string SelectedText => JoinText(Ranges().ToList());

        public bool IsWithin(Control scope) =>
            ReferenceEquals(scope, _root) || scope.IsVisualAncestorOf(_root) || _root.IsVisualAncestorOf(scope);

        public bool IsIn(TopLevel topLevel) => ReferenceEquals(topLevel, _topLevel);

        /// <summary>True while <paramref name="block"/>'s selection is the touch selection's to paint.</summary>
        public static bool Holds(SelectableTextBlock block) =>
            Active is { _ended: false } session && session._painted.ContainsKey(block);

        /// <summary>
        /// Selects the word at <paramref name="pointInBlock"/>. With <paramref name="dragPointer"/> (a long press still
        /// down), that finger then grows the selection by words until it lifts.
        /// </summary>
        public static bool BeginWord(SelectableTextBlock block, Point pointInBlock, IPointer? dragPointer)
        {
            var root = ResolveTouchRoot(block);
            if (Create(root) is not { } session)
                return false;

            var blockIndex = session._blocks.IndexOf(block);
            if (blockIndex < 0)
                return false;

            var (start, end) = WordAt(GetSelectableText(block), CharacterAt(block, pointInBlock));
            if (end <= start)
                return false;

            session._wordStart = new TextPoint(blockIndex, start);
            session._wordEnd = new TextPoint(blockIndex, end);
            session.Start(session._wordStart, session._wordEnd);
            if (dragPointer is not null)
                session.TakeDrag(dragPointer, TouchDrag.Words, root);
            root.RaiseEvent(new RoutedEventArgs(TouchSelectionStartedEvent, root));
            return true;
        }

        /// <summary>
        /// A right click: what the mouse already selected under the pointer becomes the selection, else the word there.
        /// </summary>
        public static bool BeginAtPointer(SelectableTextBlock block, Point pointInBlock)
        {
            var root = ResolveTouchRoot(block);
            var selected = GetSelection(root).Where(static range => range.Start != range.End).ToList();
            var caret = CaretAt(block, pointInBlock);
            if (selected.Any(range => ReferenceEquals(range.Block, block)
                                      && caret >= Math.Min(range.Start, range.End)
                                      && caret <= Math.Max(range.Start, range.End))
                && Create(root) is { } session)
            {
                var points = selected
                    .Select(range => (Index: session._blocks.IndexOf(range.Block), range.Start, range.End))
                    .Where(static range => range.Index >= 0)
                    .SelectMany(static range => new[]
                    {
                        new TextPoint(range.Index, Math.Min(range.Start, range.End)),
                        new TextPoint(range.Index, Math.Max(range.Start, range.End))
                    })
                    .ToList();
                if (points.Count > 0)
                {
                    if (selected[0] is { AllOf: { } all, Content: { } taken }
                        && (ReferenceEquals(all, root) || all.IsVisualAncestorOf(root)))
                    {
                        // A formula that came since, as in a reply still being written, wasn't selected.
                        var first = session._content.FindIndex(taken.Contains);
                        var last = session._content.FindLastIndex(taken.Contains);
                        session._all = session._content[first..(last + 1)];
                    }

                    // The mouse's selection hands its words over: the touch selection holds them now.
                    ClearSelection(root);
                    session.Start(points.Min(), points.Max());
                    return true;
                }
            }

            return BeginWord(block, pointInBlock, dragPointer: null);
        }

        public static bool BeginAll(Control root)
        {
            if (Create(root) is not { } session)
                return false;

            var last = session._blocks.Count - 1;
            var end = new TextPoint(last, TouchTextLength(session._blocks[last]));
            if (end <= new TextPoint(0, 0))
                return false;

            session._all = session._content;
            session.Start(new TextPoint(0, 0), end);
            return true;
        }

        private static TouchSession? Create(Control root)
        {
            if (!root.IsAttachedToVisualTree()
                || TopLevel.GetTopLevel(root) is not { } topLevel
                || AdornerLayer.GetAdornerLayer(root) is not { } layer)
                return null;

            var content = TextAndFormulasIn(root);
            // A virtualizing panel appends each part it builds, so its children keep no order: the items do.
            if (root is ItemsControl items && GetTouchDocumentText(root) is not null)
                content = [.. content.OrderBy(piece => PartIndex(items, piece))];
            return content.OfType<SelectableTextBlock>().Any() ? new TouchSession(root, topLevel, layer, content) : null;
        }

        /// <summary>The index of the item whose part of a document holds <paramref name="piece"/>.</summary>
        private static int PartIndex(ItemsControl items, Visual piece)
        {
            for (var visual = piece; visual.GetVisualParent() is { } parent; visual = parent)
            {
                if (ReferenceEquals(parent, items.ItemsPanelRoot))
                    return visual is Control container ? items.IndexFromContainer(container) : -1;
            }

            return -1;
        }

        private void Start(TextPoint first, TextPoint second)
        {
            Active?.End();
            Active = this;

            _first = first;
            _second = second;
            _layer.Children.Add(_overlay);
            _topLevel.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            _topLevel.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            _topLevel.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            _topLevel.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrolled, RoutingStrategies.Bubble, handledEventsToo: true);
            _topLevel.AddHandler(InputElement.ScrollGestureEndedEvent, OnScrollGestureEnded, RoutingStrategies.Bubble, handledEventsToo: true);
            _root.LayoutUpdated += OnLayoutUpdated;
            _root.DetachedFromVisualTree += OnRootDetached;
            _root.DataContextChanged += OnRootDataContextChanged;

            Paint();
            RebuildBar();
            Place();
        }

        public void End()
        {
            if (_ended)
                return;

            _ended = true;
            if (ReferenceEquals(Active, this))
                Active = null;

            StopAutoScroll();
            _barReveal?.Dispose();
            _copiedEnd?.Dispose();
            ReleaseDrag();
            _topLevel.RemoveHandler(InputElement.PointerPressedEvent, OnPressed);
            _topLevel.RemoveHandler(InputElement.PointerMovedEvent, OnMoved);
            _topLevel.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);
            _topLevel.RemoveHandler(ScrollViewer.ScrollChangedEvent, OnScrolled);
            _topLevel.RemoveHandler(InputElement.ScrollGestureEndedEvent, OnScrollGestureEnded);
            _root.LayoutUpdated -= OnLayoutUpdated;
            _root.DetachedFromVisualTree -= OnRootDetached;
            _root.DataContextChanged -= OnRootDataContextChanged;
            Unpaint();
            _layer.Children.Remove(_overlay);
        }

        // ── The words ────────────────────────────────────

        private (TextPoint Start, TextPoint End) Ordered() => _first <= _second ? (_first, _second) : (_second, _first);

        private IEnumerable<TextRange> Ranges()
        {
            var (start, end) = Ordered();
            for (var index = start.Block; index <= end.Block && index < _blocks.Count; index++)
            {
                var block = _blocks[index];
                var from = index == start.Block ? start.Offset : 0;
                var to = index == end.Block ? end.Offset : TouchTextLength(block);
                if (to > from)
                    yield return new TextRange(block, from, to) { AllOf = _all is null ? null : _root, Content = _all ?? _content };
            }
        }

        private TextPoint EndOfText()
        {
            var last = _blocks.Count - 1;
            return new TextPoint(last, TouchTextLength(_blocks[last]));
        }

        private void Paint()
        {
            var ranges = Ranges().ToList();
            foreach (var block in _painted.Keys.ToList())
            {
                if (ranges.Any(range => ReferenceEquals(range.Block, block)))
                    continue;
                _painted.Remove(block);
                block.SelectionStart = 0;
                block.SelectionEnd = 0;
            }

            foreach (var range in ranges)
            {
                _painted[range.Block] = (range.Block.Text, range.Block.Inlines);
                range.Block.SelectionStart = range.Start;
                range.Block.SelectionEnd = range.End;
            }
        }

        /// <summary>Paints the selection again after a press moved a block's own caret.</summary>
        public void Repaint()
        {
            foreach (var range in Ranges())
            {
                range.Block.SelectionStart = range.Start;
                range.Block.SelectionEnd = range.End;
            }
        }

        private void Unpaint()
        {
            foreach (var block in _painted.Keys)
            {
                block.SelectionStart = 0;
                block.SelectionEnd = 0;
            }

            _painted.Clear();
        }

        /// <summary>False once the text the selection was made in has gone or been rebuilt.</summary>
        private bool IsCurrent()
        {
            if (!_root.IsAttachedToVisualTree() || !ReferenceEquals(_root.DataContext, _dataContext))
                return false;

            foreach (var (block, (text, inlines)) in _painted)
            {
                if (!block.IsAttachedToVisualTree()
                    || !ReferenceEquals(block.Text, text)
                    || !ReferenceEquals(block.Inlines, inlines))
                    return false;
            }

            return true;
        }

        // ── Actions ──────────────────────────────────────

        private void RebuildBar()
        {
            var labels = InteractiveLabels.Current;
            var actions = new List<StrataTouchSelectionLayer.BarAction> { new(labels["copy"], StrataIcons.Copy, Copy) };
            var request = new StrataTextSelectionRequest(SelectedText, _root);
            foreach (var action in GetTouchActions(_root) ?? [])
            {
                if (action.Command.CanExecute(request))
                    actions.Add(new(action.Label, action.Icon, () => Run(action)));
            }

            var (start, end) = Ordered();
            // Dragging over every word still leaves out a formula before or after them.
            var leavesFormula = _all?.Count != _content.Count
                                && (_content[0] is StrataMath || _content[^1] is StrataMath);
            if (leavesFormula || start != new TextPoint(0, 0) || end != EndOfText())
                actions.Add(new(labels["selectAllText"], StrataIcons.SelectAll, SelectAll));
            _overlay.BuildBar(actions);
        }

        private void Run(StrataTextSelectionAction action)
        {
            var request = new StrataTextSelectionRequest(SelectedText, _root);
            End();
            if (action.Command.CanExecute(request))
                action.Command.Execute(request);
        }

        private void SelectAll()
        {
            _first = new TextPoint(0, 0);
            _second = EndOfText();
            _all = _content;
            Paint();
            RebuildBar();
            Place();
        }

        private async void Copy()
        {
            var ranges = Ranges().ToList();
            if (ranges.Count == 0 || _topLevel.Clipboard is not { } clipboard)
            {
                End();
                return;
            }

            var text = CopiedText(ranges);
            _copying = true;
            Unpaint();
            _overlay.ShowHandles(false);
            try
            {
                using var data = ChatClipboardData.CreateText(text);
                await clipboard.SetDataAsync(data);
                if (_ended)
                    return;
                _overlay.ShowCopied(InteractiveLabels.Current["copied"]);
                _copiedEnd = DispatcherTimer.RunOnce(End, CopiedShowTime);
            }
            catch (Exception error)
            {
                Logger.TryGet(LogEventLevel.Error, "Clipboard")?.Log(
                    _root, "Could not copy selected text: {Error}", error.Message);
                End();
            }
        }

        /// <summary>
        /// What Copy puts on the clipboard: rendered Markdown as the desktop gives a plain paste target, its Markdown made
        /// readable; text shown as it is written (a file, a tool's output) exactly as it is. After Select all, a document
        /// shown in parts copies whole, also the parts not built yet.
        /// </summary>
        private string CopiedText(List<TextRange> ranges)
        {
            var isMarkdown = ranges.Any(static range => range.Block.FindAncestorOfType<StrataMarkdown>() is not null);
            var document = GetTouchDocumentText(_root);
            if (_all is not null && document is not null)
                return isMarkdown ? MarkdownClipboardFormatter.ToPlainText(document) : document;
            if (isMarkdown)
                return MarkdownClipboardFormatter.ToPlainText(
                    MarkdownClipboardFormatter.ToPortableMarkdown(ChatClipboardData.SelectionMarkdown(ranges)));

            // A document's parts meet where its text was cut, at a line break; separate texts read a blank line apart.
            return string.Join(document is not null ? "\n" : "\n\n", ranges.Select(static range => range.Text));
        }

        // ── Placement ────────────────────────────────────

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (_ended)
                return;
            if (!IsCurrent())
            {
                End();
                return;
            }

            Place();
        }

        private void OnRootDetached(object? sender, VisualTreeAttachmentEventArgs e) => End();

        private void OnRootDataContextChanged(object? sender, EventArgs e) => End();

        /// <summary>Puts the handles at the ends and the bar over the words, inside the part of the page that shows.</summary>
        private void Place()
        {
            if (_ended || _copying || _root.TransformToVisual(_layer) is not { } rootTransform)
                return;

            var scale = Math.Max(0.1, Math.Sqrt(rootTransform.M11 * rootTransform.M11 + rootTransform.M12 * rootTransform.M12));
            var visible = VisibleRegion(out var room);
            _overlay.SetVisibleRegion(visible);

            var firstIsStart = _first <= _second;
            _firstEdge = EdgeOf(_first, firstIsStart);
            _secondEdge = EdgeOf(_second, !firstIsStart);
            PlaceHandle(_overlay.FirstHandle, _firstEdge, scale, visible);
            PlaceHandle(_overlay.SecondHandle, _secondEdge, scale, visible);

            if (_barHidden || _drag != TouchDrag.None
                || (firstIsStart ? _firstEdge : _secondEdge) is not { } top
                || (firstIsStart ? _secondEdge : _firstEdge) is not { } bottom
                || bottom.Bottom.Y < visible.Top || top.Top.Y > visible.Bottom)
            {
                _overlay.ShowBar(false);
                return;
            }

            var center = Math.Abs(top.Top.Y - bottom.Top.Y) < 1
                ? (top.Top.X + bottom.Top.X) / 2
                : new Rect(_root.Bounds.Size).TransformToAABB(rootTransform).Center.X;
            _overlay.PlaceBar(room, center, top.Top.Y, bottom.Bottom.Y, scale);
            _overlay.ShowBar(true);
        }

        private static void PlaceHandle(StrataTouchSelectionHandle handle, Edge? edge, double scale, Rect visible)
        {
            if (edge is not { } shown)
            {
                handle.IsVisible = false;
                return;
            }

            handle.Place(shown.Bottom, shown.HangsLeft, scale);
            // A drop shows only where its end shows: one under the header or the composer, or scrolled away, waits.
            var line = new Point(shown.Bottom.X, (shown.Top.Y + shown.Bottom.Y) / 2);
            handle.IsVisible = visible.Inflate(1).Contains(line);
        }

        /// <summary>
        /// Where the text shows in the layer: inside every clipping ancestor (the scroller's viewport among them) and, in a
        /// chat shell's transcript, clear of the shell's floating header and composer. <paramref name="room"/> is where the
        /// bar may float: the bar floats over what a message, a turn or a table clips, so only the outermost scroller's
        /// viewport, what holds it and the shell bound it.
        /// </summary>
        private Rect VisibleRegion(out Rect room)
        {
            var layer = new Rect(_layer.Bounds.Size);
            var region = layer;
            room = layer;
            for (var ancestor = _root.GetVisualParent(); ancestor is not null and not TopLevel;
                 ancestor = ancestor.GetVisualParent())
            {
                if (ancestor.ClipToBounds && ancestor.TransformToVisual(_layer) is { } transform)
                {
                    var clip = new Rect(ancestor.Bounds.Size).TransformToAABB(transform);
                    region = region.Intersect(clip);
                    room = ancestor is ScrollViewer scroller
                        ? layer.Intersect(scroller.Viewport is { Width: > 0, Height: > 0 } viewport
                            ? new Rect(viewport).TransformToAABB(transform)
                            : clip)
                        : room.Intersect(clip);
                }

                if (ancestor is StrataChatShell shell && shell.GetUnobscuredTranscriptBounds(_root, _layer) is { } open)
                {
                    region = region.Intersect(open);
                    room = room.Intersect(open);
                }
            }

            return region;
        }

        /// <summary>
        /// One end's edge in the layer. The start's edge is its first character's leading side, the end's its last
        /// character's trailing side, so an end at a line break stays on the line its words are on.
        /// </summary>
        private Edge? EdgeOf(TextPoint point, bool isStart)
        {
            if (point.Block < 0 || point.Block >= _blocks.Count)
                return null;

            var block = _blocks[point.Block];
            var length = TouchTextLength(block);
            if (length == 0 || !block.IsEffectivelyVisible || block.TransformToVisual(_layer) is not { } transform)
                return null;

            var index = Math.Clamp(isStart ? point.Offset : point.Offset - 1, 0, length - 1);
            var layout = block.TextLayout;
            var character = layout.HitTestTextRange(index, 1).FirstOrDefault(static rect => rect.Height > 0);
            if (character.Height <= 0)
                character = layout.HitTestTextPosition(index);

            var leading = layout.HitTestTextPosition(index).X;
            var leftToRight = Math.Abs(leading - character.Left) <= Math.Abs(leading - character.Right);
            var x = isStart == leftToRight ? character.Left : character.Right;
            var origin = new Vector(block.Padding.Left, block.Padding.Top);
            var top = (new Point(x, character.Top) + origin).Transform(transform);
            var bottom = (new Point(x, character.Bottom) + origin).Transform(transform);
            var middle = (character.Center + origin).Transform(transform);
            // A drop hangs away from its words: on the left of an edge whose words lie to its right, and the other way.
            return new Edge(top, bottom, HangsLeft: middle.X >= top.X);
        }

        private bool IsOnSelection(Point layerPoint)
        {
            foreach (var range in Ranges())
            {
                if (range.Block.TransformToVisual(_layer) is not { } transform)
                    continue;
                var origin = new Vector(range.Block.Padding.Left, range.Block.Padding.Top);
                foreach (var rect in range.Block.TextLayout.HitTestTextRange(range.Start, range.End - range.Start))
                {
                    if (rect.Translate(origin).TransformToAABB(transform).Inflate(4).Contains(layerPoint))
                        return true;
                }
            }

            return false;
        }

        // ── Gestures ─────────────────────────────────────

        private void TakeDrag(IPointer pointer, TouchDrag drag, InputElement captureTarget)
        {
            _dragPointer = pointer;
            _drag = drag;
            pointer.Capture(captureTarget);
            // Capture loss is raised only on the element that held the finger.
            _dragCapture = captureTarget;
            captureTarget.AddHandler(InputElement.PointerCaptureLostEvent, OnCaptureLost, RoutingStrategies.Direct,
                handledEventsToo: true);
            // The scroller, the drawer and other recognizers leave this finger alone until it lifts.
            if (pointer is Pointer recognized)
                recognized.IsGestureRecognitionSkipped = true;
            _overlay.ShowBar(false);
        }

        private void ReleaseDrag()
        {
            var pointer = _dragPointer;
            _dragPointer = null;
            _drag = TouchDrag.None;
            _dragCapture?.RemoveHandler(InputElement.PointerCaptureLostEvent, OnCaptureLost);
            _dragCapture = null;
            if (pointer?.Captured is Visual captured
                && (ReferenceEquals(captured, _root) || _overlay.IsVisualAncestorOf(captured)))
                pointer.Capture(null);
        }

        /// <summary>A handle was pressed: it follows the finger, which holds it where it took it.</summary>
        public bool BeginHandleDrag(StrataTouchSelectionHandle handle, PointerPressedEventArgs e)
        {
            if (_ended || _copying || _dragPointer is not null)
                return false;

            var isFirst = ReferenceEquals(handle, _overlay.FirstHandle);
            if (!isFirst && !ReferenceEquals(handle, _overlay.SecondHandle)
                || (isFirst ? _firstEdge : _secondEdge) is not { } edge)
                return false;

            _dragPoint = e.GetPosition(_layer);
            _grab = _dragPoint - edge.Bottom;
            _grabLift = edge.LineHeight / 2;
            TakeDrag(e.Pointer, isFirst ? TouchDrag.FirstHandle : TouchDrag.SecondHandle, handle);
            return true;
        }

        private void OnPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_ended || ReferenceEquals(e.Pointer, _dragPointer))
                return;
            if (e.Source is Visual source && (ReferenceEquals(source, _overlay) || _overlay.IsVisualAncestorOf(source)))
                return;

            // Any new touch hurries a "Copied" note away.
            if (_copying)
            {
                End();
                return;
            }

            _otherPointer = e.Pointer;
            _otherOrigin = e.GetPosition(_layer);
            _otherMoved = false;
            _scrolledDuringTouch = false;
            _otherOnSelection = IsOnSelection(_otherOrigin);
        }

        private void OnMoved(object? sender, PointerEventArgs e)
        {
            if (_ended)
                return;

            if (ReferenceEquals(e.Pointer, _dragPointer))
            {
                _dragPoint = e.GetPosition(_layer);
                Drag();
                UpdateAutoScroll();
                e.Handled = true;
                return;
            }

            if (!ReferenceEquals(e.Pointer, _otherPointer) || _otherMoved)
                return;

            var delta = e.GetPosition(_layer) - _otherOrigin;
            if (delta.X * delta.X + delta.Y * delta.Y < HoldSlop * HoldSlop)
                return;

            _otherMoved = true;
            // A sideways swipe (the drawer, a pager) may carry the page away; the handles wait to see.
            if (Math.Abs(delta.X) > Math.Abs(delta.Y))
                _overlay.ShowHandles(false);
            HideBarUntilSettled();
        }

        private void OnReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (_ended)
                return;

            if (ReferenceEquals(e.Pointer, _dragPointer))
            {
                _dragPoint = e.GetPosition(_layer);
                if (_drag != TouchDrag.Words)
                    Drag();
                FinishDrag();
                e.Handled = true;
                return;
            }

            if (!ReferenceEquals(e.Pointer, _otherPointer))
                return;

            _otherPointer = null;
            if (!_otherMoved)
            {
                if (_otherOnSelection)
                {
                    // A tap on the words puts the bar away, or brings it back.
                    _barReveal?.Dispose();
                    _barReveal = null;
                    _barHidden = _overlay.IsBarShown;
                    Place();
                }
                else
                {
                    End();
                }

                return;
            }

            FinishMovedTouch();
        }

        private void OnScrollGestureEnded(object? sender, ScrollGestureEndedEventArgs e)
        {
            // A scroller that takes a finger hears its lift instead of the page, so the end of its scroll stands for it.
            if (_ended || _otherPointer is null)
                return;

            _otherPointer = null;
            FinishMovedTouch();
        }

        /// <summary>A finger that moved has lifted: after a scroll the handles and bar come back, else the page went away.</summary>
        private void FinishMovedTouch()
        {
            if (_scrolledDuringTouch)
            {
                _overlay.ShowHandles(true);
                Place();
                HideBarUntilSettled();
            }
            else
            {
                // A drag that moved nothing the words are in (the drawer, say) took the page away.
                End();
            }
        }

        private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            // The platform took the finger mid-drag (a system gesture, say): the drag ends where it was.
            if (_ended || !ReferenceEquals(e.Pointer, _dragPointer) || e.Pointer.Captured is not null)
                return;

            FinishDrag();
        }

        private void FinishDrag()
        {
            StopAutoScroll();
            ReleaseDrag();
            // After a drag the first handle shows the start again.
            if (_first > _second)
                (_first, _second) = (_second, _first);
            _barHidden = false;
            RebuildBar();
            Place();
        }

        private void OnScrolled(object? sender, ScrollChangedEventArgs e)
        {
            if (_ended || Math.Abs(e.OffsetDelta.X) < 0.01 && Math.Abs(e.OffsetDelta.Y) < 0.01)
                return;

            _scrolledDuringTouch = true;
            if (_drag == TouchDrag.None)
                HideBarUntilSettled();
            Place();
        }

        private void HideBarUntilSettled()
        {
            _barHidden = true;
            _overlay.ShowBar(false);
            _barReveal?.Dispose();
            _barReveal = DispatcherTimer.RunOnce(RevealBar, BarSettleDelay);
        }

        private void RevealBar()
        {
            _barReveal = null;
            if (_ended)
                return;
            // A finger still on the glass keeps the page moving: wait for it.
            if (_otherPointer is not null && _otherMoved)
            {
                _barReveal = DispatcherTimer.RunOnce(RevealBar, BarSettleDelay);
                return;
            }

            _barHidden = false;
            Place();
        }

        /// <summary>Moves the dragged end to the finger: by words while a long press grows, by characters for a handle.</summary>
        private void Drag()
        {
            if (_drag == TouchDrag.None)
                return;

            var probe = _drag == TouchDrag.Words ? _dragPoint : _dragPoint - _grab - new Vector(0, _grabLift);
            if (Locate(probe) is not { } located)
                return;

            var (blockIndex, block, local) = located;
            var before = (_first, _second);
            if (_drag == TouchDrag.Words)
            {
                var (start, end) = WordAt(GetSelectableText(block), CharacterAt(block, local));
                var wordStart = new TextPoint(blockIndex, start);
                var wordEnd = new TextPoint(blockIndex, Math.Max(start, end));
                (_first, _second) = wordStart < _wordStart ? (wordStart, _wordEnd)
                    : wordEnd > _wordEnd ? (_wordStart, wordEnd)
                    : (_wordStart, _wordEnd);
            }
            else
            {
                var caret = new TextPoint(blockIndex, CaretAt(block, local));
                var other = _drag == TouchDrag.FirstHandle ? _second : _first;
                if (caret == other)
                    return;
                if (_drag == TouchDrag.FirstHandle)
                    _first = caret;
                else
                    _second = caret;
            }

            if ((_first, _second) != before)
                _all = null;
            Paint();
            Place();
        }

        /// <summary>The block nearest <paramref name="layerPoint"/>, and the point in the block's own coordinates.</summary>
        private (int Index, SelectableTextBlock Block, Point Local)? Locate(Point layerPoint)
        {
            var bestIndex = -1;
            var bestDistance = double.MaxValue;
            for (var index = 0; index < _blocks.Count; index++)
            {
                var block = _blocks[index];
                if (!block.IsAttachedToVisualTree() || block.TransformToVisual(_layer) is not { } transform)
                    continue;
                var bounds = new Rect(block.Bounds.Size).TransformToAABB(transform);
                var dx = Math.Max(Math.Max(bounds.Left - layerPoint.X, 0), layerPoint.X - bounds.Right);
                var dy = Math.Max(Math.Max(bounds.Top - layerPoint.Y, 0), layerPoint.Y - bounds.Bottom);
                // Distance across lines counts more than along them: a finger beside a short line means that line.
                var distance = dx * dx + dy * dy * 4;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestIndex = index;
                }
            }

            if (bestIndex < 0 || _layer.TranslatePoint(layerPoint, _blocks[bestIndex]) is not { } local)
                return null;
            return (bestIndex, _blocks[bestIndex], local);
        }

        private void UpdateAutoScroll()
        {
            VisibleRegion(out var room);
            var y = DragLineY();
            if (y > room.Top + AutoScrollEdge && y < room.Bottom - AutoScrollEdge
                || ScrollOwner() is not { } owner)
            {
                StopAutoScroll();
                return;
            }

            _autoScrollOwner = owner;
            if (_autoScroll is null)
            {
                _autoScroll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
                _autoScroll.Tick += (_, _) => AutoScroll();
            }

            _autoScroll.Start();
        }

        private double DragLineY() => _drag == TouchDrag.Words ? _dragPoint.Y : _dragPoint.Y - _grab.Y - _grabLift;

        private void AutoScroll()
        {
            if (_ended || _drag == TouchDrag.None || _autoScrollOwner is not { } scroller)
            {
                StopAutoScroll();
                return;
            }

            VisibleRegion(out var room);
            var y = DragLineY();
            var delta = y < room.Top + AutoScrollEdge
                ? -Math.Min(24, (room.Top + AutoScrollEdge - y) / 2 + 2)
                : y > room.Bottom - AutoScrollEdge
                    ? Math.Min(24, (y - room.Bottom + AutoScrollEdge) / 2 + 2)
                    : 0;
            var maximum = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            var offset = Math.Clamp(scroller.Offset.Y + delta, 0, maximum);
            if (Math.Abs(offset - scroller.Offset.Y) < 0.1)
            {
                StopAutoScroll();
                return;
            }

            scroller.Offset = new Vector(scroller.Offset.X, offset);
            // The words moved under a finger that did not: it points further on now.
            Drag();
        }

        private void StopAutoScroll()
        {
            _autoScroll?.Stop();
            _autoScrollOwner = null;
        }

        private ScrollViewer? ScrollOwner() =>
            _root.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(static scroll =>
                scroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
                && scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height);
    }
}

/// <summary>
/// A touch selection's handles and bar of actions, floated over the page on the adorner layer. It sits at the layer's
/// origin and places its parts by transform, so following a scroll costs no layout.
/// </summary>
internal sealed class StrataTouchSelectionLayer : Canvas
{
    private const double BarGap = 10;
    private const double BarMargin = 8;

    private readonly Border _bar;
    private readonly StackPanel _actions;
    private readonly MatrixTransform _barPlacement = new();
    private readonly RectangleGeometry _clip = new();
    private double _fittedRoom = double.NaN;
    private bool _isBarShown;

    internal readonly record struct BarAction(string Label, Geometry? Icon, Action Run);

    internal StrataTouchSelectionLayer()
    {
        FirstHandle = new StrataTouchSelectionHandle();
        SecondHandle = new StrataTouchSelectionHandle();
        _actions = new StackPanel { Orientation = Orientation.Horizontal };
        _bar = new Border
        {
            Name = "PART_TouchSelectionBar",
            Child = _actions,
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransform = _barPlacement,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute),
            // The bar reads in the interface's direction, whatever the text under it does.
            FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft
                ? FlowDirection.RightToLeft
                : FlowDirection.LeftToRight
        };
        _bar.Classes.Add("strata-touch-selection-bar");
        TextOptions.SetTextRenderingMode(_bar, TextRenderingMode.Antialias);
        // The handles show only where their ends show; the bar floats over what clips the words, kept in its room.
        Children.Add(new Canvas { Clip = _clip, Children = { FirstHandle, SecondHandle } });
        Children.Add(_bar);
    }

    internal StrataTouchSelectionHandle FirstHandle { get; }

    internal StrataTouchSelectionHandle SecondHandle { get; }

    internal Border Bar => _bar;

    internal bool IsBarShown => _isBarShown;

    /// <summary>The buttons the bar shows now, in order. For tests.</summary>
    internal IReadOnlyList<Button> BarButtons => _actions.Children.OfType<Button>().ToList();

    /// <summary>Neither handle draws, or takes a finger, outside what shows of the text.</summary>
    internal void SetVisibleRegion(Rect region)
    {
        if (_clip.Rect != region)
            _clip.Rect = region;
    }

    internal void BuildBar(IReadOnlyList<BarAction> actions)
    {
        _actions.Children.Clear();
        _fittedRoom = double.NaN;
        _bar.Classes.Set("copied", false);
        for (var index = 0; index < actions.Count; index++)
        {
            if (index > 0)
            {
                var divider = new Border();
                divider.Classes.Add("strata-touch-selection-divider");
                _actions.Children.Add(divider);
            }

            var action = actions[index];
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (action.Icon is not null)
                content.Children.Add(new StrataLineIcon { Data = action.Icon, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = action.Label, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = content, Focusable = false };
            AutomationProperties.SetName(button, action.Label);
            button.Classes.Add("strata-touch-selection-action");
            button.Click += (_, args) =>
            {
                args.Handled = true;
                action.Run();
            };
            _actions.Children.Add(button);
        }
    }

    /// <summary>The bar says the words were copied, for a moment, in place of its actions.</summary>
    internal void ShowCopied(string label)
    {
        _actions.Children.Clear();
        _fittedRoom = double.NaN;
        var note = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new StrataLineIcon { Data = StrataIcons.Check, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }
            }
        };
        note.Classes.Add("strata-touch-selection-note");
        _actions.Children.Add(note);
        _bar.Classes.Set("copied", true);
        ShowBar(true);
    }

    internal void ShowHandles(bool show)
    {
        FirstHandle.IsVisible = show;
        SecondHandle.IsVisible = show;
    }

    /// <summary>
    /// Puts the bar above the words when there is room, else below the end's drop, else at the top of the room; centred
    /// on <paramref name="center"/> and kept inside <paramref name="room"/>.
    /// </summary>
    internal void PlaceBar(Rect room, double center, double selectionTop, double selectionBottom, double scale)
    {
        FitBar(room.Width / scale - 2 * BarMargin);
        var size = _bar.DesiredSize * scale;
        var gap = BarGap * scale;
        var margin = BarMargin * scale;
        var dropDepth = StrataTouchSelectionHandle.DropDepth * scale;

        double y;
        if (selectionTop - gap - size.Height >= room.Top + margin)
            y = selectionTop - gap - size.Height;
        else if (selectionBottom + dropDepth + gap + size.Height <= room.Bottom - margin)
            y = selectionBottom + dropDepth + gap;
        else
            y = room.Top + margin;

        var x = Math.Clamp(center - size.Width / 2, room.Left + margin,
            Math.Max(room.Left + margin, room.Right - margin - size.Width));
        var placement = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y);
        if (_barPlacement.Matrix != placement)
            _barPlacement.Matrix = placement;
    }

    /// <summary>
    /// Labels go, the last first, while the bar is wider than <paramref name="room"/>; worked out again only when the room
    /// or the actions change, so following a scroll never lays the bar out.
    /// </summary>
    private void FitBar(double room)
    {
        if (Math.Abs(room - _fittedRoom) < 0.5)
            return;

        _fittedRoom = room;
        var labels = _actions.Children.OfType<Button>()
            .Select(static button => button.Content as StackPanel)
            .Where(static content => content is { Children.Count: > 1 })
            .Select(static content => content!.Children.OfType<TextBlock>().First())
            .ToList();
        foreach (var label in labels)
        {
            label.IsVisible = true;
            InvalidateUpToBar(label);
        }

        _bar.Measure(Size.Infinity);
        for (var index = labels.Count - 1; index >= 0 && _bar.DesiredSize.Width > room; index--)
        {
            labels[index].IsVisible = false;
            InvalidateUpToBar(labels[index]);
            _bar.Measure(Size.Infinity);
        }
    }

    /// <summary>
    /// A label shown or hidden invalidates only itself, and the bar measures again only when it is invalid too, so
    /// every control from the label up to the bar is invalidated.
    /// </summary>
    private void InvalidateUpToBar(Visual changed)
    {
        for (Visual? visual = changed; visual is not null; visual = visual.GetVisualParent())
        {
            (visual as Layoutable)?.InvalidateMeasure();
            if (ReferenceEquals(visual, _bar))
                return;
        }

        // Before the bar's first measure its buttons have no templates, so the label hangs from its button's content.
        (changed.GetLogicalParent() as Layoutable)?.InvalidateMeasure();
        _actions.InvalidateMeasure();
        _bar.InvalidateMeasure();
    }

    internal void ShowBar(bool show)
    {
        if (_isBarShown == show)
            return;

        _isBarShown = show;
        _bar.Opacity = show ? 1 : 0;
        _bar.IsHitTestVisible = show;
    }
}

/// <summary>
/// A touch selection handle: a drop hanging under one end of the selection, its point on the end. The whole square
/// around the drop takes the finger.
/// </summary>
internal sealed class StrataTouchSelectionHandle : Control
{
    /// <summary>The drop's radius.</summary>
    internal const double Radius = 11;

    /// <summary>The square that takes the finger, centred on the drop.</summary>
    internal const double HitSize = 48;

    /// <summary>How far the drop reaches below the end it marks.</summary>
    internal const double DropDepth = Radius * 2;

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<StrataTouchSelectionHandle, IBrush?>(nameof(Fill));

    private readonly MatrixTransform _placement = new();
    private bool _hangsLeft;

    static StrataTouchSelectionHandle()
    {
        AffectsRender<StrataTouchSelectionHandle>(FillProperty);
    }

    internal StrataTouchSelectionHandle()
    {
        Width = HitSize;
        Height = HitSize;
        RenderTransform = _placement;
        RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>True when the drop hangs to the left of its point (the start of left-to-right words).</summary>
    internal bool HangsLeft => _hangsLeft;

    /// <summary>The drop's point, in the handle's own coordinates.</summary>
    internal Point Tip => _hangsLeft
        ? new Point(HitSize / 2 + Radius, HitSize / 2 - Radius)
        : new Point(HitSize / 2 - Radius, HitSize / 2 - Radius);

    /// <summary>The drop's point, in the layer.</summary>
    internal Point End { get; private set; }

    internal void Place(Point end, bool hangsLeft, double scale)
    {
        if (_hangsLeft != hangsLeft)
        {
            _hangsLeft = hangsLeft;
            InvalidateVisual();
        }

        End = end;
        var tip = Tip;
        var placement = Matrix.CreateTranslation(-tip.X, -tip.Y)
                        * Matrix.CreateScale(scale, scale)
                        * Matrix.CreateTranslation(end.X, end.Y);
        if (_placement.Matrix != placement)
            _placement.Matrix = placement;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (StrataTextSelection.BeginHandleDrag(this, e))
            e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        // Transparent, not empty: the whole square takes a finger, not only the drop.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var center = new Point(HitSize / 2, HitSize / 2);
        var tip = Tip;
        var geometry = new StreamGeometry();
        using (var drop = geometry.Open())
        {
            // The square's corner at the point, then round the circle the long way back to it.
            drop.BeginFigure(tip, isFilled: true);
            drop.LineTo(new Point(center.X, center.Y - Radius));
            drop.ArcTo(new Point(tip.X, center.Y), new Size(Radius, Radius), 0, isLargeArc: true,
                _hangsLeft ? SweepDirection.CounterClockwise : SweepDirection.Clockwise);
            drop.EndFigure(isClosed: true);
        }

        context.DrawGeometry(Fill ?? Brushes.DodgerBlue, null, geometry);
    }
}
