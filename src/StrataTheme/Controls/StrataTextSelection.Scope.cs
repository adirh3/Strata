using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Logging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

public sealed partial class StrataTextSelection
{
    /// <summary>Joins descendant text blocks into one mouse selection, excluding editable controls.</summary>
    public static readonly AttachedProperty<bool> IsSelectionScopeProperty =
        AvaloniaProperty.RegisterAttached<StrataTextSelection, Control, bool>("IsSelectionScope");

    private static readonly ConditionalWeakTable<Control, SelectionScope> Scopes = new();

    public static bool GetIsSelectionScope(Control control) => control.GetValue(IsSelectionScopeProperty);
    public static void SetIsSelectionScope(Control control, bool value) => control.SetValue(IsSelectionScopeProperty, value);

    internal static void UpdateSelectionScope(Control owner)
    {
        owner.RemoveHandler(InputElement.PointerPressedEvent, OnScopePointerPressed);
        owner.RemoveHandler(InputElement.KeyDownEvent, OnScopeKeyDown);
        if (GetIsSelectionScope(owner) && ReferenceEquals(FindScopeRoot(owner), owner))
        {
            owner.AddHandler(InputElement.PointerPressedEvent, OnScopePointerPressed,
                RoutingStrategies.Tunnel, handledEventsToo: true);
            owner.AddHandler(InputElement.KeyDownEvent, OnScopeKeyDown, RoutingStrategies.Tunnel);
        }
        else
        {
            if (Scopes.TryGetValue(owner, out var scope))
                scope.Clear();
        }
    }

