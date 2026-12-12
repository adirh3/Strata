using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

public sealed class StrataTranscriptViewportChangedEventArgs : EventArgs
{
    public StrataTranscriptViewportChangedEventArgs(
        double verticalOffset,
        double viewportHeight,
        double extentHeight,
        bool isPinnedToBottom,
        double distanceFromBottom)
    {
        VerticalOffset = verticalOffset;
        ViewportHeight = viewportHeight;
        ExtentHeight = extentHeight;
        IsPinnedToBottom = isPinnedToBottom;
        DistanceFromBottom = distanceFromBottom;
    }

    public double VerticalOffset { get; }
    public double ViewportHeight { get; }
    public double ExtentHeight { get; }
    public bool IsPinnedToBottom { get; }
    public double DistanceFromBottom { get; }
}

/// <summary>
/// Full chat shell: a scrollable transcript area stacked above a docked composer,
/// with an optional header row and presence indicator. Provides smart auto-scroll
/// that pauses when the user scrolls up to read history.
/// Also aligns transcript message roles (User/Assistant/System/Tool) based on the shell flow direction.
/// </summary>
/// <remarks>
/// <para><b>XAML usage:</b></para>
/// <code>
/// &lt;controls:StrataChatShell IsOnline="True" PresenceText="Online"&gt;
///     &lt;controls:StrataChatShell.Header&gt;
///         &lt;TextBlock Text="Support Chat" FontWeight="Bold" /&gt;
///     &lt;/controls:StrataChatShell.Header&gt;
///     &lt;controls:StrataChatShell.Transcript&gt;
///         &lt;StackPanel Spacing="12"&gt;
///             &lt;!-- StrataChatMessage items here --&gt;
///         &lt;/StackPanel&gt;
///     &lt;/controls:StrataChatShell.Transcript&gt;
///     &lt;controls:StrataChatShell.Composer&gt;
///         &lt;controls:StrataChatComposer /&gt;
///     &lt;/controls:StrataChatShell.Composer&gt;
/// &lt;/controls:StrataChatShell&gt;
/// </code>
/// <para>Call <see cref="ScrollToEnd"/> during streaming to follow the tail while the
/// shell is in follow mode. Call <see cref="JumpToLatest"/> when the user explicitly
/// wants to return to the newest content.</para>
/// <para><b>Template parts:</b> PART_Root (Border), PART_LayoutRoot (Grid), PART_HeaderChrome (Border),
/// PART_TranscriptHost (Border), PART_ComposerHost (Border), PART_TranscriptScroll (ScrollViewer),
/// PART_ScrollContent (Border), PART_HeaderPresenter (ContentPresenter), PART_PresenceDot (Border),
/// PART_PresencePill (Border), PART_ScrollToBottomHost (Panel),
/// PART_ScrollToBottomButton (Button – scroll-to-bottom action),
/// PART_ScrollToBottomBackdrop (StrataBackdropBlur – optional frost, hidden by default),
/// PART_NewContentDot (Border – pulsing badge on the scroll-to-bottom button),
/// PART_TranscriptRail (StrataTranscriptRail – the scrollbar's replacement when ShowsTranscriptRail is set).</para>
/// <para><b>Pseudo-classes:</b> :online, :offline, :has-header, :has-presence, :scrolling,
/// :scrolled-away, :show-scroll-to-bottom, :has-new-content, :pulse-new-content, :chrome-overlay,
/// :header-overlay, :content-under-header, :content-under-composer, :transcript-rail.</para>
/// </remarks>
public class StrataChatShell : TemplatedControl
{
    private const int ScrollingVisualCooldownMs = 140;
    private const double UserScrollDeltaThreshold = 0.05;
    private const double LayoutShiftDeltaTolerance = 0.2;

    private ScrollViewer? _scrollViewer;
    private Panel? _transcriptPanel;
    private ItemsControl? _transcriptItemsControl;
    private INotifyCollectionChanged? _transcriptCollection;
    private readonly ChatScrollPolicy _scrollPolicy = new();
    private bool _isProgrammaticScroll;
    private bool _alignmentQueued;
    private bool _scrollQueued;
    private long _queuedScrollGeneration;
    private bool _viewportCompensationQueued;
    private long _viewportCompensationGeneration;
    private double _pendingViewportCompensation;
    private int _programmaticScrollReleaseVersion;
    private bool _forceFullAlignment = true;
    private int _lastAlignedMessageCount;
    private readonly DispatcherTimer _scrollingStateTimer;
    private DateTime _lastScrollActivityUtc;
    private bool _isTranscriptScrolling;
    private Button? _scrollToBottomButton;
    private bool _hasNewContent;
    private bool _isContentUnderComposer;
    private Control? _headerChrome;
    private Control? _composerHost;
    private Control? _scrollContent;
    private Control? _scrollToBottomHost;
    private ScrollBar? _verticalScrollBar;
    private ScrollContentPresenter? _scrollContentPresenter;
    private StrataTranscriptRail? _transcriptRail;
    private double _topChromeInset;
    private double _bottomChromeInset;


    /// <summary>Optional header content displayed at the top of the shell.</summary>
    public static readonly StyledProperty<object?> HeaderProperty =
        AvaloniaProperty.Register<StrataChatShell, object?>(nameof(Header));

    /// <summary>Scrollable transcript content hosted inside the shell's ScrollViewer.</summary>
    public static readonly StyledProperty<object?> TranscriptProperty =
        AvaloniaProperty.Register<StrataChatShell, object?>(nameof(Transcript));

    /// <summary>Composer content docked at the bottom (typically a StrataChatComposer).</summary>
    public static readonly StyledProperty<object?> ComposerProperty =
        AvaloniaProperty.Register<StrataChatShell, object?>(nameof(Composer));

    /// <summary>Whether the agent/service is online. Drives the presence dot colour.</summary>
    public static readonly StyledProperty<bool> IsOnlineProperty =
        AvaloniaProperty.Register<StrataChatShell, bool>(nameof(IsOnline), true);

    /// <summary>Text shown next to the presence dot (e.g. "Online", "Away").</summary>
    public static readonly StyledProperty<string> PresenceTextProperty =
        AvaloniaProperty.Register<StrataChatShell, string>(nameof(PresenceText), string.Empty);

    /// <summary>
    /// Whether the agent is actively streaming a response. When true and the user
    /// is scrolled away, the scroll-to-bottom button shows a pulsing accent badge.
    /// </summary>
    public static readonly StyledProperty<bool> IsStreamingProperty =
        AvaloniaProperty.Register<StrataChatShell, bool>(nameof(IsStreaming));

    /// <summary>
    /// Read-only indicator that new content is available below the current scroll
    /// position — either because the agent is streaming or new messages arrived
    /// while the user was scrolled away.
    /// </summary>
    public static readonly DirectProperty<StrataChatShell, bool> HasNewContentProperty =
        AvaloniaProperty.RegisterDirect<StrataChatShell, bool>(
            nameof(HasNewContent), o => o.HasNewContent);

