using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>
/// Controls desktop selection scopes and touch/pen text selection.
/// </summary>
public sealed partial class StrataTextSelection
{
    private const double DragThreshold = 4;
    private static readonly ConditionalWeakTable<SelectableTextBlock, GuardState> States = new();

    public static readonly AttachedProperty<bool> IsTouchSelectionEnabledProperty =
        AvaloniaProperty.RegisterAttached<StrataTextSelection, StyledElement, bool>(
            "IsTouchSelectionEnabled",
            true,
            inherits: true);

    static StrataTextSelection()
    {
        IsSelectionScopeProperty.Changed.AddClassHandler<Control>(
            static (control, _) => UpdateSelectionScope(control));
        IsTouchSelectionEnabledProperty.Changed.AddClassHandler<SelectableTextBlock>(
            static (textBlock, _) => Update(textBlock));
        IsLongPressSelectionEnabledProperty.Changed.AddClassHandler<SelectableTextBlock>(
            static (textBlock, _) => Update(textBlock));
        RegisterTouchSelectionDismissal();
    }

    private StrataTextSelection()
    {
    }

    public static bool GetIsTouchSelectionEnabled(StyledElement element) =>
        element.GetValue(IsTouchSelectionEnabledProperty);

    public static void SetIsTouchSelectionEnabled(StyledElement element, bool value) =>
        element.SetValue(IsTouchSelectionEnabledProperty, value);

    private static void Update(SelectableTextBlock textBlock)
    {
        var state = States.GetValue(textBlock, static target => new GuardState(target));
        var longPress = GetIsLongPressSelectionEnabled(textBlock);
        state.IsLongPressEnabled = longPress;
        // Long-press selection replaces dragging a selection out with a finger: a swipe always scrolls.
        state.SetSuppressing(!GetIsTouchSelectionEnabled(textBlock) || longPress);
    }

    private sealed class GuardState
    {
        private readonly SelectableTextBlock _textBlock;
        private IPointer? _pointer;
        private Point _origin;
        private bool _dragging;
        private bool _isSuppressing;
        private IDisposable? _hold;
        private bool _isLongPressEnabled;

        public GuardState(SelectableTextBlock textBlock) => _textBlock = textBlock;

        /// <summary>A long press (or a double tap, or a right click) selects the word under it, as phones do.</summary>
        public bool IsLongPressEnabled
        {
            get => _isLongPressEnabled;
            set
            {
                if (_isLongPressEnabled == value)
                    return;

                _isLongPressEnabled = value;
                if (value)
                {
                    // A long press here selects; Avalonia's own hold would also ask for a context menu (a table's, say).
                    _textBlock.SetValue(InputElement.IsHoldingEnabledProperty, false);
                    _textBlock.AddHandler(
                        InputElement.ContextRequestedEvent,
                        OnContextRequested,
                        RoutingStrategies.Tunnel);
                }
                else
                {
                    _textBlock.ClearValue(InputElement.IsHoldingEnabledProperty);
                    _textBlock.RemoveHandler(InputElement.ContextRequestedEvent, OnContextRequested);
                }
            }
        }