    private static void OnScopePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control owner || !ReferenceEquals(FindScopeRoot(owner), owner))
            return;
        if (Scopes.TryGetValue(owner, out var scope))
        {
            scope.OnPressed(sender, e);
            return;
        }
        var block = e.Source as SelectableTextBlock
            ?? (e.Source as Visual)?.FindAncestorOfType<SelectableTextBlock>();
        var properties = e.GetCurrentPoint(owner).Properties;
        if (e.Pointer.Type == PointerType.Mouse
            && (properties.IsLeftButtonPressed || properties.IsRightButtonPressed)
            && block is not null && IsSelectableSource(block, owner))
            Scopes.GetValue(owner, static root => new SelectionScope(root)).OnPressed(sender, e);
    }

    private static void OnScopeKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control owner || !ReferenceEquals(FindScopeRoot(owner), owner) || e.Source is TextBox)
            return;
        if (Scopes.TryGetValue(owner, out var scope))
        {
            scope.OnKeyDown(sender, e);
            return;
        }
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.KeyModifiers == command && e.Key is Key.A or Key.C)
            Scopes.GetValue(owner, static root => new SelectionScope(root)).OnKeyDown(sender, e);
    }

    internal readonly record struct TextRange(SelectableTextBlock Block, int Start, int End)
    {
        /// <summary>The control Select all took whole, or null for words selected by hand.</summary>
        public Control? AllOf { get; init; }

        /// <summary>
        /// The text and formulas there were when the words were selected, theirs included. What comes or goes later, as in
        /// a reply still being written, doesn't change what the selection holds.
        /// </summary>
        public List<Control>? Content { get; init; }

        public string Text
        {
            get
            {
                var text = GetSelectableText(Block);
                var start = Math.Clamp(Math.Min(Start, End), 0, text.Length);
                var end = Math.Clamp(Math.Max(Start, End), start, text.Length);
                if (Block.Inlines is { Count: > 0 } inlines && StrataMarkdown.HasInlineMath(inlines))
                    return StrataMarkdown.GetSelectedInlineText(inlines, start, end);
                return CleanSelectionText(text[start..end]);
            }
        }
    }

    /// <summary>A part of a selection: words, or a display formula selected along with them (which leaves the range empty).</summary>
    internal readonly record struct SelectedPiece(TextRange Range, StrataMath? Formula = null)
    {
        public Control Control => Formula is null ? Range.Block : Formula;
        public string Text => Formula is null ? Range.Text : Formula.SourceMarkdown;
    }

    /// <summary>
    /// The text a selection in <paramref name="block"/> reads as, at the same positions as the rendered text:
    /// a markdown task's checkbox, drawn over a space, reads as ☐ or ☑.
    /// </summary>
    internal static string GetSelectableText(SelectableTextBlock block) =>
        block.Inlines is { Count: > 0 } inlines
            ? StrataMarkdown.GetSelectionText(inlines)
            : block.Text ?? "";

    /// <summary>
    /// Full copyable text for <paramref name="block"/>, restoring inline LaTeX math markdown
    /// where <see cref="GetSelectableText"/> has object replacement characters.
    /// </summary>
    internal static string GetCopyableText(SelectableTextBlock block) =>
        block.Inlines is { Count: > 0 } inlines && StrataMarkdown.HasInlineMath(inlines)
            ? StrataMarkdown.GetSelectedInlineText(inlines, 0, int.MaxValue)
            : CleanSelectionText(GetSelectableText(block));

    internal static string CleanSelectionText(string text) => text
        .Replace("\u2005", "").Replace("\u2060", "").Replace("\uFFFC", "").Replace("\r", "")
        .Replace("\u2066", "").Replace("\u2067", "").Replace("\u2068", "").Replace("\u2069", "");

    internal static IReadOnlyList<TextRange> GetSelection(Control owner)
    {
        var scope = FindScope(owner);
        if (scope is not null && scope.Selection.Any(range =>
                ReferenceEquals(range.Block, owner) || owner.IsVisualAncestorOf(range.Block)))
            return scope.Selection;
        var content = TextAndFormulasIn(owner);
        return content.OfType<SelectableTextBlock>().Where(HasSelection)
            .Select(block => new TextRange(block, block.SelectionStart, block.SelectionEnd) { Content = content }).ToArray();
    }

    internal static string? GetSelectedText(Control owner)
    {
        var selection = GetSelection(owner);
        return selection.Count == 0 ? null : JoinText(selection);
    }

    internal static string? GetActiveSelectedText(Control owner)
    {
        var scope = FindScope(owner);
        return scope is not null && scope.Selection.Any(range => owner.IsVisualAncestorOf(range.Block))
            ? JoinText(scope.Selection)
            : null;
    }

    /// <summary>What a selection reads as: its words, and its formulas as LaTeX, a blank line apart.</summary>
    private static string JoinText(IReadOnlyList<TextRange> ranges) =>
        string.Join("\n\n", SelectedPieces(ranges).Select(piece => piece.Text));

    /// <summary>
    /// <paramref name="ranges"/> with the formulas a selection takes along, which have no text of their own to select:
    /// those between two ranges and, after Select all, those before and after them too.
    /// </summary>
    internal static List<SelectedPiece> SelectedPieces(IReadOnlyList<TextRange> ranges)
    {
        if (ranges.Count == 0 || ranges[0].Content is not { } content)
            return ranges.Select(static range => new SelectedPiece(range)).ToList();

        var isAll = ranges[0].AllOf is not null;
        // Words selected by hand start the selection, whatever comes before them.
        var next = isAll ? 0 : content.IndexOf(ranges[0].Block);
        var pieces = new List<SelectedPiece>(ranges.Count);
        foreach (var range in ranges)
        {
            AddFormulasUntil(content.IndexOf(range.Block, next));
            pieces.Add(new SelectedPiece(range));
            next++;
        }
        if (isAll)
            AddFormulasUntil(content.Count);
        return pieces;

        void AddFormulasUntil(int end)
        {
            pieces.AddRange(content[next..end].OfType<StrataMath>()
                .Select(static formula => new SelectedPiece(default, formula)));
            next = end;
        }
    }

    internal static void SelectAll(Control owner)
    {
        if (FindScopeRoot(owner) is { } root)
            Scopes.GetValue(root, static target => new SelectionScope(target)).SelectAll(owner);
    }

    internal static void PreserveSelection(Control owner) => FindScope(owner)?.RestoreSelection();
    internal static Control GetSelectionRoot(Control owner) => FindScopeRoot(owner) ?? owner;
    internal static bool HasActiveSelection(Control owner) => FindScope(owner)?.HasActiveSelection == true;

    /// <summary>The selectable text blocks inside <paramref name="owner"/>, in reading order.</summary>
    internal static List<SelectableTextBlock> TextBlocksIn(Control owner) => TextBlocks(owner);

    /// <summary>Clears any text selected inside <paramref name="owner"/>, whether the scope tracks it or one block holds it.</summary>
    internal static void ClearSelection(Control owner)
    {
        if (FindScope(owner) is { } scope && scope.ContainsSelection(owner))
            scope.Clear(includeUntracked: true);
        foreach (var block in TextBlocks(owner).Where(HasSelection))
        {
            block.SelectionStart = 0;
            block.SelectionEnd = 0;
        }
    }

    internal static bool ContainsSelection(Control owner)
    {
        var scope = FindScope(owner);
        return scope is not null && scope.ContainsSelection(owner);
    }

    private static SelectionScope? FindScope(Control owner)
    {
        return FindScopeRoot(owner) is { } root && Scopes.TryGetValue(root, out var scope) ? scope : null;
    }

    private static Control? FindScopeRoot(Control owner)
    {
        Control? result = null;
        for (Visual? current = owner; current is not null; current = current.GetVisualParent())
        {
            if (current is Control control && GetIsSelectionScope(control))
                result = control;
        }
        return result;
    }

    private static bool HasSelection(SelectableTextBlock block) =>
        block.SelectionStart != block.SelectionEnd && !string.IsNullOrEmpty(block.SelectedText);

    private static bool IsSelectableSource(Visual source, Control root) =>
        !source.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, root))
            .Any(ancestor => ancestor is TextBox or Button or ToggleButton or Slider);

    private static List<SelectableTextBlock> TextBlocks(Control root) =>
        TextAndFormulasIn(root).OfType<SelectableTextBlock>().ToList();

    /// <summary>The selectable text blocks and the display formulas inside <paramref name="root"/>, in reading order.</summary>
    internal static List<Control> TextAndFormulasIn(Control root) =>
        root.GetVisualDescendants().Prepend(root).OfType<Control>()
            .Where(control => control is SelectableTextBlock or StrataMath { DisplayMode: true, SourceMarkdown: not "" }
                && control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0
                && IsSelectableSource(control, root))
            .ToList();

    private sealed class SelectionScope
    {
        private readonly Control _root;
        private readonly List<TextRange> _selection = new();
        private List<Control>? _content;
        private List<SelectableTextBlock>? _blocks;
        private Point _pressPosition;
        private bool _frameQueued;
        private bool _edgeDrag;
        private TimeSpan? _lastScroll;
        private SelectableTextBlock? _anchor;
        private int _anchorIndex;
        private IPointer? _pointer;
        private Point _pointerPosition;
        private bool _dragging;
        private ScrollViewer? _scroll;

        public SelectionScope(Control root)
        {
            _root = root;
            root.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            root.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            root.AddHandler(InputElement.PointerReleasedEvent, OnNativeReleased, RoutingStrategies.Bubble, handledEventsToo: true);
            root.AddHandler(InputElement.PointerCaptureLostEvent, OnCaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
            root.AddHandler(InputElement.LostFocusEvent, OnLostFocus, RoutingStrategies.Bubble, handledEventsToo: true);
            root.DetachedFromVisualTree += (_, _) => Clear();
            root.DataContextChanged += (_, _) => Clear();
            root.LayoutUpdated += (_, _) => ForgetContent();
        }

        public IReadOnlyList<TextRange> Selection => _selection;
        public bool HasActiveSelection => _pointer is not null || _selection.Count > 0;
        private bool IsActive => ReferenceEquals(FindScope(_root), this);
        private List<Control> Content => _content ??= TextAndFormulasIn(_root);
        private List<SelectableTextBlock> Blocks => _blocks ??= Content.OfType<SelectableTextBlock>().ToList();

        private void ForgetContent()
        {
            _content = null;
            _blocks = null;
        }

        public void OnPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!IsActive || e.Pointer.Type != PointerType.Mouse)
                return;
            var properties = e.GetCurrentPoint(_root).Properties;
            if (properties.IsRightButtonPressed)
            {
                if (_selection.Count == 0)
                    CaptureSelection();
                return;
            }
            if (!properties.IsLeftButtonPressed)
                return;

            var block = e.Source as SelectableTextBlock
                ?? (e.Source as Visual)?.FindAncestorOfType<SelectableTextBlock>();
            if (block is null || !Blocks.Contains(block))
            {
                if (e.Source is Visual source && !source.GetVisualAncestors().Prepend(source)
                        .TakeWhile(ancestor => !ReferenceEquals(ancestor, _root))
                        .Any(ancestor => ancestor is Button or TextBox or MenuItem or ScrollBar))
                    Clear();
                return;
            }

            _pressPosition = _pointerPosition = e.GetPosition(_root);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _anchor is not null)
            {
                _pointer = e.Pointer;
                _dragging = true;
                e.Pointer.Capture(_root);
                UpdateRange(_pointerPosition, block);
                e.Handled = true;
            }
            else
            {
                Clear(includeUntracked: true);
                SetAnchor(block);
                _anchorIndex = IndexAt(block, e.GetPosition(block));
                _pointer = e.Pointer;
            }
            _scroll = FindScrollOwner(block);
        }

        private void OnMoved(object? sender, PointerEventArgs e)
        {
            if (!IsActive || !ReferenceEquals(_pointer, e.Pointer) || _anchor is null
                || !e.GetCurrentPoint(_root).Properties.IsLeftButtonPressed)
                return;
            var position = e.GetPosition(_root);
            if (position == _pointerPosition)
                return;
            _pointerPosition = position;
            var target = ClosestBlock(Blocks, _pointerPosition);
            if (target is not null)
                _scroll = FindScrollOwner(target);
            // A click (including tiny pointer jitter) near a clip is not a drag.
            var movement = position - _pressPosition;
            _edgeDrag |= movement.X * movement.X + movement.Y * movement.Y >= DragThreshold * DragThreshold;
            if (_edgeDrag) QueueScrollFrame();
            if (!_dragging && ReferenceEquals(target, _anchor))
                return;
            _dragging = true;
            e.Pointer.Capture(_root);
            UpdateRange(_pointerPosition, target);
            e.Handled = true;
        }

        private void OnReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!IsActive || !ReferenceEquals(_pointer, e.Pointer) || !_dragging)
                return;
            var position = e.GetPosition(_root);
            var end = ClosestBlock(Blocks, position);
            UpdateRange(position, end);
            e.Handled = true;
            StopDragging();

            var message = _anchor?.FindAncestorOfType<StrataChatMessage>();
            if (message is not null && end is not null
                && _selection.All(range => message.IsVisualAncestorOf(range.Block)))
            {
                var releasePoint = e.GetPosition(end);
                Dispatcher.UIThread.Post(() => message.ShowSelectionReply(end, releasePoint), DispatcherPriority.Background);
            }
        }

        private void OnNativeReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!IsActive || !ReferenceEquals(_pointer, e.Pointer) || e.InitialPressMouseButton != MouseButton.Left)
                return;
            CaptureSelection();
            StopDragging();
        }

        private void OnLostFocus(object? sender, RoutedEventArgs e)
        {
            if (IsActive && _selection.Count > 0 && _pointer is null)
                RestoreSelection();
        }

        private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (ReferenceEquals(_pointer, e.Pointer))
                StopDragging();
        }

        public async void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (!IsActive || e.Source is TextBox)
                return;
            var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.KeyModifiers == command && e.Key == Key.A)
            {
                var message = e.Source as StrataChatMessage
                    ?? (e.Source as Visual)?.FindAncestorOfType<StrataChatMessage>();
                SelectAll(message ?? _root);
                e.Handled = true;
            }
            else if (e.KeyModifiers == command && e.Key == Key.C && GetSelection(_root).Count > 0)
            {
                e.Handled = true;
                try
                {
                    var clipboard = TopLevel.GetTopLevel(_root)?.Clipboard
                        ?? throw new InvalidOperationException("The system clipboard is unavailable.");
                    using var data = ChatClipboardData.CreateRichText(SelectionMarkdown(), _root);
                    await clipboard.SetDataAsync(data);
                }
                catch (Exception error)
                {
                    Logger.TryGet(LogEventLevel.Error, "Clipboard")?.Log(
                        _root, "Could not copy selected text: {Error}", error.Message);
                }
            }
            else if (e.Key == Key.Escape && _selection.Count > 0)
            {
                Clear(includeUntracked: true);
                e.Handled = true;
            }
        }

        private string SelectionMarkdown() => ChatClipboardData.SelectionMarkdown(GetSelection(_root));

        public void SelectAll(Control owner)
        {
            Clear(includeUntracked: true);
            var content = TextAndFormulasIn(owner);
            var blocks = content.OfType<SelectableTextBlock>().ToList();
            if (blocks.Count == 0)
                return;
            blocks[0].Focus();
            SetAnchor(blocks[0]);
            _anchorIndex = 0;
            foreach (var block in blocks)
            {
                var end = TextLength(block);
                block.SelectionStart = 0;
                block.SelectionEnd = end;
                _selection.Add(new TextRange(block, 0, end) { AllOf = owner, Content = content });
            }
        }

        public void RestoreSelection()
        {
            foreach (var range in _selection)
            {
                var length = TextLength(range.Block);
                range.Block.SelectionStart = Math.Clamp(range.Start, 0, length);
                range.Block.SelectionEnd = Math.Clamp(range.End, 0, length);
            }
        }

        public bool ContainsSelection(Control owner) =>
            HasActiveSelection
            && (_anchor is not null && owner.IsVisualAncestorOf(_anchor)
                || _selection.Any(range => owner.IsVisualAncestorOf(range.Block)));

        private void SetAnchor(SelectableTextBlock? block)
        {
            if (_anchor is not null)
                _anchor.DetachedFromVisualTree -= OnAnchorDetached;
            _anchor = block;
            if (_anchor is not null)
                _anchor.DetachedFromVisualTree += OnAnchorDetached;
        }

        private void OnAnchorDetached(object? sender, VisualTreeAttachmentEventArgs e) => Clear();

        private void CaptureSelection()
        {
            _selection.Clear();
            foreach (var block in Blocks.Where(HasSelection))
                _selection.Add(new TextRange(block, block.SelectionStart, block.SelectionEnd) { Content = Content });
        }

        private void UpdateRange(Point position, SelectableTextBlock? target)
        {
            var blocks = Blocks;
            var anchorIndex = _anchor is null ? -1 : blocks.IndexOf(_anchor);
            var targetIndex = target is null ? -1 : blocks.IndexOf(target);
            if (anchorIndex < 0 || targetIndex < 0)
                return;
            var caret = IndexAt(target!, _root.TranslatePoint(position, target!) ?? default);
            var forward = anchorIndex < targetIndex || anchorIndex == targetIndex && _anchorIndex <= caret;
            var first = Math.Min(anchorIndex, targetIndex);
            var last = Math.Max(anchorIndex, targetIndex);
            for (var index = 0; index < blocks.Count; index++)
            {
                if ((index < first || index > last) && HasSelection(blocks[index]))
                {
                    blocks[index].SelectionStart = 0;
                    blocks[index].SelectionEnd = 0;
                }
            }
            _selection.Clear();
            for (var index = first; index <= last; index++)
            {
                var block = blocks[index];
                var start = index == anchorIndex ? _anchorIndex : forward ? 0 : TextLength(block);
                var end = index == targetIndex ? caret : forward ? TextLength(block) : 0;
                block.SelectionStart = Math.Clamp(start, 0, TextLength(block));
                block.SelectionEnd = Math.Clamp(end, 0, TextLength(block));
                if (HasSelection(block))
                    _selection.Add(new TextRange(block, block.SelectionStart, block.SelectionEnd) { Content = Content });
            }
        }

        private SelectableTextBlock? ClosestBlock(List<SelectableTextBlock> blocks, Point position)
        {
            SelectableTextBlock? closest = null;
            var minimum = double.MaxValue;
            foreach (var block in blocks)
            {
                if (HitBounds(block) is not { } bounds)
                    continue;
                var dx = Math.Max(Math.Max(bounds.Left - position.X, 0), position.X - bounds.Right);
                var dy = Math.Max(Math.Max(bounds.Top - position.Y, 0), position.Y - bounds.Bottom);
                var distance = dx * dx + dy * dy;
                if (distance < minimum)
                {
                    minimum = distance;
                    closest = block;
                }
            }
            return closest;
        }

        private Rect? HitBounds(SelectableTextBlock block)
        {
            // RTL ancestors can mirror coordinates; transforming only the origin reverses the bounds.
            if (block.TransformToVisual(_root) is not { } transform)
                return null;
            var bounds = new Rect(block.Bounds.Size).TransformToAABB(transform);
            foreach (var ancestor in block.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, _root)))
            {
                if (!ancestor.ClipToBounds)
                    continue;
                if (ancestor.TransformToVisual(_root) is not { } clipTransform)
                    return null;
                bounds = bounds.Intersect(new Rect(ancestor.Bounds.Size).TransformToAABB(clipTransform));
                if (bounds.Width <= 0 || bounds.Height <= 0)
                    return null;
            }
            return bounds;
        }

        private ScrollViewer? FindScrollOwner(SelectableTextBlock block) =>
            block.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(scroll =>
                scroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
                && scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height)
            ?? _root.FindAncestorOfType<ScrollViewer>();

        private static int IndexAt(SelectableTextBlock block, Point point)
        {
            var hit = block.TextLayout.HitTestPoint(point - new Vector(block.Padding.Left, block.Padding.Top));
            return Math.Clamp(hit.TextPosition, 0, TextLength(block));
        }

        private static int TextLength(SelectableTextBlock block) =>
            block.Inlines is { Count: > 0 } inlines ? inlines.Text?.Length ?? 0 : block.Text?.Length ?? 0;

        private void QueueScrollFrame()
        {
            if (_frameQueued || _scroll is null || TopLevel.GetTopLevel(_root) is not { } top) return;
            _frameQueued = true;
            top.RequestAnimationFrame(AutoScroll);
        }

        private void AutoScroll(TimeSpan now)
        {
            _frameQueued = false;
            if (!_edgeDrag || _pointer is null || _scroll is null || _anchor is null || !_root.IsEffectivelyVisible) return;
            var elapsed = _lastScroll is { } last ? Math.Clamp((now - last).TotalMilliseconds / 16, 0.25, 2) : 1;
            if (_lastScroll.HasValue)
            {
                // The previous frame moved the clip. Read the newly arranged blocks, even
                // when the mouse is stationary and no further PointerMoved event arrives.
                var target = ClosestBlock(Blocks, _pointerPosition);
                UpdateRange(_pointerPosition, target);
                if (target is not null) _scroll = FindScrollOwner(target);
            }
            _lastScroll = null;
            for (var scroll = _scroll; scroll is not null; scroll = scroll.FindAncestorOfType<ScrollViewer>())
            {
                if (_root.TranslatePoint(_pointerPosition, scroll) is not { } position) return;
                var outer = scroll.IsVisualAncestorOf(_root);
                var viewport = outer ? _root as IStrataTranscriptViewport : null;
                var insets = viewport?.ChromeInsets ?? default;
                var height = scroll.Viewport.Height - insets.Top - insets.Bottom;
                if (height <= 0) return;
                var edge = Math.Min(24, height / 2);
                var y = position.Y - insets.Top;
                var delta = y < edge ? Math.Max(-28, (y - edge) / 2)
                    : y > height - edge ? Math.Min(28, (y - height + edge) / 2) : 0;
                var offset = Math.Clamp(scroll.Offset.Y + delta * elapsed, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
                if (Math.Abs(offset - scroll.Offset.Y) < 0.01)
                {
                    if (outer) return;
                    continue;
                }

                _dragging = true;
                _pointer.Capture(_root);
                // A physical content root translates with Offset. A logical panel stays put.
                if (outer && viewport is null) _pointerPosition = _pointerPosition.WithY(_pointerPosition.Y + offset - scroll.Offset.Y);
                _lastScroll = now;
                scroll.Offset = scroll.Offset.WithY(offset);
                QueueScrollFrame();
                return;
            }
        }

        private void StopDragging()
        {
            _lastScroll = null;
            _edgeDrag = false;
            var pointer = _pointer;
            _pointer = null;
            _scroll = null;
            _dragging = false;
            if (pointer is not null && _root is IStrataTranscriptViewport) _root.InvalidateMeasure();
            if (ReferenceEquals(pointer?.Captured, _root))
                pointer.Capture(null);
        }

        public void Clear(bool includeUntracked = false)
        {
            StopDragging();
            if (_selection.Count > 0 && _root is IStrataTranscriptViewport) _root.InvalidateMeasure();
            foreach (var range in _selection)
            {
                range.Block.SelectionStart = 0;
                range.Block.SelectionEnd = 0;
            }
            _selection.Clear();
            SetAnchor(null);
            if (includeUntracked)
            {
                foreach (var block in Blocks.Where(HasSelection))
                {
                    block.SelectionStart = 0;
                    block.SelectionEnd = 0;
                }
            }
            ForgetContent();
        }
    }
}