    /// <summary>
    /// Read-only mirror of <c>:content-under-composer</c>: true while scrolled history passes behind a
    /// floating composer. Lets chrome that floats outside the shell — a host's own composer layer —
    /// frost only when there is something beneath it.
    /// </summary>
    public static readonly DirectProperty<StrataChatShell, bool> IsContentUnderComposerProperty =
        AvaloniaProperty.RegisterDirect<StrataChatShell, bool>(
            nameof(IsContentUnderComposer), o => o.IsContentUnderComposer);

    /// <summary>
    /// Runs the transcript edge to edge underneath the header and composer, which then float above it.
    /// The scroll content keeps measured margins so it rests clear of both chrome hosts, while scrolled
    /// content passes behind them. Hosts style the chrome (typically translucent glass) using the
    /// <c>:content-under-header</c> and <c>:content-under-composer</c> pseudo-classes.
    /// </summary>
    public static readonly StyledProperty<bool> ExtendsTranscriptBehindChromeProperty =
        AvaloniaProperty.Register<StrataChatShell, bool>(nameof(ExtendsTranscriptBehindChrome));

    /// <summary>
    /// Runs the transcript underneath the header only, leaving the composer docked in its own row. Use it
    /// when the header floats as glass but the composer keeps its own edge. The scroll content rests clear
    /// of the header, scrolled content passes behind it, and <c>:content-under-header</c> reports when
    /// there is something to frost. <see cref="ExtendsTranscriptBehindChrome"/> takes precedence.
    /// </summary>
    public static readonly StyledProperty<bool> ExtendsTranscriptBehindHeaderProperty =
        AvaloniaProperty.Register<StrataChatShell, bool>(nameof(ExtendsTranscriptBehindHeader));

    /// <summary>
    /// Replaces the transcript's scrollbar with <see cref="StrataTranscriptRail"/>: a slim thumb that, hovered,
    /// maps the places <see cref="TranscriptMarksRequested"/> supplies (such as the user's messages), previews
    /// the one nearest the pointer and lands on it when clicked (<see cref="TranscriptMarkInvoked"/>).
    /// </summary>
    public static readonly StyledProperty<bool> ShowsTranscriptRailProperty =
        AvaloniaProperty.Register<StrataChatShell, bool>(nameof(ShowsTranscriptRail));

    /// <summary>
    /// How far below a floating header the reading line sits: where the rail's jumps (and a host's own)
    /// land a place, and what the rail's thumb reads by. A host whose header frosts the transcript just
    /// below it sets this past the frost, so a landed place is never under it.
    /// </summary>
    public static readonly StyledProperty<double> ReadingLineGapProperty =
        AvaloniaProperty.Register<StrataChatShell, double>(nameof(ReadingLineGap), 8d);

    static StrataChatShell()
    {
        IsOnlineProperty.Changed.AddClassHandler<StrataChatShell>((c, _) => c.OnIsOnlineChanged());
        ExtendsTranscriptBehindChromeProperty.Changed.AddClassHandler<StrataChatShell>((c, _) =>
        {
            c.UpdateOverlayPseudoClasses();
            c.UpdateChromeInsets();
        });
        ExtendsTranscriptBehindHeaderProperty.Changed.AddClassHandler<StrataChatShell>((c, _) =>
        {
            c.UpdateOverlayPseudoClasses();
            c.UpdateChromeInsets();
        });
        HeaderProperty.Changed.AddClassHandler<StrataChatShell>((c, _) =>
            c.PseudoClasses.Set(":has-header", c.Header is not null));
        ShowsTranscriptRailProperty.Changed.AddClassHandler<StrataChatShell>((c, _) =>
            c.PseudoClasses.Set(":transcript-rail", c.ShowsTranscriptRail));
        ReadingLineGapProperty.Changed.AddClassHandler<StrataChatShell>((c, _) => c.ApplyRailInsets());
        PresenceTextProperty.Changed.AddClassHandler<StrataChatShell>((c, _) => c.OnPresenceTextChanged());
        IsStreamingProperty.Changed.AddClassHandler<StrataChatShell>((c, _) => c.UpdateHasNewContent());
        TranscriptProperty.Changed.AddClassHandler<StrataChatShell>((c, _) =>
        {
            c._lastAlignedMessageCount = 0;
            c.ConfigureAlignmentSubscription();
            c.ScheduleApplyTranscriptAlignment(forceFull: true);
        });
    }