        public void SetSuppressing(bool suppress)
        {
            if (_isSuppressing == suppress)
                return;

            _isSuppressing = suppress;
            if (suppress)
            {
                _textBlock.AddHandler(
                    InputElement.PointerPressedEvent,
                    OnPointerPressed,
                    RoutingStrategies.Tunnel,
                    handledEventsToo: true);
                _textBlock.AddHandler(
                    InputElement.PointerPressedEvent,
                    OnPointerPressedByBlock,
                    RoutingStrategies.Bubble,
                    handledEventsToo: true);
                _textBlock.AddHandler(
                    InputElement.PointerMovedEvent,
                    OnPointerMoved,
                    RoutingStrategies.Tunnel,
                    handledEventsToo: true);
                _textBlock.AddHandler(
                    InputElement.PointerReleasedEvent,
                    OnPointerReleased,
                    RoutingStrategies.Tunnel,
                    handledEventsToo: true);
                _textBlock.AddHandler(
                    InputElement.PointerCaptureLostEvent,
                    OnPointerCaptureLost,
                    RoutingStrategies.Direct,
                    handledEventsToo: true);
                ClearSelection();
                return;
            }

            _textBlock.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
            _textBlock.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressedByBlock);
            _textBlock.RemoveHandler(InputElement.PointerMovedEvent, OnPointerMoved);
            _textBlock.RemoveHandler(InputElement.PointerReleasedEvent, OnPointerReleased);
            _textBlock.RemoveHandler(InputElement.PointerCaptureLostEvent, OnPointerCaptureLost);
            ResetPointer();
        }

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Pointer.Type is not (PointerType.Touch or PointerType.Pen))
                return;

            CancelHold();
            _pointer = e.Pointer;
            _origin = e.GetPosition(_textBlock);
            _dragging = false;
            if (!TouchSession.Holds(_textBlock))
                ClearSelection();
            if (IsLongPressEnabled && e.Pointer.IsPrimary && e.GetCurrentPoint(_textBlock).Properties.IsLeftButtonPressed)
                StartHold();
        }

        /// <summary>After the block's own press handling, which moves its caret and so drops any selection in it.</summary>
        private void OnPointerPressedByBlock(object? sender, PointerPressedEventArgs e)
        {
            if (e.Pointer.Type is not (PointerType.Touch or PointerType.Pen) || !ReferenceEquals(e.Pointer, _pointer))
                return;

            if (IsLongPressEnabled && e.ClickCount == 2)
            {
                // A double tap selects the word, as a long press does, without growing it.
                CancelHold();
                if (TouchSession.BeginWord(_textBlock, _origin, dragPointer: null))
                    ResetPointer();
            }
            else if (TouchSession.Holds(_textBlock))
            {
                TouchSession.Active!.Repaint();
            }
        }

        private void OnPointerMoved(object? sender, PointerEventArgs e)
        {
            if (!ReferenceEquals(_pointer, e.Pointer))
                return;

            var position = e.GetPosition(_textBlock);
            var dx = position.X - _origin.X;
            var dy = position.Y - _origin.Y;
            var distance = (dx * dx) + (dy * dy);
            if (distance > HoldSlop * HoldSlop)
                CancelHold();
            _dragging |= distance >= DragThreshold * DragThreshold;
            if (_dragging && !TouchSession.Holds(_textBlock))
                ClearSelection();

            // A finger never drags a selection out of text: a swipe scrolls, and selecting starts with a long press.
            e.Handled = true;
        }

        private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!ReferenceEquals(_pointer, e.Pointer))
                return;

            CancelHold();
            if (_dragging)
            {
                if (!TouchSession.Holds(_textBlock))
                    ClearSelection();
                e.Handled = true;
            }

            ResetPointer();
        }

        private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (!ReferenceEquals(_pointer, e.Pointer))
                return;

            // The scroller took the finger: this is a scroll, not a long press.
            CancelHold();
            if (!TouchSession.Holds(_textBlock))
                ClearSelection();
            ResetPointer();
        }

        private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            // A right click (the simulator, a desktop browser) does what a long press does: it hands the words to the
            // bar of actions, what the mouse already selected or else the word under it.
            if (e.Handled || !e.TryGetPosition(_textBlock, out var point))
                return;

            if (TouchSession.BeginAtPointer(_textBlock, point))
                e.Handled = true;
        }

        private void StartHold()
        {
            var platformDelay = Application.Current?.PlatformSettings?.HoldWaitDuration ?? MinimumHoldDelay;
            var delay = LongPressDelayOverride
                        ?? (platformDelay > MinimumHoldDelay ? platformDelay : MinimumHoldDelay);
            _hold = DispatcherTimer.RunOnce(OnHold, delay, DispatcherPriority.Input);
        }

        private void OnHold()
        {
            _hold = null;
            if (_pointer is not { } pointer || !_textBlock.IsAttachedToVisualTree() || !_textBlock.IsEffectivelyVisible)
                return;

            // The finger stays down: it now grows the selection by words until it lifts.
            if (TouchSession.BeginWord(_textBlock, _origin, pointer))
                ResetPointer();
        }

        private void CancelHold()
        {
            _hold?.Dispose();
            _hold = null;
        }

        private void ClearSelection()
        {
            var length = _textBlock.Text?.Length ?? 0;
            var caret = Math.Clamp(Math.Min(_textBlock.SelectionStart, _textBlock.SelectionEnd), 0, length);
            _textBlock.SelectionStart = caret;
            _textBlock.SelectionEnd = caret;
        }

        private void ResetPointer()
        {
            CancelHold();
            _pointer = null;
            _dragging = false;
        }
    }
}