    public StrataChatShell()
    {
        _scrollingStateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(80),
        };
        _scrollingStateTimer.Tick += OnScrollingStateTimerTick;
    }

    public object? Header { get => GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public object? Transcript { get => GetValue(TranscriptProperty); set => SetValue(TranscriptProperty, value); }
    public object? Composer { get => GetValue(ComposerProperty); set => SetValue(ComposerProperty, value); }
    public bool IsOnline { get => GetValue(IsOnlineProperty); set => SetValue(IsOnlineProperty, value); }
    public string PresenceText { get => GetValue(PresenceTextProperty); set => SetValue(PresenceTextProperty, value); }
    public bool IsStreaming { get => GetValue(IsStreamingProperty); set => SetValue(IsStreamingProperty, value); }
    public bool ExtendsTranscriptBehindChrome
    {
        get => GetValue(ExtendsTranscriptBehindChromeProperty);
        set => SetValue(ExtendsTranscriptBehindChromeProperty, value);
    }
    public bool ExtendsTranscriptBehindHeader
    {
        get => GetValue(ExtendsTranscriptBehindHeaderProperty);
        set => SetValue(ExtendsTranscriptBehindHeaderProperty, value);
    }

    /// <inheritdoc cref="ShowsTranscriptRailProperty"/>
    public bool ShowsTranscriptRail
    {
        get => GetValue(ShowsTranscriptRailProperty);
        set => SetValue(ShowsTranscriptRailProperty, value);
    }

    /// <inheritdoc cref="ReadingLineGapProperty"/>
    public double ReadingLineGap
    {
        get => GetValue(ReadingLineGapProperty);
        set => SetValue(ReadingLineGapProperty, value);
    }

    /// <summary>The reading line's distance from the top of the transcript's viewport (see <see cref="ReadingLineGap"/>).</summary>
    public double ReadingLineInset => _topChromeInset + Math.Max(0, ReadingLineGap);

    private bool OverlaysHeader => ExtendsTranscriptBehindChrome || ExtendsTranscriptBehindHeader;
    public event EventHandler<StrataTranscriptViewportChangedEventArgs>? TranscriptViewportChanged;
    public event Action? JumpToLatestRequested;

    /// <summary>
    /// Asks for the transcript's marks: the places <see cref="StrataTranscriptRail"/> maps. Raised only while
    /// the rail is open or dragged — when it opens, and when the transcript's layout changes meanwhile.
    /// </summary>
    public event EventHandler<StrataTranscriptMarksRequestedEventArgs>? TranscriptMarksRequested;

    /// <summary>
    /// Raised when the reader picks a mark on the rail. A host that lands the place itself sets
    /// <see cref="StrataTranscriptMarkInvokedEventArgs.Handled"/>; otherwise the shell scrolls the mark's
    /// position to the reading line.
    /// </summary>
    public event EventHandler<StrataTranscriptMarkInvokedEventArgs>? TranscriptMarkInvoked;

    /// <summary>Tells an open rail that the transcript changed, so it reads its marks again.</summary>
    public void InvalidateTranscriptMarks() => _transcriptRail?.InvalidateMarks();

    /// <summary>The rail, while the template provides one (see <see cref="ShowsTranscriptRail"/>).</summary>
    public StrataTranscriptRail? TranscriptRail => _transcriptRail;

    /// <summary>
    /// True when the user is scrolled away and new content exists below (streaming or new messages).
    /// </summary>
    public bool HasNewContent
    {
        get => _hasNewContent;
        private set => SetAndRaise(HasNewContentProperty, ref _hasNewContent, value);
    }

    /// <inheritdoc cref="IsContentUnderComposerProperty"/>
    public bool IsContentUnderComposer
    {
        get => _isContentUnderComposer;
        private set => SetAndRaise(IsContentUnderComposerProperty, ref _isContentUnderComposer, value);
    }

    public bool IsFollowingTail => _scrollPolicy.IsFollowingTail;
    public long ScrollGeneration => _scrollPolicy.Generation;
    public ScrollViewer? TranscriptScrollViewer => _scrollViewer;
    public double VerticalOffset => _scrollViewer?.Offset.Y ?? 0d;
    public double ViewportHeight => _scrollViewer?.Viewport.Height ?? 0d;
    public double ExtentHeight => _scrollViewer?.Extent.Height ?? 0d;
    public double CurrentDistanceFromBottom => _scrollViewer is null ? 0d : DistanceFromBottom(_scrollViewer);
    public bool IsPinnedToBottom => IsFollowingTail
        && CurrentDistanceFromBottom <= ChatScrollPolicy.DefaultBottomTolerance;

    /// <summary>
    /// How much of the transcript's top a floating header covers (zero when the header is docked).
    /// Hosts that scroll to content by offset place it below this.
    /// </summary>
    public double TopChromeInset => _topChromeInset;

    /// <summary>
    /// The part of the transcript's viewport that the floating header and composer leave uncovered, in
    /// <paramref name="relativeTo"/>'s coordinates; null when <paramref name="content"/> is not in the transcript.
    /// A touch selection keeps its handles and bar inside it.
    /// </summary>
    internal Rect? GetUnobscuredTranscriptBounds(Visual content, Visual relativeTo)
    {
        if (_scrollViewer is not { } scroller
            || !scroller.IsVisualAncestorOf(content)
            || scroller.TransformToVisual(relativeTo) is not { } transform)
            return null;

        var size = scroller.Bounds.Size;
        var top = Math.Clamp(_topChromeInset, 0, size.Height);
        var bottom = Math.Clamp(_bottomChromeInset, 0, size.Height - top);
        return new Rect(0, top, size.Width, size.Height - top - bottom).TransformToAABB(transform);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        DetachTemplatePartHandlers();

        _scrollViewer = e.NameScope.Find<ScrollViewer>("PART_TranscriptScroll");
        _scrollToBottomButton = e.NameScope.Find<Button>("PART_ScrollToBottomButton");
        _headerChrome = e.NameScope.Find<Control>("PART_HeaderChrome");
        _composerHost = e.NameScope.Find<Control>("PART_ComposerHost");
        _scrollContent = e.NameScope.Find<Control>("PART_ScrollContent");
        _scrollToBottomHost = e.NameScope.Find<Control>("PART_ScrollToBottomHost");
        _verticalScrollBar = null;
        _scrollContentPresenter = null;
        _transcriptRail = e.NameScope.Find<StrataTranscriptRail>("PART_TranscriptRail");
        _transcriptRail?.Attach(this, _scrollViewer);
        _topChromeInset = 0;
        _bottomChromeInset = 0;

        AttachTemplatePartHandlers();

        _scrollingStateTimer.Stop();
        SetTranscriptScrollingState(false);

        ConfigureAlignmentSubscription();

        // Apply all pseudo-classes once; targeted handlers maintain them afterwards.
        var online = IsOnline;
        PseudoClasses.Set(":online", online);
        PseudoClasses.Set(":offline", !online);
        PseudoClasses.Set(":has-header", Header is not null);
        PseudoClasses.Set(":has-presence", !string.IsNullOrWhiteSpace(PresenceText));
        PseudoClasses.Set(":scrolled-away", !IsFollowingTail);
        PseudoClasses.Set(":transcript-rail", ShowsTranscriptRail);
        UpdateOverlayPseudoClasses();
        UpdateScrollToBottomButtonVisibility();
        UpdateChromeInsets();
        ApplyRailInsets();

        UpdateHasNewContent();
        ScheduleApplyTranscriptAlignment(forceFull: true);
        NotifyTranscriptLayoutChanged();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scrollingStateTimer.Tick -= OnScrollingStateTimerTick;
        _scrollingStateTimer.Tick += OnScrollingStateTimerTick;
        AttachTemplatePartHandlers();
        ConfigureAlignmentSubscription();
        Dispatcher.UIThread.Post(() =>
        {
            UpdateScrollToBottomButtonVisibility();
            UpdateHasNewContent();
            ApplyTranscriptAlignment(forceFull: true);
        }, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachTemplatePartHandlers();

        _scrollingStateTimer.Tick -= OnScrollingStateTimerTick;
        _scrollingStateTimer.Stop();
        SetTranscriptScrollingState(false);
        UnsubscribeTranscriptPanel();
        base.OnDetachedFromVisualTree(e);
    }

    private void AttachTemplatePartHandlers()
    {
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer.ScrollChanged += OnScrollChanged;
            _scrollViewer.RemoveHandler(InputElement.PointerWheelChangedEvent, OnUserWheelScroll);
            _scrollViewer.AddHandler(InputElement.PointerWheelChangedEvent, OnUserWheelScroll, RoutingStrategies.Bubble, handledEventsToo: true);
            _scrollViewer.RemoveHandler(InputElement.PointerPressedEvent, OnTranscriptPointerPressed);
            _scrollViewer.AddHandler(InputElement.PointerPressedEvent, OnTranscriptPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
            _scrollViewer.RemoveHandler(InputElement.KeyDownEvent, OnTranscriptKeyDown);
            _scrollViewer.AddHandler(InputElement.KeyDownEvent, OnTranscriptKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            _scrollViewer.RemoveHandler(InputElement.ScrollGestureEvent, OnTranscriptScrollGesture);
            _scrollViewer.AddHandler(InputElement.ScrollGestureEvent, OnTranscriptScrollGesture, RoutingStrategies.Bubble, handledEventsToo: true);
            _scrollViewer.TemplateApplied -= OnTranscriptScrollTemplateApplied;
            _scrollViewer.TemplateApplied += OnTranscriptScrollTemplateApplied;
        }

        if (_scrollContent is not null)
        {
            _scrollContent.RemoveHandler(RequestBringIntoViewEvent, OnTranscriptBringIntoView);
            _scrollContent.AddHandler(RequestBringIntoViewEvent, OnTranscriptBringIntoView);
            _scrollContent.RemoveHandler(InputElement.KeyDownEvent, OnTranscriptPageKeyDown);
            _scrollContent.AddHandler(InputElement.KeyDownEvent, OnTranscriptPageKeyDown);
        }

        if (_scrollToBottomButton is not null)
        {
            _scrollToBottomButton.Click -= OnScrollToBottomButtonClick;
            _scrollToBottomButton.Click += OnScrollToBottomButtonClick;
        }

        if (_headerChrome is not null)
        {
            _headerChrome.SizeChanged -= OnChromeSizeChanged;
            _headerChrome.SizeChanged += OnChromeSizeChanged;
            _headerChrome.PropertyChanged -= OnChromePropertyChanged;
            _headerChrome.PropertyChanged += OnChromePropertyChanged;
        }

        if (_composerHost is not null)
        {
            _composerHost.SizeChanged -= OnChromeSizeChanged;
            _composerHost.SizeChanged += OnChromeSizeChanged;
            _composerHost.PropertyChanged -= OnChromePropertyChanged;
            _composerHost.PropertyChanged += OnChromePropertyChanged;
        }
    }

    private void DetachTemplatePartHandlers()
    {
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer.RemoveHandler(InputElement.PointerWheelChangedEvent, OnUserWheelScroll);
            _scrollViewer.RemoveHandler(InputElement.PointerPressedEvent, OnTranscriptPointerPressed);
            _scrollViewer.RemoveHandler(InputElement.KeyDownEvent, OnTranscriptKeyDown);
            _scrollViewer.RemoveHandler(InputElement.ScrollGestureEvent, OnTranscriptScrollGesture);
            _scrollViewer.TemplateApplied -= OnTranscriptScrollTemplateApplied;
        }

        if (_scrollContent is not null)
        {
            _scrollContent.RemoveHandler(RequestBringIntoViewEvent, OnTranscriptBringIntoView);
            _scrollContent.RemoveHandler(InputElement.KeyDownEvent, OnTranscriptPageKeyDown);
        }

        if (_scrollToBottomButton is not null)
            _scrollToBottomButton.Click -= OnScrollToBottomButtonClick;

        if (_headerChrome is not null)
        {
            _headerChrome.SizeChanged -= OnChromeSizeChanged;
            _headerChrome.PropertyChanged -= OnChromePropertyChanged;
        }

        if (_composerHost is not null)
        {
            _composerHost.SizeChanged -= OnChromeSizeChanged;
            _composerHost.PropertyChanged -= OnChromePropertyChanged;
        }
    }

    private void OnChromeSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateChromeInsets();

    private void OnChromePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
            UpdateChromeInsets();
    }

    /// <summary>A full chrome overlay includes the header, so it wins over a header-only one.</summary>
    private void UpdateOverlayPseudoClasses()
    {
        PseudoClasses.Set(":chrome-overlay", ExtendsTranscriptBehindChrome);
        PseudoClasses.Set(":header-overlay", ExtendsTranscriptBehindHeader && !ExtendsTranscriptBehindChrome);
    }

    /// <summary>
    /// Keeps the scroll content clear of floating chrome at rest. A taller header (a status banner,
    /// say) moves the reader's content down with it unless the reader is following the tail, so the
    /// visible position is compensated; a taller composer (keyboard, chips) re-pins a following tail
    /// through the ordinary extent-change path.
    /// </summary>
    private void UpdateChromeInsets()
    {
        if (!OverlaysHeader)
        {
            if (_topChromeInset != 0 || _bottomChromeInset != 0)
            {
                _topChromeInset = 0;
                _bottomChromeInset = 0;
                _scrollContent?.ClearValue(MarginProperty);
                _scrollToBottomHost?.ClearValue(MarginProperty);
                ApplyScrollBarInsets();
            }

            UpdateChromeContentState();
            return;
        }

        var top = _headerChrome is { IsVisible: true } header ? header.Bounds.Height : 0d;
        var bottom = ExtendsTranscriptBehindChrome && _composerHost is { IsVisible: true } composer
            ? composer.Bounds.Height
            : 0d;
        var topDelta = top - _topChromeInset;
        if (Math.Abs(topDelta) > ChatScrollPolicy.FractionalEpsilon
            || Math.Abs(bottom - _bottomChromeInset) > ChatScrollPolicy.FractionalEpsilon)
        {
            _topChromeInset = top;
            _bottomChromeInset = bottom;
            if (_scrollContent is not null)
                _scrollContent.Margin = new Thickness(0, top, 0, bottom);
            if (_scrollToBottomHost is not null)
            {
                _scrollToBottomHost.ClearValue(MarginProperty);
                var resting = _scrollToBottomHost.Margin;
                _scrollToBottomHost.Margin = new Thickness(
                    resting.Left, resting.Top, resting.Right, resting.Bottom + bottom);
            }

            ApplyScrollBarInsets();
            if (Math.Abs(topDelta) > ChatScrollPolicy.FractionalEpsilon && !IsFollowingTail)
                CompensateForContentAbove(topDelta);
        }

        UpdateChromeContentState();
    }

    /// <summary>
    /// Keeps the scrollbar clear of floating chrome. The hosts take taps on their empty space, so a
    /// thumb beneath them could be seen but not grabbed.
    /// </summary>
    private void ApplyScrollBarInsets()
    {
        ApplyRailInsets();
        if (_verticalScrollBar is not { } bar)
            return;

        bar.ClearValue(MarginProperty);
        if (_topChromeInset <= 0 && _bottomChromeInset <= 0)
            return;

        var resting = bar.Margin;
        bar.Margin = new Thickness(
            resting.Left, resting.Top + _topChromeInset, resting.Right, resting.Bottom + _bottomChromeInset);
    }

    private void OnTranscriptScrollTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        _verticalScrollBar = e.NameScope.Find<ScrollBar>("PART_VerticalScrollBar");
        // Themes may name a plain presenter so; only a scroll presenter takes the wheel.
        _scrollContentPresenter = e.NameScope.Find("PART_ContentPresenter") as ScrollContentPresenter;
        ApplyScrollBarInsets();
    }

    /// <summary>
    /// Keeps the rail between floating chrome, like the scrollbar, and tells it where the reading line is.
    /// </summary>
    private void ApplyRailInsets()
    {
        if (_transcriptRail is not { } rail)
            return;

        rail.Margin = new Thickness(0, _topChromeInset, 0, _bottomChromeInset);
        rail.ReadingInset = ReadingLineInset;
    }

    /// <summary>The marks the rail maps, in transcript order (see <see cref="TranscriptMarksRequested"/>).</summary>
    internal IReadOnlyList<StrataTranscriptMark> CollectTranscriptMarks()
    {
        if (TranscriptMarksRequested is not { } handler)
            return Array.Empty<StrataTranscriptMark>();

        var args = new StrataTranscriptMarksRequestedEventArgs();
        handler(this, args);
        if (args.Marks.Count == 0)
            return Array.Empty<StrataTranscriptMark>();

        var marks = new List<StrataTranscriptMark>(args.Marks.Count);
        foreach (var mark in args.Marks)
        {
            if (mark is not null && double.IsFinite(mark.Position))
                marks.Add(mark);
        }

        // A stable sort: places at the same position keep the host's order.
        return marks.OrderBy(static mark => mark.Position).ToArray();
    }

    /// <summary>The reader scrolls with the rail: like a scrollbar press, it leaves the tail.</summary>
    internal void BeginRailScroll() => BeginUserScrollInput(leavesTail: true);

    /// <summary>Lands the place the reader picked on the rail: the host's way, or by its position.</summary>
    internal void InvokeTranscriptMark(StrataTranscriptMark mark)
    {
        var args = new StrataTranscriptMarkInvokedEventArgs(mark);
        TranscriptMarkInvoked?.Invoke(this, args);
        if (args.Handled)
            return;

        PreserveViewport();
        ScrollToVerticalOffset(mark.Position - ReadingLineInset);
    }

    /// <summary>
    /// Scrolls the transcript for a wheel turned over the rail, which sits outside the scroller: the event
    /// is raised again on the scroller's presenter, so it scrolls, and is observed, exactly as over the
    /// transcript itself.
    /// </summary>
    internal bool ForwardWheelToTranscript(PointerWheelEventArgs e)
    {
        if (_scrollContentPresenter is not { } presenter || TopLevel.GetTopLevel(presenter) is not { } root)
            return false;

        presenter.RaiseEvent(new PointerWheelEventArgs(
            presenter,
            e.Pointer,
            root,
            e.GetPosition(root),
            e.Timestamp,
            e.Properties,
            e.KeyModifiers,
            e.Delta)
        {
            RoutedEvent = InputElement.PointerWheelChangedEvent,
        });
        return true;
    }

    /// <summary>
    /// Lands content brought into view clear of floating chrome: the scroller moves a target to the
    /// viewport's edge, which an overlaid header or composer covers.
    /// </summary>
    private void OnTranscriptBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (_topChromeInset <= 0 && _bottomChromeInset <= 0)
            return;

        var target = e.TargetRect;
        e.TargetRect = new Rect(target.X, target.Y - _topChromeInset, target.Width,
            target.Height + _topChromeInset + _bottomChromeInset);
    }

    /// <summary>
    /// Pages by what floating chrome leaves visible. The scroller pages by its whole viewport, which
    /// would carry the lines at a page's edge under the header or composer.
    /// </summary>
    private void OnTranscriptPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.PageUp or Key.PageDown) || e.KeyModifiers != KeyModifiers.None
            || _scrollViewer is not { } scroller || _topChromeInset + _bottomChromeInset <= 0)
        {
            return;
        }

        var page = Math.Max(0d, scroller.Viewport.Height - _topChromeInset - _bottomChromeInset);
        var maxOffset = Math.Max(0d, scroller.Extent.Height - scroller.Viewport.Height);
        var offset = scroller.Offset.Y + (e.Key == Key.PageDown ? page : -page);
        scroller.Offset = scroller.Offset.WithY(Math.Clamp(offset, 0d, maxOffset));
        e.Handled = true;
    }

    /// <summary>
    /// Publishes whether scrolled content currently sits behind each floating chrome host, so glass
    /// only appears (and only spends GPU time) when there is something behind it to frost. A following
    /// tail rests clear of the composer even while streaming growth briefly precedes the scroll.
    /// </summary>
    private void UpdateChromeContentState()
    {
        var hasScroll = _scrollViewer is not null;
        PseudoClasses.Set(":content-under-header",
            OverlaysHeader && hasScroll && _topChromeInset > 0 && _scrollViewer!.Offset.Y > 0.5);
        var underComposer = ExtendsTranscriptBehindChrome && hasScroll && _bottomChromeInset > 0 && !IsFollowingTail
            && DistanceFromBottom(_scrollViewer!) > ChatScrollPolicy.DefaultBottomTolerance;
        PseudoClasses.Set(":content-under-composer", underComposer);
        IsContentUnderComposer = underComposer;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FlowDirectionProperty)
            ScheduleApplyTranscriptAlignment(forceFull: true);
    }

    private void OnIsOnlineChanged()
    {
        var online = IsOnline;
        PseudoClasses.Set(":online", online);
        PseudoClasses.Set(":offline", !online);
    }

    private void OnPresenceTextChanged()
    {
        PseudoClasses.Set(":has-presence", !string.IsNullOrWhiteSpace(PresenceText));
    }

    private void ConfigureAlignmentSubscription()
    {
        UnsubscribeTranscriptPanel();

        _transcriptPanel = Transcript as Panel;

        if (_transcriptPanel?.Children is INotifyCollectionChanged panelChildren)
        {
            _transcriptCollection = panelChildren;
            _transcriptCollection.CollectionChanged += OnTranscriptChildrenChanged;
            return;
        }

        _transcriptItemsControl = Transcript as ItemsControl;
        if (_transcriptItemsControl?.Items is INotifyCollectionChanged itemCollection)
        {
            _transcriptCollection = itemCollection;
            _transcriptCollection.CollectionChanged += OnTranscriptChildrenChanged;
        }
    }

    private void UnsubscribeTranscriptPanel()
    {
        if (_transcriptCollection is not null)
            _transcriptCollection.CollectionChanged -= OnTranscriptChildrenChanged;

        _transcriptCollection = null;
        _transcriptPanel = null;
        _transcriptItemsControl = null;
    }

    private void OnTranscriptChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var currentCount = _transcriptPanel?.Children.Count
            ?? _transcriptItemsControl?.Items.Count
            ?? 0;

        // Only incremental alignment when items are appended at the end.
        var forceFull = e.Action != NotifyCollectionChangedAction.Add
            || e.NewStartingIndex < 0
            || e.NewStartingIndex < _lastAlignedMessageCount
            || currentCount < _lastAlignedMessageCount;
        var isEndAppend = e.Action == NotifyCollectionChangedAction.Add
            && e.NewItems is { Count: > 0 }
            && e.NewStartingIndex >= 0
            && e.NewStartingIndex + e.NewItems.Count == currentCount;

        ScheduleApplyTranscriptAlignment(forceFull);

        if (_isTranscriptScrolling)
        {
            if (e.Action == NotifyCollectionChangedAction.Add && AreAllControls(e.NewItems))
                ApplyScrollingStateToItems(e.NewItems, isScrolling: true);
        }

        if (isEndAppend)
            NotifyTranscriptContentChanged();

        Dispatcher.UIThread.Post(UpdateScrollToBottomButtonVisibility, DispatcherPriority.Loaded);
    }

    private void ScheduleApplyTranscriptAlignment(bool forceFull = false)
    {
        if (forceFull)
            _forceFullAlignment = true;

        if (_alignmentQueued) return;
        _alignmentQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _alignmentQueued = false;
            ApplyTranscriptAlignment(_forceFullAlignment);
            _forceFullAlignment = false;
        }, DispatcherPriority.Loaded);
    }

    private void ApplyTranscriptAlignment(bool forceFull)
    {
        var panel = Transcript as Panel;

        if (panel is not null)
        {
            var childCount = panel.Children.Count;
            if (forceFull || _lastAlignedMessageCount > childCount)
            {
                foreach (var child in panel.Children)
                    AlignMessagesInNode(child);
            }
            else
            {
                for (var i = _lastAlignedMessageCount; i < childCount; i++)
                    AlignMessagesInNode(panel.Children[i]);
            }

            _lastAlignedMessageCount = childCount;
            return;
        }

        var itemsControl = Transcript as ItemsControl;
        if (itemsControl is not null)
        {
            var itemCount = itemsControl.Items.Count;
            if (forceFull || _lastAlignedMessageCount > itemCount)
            {
                for (var i = 0; i < itemCount; i++)
                    AlignMessagesInNode(itemsControl.ContainerFromIndex(i) ?? itemsControl.Items[i]);
            }
            else
            {
                for (var i = _lastAlignedMessageCount; i < itemCount; i++)
                    AlignMessagesInNode(itemsControl.ContainerFromIndex(i) ?? itemsControl.Items[i]);
            }

            _lastAlignedMessageCount = itemCount;
            return;
        }

        ApplyAlignmentRecursive(Transcript);
        _lastAlignedMessageCount = 0;
    }

    private void AlignMessagesInNode(object? node)
    {
        if (node is null)
            return;

        if (node is StrataChatMessage message)
        {
            ApplyAlignment(message);
            return;
        }

        if (node is ContentControl contentControl)
        {
            AlignMessagesInNode(contentControl.Content);
            return;
        }

        if (node is Decorator decorator)
        {
            AlignMessagesInNode(decorator.Child);
            return;
        }

        if (node is Panel panel)
        {
            foreach (var child in panel.Children)
                AlignMessagesInNode(child);
        }
    }

    private static void ApplyAlignment(StrataChatMessage message)
    {
        var alignment = message.Role switch
        {
            StrataChatRole.User => HorizontalAlignment.Right,
            StrataChatRole.Assistant => HorizontalAlignment.Left,
            StrataChatRole.System => HorizontalAlignment.Left,
            StrataChatRole.Tool => HorizontalAlignment.Left,
            _ => HorizontalAlignment.Stretch
        };

        var maxWidth = message.Role switch
        {
            StrataChatRole.User => 560d,
            StrataChatRole.Assistant => 760d,
            StrataChatRole.System => 760d,
            StrataChatRole.Tool => 760d,
            _ => double.PositiveInfinity
        };

        if (message.HorizontalAlignment != alignment)
            message.HorizontalAlignment = alignment;

        if (message.MaxWidth != maxWidth)
            message.MaxWidth = maxWidth;
    }

    /// <summary>
    /// Walks the transcript tree and applies alignment directly, avoiding
    /// the intermediate list allocation that CollectTranscriptMessages used.
    /// </summary>
    private static void ApplyAlignmentRecursive(object? node)
    {
        if (node is null)
            return;

        if (node is StrataChatMessage message)
        {
            ApplyAlignment(message);
            return;
        }

        if (node is ContentControl contentControl)
        {
            ApplyAlignmentRecursive(contentControl.Content);
            return;
        }

        if (node is Decorator decorator)
        {
            ApplyAlignmentRecursive(decorator.Child);
            return;
        }

        if (node is Panel panel)
        {
            foreach (var child in panel.Children)
                ApplyAlignmentRecursive(child);

            return;
        }

        if (node is ItemsControl itemsControl)
        {
            for (var i = 0; i < itemsControl.Items.Count; i++)
                ApplyAlignmentRecursive(itemsControl.ContainerFromIndex(i) ?? itemsControl.Items[i]);
        }
    }

    /// <summary>
    /// Scrolls transcript to the bottom. Call this during streaming/generation.
    /// Respects user scroll-away: if the user scrolled up, this is a no-op
    /// until <see cref="ResetAutoScroll"/> is called.
    /// Coalesced: multiple calls within the same frame produce one scroll.
    /// </summary>
    public void ScrollToEnd() => NotifyTranscriptContentChanged();

    /// <summary>
    /// Re-enters follow-tail mode and jumps to the newest visible content.
    /// Use this for explicit user intent such as sending a message or tapping
    /// the scroll-to-bottom button.
    /// </summary>
    public void JumpToLatest()
    {
        ExecuteScrollDecision(_scrollPolicy.RequestRevealSentMessage());
        RefreshScrollPolicyState();
    }

    /// <summary>
    /// Re-enters follow-tail mode without forcing an immediate scroll.
    /// </summary>
    public void EnterFollowTailMode()
    {
        _scrollPolicy.EnterFollowMode();
        RefreshScrollPolicyState();
    }

    /// <summary>
    /// Leaves follow mode for explicit navigation to older content.
    /// </summary>
    public void PreserveViewport()
    {
        _scrollPolicy.PreserveViewport();
        RefreshScrollPolicyState();
    }

    /// <summary>
    /// Starts a deterministic chat-open landing at the bottom.
    /// </summary>
    public void RequestInitialBottom()
    {
        ExecuteScrollDecision(_scrollPolicy.RequestInitialBottom());
        RefreshScrollPolicyState();
    }

    /// <summary>
    /// Reports newly arrived transcript content. Follows only when the reader is already following.
    /// </summary>
    public void NotifyTranscriptContentChanged()
    {
        ExecuteScrollDecision(_scrollPolicy.OnContentChanged(CaptureMetrics(), markAsUnseen: true));
        RefreshScrollPolicyState();
    }

    /// <summary>
    /// Reports layout-only growth such as streaming measurement, resizing, or virtualization.
    /// </summary>
    public void NotifyTranscriptLayoutChanged()
    {
        ExecuteScrollDecision(_scrollPolicy.OnContentChanged(CaptureMetrics(), markAsUnseen: false));
        RefreshScrollPolicyState();
    }

    /// <summary>
    /// Preserves the reader's visual position when content strictly above the viewport changes height.
    /// </summary>
    public void CompensateForContentAbove(double delta)
    {
        ExecuteScrollDecision(_scrollPolicy.OnContentAboveViewportResized(delta));
    }

    private void ExecuteScrollDecision(ChatScrollDecision decision)
    {
        switch (decision.Action)
        {
            case ChatScrollAction.ScrollToBottom:
                QueueScrollToEnd(decision.Generation);
                break;
            case ChatScrollAction.CompensateViewport:
                QueueViewportCompensation(decision);
                break;
        }
    }

    private void QueueScrollToEnd(long generation)
    {
        if (_scrollViewer is null || generation != _scrollPolicy.Generation || !IsFollowingTail)
            return;

        _queuedScrollGeneration = generation;
        if (_scrollQueued)
            return;

        _scrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollQueued = false;
            var queuedGeneration = _queuedScrollGeneration;
            if (!CanApplyFollowDecision(queuedGeneration))
                return;

            ApplyProgrammaticScroll(static scrollViewer => scrollViewer.ScrollToEnd());

            Dispatcher.UIThread.Post(() =>
            {
                if (!CanApplyFollowDecision(queuedGeneration))
                    return;

                ApplyProgrammaticScroll(static scrollViewer => scrollViewer.ScrollToEnd());
                _scrollPolicy.OnBottomLanded(CaptureMetrics());
                RefreshScrollPolicyState();
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Render);
    }

    private void QueueViewportCompensation(ChatScrollDecision decision)
    {
        if (decision.Generation != _scrollPolicy.Generation || IsFollowingTail)
            return;

        if (!_viewportCompensationQueued
            || _viewportCompensationGeneration != decision.Generation)
        {
            _pendingViewportCompensation = 0d;
            _viewportCompensationGeneration = decision.Generation;
        }

        _pendingViewportCompensation += decision.OffsetDelta;
        if (_viewportCompensationQueued)
            return;

        _viewportCompensationQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _viewportCompensationQueued = false;
            var delta = _pendingViewportCompensation;
            _pendingViewportCompensation = 0d;

            if (_scrollViewer is null
                || _viewportCompensationGeneration != _scrollPolicy.Generation
                || IsFollowingTail
                || Math.Abs(delta) < ChatScrollPolicy.FractionalEpsilon)
            {
                return;
            }

            var maxOffset = Math.Max(0d, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
            var targetOffset = Math.Clamp(_scrollViewer.Offset.Y + delta, 0d, maxOffset);
            ApplyProgrammaticScroll(scrollViewer =>
                scrollViewer.Offset = scrollViewer.Offset.WithY(targetOffset));
        }, DispatcherPriority.Loaded);
    }

    private bool CanApplyFollowDecision(long generation) =>
        _scrollViewer is not null
        && generation == _scrollPolicy.Generation
        && IsFollowingTail;

    private void ApplyProgrammaticScroll(Action<ScrollViewer> apply)
    {
        if (_scrollViewer is null)
            return;

        _isProgrammaticScroll = true;
        var releaseVersion = ++_programmaticScrollReleaseVersion;
        apply(_scrollViewer);
        UpdateScrollToBottomButtonVisibility();
        RaiseTranscriptViewportChanged();

        Dispatcher.UIThread.Post(() =>
        {
            if (releaseVersion == _programmaticScrollReleaseVersion)
                _isProgrammaticScroll = false;
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Resets the user-scrolled-away flag so auto-scroll resumes.
    /// Call this when the user sends a new message.
    /// </summary>
    public void ResetAutoScroll() => EnterFollowTailMode();

    public void ScrollToVerticalOffset(double verticalOffset)
    {
        TryScrollToVerticalOffset(verticalOffset, _scrollPolicy.Generation);
    }

    public bool TryScrollToVerticalOffset(double verticalOffset, long expectedGeneration)
    {
        if (_scrollViewer is null || expectedGeneration != _scrollPolicy.Generation)
            return false;

        var maxOffset = Math.Max(0d, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
        var clampedOffset = Math.Clamp(verticalOffset, 0d, maxOffset);

        ApplyProgrammaticScroll(scrollViewer =>
            scrollViewer.Offset = scrollViewer.Offset.WithY(clampedOffset));
        return true;
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_scrollViewer is null)
            return;

        UpdateScrollToBottomButtonVisibility();
        UpdateChromeContentState();
        // The initial Render/Loaded landing can precede markdown measurement or a composer's
        // height transition. Follow the resulting geometry even if Offset did not change, and
        // do not mistake a viewport expansion's upward clamp for the reader leaving the tail.
        // Real upward input has already left follow mode and invalidated queued generations.
        if (IsFollowingTail
            && (Math.Abs(e.ExtentDelta.Y) > UserScrollDeltaThreshold
                || Math.Abs(e.ViewportDelta.Y) > UserScrollDeltaThreshold))
        {
            if (CurrentDistanceFromBottom > ChatScrollPolicy.FractionalEpsilon)
                NotifyTranscriptLayoutChanged();
            RaiseTranscriptViewportChanged();
            return;
        }

        if (_isProgrammaticScroll)
        {
            RaiseTranscriptViewportChanged();
            return;
        }

        var offsetDeltaY = Math.Abs(e.OffsetDelta.Y);
        if (offsetDeltaY < UserScrollDeltaThreshold)
            return;

        // Ignore extent-driven anchor shifts caused by streaming/layout growth.
        if (IsLikelyLayoutDrivenOffsetChange(e, offsetDeltaY))
            return;

        MarkTranscriptScrollingActive();
        _scrollPolicy.OnUserScroll(CaptureMetrics(), e.OffsetDelta.Y);
        RefreshScrollPolicyState();
        RaiseTranscriptViewportChanged();
    }

    private void OnUserWheelScroll(object? sender, PointerWheelEventArgs e)
    {
        BeginUserScrollInput(leavesTail: e.Delta.Y > 0);
    }

    private void OnTranscriptPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsScrollbarInteraction(e.Source))
            return;

        BeginUserScrollInput(leavesTail: true);
    }

    private void OnTranscriptKeyDown(object? sender, KeyEventArgs e)
    {
        var isPageScroll = e.Key is Key.PageUp or Key.PageDown;
        var isScrollbarScroll = IsScrollbarInteraction(e.Source)
            && e.Key is Key.Up or Key.Down or Key.Home or Key.End;
        if (!isPageScroll && !isScrollbarScroll)
            return;

        BeginUserScrollInput(leavesTail: e.Key is Key.PageUp or Key.Up or Key.Home);
    }

    private void OnTranscriptScrollGesture(object? sender, ScrollGestureEventArgs e)
    {
        BeginUserScrollInput(leavesTail: e.Delta.Y < -ChatScrollPolicy.FractionalEpsilon);
    }

    private void BeginUserScrollInput(bool leavesTail)
    {
        _programmaticScrollReleaseVersion++;
        _isProgrammaticScroll = false;
        MarkTranscriptScrollingActive();
        _scrollPolicy.OnUserInput(leavesTail);
        RefreshScrollPolicyState();
    }

    private void MarkTranscriptScrollingActive()
    {
        _lastScrollActivityUtc = DateTime.UtcNow;

        if (!_isTranscriptScrolling)
            SetTranscriptScrollingState(true);

        if (!_scrollingStateTimer.IsEnabled)
            _scrollingStateTimer.Start();
    }

    private void OnScrollingStateTimerTick(object? sender, EventArgs e)
    {
        if (!_isTranscriptScrolling)
        {
            _scrollingStateTimer.Stop();
            return;
        }

        if ((DateTime.UtcNow - _lastScrollActivityUtc).TotalMilliseconds < ScrollingVisualCooldownMs)
            return;

        _scrollingStateTimer.Stop();
        SetTranscriptScrollingState(false);
    }

    private void SetTranscriptScrollingState(bool isScrolling)
    {
        if (_isTranscriptScrolling == isScrolling)
            return;

        _isTranscriptScrolling = isScrolling;
        PseudoClasses.Set(":scrolling", isScrolling);
        ApplyTranscriptScrollingState(isScrolling);
    }

    private void ApplyTranscriptScrollingState(bool isScrolling)
    {
        // Walk children and set IsHostScrolling on each StrataChatMessage.
        // The handler avoids pseudo-class changes (which trigger InvalidateMeasure)
        // and only toggles IsHitTestVisible on the message bubble.
        var itemsControl = Transcript as ItemsControl;
        if (itemsControl is not null)
        {
            if (itemsControl.ItemsPanelRoot is Panel itemsHostPanel)
            {
                foreach (var child in itemsHostPanel.Children)
                {
                    ReleaseScrollingRenderHint(child);
                    if (!TryApplyScrollingStateFlatScan(child, isScrolling))
                        ApplyScrollingStateRecursive(child, isScrolling);
                }
                return;
            }
            return;
        }

        if (Transcript is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                ReleaseScrollingRenderHint(child);
                if (!TryApplyScrollingStateFlatScan(child, isScrolling))
                    ApplyScrollingStateRecursive(child, isScrolling);
            }
            return;
        }

        ApplyScrollingStateRecursive(Transcript, isScrolling);
    }

    // NOTE: transcript containers must never be given a BitmapCache.
    //
    // Rasterizing each visible container into a cached bitmap while the transcript scrolls looks like
    // a win, but on Windows every cached visual becomes a composition-level offscreen render target
    // (Avalonia's ServerCompositionVisualCache -> CreateOffscreenRenderTarget). With the Skia OpenGL
    // backend (ANGLE by default, and WGL) that lands in GlSkiaGpu.TryCreateSurface -> FboSkiaSurface,
    // which allocates raw GL objects (texture + stencil renderbuffer) that are unbudgeted — invisible
    // to SkiaOptions.MaxGpuResourceSizeBytes — and have no finalizer. The transcript re-sizes and
    // re-hints its containers continuously while scrolling, so those surfaces churned faster than they
    // were reclaimed and leaked GPU/committed memory at roughly 20 MB/s: a 3-minute scroll took the
    // process from 14 MB to 3.8 GB of GPU memory with the managed heap completely flat. That is what
    // eventually killed the app, either as an OutOfMemoryException on the compositor thread or as an
    // access violation inside gr_direct_context_flush_and_submit once a GPU allocation failed.
    //
    // Measurement also showed the cache was never actually buying responsiveness: with it removed the
    // transcript-scroll UI latency improved across the board (p95 44.0 -> 37.4 ms, p99 86.3 -> 68.2 ms,
    // worst stall 785.8 -> 332.4 ms, jank frames 34 -> 14, freezes 9 -> 4). Scroll simplification is
    // handled by StrataChatMessage.IsHostScrolling instead, which costs no GPU memory.
    private static void ReleaseScrollingRenderHint(Control container)
    {
        if (container.CacheMode is not null)
            container.CacheMode = null;
    }

    /// <summary>
    /// Fast non-recursive scan for StrataChatMessage inside a single container.
    /// Handles the common case of ContentPresenter wrapping a message control
    /// without the overhead of a full recursive tree walk.
    /// </summary>
    private static bool TryApplyScrollingStateFlatScan(Control container, bool isScrolling)
    {
        // Direct message
        if (container is StrataChatMessage message)
        {
            if (message.IsHostScrolling != isScrolling)
                message.IsHostScrolling = isScrolling;
            return true;
        }

        // ContentPresenter wrapping a message (ItemsControl container)
        if (container is ContentPresenter cp)
        {
            if (cp.Content is StrataChatMessage cpMsg)
            {
                if (cpMsg.IsHostScrolling != isScrolling)
                    cpMsg.IsHostScrolling = isScrolling;
                return true;
            }
            // Content might be a non-message control (StrataThink, etc.) — skip
            return false;
        }

        return false;
    }

    private static void ApplyScrollingStateToItems(IList? items, bool isScrolling)
    {
        if (items is null || items.Count == 0)
            return;

        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is Control control)
            {
                ReleaseScrollingRenderHint(control);
                if (TryApplyScrollingStateFlatScan(control, isScrolling))
                    continue;
            }

            ApplyScrollingStateRecursive(items[i], isScrolling);
        }
    }

    private static bool AreAllControls(IList? items)
    {
        if (items is null || items.Count == 0)
            return false;

        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not Control)
                return false;
        }

        return true;
    }

    private static void ApplyScrollingStateRecursive(object? node, bool isScrolling)
    {
        if (node is null)
            return;

        if (node is StrataChatMessage message)
        {
            if (message.IsHostScrolling != isScrolling)
                message.IsHostScrolling = isScrolling;
            return;
        }

        if (node is ContentControl contentControl)
        {
            ApplyScrollingStateRecursive(contentControl.Content, isScrolling);
            return;
        }

        if (node is Decorator decorator)
        {
            ApplyScrollingStateRecursive(decorator.Child, isScrolling);
            return;
        }

        if (node is Panel panel)
        {
            foreach (var child in panel.Children)
                ApplyScrollingStateRecursive(child, isScrolling);
        }
    }

    private static bool IsLikelyLayoutDrivenOffsetChange(ScrollChangedEventArgs e, double absoluteOffsetDeltaY)
    {
        var extentDeltaY = Math.Abs(e.ExtentDelta.Y);
        if (extentDeltaY < UserScrollDeltaThreshold)
            return false;

        var viewportDeltaY = Math.Abs(e.ViewportDelta.Y);
        if (viewportDeltaY > UserScrollDeltaThreshold)
            return false;

        return Math.Abs(absoluteOffsetDeltaY - extentDeltaY) <= LayoutShiftDeltaTolerance;
    }

    private static double DistanceFromBottom(ScrollViewer scrollViewer)
    {
        return Math.Max(0d, scrollViewer.Extent.Height - scrollViewer.Viewport.Height - scrollViewer.Offset.Y);
    }

    private void UpdateScrollToBottomButtonVisibility()
    {
        var shouldShow = _scrollViewer is not null
            && DistanceFromBottom(_scrollViewer) > ChatScrollPolicy.DefaultBottomTolerance;

        PseudoClasses.Set(":show-scroll-to-bottom", shouldShow);
    }

    private void RaiseTranscriptViewportChanged()
    {
        if (_scrollViewer is null)
            return;

        TranscriptViewportChanged?.Invoke(
            this,
            new StrataTranscriptViewportChangedEventArgs(
                _scrollViewer.Offset.Y,
                _scrollViewer.Viewport.Height,
                _scrollViewer.Extent.Height,
                IsPinnedToBottom,
                DistanceFromBottom(_scrollViewer)));
    }

    private static bool IsScrollbarInteraction(object? source)
    {
        if (source is not Control control)
            return false;

        return control is ScrollBar or Thumb or Track or RepeatButton
            || control.FindAncestorOfType<ScrollBar>() is not null
            || control.FindAncestorOfType<Thumb>() is not null
            || control.FindAncestorOfType<Track>() is not null;
    }

    private ChatScrollMetrics CaptureMetrics()
    {
        return _scrollViewer is null
            ? new ChatScrollMetrics(0d, 0d, 0d)
            : new ChatScrollMetrics(
                _scrollViewer.Offset.Y,
                _scrollViewer.Extent.Height,
                _scrollViewer.Viewport.Height);
    }

    private void RefreshScrollPolicyState()
    {
        PseudoClasses.Set(":scrolled-away", !IsFollowingTail);
        UpdateHasNewContent();
        UpdateChromeContentState();
    }

    /// <summary>
    /// Re-evaluates whether the scroll-to-bottom badge should be visible.
    /// True when the user is scrolled away AND either streaming or unseen messages exist.
    /// The badge pulses only while actively streaming; it shows as a static dot
    /// for unseen content when streaming has ended.
    /// </summary>
    private void UpdateHasNewContent()
    {
        var hasNew = !IsFollowingTail && (_scrollPolicy.HasUnseenContent || IsStreaming);

        PseudoClasses.Set(":has-new-content", hasNew);
        PseudoClasses.Set(":pulse-new-content", hasNew && IsStreaming);

        HasNewContent = hasNew;
    }

    private void OnScrollToBottomButtonClick(object? sender, RoutedEventArgs e)
    {
        if (JumpToLatestRequested is not null)
        {
            JumpToLatestRequested.Invoke();
            return;
        }

        JumpToLatest();
    }

}
