using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading.Tasks;

namespace StrataTheme.Controls;

public readonly record struct StrataMarkdownDiagnosticsSnapshot(
    long InstanceCount,
    long RebuildCount,
    long FullParseCount,
    long IncrementalParseCount,
    long PlainTextFastPathCount,
    long ParsedBlockCount,
    long ControlCreateCount,
    long TableRenderCount,
    long TableReuseCount,
    long TableRowCount,
    long TableCellCount,
    long TotalRebuildTicks)
{
    public double TotalRebuildMilliseconds => TotalRebuildTicks * 1000d / Stopwatch.Frequency;

    public double AverageRebuildMilliseconds => RebuildCount == 0
        ? 0
        : TotalRebuildMilliseconds / RebuildCount;

    public static StrataMarkdownDiagnosticsSnapshot operator -(
        StrataMarkdownDiagnosticsSnapshot after,
        StrataMarkdownDiagnosticsSnapshot before) => new(
            after.InstanceCount - before.InstanceCount,
            after.RebuildCount - before.RebuildCount,
            after.FullParseCount - before.FullParseCount,
            after.IncrementalParseCount - before.IncrementalParseCount,
            after.PlainTextFastPathCount - before.PlainTextFastPathCount,
            after.ParsedBlockCount - before.ParsedBlockCount,
            after.ControlCreateCount - before.ControlCreateCount,
            after.TableRenderCount - before.TableRenderCount,
            after.TableReuseCount - before.TableReuseCount,
            after.TableRowCount - before.TableRowCount,
            after.TableCellCount - before.TableCellCount,
            after.TotalRebuildTicks - before.TotalRebuildTicks);
}

/// <summary>
/// Lightweight markdown renderer. Supports headings, bullet lists, paragraphs,
/// inline links and images, and fenced code blocks with syntax highlighting (via TextMate).
/// </summary>
/// <remarks>
/// <para><b>XAML usage (standalone card):</b></para>
/// <code>
/// &lt;controls:StrataMarkdown Markdown="## Hello\nSome **text** here."
///                            ShowTitle="True" Title="Response" /&gt;
/// </code>
/// <para><b>XAML usage (inline in a chat message):</b></para>
/// <code>
/// &lt;controls:StrataMarkdown Markdown="{Binding Text}" IsInline="True" /&gt;
/// </code>
/// </remarks>
public partial class StrataMarkdown : ContentControl
{
    /// <summary>
    /// A line of markdown text is this many times its font size tall. Paragraphs, headings and list items
    /// that follow one another read as one text, a blank line of this height apart.
    /// </summary>
    public const double TextLineHeightRatio = 1.52;

    /// <summary>The space between markdown's blocks: a text, a table, a code block, a quote.</summary>
    public const double BlockSpacing = 10;

    // ── Cached static layout values to avoid repeated heap allocations ──
    private static readonly Thickness BulletDotMargin = new(0, 7, 0, 0);
    private static readonly CornerRadius BulletDotCornerRadius = new(2.5);
    private static readonly Thickness ZeroThickness = new(0);
    private static readonly Thickness HrMargin = new(0, 4, 0, 4);

    private Border? _surface;
    private TextBlock? _title;
    private readonly StackPanel _contentHost;
    private IBrush? _inlineCodeBrush;
    private IBrush? _linkBrush;
    private readonly Dictionary<Run, string> _linkRuns = new();
    private string _lastThemeVariant = string.Empty;
    private double _bodyFontSize = 14;
    private readonly Dictionary<string, StrataChart> _chartCache = new();
    private readonly HashSet<string> _chartKeysUsed = new();
    private readonly Dictionary<string, StrataMermaid> _diagramCache = new();
    private readonly HashSet<string> _diagramKeysUsed = new();
    private Border? _chartPlaceholder;

    private readonly Dictionary<string, StrataConfidence> _confidenceCache = new();
    private readonly HashSet<string> _confidenceKeysUsed = new();

    private readonly Dictionary<string, StrataFork> _comparisonCache = new();
    private readonly HashSet<string> _comparisonKeysUsed = new();

    private readonly Dictionary<string, StrataCard> _cardCache = new();
    private readonly HashSet<string> _cardKeysUsed = new();

    private readonly Dictionary<string, Control> _sourcesCache = new();
    private readonly HashSet<string> _sourcesKeysUsed = new();

    private readonly Dictionary<string, MarkdownTableView> _tableCache = new();
    private readonly HashSet<string> _tableKeysUsed = new();

    private static long _diagnosticInstanceCount;
    private static long _diagnosticRebuildCount;
    private static long _diagnosticFullParseCount;
    private static long _diagnosticIncrementalParseCount;
    private static long _diagnosticPlainTextFastPathCount;
    private static long _diagnosticParsedBlockCount;
    private static long _diagnosticControlCreateCount;
    private static long _diagnosticTableRenderCount;
    private static long _diagnosticTableReuseCount;
    private static long _diagnosticTableRowCount;
    private static long _diagnosticTableCellCount;
    private static long _diagnosticTotalRebuildTicks;

    private Border? _blockPlaceholder;

    // ── Cached shared objects ──
    private static readonly Lazy<Cursor> HandCursorLazy = new(() => new Cursor(StandardCursorType.Hand));

    // ── Block group merging ──
    // Consecutive same-kind text blocks are merged into a single SelectableTextBlock
    // to reduce control count. Each MdBlockGroup describes a run of blocks rendered
    // by one control.
    private readonly record struct MdBlockGroup(int StartIndex, int Count, MdBlockKind Kind, int Level);

    private readonly List<MdBlockGroup> _groupListA = new();
    private readonly List<MdBlockGroup> _groupListB = new();
    private List<MdBlockGroup> _previousGroups;

    // ── Incremental state ──
    private readonly List<MdBlock> _blockListA = new();
    private readonly List<MdBlock> _blockListB = new();
    private List<MdBlock> _previousBlocks;
    private string? _previousMarkdownNormalized;
    private int _previousMarkdownLength;
    private FlowDirection? _renderedFlowDirection;

    // ── Rebuild debouncing for rapid streaming ──
    private bool _rebuildQueued;
    private System.Threading.CancellationTokenSource? _rebuildDelayCts;
    private DateTime _lastRebuildAtUtc;

    // Tracks whether this control is currently in the visual tree. When RetainContentOnDetach is
    // set, a detached control stays alive and bound (e.g. the transcript bubbles of a backgrounded
    // chat), so a streaming/finishing update would otherwise parse + syntax-highlight on the UI
    // thread while off-screen and freeze the foreground chat. Parsing is deferred until reattach.
    private bool _isAttachedToVisualTree;
    private bool _rebuildDeferredWhileHidden;

    // ── Reusable buffers to avoid per-rebuild allocations ──
    private readonly List<string> _evictBuffer = new();
    private readonly MarkdownParser _parser = new();
    // Text without any of these has no markdown in it; lists ("- ", "1. ") and rules ("---") need theirs too.
    private static readonly SearchValues<char> MarkdownMarkers = SearchValues.Create("`#*_[|>~-0123456789");
    private static readonly Regex PlainTextMarkdownBlockPattern = new(
        @"(^|\n)\s{0,3}(#{1,6}\s+|[-*+]\s+|\d+\.\s+|>(?=[^\r\n])|```|~~~|[-*]\s+\[([ xX])\]\s+|\[\^[^\]\s]+\]:)",
        RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex PlainTextMarkdownInlinePattern = new(
        @"(\[[^\]\r\n]+\]\([^)\r\n]+\)|!\[[^\]\r\n]*\]\([^)\r\n]+\)|`[^`\r\n]+`|\*\*[^*\r\n]+\*\*|__[^_\r\n]+__|~~[^~\r\n]+~~|(?<!\w)_[^_\r\n]+_(?!\w))",
        RegexOptions.Compiled);
    private static readonly Regex PlainTextMarkdownTablePattern = new(
        @"^\s*\|?.+\|.+\n\s*\|?\s*:?-{3,}",
        RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex PlainTextMarkdownRulePattern = new(
        @"(^|\n)\s{0,3}([-*_])(?:\s*\2){2,}\s*(\n|$)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>Markdown source text. The control re-renders whenever this changes.</summary>
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<StrataMarkdown, string?>(nameof(Markdown));

    /// <summary>Title text shown above the rendered content when <see cref="ShowTitle"/> is true.</summary>
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<StrataMarkdown, string>(nameof(Title), "Markdown");

    /// <summary>Whether to display the <see cref="Title"/> header above the content.</summary>
    public static readonly StyledProperty<bool> ShowTitleProperty =
        AvaloniaProperty.Register<StrataMarkdown, bool>(nameof(ShowTitle));

    /// <summary>When true, strips the card-like surface border for embedding inside other controls.</summary>
    public static readonly StyledProperty<bool> IsInlineProperty =
        AvaloniaProperty.Register<StrataMarkdown, bool>(nameof(IsInline));

    /// <summary>
    /// When true, the built visual tree and parse caches are kept when the control is
    /// detached from the visual tree, instead of being cleared. A later re-attach then
    /// reuses them (hitting the identical-content fast path) instead of reparsing from
    /// scratch. Used by hosts that temporarily un-parent and re-parent the control (e.g.
    /// the chat transcript when switching between chats) so switching back is near-instant.
    /// The retained tree is released only when the host evicts it (or the control is GC'd).
    /// </summary>
    public static readonly StyledProperty<bool> RetainContentOnDetachProperty =
        AvaloniaProperty.Register<StrataMarkdown, bool>(nameof(RetainContentOnDetach));

    /// <summary>
    /// Allows <c>file:</c> links and local filesystem paths to launch. Disabled by default because
    /// markdown commonly contains untrusted model output.
    /// </summary>
    public static readonly StyledProperty<bool> AllowLocalFileLinksProperty =
        AvaloniaProperty.Register<StrataMarkdown, bool>(nameof(AllowLocalFileLinks));

    /// <summary>
    /// Internal performance test toggle: when true, append updates reparse only the
    /// last unstable block instead of the full document.
    /// </summary>
    internal static readonly StyledProperty<bool> EnableAppendTailParsingProperty =
        AvaloniaProperty.Register<StrataMarkdown, bool>(nameof(EnableAppendTailParsing), true);

    /// <summary>
    /// Internal performance test toggle: minimum delay between rebuild passes
    /// during rapid markdown updates.
    /// </summary>
    internal static readonly StyledProperty<int> StreamingRebuildThrottleMsProperty =
        AvaloniaProperty.Register<StrataMarkdown, int>(nameof(StreamingRebuildThrottleMs), 42);

    static StrataMarkdown()
    {
        StrataTextSelection.IsSelectionScopeProperty.OverrideDefaultValue<StrataMarkdown>(true);
        MarkdownProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.ScheduleRebuild());
        TitleProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.UpdateFrame());
        ShowTitleProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.UpdateFrame());
        IsInlineProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.UpdateFrame());
        FlowDirectionProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.ScheduleRebuild());
        EnableAppendTailParsingProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.ScheduleRebuild());
        StreamingRebuildThrottleMsProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.ScheduleRebuild());
        StrataTextSelection.IsLongPressSelectionEnabledProperty.Changed.AddClassHandler<StrataMarkdown>((control, _) => control.ScheduleRebuild());
        InitializeInteractionProperties();
        InitializeCommentProperties();
    }

    public static StrataMarkdownDiagnosticsSnapshot CaptureDiagnostics() => new(
        System.Threading.Interlocked.Read(ref _diagnosticInstanceCount),
        System.Threading.Interlocked.Read(ref _diagnosticRebuildCount),
        System.Threading.Interlocked.Read(ref _diagnosticFullParseCount),
        System.Threading.Interlocked.Read(ref _diagnosticIncrementalParseCount),
        System.Threading.Interlocked.Read(ref _diagnosticPlainTextFastPathCount),
        System.Threading.Interlocked.Read(ref _diagnosticParsedBlockCount),
        System.Threading.Interlocked.Read(ref _diagnosticControlCreateCount),
        System.Threading.Interlocked.Read(ref _diagnosticTableRenderCount),
        System.Threading.Interlocked.Read(ref _diagnosticTableReuseCount),
        System.Threading.Interlocked.Read(ref _diagnosticTableRowCount),
        System.Threading.Interlocked.Read(ref _diagnosticTableCellCount),
        System.Threading.Interlocked.Read(ref _diagnosticTotalRebuildTicks));

    public static void ResetDiagnostics()
    {
        System.Threading.Interlocked.Exchange(ref _diagnosticInstanceCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticRebuildCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticFullParseCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticIncrementalParseCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticPlainTextFastPathCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticParsedBlockCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticControlCreateCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticTableRenderCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticTableReuseCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticTableRowCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticTableCellCount, 0);
        System.Threading.Interlocked.Exchange(ref _diagnosticTotalRebuildTicks, 0);
    }

    /// <summary>
    /// Permanently releases a retained detached markdown tree and its render caches.
    /// Hosts that intend to reuse the control should keep <see cref="RetainContentOnDetach"/> enabled
    /// and must not call this method; terminal eviction paths call it before dropping the control.
    /// </summary>
    public void ReleaseRetainedContent()
    {
        if (_isAttachedToVisualTree)
            throw new InvalidOperationException("Retained markdown content can only be released while detached.");

        _rebuildDelayCts?.Cancel();
        _rebuildDelayCts?.Dispose();
        _rebuildDelayCts = null;
        _rebuildQueued = false;
        _rebuildDeferredWhileHidden = false;
        _lastRebuildAtUtc = default;

        DetachLinkHandlers();
        _linkRuns.Clear();

        CancelPlaceholderAnimations(_chartPlaceholder);
        CancelPlaceholderAnimations(_blockPlaceholder);
        _chartPlaceholder = null;
        _blockPlaceholder = null;

        _chartCache.Clear();
        _chartKeysUsed.Clear();
        _diagramCache.Clear();
        _diagramKeysUsed.Clear();
        _confidenceCache.Clear();
        _confidenceKeysUsed.Clear();
        _comparisonCache.Clear();
        _comparisonKeysUsed.Clear();
        _cardCache.Clear();
        _cardKeysUsed.Clear();
        _sourcesCache.Clear();
        _sourcesKeysUsed.Clear();
        _tableCache.Clear();
        _tableKeysUsed.Clear();
        _interactionCache.Clear();
        _interactionKeysUsed.Clear();
        _interactionIdsUsed.Clear();
        ClearImageCache();
        _imageKeysUsed.Clear();

        _contentHost.Children.Clear();
        _blockListA.Clear();
        _blockListB.Clear();
        _groupListA.Clear();
        _groupListB.Clear();
        _previousMarkdownNormalized = null;
        _previousMarkdownLength = 0;
        _renderedFlowDirection = null;
    }

    /// <summary>
    /// Releases caches, event handlers, and disposables when this control leaves the
    /// visual tree. Without this, orphaned StrataMarkdown instances hold charts,
    /// diagrams, tables, link-handler delegates, and CancellationTokenSources in memory
    /// indefinitely.
    /// </summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttachedToVisualTree = false;
        ReleaseLinkCard();

        _rebuildDelayCts?.Cancel();
        _rebuildDelayCts?.Dispose();
        _rebuildDelayCts = null;

        if (RetainContentOnDetach)
        {
            // Keep the built visual tree, parse state, caches and link handlers so a later
            // re-attach reuses them (identical-content fast path) instead of reparsing. Only
            // the pending delayed-rebuild timer is cancelled above to avoid a dangling async
            // callback; a re-attach reschedules a (cheap) verifying rebuild.
            base.OnDetachedFromVisualTree(e);
            return;
        }

        ReleaseRetainedContent();

        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        StrataTextSelection.UpdateSelectionScope(this);

        _isAttachedToVisualTree = true;

        // A rebuild deferred while detached (FlushQueuedRebuild's RetainContentOnDetach guard) must
        // still be re-posted on reattach even when Markdown is now null -- otherwise the deferred
        // change is lost: the retained tree keeps showing stale content and _rebuildQueued stays
        // stuck true. So only take the nothing-to-render early-out when no deferred rebuild is
        // pending. (Today no caller sets Markdown = null on a retained control, but the deferral
        // guard makes this reachable in principle, so keep the two in sync.)
        if (Markdown is null && !(RetainContentOnDetach && _rebuildQueued))
            return;

        // If re-attached after being detached (e.g. control recycling), rebuild
        // from the current Markdown value since OnDetachedFromVisualTree clears state.
        if (_contentHost.Children.Count == 0)
        {
            // A retain-detach cancels any pending delayed rebuild but intentionally leaves
            // _rebuildQueued set (so the else-if below can re-post it). If that cancellation
            // happened before the rebuild ever ran while content was still empty (e.g. a
            // just-started assistant turn was switched away-and-back mid-throttle), _rebuildQueued
            // would still be true here and ScheduleRebuild() would early-return -- leaving the
            // control permanently blank with the flag stuck. When empty we always want a rebuild,
            // so clear the stale flag first.
            _rebuildQueued = false;
            ScheduleRebuild();
        }
        else if (RetainContentOnDetach && _rebuildQueued)
        {
            // Content was retained across detach AND a rebuild was still pending when we detached --
            // either its delayed rebuild timer was cancelled by OnDetached, or a background update
            // (e.g. the chat kept streaming / finished writing while off-screen) was deferred by
            // FlushQueuedRebuild because we were detached. Re-post one rebuild so the retained tree
            // reflects the latest Markdown. When nothing was pending (_rebuildQueued == false), the
            // retained tree is already current, so we do NOTHING -- this is the hot switch-back path
            // and must stay free of any reparse/refresh work.
            _rebuildQueued = false;
            ScheduleRebuild();
        }
        else if (_renderedFlowDirection is { } renderedDirection
                 && renderedDirection != FlowDirection)
        {
            ScheduleRebuild();
        }
    }

    private bool IsVirtualizedTranscript { get; }
    private bool NeedsVisibleHost => IsVirtualizedTranscript || RetainContentOnDetach;

    // An opening transcript can spend its existing layout slices on the blocks
    // of a long answer. The parsed groups are the work list; no second parse,
    // scheduler or cache. Ordinary and streaming updates always run to completion.
    internal bool PrepareFirstGroupOnly { get; set; }
    internal bool HasUnbuiltGroups => _contentHost.Children.Count < _previousGroups.Count;

    internal void PrepareNextGroup()
    {
        AppendGroup(_previousBlocks, _previousGroups, _contentHost.Children.Count);
        Presenter?.InvalidateMeasure();
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // A virtualized row must not publish the height of an empty presenter first.
        // Only the first attached layout consumes a pending rebuild; appends stay throttled.
        if ((_rebuildDeferredWhileHidden || IsVirtualizedTranscript && _rebuildQueued && _lastRebuildAtUtc == default)
            && _isAttachedToVisualTree && IsEffectivelyVisible)
            FlushQueuedRebuild();
        return base.MeasureOverride(availableSize);
    }

    /// <summary>Detach Tapped/PointerMoved handlers from all SelectableTextBlocks in the content host.</summary>
    private void DetachLinkHandlers()
    {
        DetachLinkHandlersFromChildren(_contentHost);
    }

    private void DetachLinkHandlersFromChildren(Panel panel)
    {
        foreach (var child in panel.Children)
        {
            if (child is not Control control)
                continue;

            var tb = FindSelectableTextBlock(control);
            if (tb is not null)
            {
                DetachLinkHandlers(tb);
            }

            if (child is Panel nested)
            {
                DetachLinkHandlersFromChildren(nested);
            }
            else if (child is Decorator decorator && decorator.Child is Panel decoratorPanel)
            {
                DetachLinkHandlersFromChildren(decoratorPanel);
            }
        }
    }

    private void AttachLinkHandlers(SelectableTextBlock textBlock)
    {
        DetachLinkHandlers(textBlock);
        // Without a background only the glyphs take the pointer, leaving the space between lines and
        // around short labels dead; a transparent one lets the whole block, and the links' slop, be hit.
        if (textBlock.Background is null)
            textBlock.Background = Brushes.Transparent;
        textBlock.AddHandler(InputElement.TappedEvent, OnLinkTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        textBlock.AddHandler(InputElement.PointerPressedEvent, OnTextBlockPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        textBlock.PointerMoved += OnTextBlockPointerMoved;
        textBlock.PointerExited += OnTextBlockPointerExited;
    }

    private void DetachLinkHandlers(SelectableTextBlock textBlock)
    {
        textBlock.RemoveHandler(InputElement.TappedEvent, OnLinkTapped);
        textBlock.RemoveHandler(InputElement.PointerPressedEvent, OnTextBlockPointerPressed);
        textBlock.PointerMoved -= OnTextBlockPointerMoved;
        textBlock.PointerExited -= OnTextBlockPointerExited;
    }

    /// <summary>
    /// Debounces rapid Markdown changes (e.g., streaming tokens) into a single rebuild pass.
    /// This prevents multiple full parses within the same UI frame.
    /// </summary>
    private void ScheduleRebuild()
    {
        if (_rebuildQueued)
            return;

        // Initial virtualized content is measured by the viewport. A Loaded job for
        // each block would both duplicate that work and outlive superseded screens.
        _rebuildQueued = true;
        if (IsVirtualizedTranscript && _lastRebuildAtUtc == default)
        {
            InvalidateMeasure();
            return;
        }

        var throttleMs = Math.Max(0, StreamingRebuildThrottleMs);
        var elapsedSinceLastRebuildMs = _lastRebuildAtUtc == default
            ? int.MaxValue
            : (int)Math.Max(0, (DateTime.UtcNow - _lastRebuildAtUtc).TotalMilliseconds);
        var delayMs = throttleMs <= 0
            ? 0
            : Math.Max(0, throttleMs - elapsedSinceLastRebuildMs);

        _rebuildDelayCts?.Cancel();
        _rebuildDelayCts?.Dispose();
        _rebuildDelayCts = null;

        if (delayMs <= 0)
        {
            Dispatcher.UIThread.Post(FlushQueuedRebuild, DispatcherPriority.Loaded);
            return;
        }

        var cts = new System.Threading.CancellationTokenSource();
        var token = cts.Token;
        _rebuildDelayCts = cts;

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested)
                return;

            FlushQueuedRebuild();
        }, DispatcherPriority.Background);
    }

    // A jump can arrive between attachment and the queued Loaded rebuild. Only
    // its target needs current text and block positions before we can hit-test it.
    internal void PrepareForNavigation()
    {
        if (!_isAttachedToVisualTree || !IsEffectivelyVisible) return;
        if (_rebuildQueued)
        {
            _rebuildDelayCts?.Cancel();
            FlushQueuedRebuild();
        }
        if (!_contentHost.IsArrangeValid) UpdateLayout();
    }

    private void FlushQueuedRebuild()
    {
        if (!_rebuildQueued)
            return;

        // Hidden cards and offscreen updates must not parse on the foreground chat's UI thread.
        if (NeedsVisibleHost && !_isAttachedToVisualTree)
            return;

        if (NeedsVisibleHost && !IsEffectivelyVisible)
        {
            _rebuildDeferredWhileHidden = true;
            InvalidateMeasure();
            return;
        }

        _rebuildDeferredWhileHidden = false;
        _rebuildQueued = false;
        _lastRebuildAtUtc = DateTime.UtcNow;
        _rebuildDelayCts?.Dispose();
        _rebuildDelayCts = null;
        Rebuild();
    }

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public bool ShowTitle
    {
        get => GetValue(ShowTitleProperty);
        set => SetValue(ShowTitleProperty, value);
    }

    public bool IsInline
    {
        get => GetValue(IsInlineProperty);
        set => SetValue(IsInlineProperty, value);
    }

    public bool RetainContentOnDetach
    {
        get => GetValue(RetainContentOnDetachProperty);
        set => SetValue(RetainContentOnDetachProperty, value);
    }

    public bool AllowLocalFileLinks
    {
        get => GetValue(AllowLocalFileLinksProperty);
        set => SetValue(AllowLocalFileLinksProperty, value);
    }

    internal bool EnableAppendTailParsing
    {
        get => GetValue(EnableAppendTailParsingProperty);
        set => SetValue(EnableAppendTailParsingProperty, value);
    }

    internal int StreamingRebuildThrottleMs
    {
        get => GetValue(StreamingRebuildThrottleMsProperty);
        set => SetValue(StreamingRebuildThrottleMsProperty, value);
    }

    public StrataMarkdown() : this(virtualizedTranscript: false) { }

    internal StrataMarkdown(bool virtualizedTranscript)
    {
        AddHandler(StrataInteractiveBlock.RequestedEvent, OnInteractiveRequest);
        System.Threading.Interlocked.Increment(ref _diagnosticInstanceCount);
        IsVirtualizedTranscript = virtualizedTranscript;
        _contentHost = new StackPanel
        {
            Spacing = BlockSpacing,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _previousBlocks = _blockListA;
        _previousGroups = _groupListA;
        _lastThemeVariant = GetCurrentThemeVariantName();
        if (virtualizedTranscript) IsInline = true;
        else UpdateFrame();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ImageBaseDirectoryProperty)
        {
            _previousBlocks.Clear();
            _previousGroups.Clear();
            _previousMarkdownNormalized = null;
            _previousMarkdownLength = 0;
            ScheduleRebuild();
            return;
        }

        if (string.Equals(change.Property.Name, nameof(FontSize), StringComparison.Ordinal))
        {
            // FontSize is an inherited property, so it re-resolves every time this control
            // leaves and re-enters the visual tree -- which happens on every chat switch for a
            // mounted transcript. Discarding the parsed/rendered tree and full-reparsing on each
            // such notification (even when the effective body size is unchanged) is what made
            // retained markdown re-parse on every switch. Only rebuild when the effective body
            // font size genuinely changed; otherwise the retained tree is already correct.
            var effectiveFontSize = GetBodyFontSize();
            if (Math.Abs(effectiveFontSize - _bodyFontSize) < 0.5)
                return;

            _previousBlocks.Clear();
            _previousGroups.Clear();
            _previousMarkdownNormalized = null;
            _previousMarkdownLength = 0;
            Rebuild();
            return;
        }

        if (!string.Equals(change.Property.Name, "ActualThemeVariant", StringComparison.Ordinal))
            return;

        var currentVariant = GetCurrentThemeVariantName();
        if (string.Equals(currentVariant, _lastThemeVariant, StringComparison.Ordinal))
            return;

        _lastThemeVariant = currentVariant;
        _inlineCodeBrush = null;
        _linkBrush = null;
        _linkHoverBrush = null;
        _citationBrush = null;
        _taskMarkerBrushes = null;
        _taskDoneBrush = null;
        // Force full rebuild (not incremental) since brushes changed
        _previousBlocks.Clear();
        _previousGroups.Clear();
        _previousMarkdownNormalized = null;
        _previousMarkdownLength = 0;
        Rebuild();
    }

    private void UpdateFrame()
    {
        // A transcript has a bubble already. Don't build or style a second surface
        // and a hidden title for each answer. Keep the inline hit area between blocks.
        if (_surface is null && IsInline && !ShowTitle)
        {
            _contentHost.Background = Brushes.Transparent;
            Content = _contentHost;
            return;
        }

        if (_surface is null || _title is null)
        {
            Content = null;
            _contentHost.ClearValue(Panel.BackgroundProperty);
            _title = new TextBlock { Name = "MarkdownTitle" };
            _title.Classes.Add("strata-md-title");
            _surface = new MarkdownBorder { Name = "MarkdownSurface", Child = _contentHost };
            Content = new StackPanel { Spacing = 6, Children = { _title, _surface } };
        }
        _title.Text = Title;
        _title.IsVisible = ShowTitle && !string.IsNullOrWhiteSpace(Title);
        _surface.Classes.Set("strata-md-surface", !IsInline);
        _surface.Classes.Set("strata-md-surface-inline", IsInline);
    }

    private double _cachedBodyFontSize;

    /// <summary>Returns the effective body font size, using the inherited FontSize if &gt; 12, otherwise resolving Font.SizeBody.</summary>
    private double GetBodyFontSize()
    {
        var fs = FontSize;
        if (fs > 12) return fs;

        if (_cachedBodyFontSize > 0) return _cachedBodyFontSize;

        // Try resolving from theme resources
        if (this.TryFindResource("Font.SizeBody", ActualThemeVariant, out var res) && res is double d)
        {
            _cachedBodyFontSize = d;
            return d;
        }

        return 14; // Strata default
    }

    private void Rebuild()
    {
        if (NeedsVisibleHost && (!_isAttachedToVisualTree || !IsEffectivelyVisible))
        {
            ScheduleRebuild();
            return;
        }

        var rebuildStart = Stopwatch.GetTimestamp();

        try
        {
            _bodyFontSize = GetBodyFontSize();
            // Long-press selection takes its text from other blocks, so turning it on or off builds the text anew.
            if (StrataTextSelection.GetIsLongPressSelectionEnabled(this) != _touchBlocks)
            {
                _touchBlocks = !_touchBlocks;
                _previousBlocks.Clear();
                _previousGroups.Clear();
                _previousMarkdownNormalized = null;
                _previousMarkdownLength = 0;
            }

            _interactionKeysUsed.Clear();
            _interactionIdsUsed.Clear();
            _chartKeysUsed.Clear();
            _diagramKeysUsed.Clear();
            _confidenceKeysUsed.Clear();
            _comparisonKeysUsed.Clear();
            _cardKeysUsed.Clear();
            _sourcesKeysUsed.Clear();
            _tableKeysUsed.Clear();
            _imageKeysUsed.Clear();

            var source = Markdown;
            var flowDirectionChanged = _renderedFlowDirection is { } renderedDirection
                                       && renderedDirection != FlowDirection;
            if (string.IsNullOrWhiteSpace(source))
            {
                _contentHost.Children.Clear();
                ClearLinkRuns();
                _previousBlocks.Clear();
                _previousGroups.Clear();
                _previousMarkdownNormalized = null;
                _previousMarkdownLength = 0;
                _renderedFlowDirection = FlowDirection;
                EvictStaleCaches();
                return;
            }

            var normalized = NormalizeLineEndings(source);

            // Fast path: identical content — skip everything
            if (normalized.Length == _previousMarkdownLength &&
                string.Equals(normalized, _previousMarkdownNormalized, StringComparison.Ordinal) &&
                !HasRetryReadyImageEntries())
            {
                RefreshDirectionalTextControls(
                    normalized,
                    _previousBlocks,
                    _previousGroups,
                    flowDirectionChanged);
                _renderedFlowDirection = FlowDirection;

                // Re-mark all cache keys as used so eviction doesn't clear them
                foreach (var block in _previousBlocks)
                    TrackCacheKeysForBlock(block);
                EvictStaleCaches();
                return;
            }

            if (!RequiresMarkdownRendering(normalized)
                && !RequiresDirectionalBlockRendering(normalized))
            {
                System.Threading.Interlocked.Increment(ref _diagnosticPlainTextFastPathCount);
                RebuildPlainText(normalized);
                return;
            }

            // Streaming fast path: new text appends to old text.
            var isStreamingAppend = _previousMarkdownNormalized is not null &&
                                    normalized.Length > _previousMarkdownLength &&
                                    normalized.AsSpan().StartsWith(_previousMarkdownNormalized.AsSpan());

            // Use the list NOT currently holding previous blocks to avoid allocation
            var newBlocks = ReferenceEquals(_previousBlocks, _blockListA) ? _blockListB : _blockListA;
            if (isStreamingAppend && EnableAppendTailParsing &&
                _previousMarkdownNormalized is not null && _previousBlocks.Count > 0)
            {
                ParseBlocksIncrementalAppendPooled(_previousMarkdownNormalized, _previousBlocks, normalized, newBlocks);
                System.Threading.Interlocked.Increment(ref _diagnosticIncrementalParseCount);
            }
            else
            {
                ParseBlocksPooled(normalized, newBlocks);
                System.Threading.Interlocked.Increment(ref _diagnosticFullParseCount);
            }

            System.Threading.Interlocked.Add(ref _diagnosticParsedBlockCount, newBlocks.Count);

            // Compute groups for the new blocks
            var newGroups = ReferenceEquals(_previousGroups, _groupListA) ? _groupListB : _groupListA;
            ComputeGroups(newBlocks, newGroups);

            // ── Incremental diff: only touch changed groups ──
            ApplyGroupsDiff(newBlocks, newGroups, isStreamingAppend);
            if (flowDirectionChanged)
                RefreshDirectionalTextControls(normalized, newBlocks, newGroups, rebuildContent: true);

            _previousBlocks = newBlocks;
            _previousGroups = newGroups;
            _previousMarkdownNormalized = normalized;
            _previousMarkdownLength = normalized.Length;
            _renderedFlowDirection = FlowDirection;

            EvictStaleCaches();
        }
        finally
        {
            System.Threading.Interlocked.Increment(ref _diagnosticRebuildCount);
            System.Threading.Interlocked.Add(ref _diagnosticTotalRebuildTicks, Stopwatch.GetTimestamp() - rebuildStart);
        }
    }

    private void RebuildPlainText(string normalized)
    {
        _contentHost.Children.Clear();
        ClearLinkRuns();

        var textBlock = CreateRichText(normalized, _bodyFontSize, _bodyFontSize * TextLineHeightRatio, TextWrapping.Wrap);
        textBlock.Classes.Add("strata-md-paragraph");
        _contentHost.Children.Add(WrapWithCodeLayer(textBlock));

        _previousBlocks.Clear();
        _previousGroups.Clear();
        _previousMarkdownNormalized = normalized;
        _previousMarkdownLength = normalized.Length;
        _renderedFlowDirection = FlowDirection;
        EvictStaleCaches();
    }

    internal static bool RequiresMarkdownRendering(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        if (MathDelimiterParser.ContainsMath(text))
            return true;

        if (!text.AsSpan().ContainsAny(MarkdownMarkers))
            return false;

        return PlainTextMarkdownBlockPattern.IsMatch(text)
            || PlainTextMarkdownInlinePattern.IsMatch(text)
            || PlainTextMarkdownTablePattern.IsMatch(text)
            || PlainTextMarkdownRulePattern.IsMatch(text);
    }

    private static bool RequiresDirectionalBlockRendering(string text)
    {
        if (!HasLogicalBlankLine(text))
            return false;

        FlowDirection? direction = null;
        foreach (var block in MarkdownParser.Parse(text))
        {
            if (!IsMergeableKind(block.Kind))
                continue;

            var blockDirection = DetectBlockDirection(block);
            if (direction is not null
                && blockDirection is not null
                && direction != blockDirection)
            {
                return true;
            }

            direction ??= blockDirection;
        }

        return false;
    }

    private static bool HasLogicalBlankLine(string text)
    {
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            var newline = remaining.IndexOf('\n');
            if (newline < 0)
                return false;

            if (remaining[..newline].Trim().IsEmpty)
                return true;

            remaining = remaining[(newline + 1)..];
        }

        return false;
    }

    /// <summary>
    /// Parses markdown text into a flat list of lightweight block descriptors.
    /// Delegates to <see cref="MarkdownParser.Parse"/>.
    /// </summary>
    internal static List<MdBlock> ParseBlocks(string normalized) => MarkdownParser.Parse(normalized);

    /// <summary>
    /// Instance-level parse that reuses cached StringBuilders and a pooled target list.
    /// </summary>
    private void ParseBlocksPooled(string normalized, List<MdBlock> target) => _parser.ParsePooled(normalized, target);

    internal static List<MdBlock> ParseBlocksIncrementalAppend(
        string previousNormalized,
        IReadOnlyList<MdBlock> previousBlocks,
        string nextNormalized) => MarkdownParser.ParseIncrementalAppend(previousNormalized, previousBlocks, nextNormalized);

    /// <summary>
    /// Instance-level incremental append that reuses cached StringBuilders and a pooled target list.
    /// </summary>
    private void ParseBlocksIncrementalAppendPooled(
        string previousNormalized,
        IReadOnlyList<MdBlock> previousBlocks,
        string nextNormalized,
        List<MdBlock> target) => _parser.ParseIncrementalAppendPooled(previousNormalized, previousBlocks, nextNormalized, target);

    private static string NormalizeLineEndings(string source) => MarkdownParser.NormalizeLineEndings(source);

    /// <summary>
    /// Checks whether two groups cover identical blocks (same kind, level, count, and content).
    /// </summary>
    private static bool GroupsEqual(
        IReadOnlyList<MdBlock> oldBlocks, MdBlockGroup oldGroup,
        IReadOnlyList<MdBlock> newBlocks, MdBlockGroup newGroup)
    {
        if (oldGroup.Kind != newGroup.Kind || oldGroup.Level != newGroup.Level || oldGroup.Count != newGroup.Count)
            return false;
        for (int i = 0; i < oldGroup.Count; i++)
        {
            if (!oldBlocks[oldGroup.StartIndex + i].Equals(newBlocks[newGroup.StartIndex + i]))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Group-level diff: compares old and new groups, reusing controls for unchanged groups,
    /// updating in-place where possible, and creating/removing controls as needed.
    /// Each group maps to exactly one child control in _contentHost.
    /// </summary>
    private void ApplyGroupsDiff(List<MdBlock> newBlocks, List<MdBlockGroup> newGroups, bool isStreamingAppend)
    {
        var oldGroups = _previousGroups;
        var oldBlocks = _previousBlocks;
        var oldGroupCount = oldGroups.Count;
        var newGroupCount = newGroups.Count;

        // Safety: children count must match old group count
        if (_contentHost.Children.Count != oldGroupCount)
        {
            RebuildChildrenFromGroups(newBlocks, newGroups);
            return;
        }

        if (HasRetryReadyImageEntries())
        {
            RebuildChildrenFromGroups(newBlocks, newGroups);
            return;
        }

        // The final group can merge with its predecessor when appended text changes its dominant
        // writing direction. Backtrack two groups so that boundary is always revalidated.
        var diffStart = isStreamingAppend && oldGroupCount > 1 ? oldGroupCount - 2 : 0;
        diffStart = Math.Min(diffStart, newGroupCount);

        // Track cache keys for skipped unchanged groups
        for (int g = 0; g < diffStart; g++)
        {
            var grp = newGroups[g];

            // A formula that ends in the appended text takes in blocks from earlier groups.
            if (!GroupsEqual(oldBlocks, oldGroups[g], newBlocks, grp))
            {
                diffStart = g;
                break;
            }

            for (int i = 0; i < grp.Count; i++)
                TrackCacheKeysForBlock(newBlocks[grp.StartIndex + i]);
        }

        var minGroupCount = Math.Min(oldGroupCount, newGroupCount);

        for (int g = diffStart; g < minGroupCount; g++)
        {
            var oldGroup = oldGroups[g];
            var newGroup = newGroups[g];

            // Identical groups - skip
            if (GroupsEqual(oldBlocks, oldGroup, newBlocks, newGroup))
            {
                if (g < _contentHost.Children.Count &&
                    (newGroup.Count > 1
                        ? IsMergeableKind(newGroup.Kind)
                        : IsTextBlockKind(newBlocks[newGroup.StartIndex].Kind)))
                {
                    ApplyDirectionalTextLayout(
                        _contentHost.Children[g],
                        FlowDirection,
                        GetGroupDirectionSource(newBlocks, newGroup));
                }

                for (int i = 0; i < newGroup.Count; i++)
                    TrackCacheKeysForBlock(newBlocks[newGroup.StartIndex + i]);
                continue;
            }

            // Single-block non-mergeable: use existing in-place update fast paths
            if (newGroup.Count == 1 && oldGroup.Count == 1)
            {
                var oldBlock = oldBlocks[oldGroup.StartIndex];
                var newBlock = newBlocks[newGroup.StartIndex];

                // Code block in-place update
                if (oldBlock.Kind == MdBlockKind.CodeBlock &&
                    newBlock.Kind == MdBlockKind.CodeBlock &&
                    string.Equals(oldBlock.Language, newBlock.Language, StringComparison.Ordinal) &&
                    g < _contentHost.Children.Count &&
                    TryUpdateCodeBlockInPlace(_contentHost.Children[g], newBlock.Content))
                {
                    continue;
                }

                // Display math block in-place update (smooth streaming for $$...$$ / \[...\] / ```math)
                if (oldBlock.Kind == MdBlockKind.Math &&
                    newBlock.Kind == MdBlockKind.Math &&
                    g < _contentHost.Children.Count &&
                    TryUpdateMathBlockInPlace(_contentHost.Children[g], newBlock.Content))
                {
                    continue;
                }

                // Text block in-place update (blockquotes, single paragraphs, tasks)
                if (oldBlock.Kind == newBlock.Kind &&
                    oldBlock.Level == newBlock.Level &&
                    IsTextBlockKind(newBlock.Kind) &&
                    g < _contentHost.Children.Count &&
                    TryUpdateTextBlockInPlace(_contentHost.Children[g], newBlock.Content, newBlock))
                {
                    continue;
                }
            }

            // Notes stream last, so their list is updated in place token by token.
            if (newGroup.Kind == MdBlockKind.Footnote && oldGroup.Kind == MdBlockKind.Footnote &&
                g < _contentHost.Children.Count &&
                TryUpdateFootnotesInPlace(_contentHost.Children[g], newBlocks, newGroup))
            {
                continue;
            }

            // Merged list-group update: reuse the existing wrapped SelectableTextBlock
            // when both sides are list/text mergeable and only the grouped content changed.
            if (newGroup.Count >= 1 && IsMergeableKind(newGroup.Kind) &&
                IsMergeableKind(oldGroup.Kind) &&
                g < _contentHost.Children.Count &&
                TryUpdateMergedGroupInPlace(_contentHost.Children[g], newBlocks, newGroup))
            {
                continue;
            }

            // Full replacement
            var replacement = newGroup.Count > 1
                ? CreateMergedTextControl(newBlocks, newGroup)
                : CreateControlForBlock(newBlocks[newGroup.StartIndex]);

            if (_contentHost.Children.Count != oldGroupCount || g >= _contentHost.Children.Count)
            {
                RebuildChildrenFromGroups(newBlocks, newGroups);
                return;
            }

            RemoveLinkRunsForControl(_contentHost.Children[g]);

            if (ReferenceEquals(replacement.Parent, _contentHost))
            {
                RebuildChildrenFromGroups(newBlocks, newGroups);
                return;
            }

            _contentHost.Children[g] = replacement;
        }

        if (_contentHost.Children.Count < minGroupCount)
        {
            RebuildChildrenFromGroups(newBlocks, newGroups);
            return;
        }

        // Append new groups
        for (int g = minGroupCount; g < newGroupCount; g++)
        {
            if (!AppendGroup(newBlocks, newGroups, g)) return;
            if (PrepareFirstGroupOnly && oldGroupCount == 0) break;
        }

        // Remove trailing stale groups
        for (int g = _contentHost.Children.Count - 1; g >= newGroupCount; g--)
        {
            RemoveLinkRunsForControl(_contentHost.Children[g]);
            _contentHost.Children.RemoveAt(g);
        }
    }

    private bool AppendGroup(IReadOnlyList<MdBlock> blocks, IReadOnlyList<MdBlockGroup> groups, int index)
    {
        var group = groups[index];
        var control = group.Count > 1
            ? CreateMergedTextControl(blocks, group)
            : CreateControlForBlock(blocks[group.StartIndex]);
        if (ReferenceEquals(control.Parent, _contentHost))
        {
            RebuildChildrenFromGroups(blocks, groups);
            return false;
        }
        _contentHost.Children.Add(control);
        return true;
    }

    private void RebuildChildrenFromGroups(IReadOnlyList<MdBlock> blocks, IReadOnlyList<MdBlockGroup> groups)
    {
        _contentHost.Children.Clear();
        ClearLinkRuns();
        // Every group is created again below, so interaction ids claimed earlier in this pass are released.
        _interactionIdsUsed.Clear();
        foreach (var group in groups)
        {
            var control = group.Count > 1
                ? CreateMergedTextControl(blocks, group)
                : CreateControlForBlock(blocks[group.StartIndex]);
            if (control.Parent is Panel parent)
                parent.Children.Remove(control);
            _contentHost.Children.Add(control);
        }
    }

    private void DetachFromForeignParent(Control control)
    {
        if (control.Parent is Panel oldParent && !ReferenceEquals(oldParent, _contentHost))
            oldParent.Children.Remove(control);
    }

    /// <summary>
    /// Tracks cache keys for a block that won't be rebuilt (used for cache eviction).
    /// </summary>
    private void TrackCacheKeysForBlock(MdBlock block)
    {
        if (CanContainInlineImages(block.Kind))
            TrackImageCacheKeys(block.Content);

        switch (block.Kind)
        {
            case MdBlockKind.Chart:
                _chartKeysUsed.Add(block.Content.Trim());
                break;
            case MdBlockKind.Interactive:
                TrackInteraction(block);
                break;
            case MdBlockKind.Mermaid:
                var trimmed = block.Content.Trim();
                var trimmedSpan = trimmed.AsSpan().TrimStart();
                var nlIdx = trimmedSpan.IndexOf('\n');
                var firstLine = nlIdx >= 0 ? trimmedSpan[..nlIdx].TrimStart() : trimmedSpan;
                if (firstLine.StartsWith("graph", StringComparison.OrdinalIgnoreCase) ||
                    firstLine.StartsWith("flowchart", StringComparison.OrdinalIgnoreCase) ||
                    firstLine.StartsWith("sequencediagram", StringComparison.OrdinalIgnoreCase) ||
                    firstLine.StartsWith("statediagram", StringComparison.OrdinalIgnoreCase) ||
                    firstLine.StartsWith("erdiagram", StringComparison.OrdinalIgnoreCase) ||
                    firstLine.StartsWith("classdiagram", StringComparison.OrdinalIgnoreCase) ||
                    firstLine.StartsWith("timeline", StringComparison.OrdinalIgnoreCase) ||
                    firstLine.StartsWith("quadrantchart", StringComparison.OrdinalIgnoreCase) ||
                    firstLine.StartsWith("quadrant-chart", StringComparison.OrdinalIgnoreCase))
                    _diagramKeysUsed.Add("mermaid-diag:" + trimmed);
                else
                    _chartKeysUsed.Add("mermaid:" + trimmed);
                break;
            case MdBlockKind.Confidence:
                _confidenceKeysUsed.Add(block.Content.Trim());
                break;
            case MdBlockKind.Comparison:
                _comparisonKeysUsed.Add(block.Content.Trim());
                break;
            case MdBlockKind.Card:
                _cardKeysUsed.Add(block.Content.Trim());
                break;
            case MdBlockKind.Sources:
                _sourcesKeysUsed.Add(block.Content.Trim());
                break;
            case MdBlockKind.Table:
                _tableKeysUsed.Add(MarkdownParser.GetTableCacheKey(block.Content));
                break;
            case MdBlockKind.Image:
                if (TryResolveMarkdownImageSource(block.Language, out var source, ImageBaseDirectory))
                    _imageKeysUsed.Add(source.CacheKey);
                break;
        }
    }

    /// <summary>Creates a UI control for a parsed block descriptor.</summary>
    private Control CreateControlForBlock(MdBlock block)
    {
        System.Threading.Interlocked.Increment(ref _diagnosticControlCreateCount);

        return block.Kind switch
        {
            MdBlockKind.Paragraph => CreateParagraphControl(block.Content),
            MdBlockKind.Heading => CreateHeadingControl(block.Content, block.Level),
            MdBlockKind.Bullet => CreateBulletControl(block.Content, block.Level),
            MdBlockKind.NumberedItem => CreateNumberedItemControl(block.Content, block.Level),
            MdBlockKind.TaskItem => CreateTaskItemControl(block.Content, block.Level == 1),
            MdBlockKind.CodeBlock => CreateCodeBlockControl(block.Content, block.Language),
            MdBlockKind.HorizontalRule => CreateHorizontalRuleControl(),
            MdBlockKind.Blockquote => CreateBlockquoteControl(block.Content),
            MdBlockKind.Table => CreateTableControl(block.Content),
            MdBlockKind.Image => CreateImageBlockControl(block.Content, block.Language),
            MdBlockKind.Chart => CreateChartControl(block.Content, block.IsClosed),
            MdBlockKind.Mermaid => CreateMermaidControl(block.Content),
            MdBlockKind.Confidence => CreateConfidenceControl(block.Content, block.IsClosed),
            MdBlockKind.Comparison => CreateComparisonControl(block.Content, block.IsClosed),
            MdBlockKind.Card => CreateCardControl(block.Content, block.IsClosed),
            MdBlockKind.Sources => CreateSourcesControl(block.Content, block.IsClosed),
            MdBlockKind.Interactive => CreateInteractiveControl(block),
            MdBlockKind.Footnote => CreateFootnotesControl([block], 0, 1),
            MdBlockKind.Math => CreateMathBlockControl(block.Content),
            _ => new MarkdownBorder(),
        };
    }

    private void EvictStaleCaches()
    {
        EvictFromCache(_chartCache, _chartKeysUsed);
        EvictFromCache(_diagramCache, _diagramKeysUsed);
        EvictFromCache(_confidenceCache, _confidenceKeysUsed);
        EvictFromCache(_comparisonCache, _comparisonKeysUsed);
        EvictFromCache(_cardCache, _cardKeysUsed);
        EvictFromCache(_sourcesCache, _sourcesKeysUsed);
        EvictFromCache(_tableCache, _tableKeysUsed);
        EvictFromCache(_interactionCache, _interactionKeysUsed);
        EvictStaleImageCache();
    }

    /// <summary>Remove cache entries not in the used set, without LINQ/ToList allocations.</summary>
    private void EvictFromCache<T>(Dictionary<string, T> cache, HashSet<string> used)
    {
        if (cache.Count == 0) return;
        _evictBuffer.Clear();
        foreach (var key in cache.Keys)
            if (!used.Contains(key))
                _evictBuffer.Add(key);
        foreach (var key in _evictBuffer)
            cache.Remove(key);
    }

    private Control CreateParagraphControl(string text)
    {
        var paragraph = CreateRichText(text, _bodyFontSize, _bodyFontSize * TextLineHeightRatio, TextWrapping.Wrap);
        paragraph.Classes.Add("strata-md-paragraph");
        return WrapWithCodeLayer(paragraph);
    }

    private Control CreateHeadingControl(string text, int level)
    {
        var heading = CreateRichText(
            text,
            level switch
            {
                1 => _bodyFontSize * 1.28,
                2 => _bodyFontSize * 1.12,
                _ => _bodyFontSize * 1.04
            },
            _bodyFontSize * 1.6,
            TextWrapping.Wrap);
        heading.FontWeight = FontWeight.SemiBold;
        heading.Margin = new Thickness(0, level switch { 1 => 14, 2 => 10, _ => 6 }, 0, 2);
        heading.Classes.Add("strata-md-heading");
        return WrapWithCodeLayer(heading);
    }

    private Control CreateBulletControl(string text, int indentLevel = 0)
    {
        var textBlock = CreateRichText(text, _bodyFontSize, _bodyFontSize * TextLineHeightRatio, TextWrapping.Wrap, "• ");
        textBlock.Classes.Add("strata-md-bullet-text");
        textBlock.Margin = indentLevel == 0 ? ZeroThickness : new Thickness(indentLevel * 16, 0, 0, 0);
        return WrapWithCodeLayer(textBlock);
    }

    private Control CreateBlockquoteControl(string text)
    {
        var textBlock = CreateRichText(text, _bodyFontSize, _bodyFontSize * TextLineHeightRatio, TextWrapping.Wrap);
        textBlock.Classes.Add("strata-md-paragraph");
        var labels = InteractiveLabels.Current;
        var copyLabel = labels["copy"];
        var copiedLabel = labels["copied"];
        var copy = new Button
        {
            Name = "PART_CopyQuoteButton",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = HandCursorLazy.Value,
        };
        copy.Classes.Add("strata-md-quote-copy");
        var feedback = new CopyFeedback(copy, new StrataLineIcon
        {
            Width = 14,
            Height = 14,
            StrokeThickness = 1.7,
        }, copyLabel, copiedLabel);
        ToolTip.SetTip(copy, copyLabel);
        AutomationProperties.SetName(copy, copyLabel);
        copy.Click += async (_, _) =>
        {
            var clipboard = TopLevel.GetTopLevel(copy)?.Clipboard;
            string? failure = null;
            if (clipboard is null)
            {
                failure = labels["clipboardUnavailable"];
            }
            else
            {
                var content = StrataTextSelection.GetCopyableText(textBlock);
                using var data = ChatClipboardData.CreateText(content);
                try
                {
                    await clipboard.SetDataAsync(data);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to copy markdown quote to clipboard: {ex}");
                    failure = labels["copyFailed"];
                }
            }

            await feedback.ShowAsync(failure);
        };

        var textHost = WrapWithCodeLayer(textBlock);
        textHost.Margin = new Thickness(0, 0, 28, 0);
        textHost.VerticalAlignment = VerticalAlignment.Center;

        var layout = new Grid();
        layout.Children.Add(textHost);
        layout.Children.Add(copy);

        var border = new MarkdownQuoteBorder(textBlock)
        {
            Name = "MarkdownQuote",
            Child = layout,
            FlowDirection = textBlock.FlowDirection,
        };
        border.Classes.Add("strata-md-blockquote");
        return border;
    }

    private Control CreateTaskItemControl(string text, bool isChecked)
    {
        var textBlock = NewTextBlock();
        textBlock.FontSize = _bodyFontSize;
        textBlock.LineHeight = _bodyFontSize * TextLineHeightRatio;
        textBlock.TextWrapping = TextWrapping.Wrap;
        textBlock.ClipToBounds = false;
        textBlock.Margin = ZeroThickness;
        textBlock.Classes.Add("strata-md-task-text");
        ApplyDirectionalTextLayout(textBlock, FlowDirection, text);
        if (PopulateTaskItem(textBlock, text, isChecked))
            AttachLinkHandlers(textBlock);
        return WrapWithCodeLayer(textBlock);
    }

    private static readonly Thickness RtlTextPadding = new(0, 0, 4, 0);

    internal static void ApplyDirectionalTextLayout(
        SelectableTextBlock textBlock,
        FlowDirection flowDirection,
        string? sourceText = null)
    {
        // Around code or a formula there may be nothing with a direction, such as the number of a list item.
        var resolvedDirection = DetectDirection(GetRenderedDirectionSource(textBlock))
                                ?? DetectDirection(GetVisibleMarkdownDirectionSource(sourceText))
                                ?? flowDirection;
        var isRtl = resolvedDirection == FlowDirection.RightToLeft;

        textBlock.FlowDirection = resolvedDirection;
        textBlock.TextAlignment = isRtl ? TextAlignment.Right : TextAlignment.Left;
        textBlock.Padding = isRtl ? RtlTextPadding : ZeroThickness;

        if (textBlock.Parent is InlineCodeLayer layer)
            layer.FlowDirection = resolvedDirection;
    }

    private static FlowDirection? DetectDirection(string? text) =>
        StrataTextDirectionDetector.DetectLeading(text) ?? StrataTextDirectionDetector.Detect(text);

    private static string? GetRenderedDirectionSource(SelectableTextBlock textBlock)
    {
        if (!string.IsNullOrWhiteSpace(textBlock.Text))
            return textBlock.Text;
        if (textBlock.Inlines is not { Count: > 0 } inlines)
            return null;

        var source = new StringBuilder(StrataTextDirectionDetector.DefaultScanLimit);
        AppendRenderedDirectionSource(inlines, source);
        return source.ToString();
    }

    private static void AppendRenderedDirectionSource(IEnumerable<Inline> inlines, StringBuilder source)
    {
        foreach (var inline in inlines)
        {
            if (source.Length >= StrataTextDirectionDetector.DefaultScanLimit)
                return;

            switch (inline)
            {
                case InlineCodeRun:
                case InlineMathContainer:
                    break;
                case Run run when !string.IsNullOrEmpty(run.Text):
                    source.Append(run.Text);
                    break;
                case LineBreak:
                    source.AppendLine();
                    break;
                case Span span when span.Inlines is { Count: > 0 } children:
                    AppendRenderedDirectionSource(children, source);
                    break;
            }
        }
    }

    private static string? GetVisibleMarkdownDirectionSource(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return markdown;

        var source = new StringBuilder(Math.Min(
            markdown.Length,
            StrataTextDirectionDetector.DefaultScanLimit));
        StringBuilder? codeSource = null;
        for (var index = 0;
             index < markdown.Length && source.Length < StrataTextDirectionDetector.DefaultScanLimit;
             index++)
        {
            // Code and formulas are written in Latin letters whatever the language of the text around them.
            if (MathDelimiterParser.TryFindCodeOrMath(markdown, index, out var codeEnd, out var code))
            {
                codeSource ??= new StringBuilder();
                var remaining = StrataTextDirectionDetector.DefaultScanLimit - codeSource.Length;
                codeSource.Append(code[..Math.Min(code.Length, remaining)]);
                source.Append(' ');
                index = codeEnd - 1;
                continue;
            }

            if (markdown[index] == '[')
            {
                var labelEnd = markdown.IndexOf(']', index + 1);
                if (labelEnd > index
                    && labelEnd + 1 < markdown.Length
                    && markdown[labelEnd + 1] == '(')
                {
                    var targetEnd = markdown.IndexOf(')', labelEnd + 2);
                    if (targetEnd > labelEnd)
                    {
                        source.Append(markdown, index + 1, labelEnd - index - 1);
                        index = targetEnd;
                        continue;
                    }
                }
            }

            source.Append(markdown[index]);
        }

        var visibleText = source.ToString();
        return codeSource is not null && StrataTextDirectionDetector.DetectLeading(visibleText) is null
            ? codeSource.ToString()
            : visibleText;
    }

    internal static void ApplyDirectionalTextLayout(
        Control control,
        FlowDirection flowDirection,
        string? sourceText = null)
    {
        var textBlock = FindSelectableTextBlock(control);
        if (textBlock is not null)
        {
            ApplyDirectionalTextLayout(textBlock, flowDirection, sourceText);
            if (control is MarkdownQuoteBorder quote)
                quote.FlowDirection = textBlock.FlowDirection;
        }
    }

    private void RefreshDirectionalTextControls(
        string normalized,
        IReadOnlyList<MdBlock> blocks,
        IReadOnlyList<MdBlockGroup> groups,
        bool rebuildContent)
    {
        if (groups.Count == 0)
        {
            if (_contentHost.Children.Count != 1)
                return;

            if (rebuildContent)
            {
                if (!TryUpdateTextBlockInPlace(_contentHost.Children[0], normalized))
                    RebuildPlainText(normalized);
            }
            else
            {
                ApplyDirectionalTextLayout(_contentHost.Children[0], FlowDirection, normalized);
            }

            return;
        }

        var groupCount = Math.Min(groups.Count, _contentHost.Children.Count);
        for (var groupIndex = 0; groupIndex < groupCount; groupIndex++)
        {
            var group = groups[groupIndex];
            if (group.Count > 1)
            {
                if (IsMergeableKind(group.Kind))
                {
                    if (rebuildContent)
                    {
                        if (!TryUpdateMergedGroupInPlace(_contentHost.Children[groupIndex], blocks, group))
                            ReplaceTextGroupControl(groupIndex, blocks, group);
                    }
                    else
                    {
                        ApplyDirectionalTextLayout(
                            _contentHost.Children[groupIndex],
                            FlowDirection,
                            GetGroupDirectionSource(blocks, group));
                    }
                }
                continue;
            }

            var block = blocks[group.StartIndex];
            if (block.Kind == MdBlockKind.Table && rebuildContent)
            {
                if (_contentHost.Children[groupIndex] is MarkdownTableView tableView)
                    tableView.RefreshDirection(this);
                else
                    ReplaceTextGroupControl(groupIndex, blocks, group);
                continue;
            }

            if (!IsTextBlockKind(block.Kind))
                continue;

            if (rebuildContent)
            {
                if (!TryUpdateTextBlockInPlace(_contentHost.Children[groupIndex], block.Content, block))
                    ReplaceTextGroupControl(groupIndex, blocks, group);
            }
            else
            {
                ApplyDirectionalTextLayout(_contentHost.Children[groupIndex], FlowDirection, block.Content);
            }
        }
    }

    private void ReplaceTextGroupControl(
        int groupIndex,
        IReadOnlyList<MdBlock> blocks,
        MdBlockGroup group)
    {
        var existing = _contentHost.Children[groupIndex];
        var replacement = group.Count > 1
            ? CreateMergedTextControl(blocks, group)
            : CreateControlForBlock(blocks[group.StartIndex]);

        RemoveLinkRunsForControl(existing);
        _contentHost.Children[groupIndex] = replacement;
    }

    // The text is built for long-press selection, from blocks a finger takes anywhere on.
    private bool _touchBlocks;

    private MarkdownTextBlock NewTextBlock() => _touchBlocks ? new TouchMarkdownTextBlock() : new MarkdownTextBlock();

    private SelectableTextBlock CreateRichText(string text, double fontSize, double lineHeight, TextWrapping wrapping, string? prefix = null)
    {
        var textBlock = NewTextBlock();
        textBlock.FontSize = fontSize;
        textBlock.LineHeight = lineHeight;
        textBlock.TextWrapping = wrapping;
        textBlock.ClipToBounds = false;
        textBlock.Margin = ZeroThickness;
        ApplyDirectionalTextLayout(textBlock, FlowDirection, text);
        var inlines = new InlineCollection();
        var hadLinks = AppendFormattedInlines(textBlock, inlines, text, prefix, forceInlines: false);
        ApplyFormattedInlines(textBlock, inlines, lineHeight);

        if (hadLinks)
        {
            AttachLinkHandlers(textBlock);
        }

        return textBlock;
    }

    private static void ApplyFormattedInlines(SelectableTextBlock textBlock, InlineCollection inlines, double lineHeight)
    {
        // A fixed text line height clips inline images instead of measuring their full height. Formulas keep it: the
        // text block makes room for the tall ones.
        textBlock.LineHeight = inlines.Any(inline => inline is InlineUIContainer and not InlineMathContainer)
            ? double.NaN
            : lineHeight;
        if (inlines.Count > 0)
            textBlock.Inlines = inlines;
    }

    /// <summary>
    /// Span-based inline parser. Scans text character-by-character to find inline
    /// code, bold, italic, bold-italic, and links without allocating regex Match objects.
    /// Inspired by FastAvaloniaMarkdown's zero-allocation inline parser.
    /// Returns true if any link inlines were added.
    /// </summary>
    internal bool AppendFormattedInlines(SelectableTextBlock target, string text, string? prefix = null, bool forceInlines = false) =>
        AppendFormattedInlines(target, target.Inlines, text, prefix, forceInlines);

    /// <summary>
    /// Appends <paramref name="text"/>'s inlines to <paramref name="inlines"/>, laid out for
    /// <paramref name="target"/>. Build a new text's inlines in a collection of their own and give it to the
    /// text block once: every inline added to a selectable text block's own collection re-reads all its text
    /// to keep the selection in range, which made long paragraphs quadratic.
    /// </summary>
    private bool AppendFormattedInlines(SelectableTextBlock target, InlineCollection? inlines, string text, string? prefix, bool forceInlines)
    {
        if (!string.IsNullOrEmpty(prefix) && string.IsNullOrEmpty(text))
        {
            var displayPrefix = PrepareDirectionalText(target, prefix);
            if (forceInlines)
                inlines?.Add(new Run(displayPrefix));
            else
                target.Text = displayPrefix;
            return false;
        }

        if (string.IsNullOrEmpty(text))
            return false;

        var span = text.AsSpan();

        // Fast path: no special characters — set Text directly (no Inlines list)
        // Skip when forceInlines is set (merged groups need Run objects to preserve
        // previously added LineBreak/Run inlines from earlier items in the group).
        if (!forceInlines && span.IndexOfAny('`', '*', '[') < 0 && span.IndexOfAny('~', '_', '!') < 0
            && span.IndexOfAny('$', '\\') < 0
            && span.IndexOf("://", StringComparison.Ordinal) < 0)
        {
            target.Text = PrepareDirectionalText(
                target,
                string.IsNullOrEmpty(prefix) ? text : prefix + text);
            return false;
        }

        if (!string.IsNullOrEmpty(prefix))
            inlines?.Add(new Run(PrepareDirectionalText(target, prefix)));

        int pos = 0;
        int textStart = 0;
        bool hasLinks = false;

        while (pos < span.Length)
        {
            var c = span[pos];

            // Inline code: `code` or ``code``
            if (MarkdownParser.TryMatchCodeSpan(span, pos, out var codeEnd, out var code))
            {
                // Flush preceding plain text
                if (pos > textStart)
                    inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                inlines?.Add(CreateInlineCode(code.ToString(), target.FontSize));
                pos = codeEnd;
                textStart = pos;
                continue;
            }

            // Inline LaTeX math: $...$, \(...\), inline $$...$$, inline \[...\]
            if (c is '$' or '\\' && MathDelimiterParser.TryMatchInlineMath(span, pos, out var mathEnd, out var latex, out var sourceMarkdown, out var isDisplayMath))
            {
                if (pos > textStart)
                    inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                inlines?.Add(CreateInlineMath(latex, sourceMarkdown, isDisplayMath, target.FontSize));
                pos = mathEnd;
                textStart = pos;
                continue;
            }

            // Bold/Italic with *
            if (c == '*')
            {
                // Count consecutive asterisks
                int starCount = 1;
                while (pos + starCount < span.Length && span[pos + starCount] == '*')
                    starCount++;

                if (starCount >= 3)
                {
                    // Try bold-italic: ***text***
                    int closeIdx = FindClosingDelimiter(span, pos + 3, '*', 3);
                    if (closeIdx >= 0)
                    {
                        if (pos > textStart)
                            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                        var innerText = text[(pos + 3)..closeIdx];
                        hasLinks |= AppendNestedCodeInlines(target, inlines, innerText, FontWeight.Bold, FontStyle.Italic);
                        pos = closeIdx + 3;
                        textStart = pos;
                        continue;
                    }
                }

                if (starCount >= 2)
                {
                    // Try bold: **text**
                    int closeIdx = FindClosingDelimiter(span, pos + 2, '*', 2);
                    if (closeIdx >= 0)
                    {
                        if (pos > textStart)
                            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                        var innerText = text[(pos + 2)..closeIdx];
                        hasLinks |= AppendNestedCodeInlines(target, inlines, innerText, FontWeight.Bold, FontStyle.Normal);
                        pos = closeIdx + 2;
                        textStart = pos;
                        continue;
                    }
                }

                if (starCount >= 1)
                {
                    // Try italic: *text*
                    int closeIdx = FindClosingDelimiter(span, pos + 1, '*', 1);
                    if (closeIdx >= 0)
                    {
                        if (pos > textStart)
                            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                        var innerText = text[(pos + 1)..closeIdx];
                        hasLinks |= AppendNestedCodeInlines(target, inlines, innerText, FontWeight.Normal, FontStyle.Italic);
                        pos = closeIdx + 1;
                        textStart = pos;
                        continue;
                    }
                }
            }

            // Citation: [1](url), [^id] or ([Site](url)); an app's own link is its chip instead.
            if (c is '[' or '(' && TryMatchCitation(span, pos, out var citationEnd, out var citationLabel,
                    out var citationTarget, out var footnoteId) && !IsAppLink(citationTarget))
            {
                if (pos > textStart)
                    inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));
                inlines?.Add(CreateCitationRun(citationLabel, citationTarget, footnoteId, target.FontSize));
                hasLinks = true;
                pos = citationEnd;
                textStart = pos;
                continue;
            }

            // Link: [text](url)
            if (c == '[')
            {
                int bracketClose = FindClosingBracket(span, pos + 1);
                if (bracketClose >= 0 && bracketClose + 1 < span.Length && span[bracketClose + 1] == '(')
                {
                    int parenClose = FindClosingParen(span, bracketClose + 2);
                    if (parenClose >= 0)
                    {
                        if (pos > textStart)
                            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                        var linkLabel = text[(pos + 1)..bracketClose];
                        var linkTarget = NormalizeLinkTarget(text[(bracketClose + 2)..parenClose]);

                        if (IsAppLink(linkTarget))
                        {
                            inlines?.Add(CreateAppLinkRun(linkLabel, linkTarget));
                            hasLinks = true;
                            pos = parenClose + 1;
                            textStart = pos;
                            continue;
                        }

                        var linkRun = new Run(PrepareDirectionalText(target, linkLabel))
                        {
                            Foreground = _linkBrush ??= ResolveLinkBrush(),
                            TextDecorations = TextDecorations.Underline,
                        };
                        _linkRuns[linkRun] = linkTarget;
                        hasLinks = true;
                        inlines?.Add(linkRun);
                        pos = parenClose + 1;
                        textStart = pos;
                        continue;
                    }
                }
            }

            // Image: ![alt](url)
            if (c == '!' && pos + 1 < span.Length && span[pos + 1] == '[')
            {
                int bracketClose = FindClosingBracket(span, pos + 2);
                if (bracketClose >= 0 && bracketClose + 1 < span.Length && span[bracketClose + 1] == '(')
                {
                    int parenClose = FindClosingParen(span, bracketClose + 2);
                    if (parenClose >= 0)
                    {
                        if (pos > textStart)
                            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                        var altText = text[(pos + 2)..bracketClose];
                        var imageUrl = text[(bracketClose + 2)..parenClose].Trim();
                        inlines?.Add(CreateImageInline(
                            PrepareDirectionalText(target, altText),
                            imageUrl,
                            target.FontSize));
                        pos = parenClose + 1;
                        textStart = pos;
                        continue;
                    }
                }
            }

            // Strikethrough: ~~text~~
            if (c == '~' && pos + 1 < span.Length && span[pos + 1] == '~')
            {
                int closeIdx = FindClosingDelimiter(span, pos + 2, '~', 2);
                if (closeIdx >= 0)
                {
                    if (pos > textStart)
                        inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                    var innerText = text[(pos + 2)..closeIdx];
                    inlines?.Add(new Run(PrepareDirectionalText(target, innerText))
                    {
                        TextDecorations = TextDecorations.Strikethrough,
                    });
                    pos = closeIdx + 2;
                    textStart = pos;
                    continue;
                }
            }

            // Bold/Italic with _ (only at word boundary — skip mid-word underscores)
            if (c == '_' && (pos == 0 || !char.IsLetterOrDigit(span[pos - 1])))
            {
                int underCount = 1;
                while (pos + underCount < span.Length && span[pos + underCount] == '_')
                    underCount++;

                if (underCount >= 2)
                {
                    int closeIdx = FindClosingDelimiter(span, pos + 2, '_', 2);
                    if (closeIdx >= 0 && (closeIdx + 2 >= span.Length || !char.IsLetterOrDigit(span[closeIdx + 2])))
                    {
                        if (pos > textStart)
                            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                        var innerText = text[(pos + 2)..closeIdx];
                        hasLinks |= AppendNestedCodeInlines(target, inlines, innerText, FontWeight.Bold, FontStyle.Normal);
                        pos = closeIdx + 2;
                        textStart = pos;
                        continue;
                    }
                }

                if (underCount >= 1)
                {
                    int closeIdx = FindClosingDelimiter(span, pos + 1, '_', 1);
                    if (closeIdx >= 0 && (closeIdx + 1 >= span.Length || !char.IsLetterOrDigit(span[closeIdx + 1])))
                    {
                        if (pos > textStart)
                            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));

                        var innerText = text[(pos + 1)..closeIdx];
                        hasLinks |= AppendNestedCodeInlines(target, inlines, innerText, FontWeight.Normal, FontStyle.Italic);
                        pos = closeIdx + 1;
                        textStart = pos;
                        continue;
                    }
                }
            }

            // Autolink: https://… or <https://…>
            if (c is '<' or 'h' or 'H' && TryMatchAutolink(span, pos, out var autolinkEnd, out var autolinkUrl))
            {
                if (pos > textStart)
                    inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos])));
                inlines?.Add(CreateLinkRun(autolinkUrl, autolinkUrl));
                hasLinks = true;
                pos = autolinkEnd;
                textStart = pos;
                continue;
            }

            pos++;
        }

        // Flush remaining plain text
        if (textStart == 0 && pos == span.Length)
        {
            // No formatting found — set Text directly (avoids creating Inlines)
            // When forceInlines is active, always use a Run to avoid clearing
            // inlines that were already appended for prior items in a merged group.
            if (!forceInlines && (inlines == null || inlines.Count == 0))
                target.Text = PrepareDirectionalText(target, text);
            else
                inlines?.Add(new Run(PrepareDirectionalText(target, text)));
        }
        else if (textStart < span.Length)
        {
            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..])));
        }

        return hasLinks;
    }

    /// <summary>
    /// Span-based nested inline scanner for bold/italic content. Handles inline code
    /// and links within styled text. Returns true if any link inlines were added.
    /// </summary>
    internal bool AppendNestedCodeInlines(SelectableTextBlock target, InlineCollection? inlines, string text,
        FontWeight weight, FontStyle style)
    {
        var span = text.AsSpan();
        int pos = 0;
        int textStart = 0;
        bool foundSpecial = false;
        bool hasLinks = false;

        while (pos < span.Length)
        {
            if (MarkdownParser.TryMatchCodeSpan(span, pos, out var codeEnd, out var code))
            {
                foundSpecial = true;

                if (pos > textStart)
                    inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos]))
                    {
                        FontWeight = weight,
                        FontStyle = style
                    });

                inlines?.Add(CreateInlineCode(code.ToString(), target.FontSize, weight, style));
                pos = codeEnd;
                textStart = pos;
                continue;
            }

            // Inline LaTeX math inside styled spans (e.g., **$\alpha + \beta$**)
            if (span[pos] is '$' or '\\' && MathDelimiterParser.TryMatchInlineMath(span, pos, out var nestedMathEnd, out var nestedLatex, out var nestedSource, out var nestedDisplay))
            {
                foundSpecial = true;
                if (pos > textStart)
                    inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos]))
                    {
                        FontWeight = weight,
                        FontStyle = style
                    });

                inlines?.Add(CreateInlineMath(nestedLatex, nestedSource, nestedDisplay, target.FontSize));
                pos = nestedMathEnd;
                textStart = pos;
                continue;
            }

            // Citation: [1](url), [^id] or ([Site](url)); an app's own link is its chip instead.
            if (span[pos] is '[' or '(' && TryMatchCitation(span, pos, out var citationEnd, out var citationLabel,
                    out var citationTarget, out var footnoteId) && !IsAppLink(citationTarget))
            {
                foundSpecial = true;
                hasLinks = true;
                if (pos > textStart)
                    inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos]))
                    {
                        FontWeight = weight,
                        FontStyle = style
                    });
                inlines?.Add(CreateCitationRun(citationLabel, citationTarget, footnoteId, target.FontSize));
                pos = citationEnd;
                textStart = pos;
                continue;
            }

            // Link: [text](url)
            if (span[pos] == '[')
            {
                int bracketClose = FindClosingBracket(span, pos + 1);
                if (bracketClose >= 0 && bracketClose + 1 < span.Length && span[bracketClose + 1] == '(')
                {
                    int parenClose = FindClosingParen(span, bracketClose + 2);
                    if (parenClose >= 0)
                    {
                        foundSpecial = true;
                        hasLinks = true;

                        if (pos > textStart)
                            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos]))
                            {
                                FontWeight = weight,
                                FontStyle = style
                            });

                        var linkLabel = text[(pos + 1)..bracketClose];
                        var linkTarget = NormalizeLinkTarget(text[(bracketClose + 2)..parenClose]);

                        if (IsAppLink(linkTarget))
                        {
                            inlines?.Add(CreateAppLinkRun(linkLabel, linkTarget, weight, style));
                            pos = parenClose + 1;
                            textStart = pos;
                            continue;
                        }

                        var linkRun = new Run(PrepareDirectionalText(target, linkLabel))
                        {
                            FontWeight = weight,
                            FontStyle = style,
                            Foreground = _linkBrush ??= ResolveLinkBrush(),
                            TextDecorations = TextDecorations.Underline,
                        };
                        _linkRuns[linkRun] = linkTarget;
                        inlines?.Add(linkRun);
                        pos = parenClose + 1;
                        textStart = pos;
                        continue;
                    }
                }
            }

            // Strikethrough: ~~text~~
            if (span[pos] == '~' && pos + 1 < span.Length && span[pos + 1] == '~')
            {
                int closeIdx = FindClosingDelimiter(span, pos + 2, '~', 2);
                if (closeIdx >= 0)
                {
                    foundSpecial = true;

                    if (pos > textStart)
                        inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos]))
                        {
                            FontWeight = weight,
                            FontStyle = style
                        });

                    var innerText = text[(pos + 2)..closeIdx];
                    inlines?.Add(new Run(PrepareDirectionalText(target, innerText))
                    {
                        FontWeight = weight,
                        FontStyle = style,
                        TextDecorations = TextDecorations.Strikethrough,
                    });
                    pos = closeIdx + 2;
                    textStart = pos;
                    continue;
                }
            }

            // Autolink: https://… or <https://…>
            if (span[pos] is '<' or 'h' or 'H' && TryMatchAutolink(span, pos, out var autolinkEnd, out var autolinkUrl))
            {
                foundSpecial = true;
                hasLinks = true;
                if (pos > textStart)
                    inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..pos]))
                    {
                        FontWeight = weight,
                        FontStyle = style
                    });
                inlines?.Add(CreateLinkRun(autolinkUrl, autolinkUrl, weight, style));
                pos = autolinkEnd;
                textStart = pos;
                continue;
            }

            pos++;
        }

        if (!foundSpecial)
        {
            inlines?.Add(new Run(PrepareDirectionalText(target, text))
            {
                FontWeight = weight,
                FontStyle = style
            });
        }
        else if (textStart < span.Length)
        {
            inlines?.Add(new Run(PrepareDirectionalText(target, text[textStart..]))
            {
                FontWeight = weight,
                FontStyle = style
            });
        }

        return hasLinks;
    }

    private static string PrepareDirectionalText(SelectableTextBlock target, string text)
    {
        var flowDirection = StrataTextDirectionDetector.DetectLeading(text)
                            ?? StrataTextDirectionDetector.Detect(text)
                            ?? target.FlowDirection;
        return StrataTextDirectionDetector.OrientFlowArrows(text, flowDirection);
    }

    /// <summary>
    /// A web address written without link syntax at <paramref name="pos"/>: bare (https://example.com)
    /// or in angle brackets (&lt;https://example.com&gt;), as GitHub-flavored markdown links them. A bare
    /// address leaves out the punctuation that ends its sentence and a closing parenthesis it didn't open.
    /// </summary>
    internal static bool TryMatchAutolink(ReadOnlySpan<char> span, int pos, out int end, out string url)
    {
        end = pos;
        url = "";
        if (span[pos] == '<')
        {
            var close = span[(pos + 1)..].IndexOfAny('>', '<');
            if (close <= 0 || span[pos + 1 + close] != '>')
                return false;
            var inner = span.Slice(pos + 1, close);
            if (WebSchemeLength(inner) is not (> 0 and var scheme) || inner.ContainsAny(' ', '\t', '\n')
                || !HasAddressAfterScheme(inner[scheme..]))
                return false;
            url = inner.ToString();
            end = pos + close + 2;
            return true;
        }

        if (pos > 0 && (char.IsLetterOrDigit(span[pos - 1]) || "/.:-_@=&#%+~".Contains(span[pos - 1])))
            return false;
        var schemeLength = WebSchemeLength(span[pos..]);
        if (schemeLength == 0)
            return false;

        var stop = pos + schemeLength;
        // CJK and other scripts put their own punctuation (。，」) right after an address, with no space.
        while (stop < span.Length && !char.IsWhiteSpace(span[stop]) && span[stop] is not ('<' or '>' or '"' or '`')
               && !(span[stop] > '\u007f' && char.IsPunctuation(span[stop])))
            stop++;
        while (stop > pos + schemeLength)
        {
            var last = span[stop - 1];
            if (".,:;!?*_~'".Contains(last)
                || last == ')' && span[pos..stop].Count(')') > span[pos..stop].Count('(')
                || last == ']' && span[pos..stop].Count(']') > span[pos..stop].Count('['))
            {
                stop--;
                continue;
            }
            break;
        }
        if (!HasAddressAfterScheme(span[(pos + schemeLength)..stop]))
            return false;
        url = span[pos..stop].ToString();
        end = stop;
        return true;

        static int WebSchemeLength(ReadOnlySpan<char> text) =>
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8
            : text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;

        static bool HasAddressAfterScheme(ReadOnlySpan<char> rest) => rest.Length > 0 && char.IsLetterOrDigit(rest[0]);
    }

    private Run CreateLinkRun(string label, string target, FontWeight weight = default, FontStyle style = default)
    {
        var linkRun = new Run(label)
        {
            Foreground = _linkBrush ??= ResolveLinkBrush(),
            TextDecorations = TextDecorations.Underline,
        };
        if (weight != default)
            linkRun.FontWeight = weight;
        if (style != default)
            linkRun.FontStyle = style;
        _linkRuns[linkRun] = NormalizeLinkTarget(target);
        return linkRun;
    }

    /// <summary>
    /// Finds closing delimiter sequence (e.g., **, ***) starting from <paramref name="start"/>,
    /// outside of the code and formulas on the way.
    /// Returns index of the first char of the closing delimiter, or -1 if not found.
    /// </summary>
    internal static int FindClosingDelimiter(ReadOnlySpan<char> span, int start, char delimiter, int count)
    {
        for (int i = start; i <= span.Length - count; i++)
        {
            if (MathDelimiterParser.TryFindCodeOrMath(span, i, out var literalEnd, out _))
            {
                i = literalEnd - 1;
                continue;
            }

            if (span[i] == delimiter)
            {
                int matchCount = 1;
                while (matchCount < count && i + matchCount < span.Length && span[i + matchCount] == delimiter)
                    matchCount++;

                if (matchCount >= count)
                    return i;
            }
        }
        return -1;
    }

    /// <summary>Finds matching ] for a [ starting from <paramref name="start"/>.</summary>
    internal static int FindClosingBracket(ReadOnlySpan<char> span, int start)
    {
        for (int i = start; i < span.Length; i++)
        {
            if (span[i] == ']') return i;
            if (span[i] == '[') return -1; // nested brackets not supported
        }
        return -1;
    }

    /// <summary>Finds matching ) for a ( starting from <paramref name="start"/>.</summary>
    internal static int FindClosingParen(ReadOnlySpan<char> span, int start)
    {
        int depth = 1;
        for (int i = start; i < span.Length; i++)
        {
            if (span[i] == '(') depth++;
            else if (span[i] == ')')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// Opens a markdown link. Routed through the <see cref="TopLevel"/>'s launcher rather than
    /// <c>Process.Start</c> so links work on every platform Strata runs on — mobile heads have no
    /// shell to start a process with, and a tapped link there would silently do nothing.
    /// <c>Process.Start</c> stays as the fallback for a control that is not attached to a TopLevel.
    /// </summary>
    private void OpenLink(string linkTarget)
    {
        linkTarget = NormalizeLinkTarget(linkTarget);

        if (string.IsNullOrWhiteSpace(linkTarget))
            return;

        var launcher = TopLevel.GetTopLevel(this)?.Launcher;

        try
        {
            if (IsAppLink(linkTarget))
            {
                AppLinkHandler!.Open(linkTarget, this);
                return;
            }

            if (Uri.TryCreate(linkTarget, UriKind.Absolute, out var absoluteUri))
            {
                if (IsAllowedExternalUri(absoluteUri)
                    || (AllowLocalFileLinks && absoluteUri.IsFile))
                {
                    if (launcher is not null)
                        _ = launcher.LaunchUriAsync(absoluteUri);
                    else
                        ShellOpen(absoluteUri.ToString());
                }

                return;
            }

            if (!AllowLocalFileLinks)
                return;

            var resolvedPath = ResolveLocalPath(linkTarget);
            if (string.IsNullOrWhiteSpace(resolvedPath))
                return;

            if (launcher is null)
                ShellOpen(resolvedPath);
            else if (Directory.Exists(resolvedPath))
                _ = launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(resolvedPath));
            else if (File.Exists(resolvedPath))
                _ = launcher.LaunchFileInfoAsync(new FileInfo(resolvedPath));
            else
                ShellOpen(resolvedPath);
        }
        catch
        {
        }
    }

    private static void ShellOpen(string target)
    {
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsBrowser())
            return;

        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private string BuildLinkTooltip(string linkTarget)
    {
        linkTarget = NormalizeLinkTarget(linkTarget);

        if (Uri.TryCreate(linkTarget, UriKind.Absolute, out var absoluteUri))
        {
            return IsAllowedExternalUri(absoluteUri)
                   || (AllowLocalFileLinks && absoluteUri.IsFile)
                ? UiLabels.Format("openLink", absoluteUri)
                : UiLabels.Format("blockedLink", absoluteUri);
        }

        if (AllowLocalFileLinks)
        {
            var resolvedPath = ResolveLocalPath(linkTarget);
            if (!string.IsNullOrWhiteSpace(resolvedPath))
                return UiLabels.Format("openFile", resolvedPath);
        }

        return UiLabels.Format("reference", linkTarget);
    }

    internal static bool IsAllowedExternalUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp
        || uri.Scheme == Uri.UriSchemeHttps
        || uri.Scheme == Uri.UriSchemeMailto;

    private static string? ResolveLocalPath(string linkTarget)
    {
        linkTarget = NormalizeLinkTarget(linkTarget);

        if (Path.IsPathRooted(linkTarget))
            return File.Exists(linkTarget) ? linkTarget : null;

        var current = Directory.GetCurrentDirectory();
        var candidate = Path.GetFullPath(Path.Combine(current, linkTarget));
        if (File.Exists(candidate))
            return candidate;

        var cursor = new DirectoryInfo(current);
        for (var i = 0; i < 6 && cursor is not null; i++)
        {
            candidate = Path.Combine(cursor.FullName, linkTarget);
            if (File.Exists(candidate))
                return candidate;

            cursor = cursor.Parent;
        }

        return null;
    }

    internal static string NormalizeLinkTarget(string linkTarget)
    {
        var trimmed = linkTarget.Trim();
        StringBuilder? cleaned = null;

        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                if (cleaned is null)
                {
                    cleaned = new StringBuilder(trimmed.Length);
                    if (i > 0)
                        cleaned.Append(trimmed, 0, i);
                }

                continue;
            }

            cleaned?.Append(c);
        }

        return cleaned?.ToString() ?? trimmed;
    }


    /// <summary>
    /// Updates a code block control in-place during streaming, avoiding full control
    /// re-creation. Returns false if the control structure doesn't match.
    /// </summary>
    private static bool TryUpdateCodeBlockInPlace(Control existing, string newContent)
    {
        // Navigate: Border (shell) -> StackPanel -> [1] ScrollViewer -> StrataCodeBlock
        if (existing is not Border { Child: StackPanel stack } || stack.Children.Count < 2)
            return false;

        if (stack.Children[1] is not ScrollViewer { Content: StrataCodeBlock codeBlock } scroller)
            return false;

        var normalizedCode = newContent.TrimEnd('\r', '\n');
        var displayCode = string.IsNullOrWhiteSpace(normalizedCode) ? " " : normalizedCode;

        codeBlock.Text = displayCode;
        var lineCount = CountLines(displayCode);
        codeBlock.MinHeight = lineCount * StrataCodeBlock.CodeLineHeight;
        return true;
    }

    /// <summary>Returns true for block kinds whose control contains an updatable SelectableTextBlock.</summary>
    private static bool IsTextBlockKind(MdBlockKind kind) =>
        kind is MdBlockKind.Paragraph or MdBlockKind.Heading or MdBlockKind.Bullet or MdBlockKind.NumberedItem or MdBlockKind.Blockquote or MdBlockKind.TaskItem;

    /// <summary>Returns true for block kinds that can be merged into a single SelectableTextBlock when consecutive.</summary>
    private static bool IsMergeableKind(MdBlockKind kind) =>
        kind is MdBlockKind.Paragraph or MdBlockKind.Heading or MdBlockKind.Bullet
            or MdBlockKind.NumberedItem or MdBlockKind.TaskItem;

    /// <summary>
    /// Scans blocks and produces groups of consecutive mergeable blocks.
    /// Consecutive text-based blocks merge while their resolved writing direction remains the same.
    /// Per-block formatting is applied via Run-level styling in <see cref="PopulateMergedInlines"/>.
    /// </summary>
    private static void ComputeGroups(IReadOnlyList<MdBlock> blocks, List<MdBlockGroup> groups)
    {
        groups.Clear();
        if (blocks.Count == 0) return;

        int i = 0;
        while (i < blocks.Count)
        {
            var block = blocks[i];
            if (block.Kind == MdBlockKind.Footnote)
            {
                // Definitions that follow one another make one list of notes.
                var footnotesStart = i;
                while (i < blocks.Count && blocks[i].Kind == MdBlockKind.Footnote)
                    i++;
                groups.Add(new MdBlockGroup(footnotesStart, i - footnotesStart, MdBlockKind.Footnote, 0));
                continue;
            }

            if (!IsMergeableKind(block.Kind))
            {
                groups.Add(new MdBlockGroup(i, 1, block.Kind, block.Level));
                i++;
                continue;
            }

            int groupStart = i;
            var groupDirection = DetectBlockDirection(block);
            i++;
            while (i < blocks.Count && IsMergeableKind(blocks[i].Kind))
            {
                var nextDirection = DetectBlockDirection(blocks[i]);
                if (groupDirection is not null
                    && nextDirection is not null
                    && groupDirection != nextDirection)
                {
                    break;
                }

                groupDirection ??= nextDirection;
                i++;
            }
            groups.Add(new MdBlockGroup(groupStart, i - groupStart, MdBlockKind.Paragraph, 0));
        }
    }

    private static FlowDirection? DetectBlockDirection(MdBlock block) =>
        StrataTextDirectionDetector.DetectLeading(GetVisibleMarkdownDirectionSource(block.Content));

    /// <summary>
    /// Updates the SelectableTextBlock inside an existing paragraph/blockquote/task
    /// control in-place. Avoids recreating the Grid/Border/SelectableTextBlock subtree.
    /// Returns false if the control structure doesn't match expectations.
    /// </summary>
    private bool TryUpdateTextBlockInPlace(Control existing, string newContent, MdBlock? block = null)
    {
        // A list item's marker and a heading's size aren't in their content, which is all that's written here.
        if (block?.Kind is MdBlockKind.Heading or MdBlockKind.Bullet or MdBlockKind.NumberedItem)
            return false;

        var tb = FindSelectableTextBlock(existing);
        if (tb is null)
            return false;

        // Remove old link runs for this text block before clearing inlines
        RemoveLinkRunsForTextBlock(tb);

        tb.Text = null;
        tb.Inlines?.Clear();
        ApplyDirectionalTextLayout(tb, FlowDirection, newContent);
        if (existing is MarkdownQuoteBorder quote)
            quote.FlowDirection = tb.FlowDirection;
        if (block is { Kind: MdBlockKind.TaskItem } task)
        {
            // A task streams in with its checkbox kept in front of it.
            PopulateTaskItem(tb, newContent, task.Level == 1);
        }
        else
        {
            var inlines = new InlineCollection();
            AppendFormattedInlines(tb, inlines, newContent, null, forceInlines: false);
            ApplyFormattedInlines(tb, inlines, tb.FontSize * TextLineHeightRatio);
        }

        // Re-wire link handlers if needed
        if (tb.Inlines != null)
        {
            bool hasLinks = false;
            foreach (var inline in tb.Inlines)
            {
                if (inline is Run run && _linkRuns.ContainsKey(run))
                {
                    hasLinks = true;
                    break;
                }
            }

            // Detach/attach handlers as needed
            DetachLinkHandlers(tb);
            if (hasLinks)
            {
                AttachLinkHandlers(tb);
            }
        }

        // The InlineCodeLayer draws rounded backgrounds behind InlineCodeRun spans.
        // Its Render is not automatically re-called when the child TextBlock's
        // inlines change, so we must explicitly invalidate it.
        (tb.Parent as Visual)?.InvalidateVisual();

        return true;
    }

    /// <summary>Finds the SelectableTextBlock inside paragraph/heading/bullet/numbered/blockquote controls.</summary>
    private static SelectableTextBlock? FindSelectableTextBlock(Control control)
    {
        // Paragraph/Heading: the control IS a SelectableTextBlock
        if (control is SelectableTextBlock stb)
            return stb;

        if (control is MarkdownQuoteBorder quote)
            return quote.TextBlock;

        // InlineCodeLayer or other Decorator wrapping a TextBlock
        if (control is Decorator { Child: Control decoratorChild })
            return FindSelectableTextBlock(decoratorChild);

        // Bullet/NumberedItem: Grid with content at column 2
        if (control is Grid grid)
        {
            for (int i = 0; i < grid.Children.Count; i++)
            {
                if (grid.Children[i] is Control child && Grid.GetColumn(child) == 2)
                    return FindSelectableTextBlock(child);
            }
        }

        return null;
    }

    /// <summary>Removes link tracking entries for Run objects belonging to a specific text block.</summary>
    private void RemoveLinkRunsForTextBlock(SelectableTextBlock tb)
    {
        if (_linkRuns.Count == 0 || tb.Inlines == null)
            return;

        foreach (var inline in tb.Inlines)
        {
            if (inline is Run run)
                _linkRuns.Remove(run);
        }
    }

    /// <summary>Cleans up link tracking for all SelectableTextBlocks inside a control being removed.</summary>
    private void RemoveLinkRunsForControl(Control control)
    {
        if (_linkRuns.Count == 0)
            return;

        var tb = FindSelectableTextBlock(control);
        if (tb is not null)
            RemoveLinkRunsForTextBlock(tb);
    }

    /// <summary>Counts newline characters in a string + 1, without allocating a Split array.</summary>
    private static int CountLines(string text)
    {
        int count = 1;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') count++;
        return count;
    }

    private Control CreateCodeBlockControl(string code, string language)
    {
        var normalizedCode = code.TrimEnd('\r', '\n');
        var displayCode = string.IsNullOrWhiteSpace(normalizedCode) ? " " : normalizedCode;
        var lineCount = CountLines(displayCode);

        var shell = new MarkdownBorder { Name = "MarkdownCode" };
        shell.Classes.Add("strata-md-code-block");

        var langText = language?.Trim().ToLowerInvariant() ?? string.Empty;
        var wrap = langText is "" or "text" or "txt" or "plain" or "plaintext" or "plain-text"
            or "markdown" or "md";

        // Header row with language label + copy button
        var headerRow = new DockPanel
        {
            Margin = new Thickness(10, 6, 6, 0)
        };

        if (!string.IsNullOrWhiteSpace(langText))
        {
            var label = new TextBlock
            {
                Text = langText,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            label.Classes.Add("strata-md-code-lang");
            headerRow.Children.Add(label);
        }

        var copyBtn = new Button
        {
            Content = new TextBlock
            {
                Text = UiLabels["copy"],
                FontSize = 11,
                Foreground = Brushes.Gray
            },
            Padding = new Thickness(8, 2),
            MinHeight = 0,
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = HandCursorLazy.Value
        };
        copyBtn.Classes.Add("subtle");
        DockPanel.SetDock(copyBtn, Dock.Right);
        headerRow.Children.Insert(0, copyBtn);

        // Syntax-highlighted code block.
        // MinHeight on the code block ensures the text keeps its natural height
        // even when the horizontal scrollbar appears and the ScrollViewer's
        // internal Grid must allocate an extra row for it.
        // Horizontal padding is applied as Margin on the code block (not Padding
        // on the ScrollViewer) so it is included in the scroll extent — otherwise
        // the last ~20 px of long lines would be unreachable.
        var codeBlock = new StrataCodeBlock
        {
            DeferHighlighting = IsVirtualizedTranscript,
            Language = langText,
            Text = displayCode,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = lineCount * StrataCodeBlock.CodeLineHeight,
            Margin = new Thickness(10, 0, 10, 0),
        };
        codeBlock.Classes.Add("strata-md-code-editor");

        var scroller = new ScrollViewer
        {
            Content = codeBlock,
            HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 400,
            Padding = new Thickness(0, 4, 0, 8),
        };
        scroller.Classes.Add("strata-md-code-scroll");

        // Read text from the code block directly (not a closure capture) so in-place
        // streaming updates to codeBlock.Text are reflected in the copy action.
        copyBtn.Click += async (_, _) =>
        {
            var topLevel = TopLevel.GetTopLevel(copyBtn);
            if (topLevel?.Clipboard is not null)
            {
                var data = new DataTransfer();
                data.Add(DataTransferItem.CreateText(codeBlock.Text ?? ""));
                await topLevel.Clipboard.SetDataAsync(data);
            }

            if (copyBtn.Content is TextBlock tb)
            {
                tb.Text = UiLabels["copied"];
                await Task.Delay(1200);
                tb.Text = UiLabels["copy"];
            }
        };

        var stack = new StackPanel { Spacing = 0 };
        stack.Children.Add(headerRow);
        stack.Children.Add(scroller);

        shell.Child = stack;
        return shell;
    }

    private static readonly JsonDocumentOptions VizJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// Parses the JSON payload of a visualization block (chart, comparison, card, confidence,
    /// sources). Tries a strict parse first. When <paramref name="allowRepair"/> is true and the
    /// strict parse fails, it attempts a structure-balancing repair so a *complete* block still
    /// renders when the model emits a nearly-valid payload — most commonly a dropped trailing
    /// brace/bracket. Repair is intentionally gated to complete (closed-fence) blocks: while a
    /// block is still streaming its JSON is legitimately incomplete on every chunk, so repairing
    /// it would churn a half-built control (and restart chart animations) instead of showing the
    /// placeholder. Throws when neither parse succeeds, so callers keep their placeholder fallback
    /// for genuinely broken (or still-streaming) input.
    /// </summary>
    internal static JsonDocument ParseVizJson(string trimmed, bool allowRepair)
    {
        // A catch filter here can abort the Mono WebAssembly AOT runtime on invalid JSON,
        // before the renderer gets a chance to show its fallback.
        try
        {
            return JsonDocument.Parse(trimmed, VizJsonOptions);
        }
        catch (JsonException)
        {
            if (!allowRepair)
                throw;
        }

        return JsonDocument.Parse(RepairVizJson(trimmed), VizJsonOptions);
    }

    /// <summary>
    /// Best-effort repair of a nearly-valid JSON payload: closes a dangling string value and
    /// balances any unclosed objects/arrays. The scan is string-aware, so braces, brackets, and
    /// quotes inside string values are never altered. Returns the input untouched when it is
    /// already balanced. Trailing commas are tolerated by <see cref="VizJsonOptions"/> at parse time.
    /// </summary>
    internal static string RepairVizJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return json ?? string.Empty;

        var s = json.Trim();
        var closers = new Stack<char>();
        var inString = false;
        var escape = false;

        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }

            switch (c)
            {
                case '"': inString = true; break;
                case '{': closers.Push('}'); break;
                case '[': closers.Push(']'); break;
                case '}':
                case ']':
                    if (closers.Count > 0) closers.Pop();
                    break;
            }
        }

        if (!inString && closers.Count == 0)
            return s;

        var sb = new StringBuilder(s.Length + closers.Count + 1);
        sb.Append(s);
        if (inString)
            sb.Append('"');
        while (closers.Count > 0)
            sb.Append(closers.Pop());
        return sb.ToString();
    }

    private Control CreateChartControl(string json, bool allowRepair)
    {
        var trimmed = json.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return GetChartPlaceholder();

        // Reuse cached chart if JSON hasn't changed (preserves animation state during streaming)
        if (_chartCache.TryGetValue(trimmed, out var cached))
        {
            _chartKeysUsed.Add(trimmed);
            DetachFromForeignParent(cached);
            return cached;
        }

        try
        {
            using var doc = ParseVizJson(trimmed, allowRepair);
            var root = doc.RootElement;

            var typeStr = root.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : "bar";
            var chartType = typeStr?.ToLowerInvariant() switch
            {
                "line" => StrataChartType.Line,
                "bar" => StrataChartType.Bar,
                "donut" => StrataChartType.Donut,
                "pie" => StrataChartType.Pie,
                _ => StrataChartType.Bar
            };

            var labels = new List<string>();
            if (root.TryGetProperty("labels", out var labelsProp) && labelsProp.ValueKind == JsonValueKind.Array)
                foreach (var l in labelsProp.EnumerateArray())
                    labels.Add(l.GetString() ?? "");

            var seriesList = new List<StrataChartSeries>();
            if (root.TryGetProperty("series", out var seriesProp) && seriesProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in seriesProp.EnumerateArray())
                {
                    var name = s.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
                    var values = new List<double>();
                    if (s.TryGetProperty("values", out var vp) && vp.ValueKind == JsonValueKind.Array)
                        foreach (var v in vp.EnumerateArray())
                            values.Add(v.TryGetDouble(out var d) ? d : 0);
                    seriesList.Add(new StrataChartSeries { Name = name, Values = values });
                }
            }

            var showLegend = !root.TryGetProperty("showLegend", out var slp) || slp.ValueKind != JsonValueKind.False;
            var showGrid = !root.TryGetProperty("showGrid", out var sgp) || sgp.ValueKind != JsonValueKind.False;
            var height = root.TryGetProperty("height", out var hp) && hp.TryGetDouble(out var hv) ? hv : 220;

            var chart = new StrataChart
            {
                ChartType = chartType,
                Labels = labels,
                Series = seriesList,
                ShowLegend = showLegend,
                ShowGrid = showGrid,
                ChartHeight = Math.Clamp(height, 120, 500),
                ShowToolbar = true,
            };

            if (root.TryGetProperty("donutCenterValue", out var dcv))
                chart.DonutCenterValue = dcv.GetString();
            if (root.TryGetProperty("donutCenterLabel", out var dcl))
                chart.DonutCenterLabel = dcl.GetString();

            _chartCache[trimmed] = chart;
            _chartKeysUsed.Add(trimmed);
            return chart;
        }
        catch
        {
            // Incomplete/malformed JSON during streaming — show placeholder
            return GetChartPlaceholder();
        }
    }

    private Control CreateMermaidControl(string mermaidText)
    {
        var trimmed = mermaidText.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return GetChartPlaceholder();

        var trimmedSpan = trimmed.AsSpan();
        var nlIndex = trimmedSpan.IndexOf('\n');
        var firstLine = (nlIndex >= 0 ? trimmedSpan[..nlIndex] : trimmedSpan).TrimStart();

        // Diagram types → StrataMermaid
        if (firstLine.StartsWith("graph", StringComparison.OrdinalIgnoreCase) ||
            firstLine.StartsWith("flowchart", StringComparison.OrdinalIgnoreCase) ||
            firstLine.StartsWith("sequencediagram", StringComparison.OrdinalIgnoreCase) ||
            firstLine.StartsWith("statediagram", StringComparison.OrdinalIgnoreCase) ||
            firstLine.StartsWith("erdiagram", StringComparison.OrdinalIgnoreCase) ||
            firstLine.StartsWith("classdiagram", StringComparison.OrdinalIgnoreCase) ||
            firstLine.StartsWith("timeline", StringComparison.OrdinalIgnoreCase) ||
            firstLine.StartsWith("quadrantchart", StringComparison.OrdinalIgnoreCase) ||
            firstLine.StartsWith("quadrant-chart", StringComparison.OrdinalIgnoreCase))
        {
            return CreateMermaidDiagramControl(trimmed);
        }

        // Chart types → StrataChart
        var cacheKey = "mermaid:" + trimmed;
        if (_chartCache.TryGetValue(cacheKey, out var cached))
        {
            _chartKeysUsed.Add(cacheKey);
            DetachFromForeignParent(cached);
            return cached;
        }

        try
        {
            StrataChart? chart = null;

            if (trimmed.StartsWith("pie", StringComparison.OrdinalIgnoreCase))
                chart = ParseMermaidPie(trimmed);
            else if (trimmed.StartsWith("xychart-beta", StringComparison.OrdinalIgnoreCase)
                  || trimmed.StartsWith("xychart", StringComparison.OrdinalIgnoreCase))
                chart = ParseMermaidXyChart(trimmed);

            if (chart is not null)
            {
                _chartCache[cacheKey] = chart;
                _chartKeysUsed.Add(cacheKey);
                return chart;
            }
            else
            {
                return CreateCodeBlockControl(trimmed, "mermaid");
            }
        }
        catch
        {
            return GetChartPlaceholder();
        }
    }

    private Control CreateMermaidDiagramControl(string mermaidText)
    {
        var cacheKey = "mermaid-diag:" + mermaidText;
        if (_diagramCache.TryGetValue(cacheKey, out var cached))
        {
            _diagramKeysUsed.Add(cacheKey);
            DetachFromForeignParent(cached);
            return cached;
        }

        var diagram = new StrataMermaid
        {
            Source = mermaidText,
        };
        _diagramCache[cacheKey] = diagram;
        _diagramKeysUsed.Add(cacheKey);
        return diagram;
    }

    private static readonly Regex MermaidPieEntryRegex = new(
        @"^\s*""(?<label>[^""]+)""\s*:\s*(?<value>[\d.]+)",
        RegexOptions.Compiled);

    private StrataChart? ParseMermaidPie(string text)
    {
        var lines = text.Split('\n');
        var labels = new List<string>();
        var values = new List<double>();
        string? title = null;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();

            if (line.StartsWith("pie", StringComparison.OrdinalIgnoreCase))
                continue;

            if (line.StartsWith("title ", StringComparison.OrdinalIgnoreCase))
            {
                title = MermaidTextHelper.NormalizeLabelText(line[6..]);
                continue;
            }

            var match = MermaidPieEntryRegex.Match(line);
            if (match.Success)
            {
                labels.Add(MermaidTextHelper.NormalizeLabelText(match.Groups["label"].Value));
                if (double.TryParse(match.Groups["value"].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var val))
                    values.Add(val);
                else
                    values.Add(0);
            }
        }

        if (labels.Count == 0 || values.Count == 0)
            return null;

        var total = values.Sum();
        var chart = new StrataChart
        {
            ChartType = StrataChartType.Pie,
            Labels = labels,
            Series = new List<StrataChartSeries>
            {
                new() { Name = title ?? "", Values = values }
            },
            ShowLegend = true,
            ShowGrid = false,
            ChartHeight = 220,
            ShowToolbar = true,
        };

        return chart;
    }

    private static readonly Regex MermaidBracketListRegex = new(
        @"\[(?<items>[^\]]*)\]",
        RegexOptions.Compiled);

    private static readonly Regex MermaidQuotedListRegex = new(
        @"""(?<item>[^""]*)""|(?<bare>[\w.]+)",
        RegexOptions.Compiled);

    private StrataChart? ParseMermaidXyChart(string text)
    {
        var lines = text.Split('\n');
        string? title = null;
        var xLabels = new List<string>();
        var barSeriesValues = new List<List<double>>();
        var lineSeriesValues = new List<List<double>>();

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();

            if (line.StartsWith("xychart", StringComparison.OrdinalIgnoreCase))
                continue;

            if (line.StartsWith("title", StringComparison.OrdinalIgnoreCase))
            {
                var rest = MermaidTextHelper.NormalizeLabelText(line[5..]);
                if (!string.IsNullOrWhiteSpace(rest))
                    title = rest;
                continue;
            }

            if (line.StartsWith("x-axis", StringComparison.OrdinalIgnoreCase))
            {
                var rest = line[6..].Trim();
                xLabels = ParseMermaidBracketValues(rest);
                continue;
            }

            if (line.StartsWith("y-axis", StringComparison.OrdinalIgnoreCase))
                continue; // Informational only — StrataChart auto-scales

            if (line.StartsWith("bar", StringComparison.OrdinalIgnoreCase))
            {
                var rest = line[3..].Trim();
                var nums = ParseMermaidNumericList(rest);
                if (nums.Count > 0)
                    barSeriesValues.Add(nums);
                continue;
            }

            if (line.StartsWith("line", StringComparison.OrdinalIgnoreCase))
            {
                var rest = line[4..].Trim();
                var nums = ParseMermaidNumericList(rest);
                if (nums.Count > 0)
                    lineSeriesValues.Add(nums);
                continue;
            }
        }

        var hasBar = barSeriesValues.Count > 0;
        var hasLine = lineSeriesValues.Count > 0;
        if (!hasBar && !hasLine) return null;

        // If no explicit x-axis labels, generate numeric indices
        var maxCount = Math.Max(
            barSeriesValues.DefaultIfEmpty(new()).Max(s => s.Count),
            lineSeriesValues.DefaultIfEmpty(new()).Max(s => s.Count));
        if (xLabels.Count == 0)
            for (int i = 1; i <= maxCount; i++)
                xLabels.Add(i.ToString());

        // Determine chart type: prefer Bar when bars exist, Line when only lines
        var chartType = hasBar ? StrataChartType.Bar : StrataChartType.Line;

        var seriesList = new List<StrataChartSeries>();
        for (int i = 0; i < barSeriesValues.Count; i++)
            seriesList.Add(new StrataChartSeries
            {
                Name = barSeriesValues.Count > 1 ? UiLabels.Format("barSeries", i + 1) : title ?? UiLabels["bar"],
                Values = barSeriesValues[i]
            });
        for (int i = 0; i < lineSeriesValues.Count; i++)
            seriesList.Add(new StrataChartSeries
            {
                Name = lineSeriesValues.Count > 1 ? UiLabels.Format("lineSeries", i + 1) : title ?? UiLabels["line"],
                Values = lineSeriesValues[i]
            });

        // When mixed bar+line, use Line type so both are visible as overlapping series
        if (hasBar && hasLine)
            chartType = StrataChartType.Line;

        return new StrataChart
        {
            ChartType = chartType,
            Labels = xLabels,
            Series = seriesList,
            ShowLegend = seriesList.Count > 1,
            ShowGrid = true,
            ChartHeight = 220,
            ShowToolbar = true,
        };
    }

    private static List<string> ParseMermaidBracketValues(string text)
    {
        var results = new List<string>();
        var bracketMatch = MermaidBracketListRegex.Match(text);
        if (bracketMatch.Success)
        {
            var inner = bracketMatch.Groups["items"].Value;
            foreach (var part in inner.Split(','))
            {
                var val = part.Trim().Trim('"');
                val = MermaidTextHelper.NormalizeLabelText(val);
                if (!string.IsNullOrWhiteSpace(val))
                    results.Add(val);
            }
        }
        else
        {
            // Fallback: try to parse label after possible quoted title text
            var quoteIdx = text.IndexOf('"');
            if (quoteIdx >= 0)
            {
                // e.g.: "Month" Jan, Feb, Mar
                // Find closing quote, then parse remaining comma-separated values
                var closeQuote = text.IndexOf('"', quoteIdx + 1);
                if (closeQuote >= 0)
                {
                    var rest = text[(closeQuote + 1)..].Trim();
                    foreach (var part in rest.Split(','))
                    {
                        var val = part.Trim().Trim('"');
                        val = MermaidTextHelper.NormalizeLabelText(val);
                        if (!string.IsNullOrWhiteSpace(val))
                            results.Add(val);
                    }
                }
            }
        }
        return results;
    }

    private static List<double> ParseMermaidNumericList(string text)
    {
        var results = new List<double>();
        var bracketMatch = MermaidBracketListRegex.Match(text);
        if (bracketMatch.Success)
        {
            var inner = bracketMatch.Groups["items"].Value;
            foreach (var part in inner.Split(','))
            {
                var trimmed = part.Trim();
                if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                    results.Add(val);
            }
        }
        return results;
    }

    private Control GetChartPlaceholder()
    {
        // Reuse the cached placeholder so dot animations survive rebuilds
        if (_chartPlaceholder is null)
        {
            _chartPlaceholder = new MarkdownBorder
            {
                Name = "MarkdownCode",
                Height = 100,
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            _chartPlaceholder.Classes.Add("strata-md-code-block");

            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 8,
            };

            var icon = new TextBlock
            {
                Text = "\U0001F4CA",
                FontSize = 22,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = 0.35,
            };

            var dotsRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 6,
            };

            for (int i = 0; i < 3; i++)
            {
                var dot = new MarkdownBorder
                {
                    Name = "MarkdownPlaceholderDot",
                    Width = 5,
                    Height = 5,
                    CornerRadius = new CornerRadius(2.5),
                    Opacity = 0.3,
                };
                dot.Classes.Add("strata-md-bullet-dot");
                dotsRow.Children.Add(dot);
            }

            stack.Children.Add(icon);
            stack.Children.Add(dotsRow);
            _chartPlaceholder.Child = stack;

            // Start dot animations once the placeholder is in the visual tree
            _chartPlaceholder.AttachedToVisualTree += (_, _) =>
            {
                var dots = dotsRow.Children.OfType<Border>().ToList();
                for (int i = 0; i < dots.Count; i++)
                    StartDotPulse(dots[i], i * 200);
            };
        }

        // Remove from previous parent if attached to another host
        DetachFromForeignParent(_chartPlaceholder);

        return _chartPlaceholder;
    }

    private static void StartDotPulse(Border dot, int delayMs)
    {
        // Guard against double-starting
        if (dot.Tag is System.Threading.CancellationTokenSource existingCts)
        {
            if (!existingCts.IsCancellationRequested) return;
        }

        var cts = new System.Threading.CancellationTokenSource();
        var token = cts.Token;
        dot.Tag = cts;

        async void Animate()
        {
            try
            {
                if (delayMs > 0)
                    await Task.Delay(delayMs, token);

                while (!token.IsCancellationRequested)
                {
                    dot.Opacity = 0.7;
                    await Task.Delay(400, token);
                    dot.Opacity = 0.2;
                    await Task.Delay(400, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        Animate();
    }

    private static void CancelPlaceholderAnimations(Border? placeholder)
    {
        if (placeholder is null)
            return;

        foreach (var dot in placeholder.GetVisualDescendants().OfType<Border>())
        {
            if (dot.Tag is not System.Threading.CancellationTokenSource cts)
                continue;

            cts.Cancel();
            cts.Dispose();
            dot.Tag = null;
        }
    }

    private Control GetBlockPlaceholder(string emoji)
    {
        if (_blockPlaceholder is null)
        {
            _blockPlaceholder = new MarkdownBorder
            {
                Name = "MarkdownCode",
                Height = 60,
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            _blockPlaceholder.Classes.Add("strata-md-code-block");

            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 8,
                Orientation = Orientation.Horizontal,
            };

            var icon = new TextBlock
            {
                Text = emoji,
                FontSize = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = 0.35,
            };

            var dotsRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 6,
            };

            for (int i = 0; i < 3; i++)
            {
                var dot = new MarkdownBorder
                {
                    Name = "MarkdownPlaceholderDot",
                    Width = 5,
                    Height = 5,
                    CornerRadius = new CornerRadius(2.5),
                    Opacity = 0.3,
                };
                dot.Classes.Add("strata-md-bullet-dot");
                dotsRow.Children.Add(dot);
            }

            stack.Children.Add(icon);
            stack.Children.Add(dotsRow);
            _blockPlaceholder.Child = stack;

            _blockPlaceholder.AttachedToVisualTree += (_, _) =>
            {
                var dots = dotsRow.Children.OfType<Border>().ToList();
                for (int i = 0; i < dots.Count; i++)
                    StartDotPulse(dots[i], i * 200);
            };
        }

        DetachFromForeignParent(_blockPlaceholder);

        return _blockPlaceholder;
    }

    private Control CreateConfidenceControl(string json, bool allowRepair)
    {
        var trimmed = json.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return GetBlockPlaceholder("\U0001F3AF");

        if (_confidenceCache.TryGetValue(trimmed, out var cached))
        {
            _confidenceKeysUsed.Add(trimmed);
            DetachFromForeignParent(cached);
            return cached;
        }

        try
        {
            using var doc = ParseVizJson(trimmed, allowRepair);
            var root = doc.RootElement;

            var label = root.TryGetProperty("label", out var lp) ? lp.GetString() ?? UiLabels["confidence"] : UiLabels["confidence"];
            var value = root.TryGetProperty("value", out var vp) && vp.TryGetDouble(out var v) ? v : 72;
            var explanation = root.TryGetProperty("explanation", out var ep) ? ep.GetString() : null;

            var ctrl = new StrataConfidence
            {
                Label = label,
                Confidence = Math.Clamp(value, 0, 100),
                Margin = new Thickness(0, 4, 0, 4),
            };

            if (!string.IsNullOrWhiteSpace(explanation))
                ctrl.Explanation = new StrataMarkdown { Markdown = explanation, IsInline = true, InteractionLanguage = InteractionLanguage };

            _confidenceCache[trimmed] = ctrl;
            _confidenceKeysUsed.Add(trimmed);
            return ctrl;
        }
        catch
        {
            return GetBlockPlaceholder("\U0001F3AF");
        }
    }

    private Control CreateComparisonControl(string json, bool allowRepair)
    {
        var trimmed = json.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return GetBlockPlaceholder("\u2696\uFE0F");

        if (_comparisonCache.TryGetValue(trimmed, out var cached))
        {
            _comparisonKeysUsed.Add(trimmed);
            DetachFromForeignParent(cached);
            return cached;
        }

        try
        {
            using var doc = ParseVizJson(trimmed, allowRepair);
            var root = doc.RootElement;

            var titleA = UiLabels["optionA"];
            var contentA = "";
            var titleB = UiLabels["optionB"];
            var contentB = "";

            if (root.TryGetProperty("optionA", out var aProp))
            {
                if (aProp.TryGetProperty("title", out var at)) titleA = at.GetString() ?? titleA;
                if (aProp.TryGetProperty("content", out var ac)) contentA = ac.GetString() ?? "";
            }

            if (root.TryGetProperty("optionB", out var bProp))
            {
                if (bProp.TryGetProperty("title", out var bt)) titleB = bt.GetString() ?? titleB;
                if (bProp.TryGetProperty("content", out var bc)) contentB = bc.GetString() ?? "";
            }

            var ctrl = new StrataFork
            {
                OptionATitle = titleA,
                OptionBTitle = titleB,
                OptionAContent = new StrataMarkdown { Markdown = contentA, IsInline = true, InteractionLanguage = InteractionLanguage },
                OptionBContent = new StrataMarkdown { Markdown = contentB, IsInline = true, InteractionLanguage = InteractionLanguage },
                Margin = new Thickness(0, 4, 0, 4),
            };

            _comparisonCache[trimmed] = ctrl;
            _comparisonKeysUsed.Add(trimmed);
            return ctrl;
        }
        catch
        {
            return GetBlockPlaceholder("\u2696\uFE0F");
        }
    }

    private Control CreateCardControl(string json, bool allowRepair)
    {
        var trimmed = json.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return GetBlockPlaceholder("\U0001F4CB");

        if (_cardCache.TryGetValue(trimmed, out var cached))
        {
            _cardKeysUsed.Add(trimmed);
            DetachFromForeignParent(cached);
            return cached;
        }

        try
        {
            using var doc = ParseVizJson(trimmed, allowRepair);
            var root = doc.RootElement;

            var header = root.TryGetProperty("header", out var hp) ? hp.GetString() ?? "" : "";
            var summary = root.TryGetProperty("summary", out var sp) ? sp.GetString() ?? "" : "";
            var detail = root.TryGetProperty("detail", out var dp) ? dp.GetString() ?? "" : "";

            var ctrl = new StrataCard
            {
                Margin = new Thickness(0, 4, 0, 4),
            };

            if (!string.IsNullOrWhiteSpace(header))
            {
                ctrl.Header = new TextBlock
                {
                    Text = header,
                    FontWeight = FontWeight.SemiBold,
                    FontSize = _bodyFontSize * 1.08,
                    TextWrapping = TextWrapping.Wrap,
                };
            }

            if (!string.IsNullOrWhiteSpace(summary))
                ctrl.Summary = new StrataMarkdown { Markdown = summary, IsInline = true, InteractionLanguage = InteractionLanguage };

            if (!string.IsNullOrWhiteSpace(detail))
                ctrl.Detail = new StrataMarkdown { Markdown = detail, IsInline = true, InteractionLanguage = InteractionLanguage };

            _cardCache[trimmed] = ctrl;
            _cardKeysUsed.Add(trimmed);
            return ctrl;
        }
        catch
        {
            return GetBlockPlaceholder("\U0001F4CB");
        }
    }

    private Control CreateSourcesControl(string json, bool allowRepair)
    {
        var trimmed = json.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return GetBlockPlaceholder("\U0001F4CE");

        if (_sourcesCache.TryGetValue(trimmed, out var cached))
        {
            _sourcesKeysUsed.Add(trimmed);
            DetachFromForeignParent(cached);
            return cached;
        }

        try
        {
            using var doc = ParseVizJson(trimmed, allowRepair);
            var root = doc.RootElement;

            if (!root.TryGetProperty("sources", out var sourcesProp) || sourcesProp.ValueKind != JsonValueKind.Array)
                return GetBlockPlaceholder("\U0001F4CE");

            var panel = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 4, 0, 4),
            };

            var index = 1;
            foreach (var src in sourcesProp.EnumerateArray())
            {
                var title = src.TryGetProperty("title", out var tp) ? tp.GetString() ?? UiLabels["source"] : UiLabels["source"];
                var snippet = src.TryGetProperty("snippet", out var snp) ? snp.GetString() : null;
                var origin = src.TryGetProperty("origin", out var op) ? op.GetString() : null;
                var relevance = src.TryGetProperty("relevance", out var rp) && rp.TryGetDouble(out var rv) ? rv : 0;

                var trace = new StrataTrace
                {
                    Index = index++,
                    Title = title,
                    Snippet = snippet,
                    Origin = origin,
                    Relevance = relevance,
                    Margin = new Thickness(0, 0, 4, 4),
                };

                panel.Children.Add(trace);
            }

            _sourcesCache[trimmed] = panel;
            _sourcesKeysUsed.Add(trimmed);
            return panel;
        }
        catch
        {
            return GetBlockPlaceholder("\U0001F4CE");
        }
    }

    private static int GetInlineTextLength(Inline inline) => inline switch
    {
        Run run => run.Text?.Length ?? 0,
        LineBreak => Environment.NewLine.Length,
        _ => 1,
    };

    internal string? GetLinkTarget(Run run) => TryResolveLink(run, out var target) ? target : null;

    internal string? GetLinkAtPoint(SelectableTextBlock tb, Point point) => HitTestLink(tb, point)?.Target;

    private void OnLinkTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not SelectableTextBlock tb) return;

        var url = GetLinkAtPoint(tb, e.GetPosition(tb));
        if (url == null)
            return;

        e.Handled = true;
        HideLinkCard();
        OpenLink(url);
    }

    private static IBrush ResolveLinkBrush()
    {
        if (TryGetApplicationResource("Brush.AccentDefault", out var res) &&
            res is IBrush brush)
        {
            return brush;
        }

        return Brushes.DodgerBlue;
    }

    private Inline CreateInlineCode(string codeText, double fontSize,
        FontWeight weight = default, FontStyle style = default)
    {
        // Use a Run so that the inline code text participates directly in the
        // text layout's baseline calculation, guaranteeing alignment with
        // surrounding text.  InlineUIContainer+Border cannot achieve this
        // because the layout engine treats the Border as an opaque box and
        // has no access to the inner TextBlock's baseline.
        //
        // Rounded corners are achieved by InlineCodeLayer.Render which draws
        // rounded rectangles behind InlineCodeRun spans using the text line's bidirectional bounds,
        // keeping Background null here to prevent the default flat-rect rendering.
        // Isolate code so punctuation and adjacent code spans cannot join the surrounding RTL prose.
        return new InlineCodeRun($"\u2066\u2005{codeText}\u2005\u2069")
        {
            FontSize = fontSize,
            FontWeight = weight == default ? FontWeight.Normal : weight,
            FontStyle = style,
            CodeBackground = _inlineCodeBrush ??= ResolveInlineCodeBrush(),
        };
    }

    private static IBrush ResolveInlineCodeBrush()
    {
        if (TryGetApplicationResource("Brush.Surface2", out var res) &&
            res is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(Color.FromArgb(25, 128, 128, 128));
    }

    private static string GetCurrentThemeVariantName() =>
        ResolveThemeVariantName(
            TryGetApplicationThemeVariant(out var themeVariant) ? themeVariant : ThemeVariant.Light);

    /// <summary>
    /// Names a possibly-unresolved theme variant.
    ///
    /// <para><c>Application.ActualThemeVariant</c> is typed non-nullable but is genuinely null until
    /// the platform has resolved a variant. That window exists only when
    /// <c>RequestedThemeVariant</c> is <see cref="ThemeVariant.Default"/> — the "follow the OS"
    /// setting — because Avalonia then has to consult platform settings rather than use a value it
    /// was handed. On Android those settings are not available while the first view is still being
    /// constructed, so calling <c>ToString()</c> on the variant threw and killed the process before
    /// the window ever appeared. Desktop never saw it: its platform settings resolve synchronously.
    /// </para>
    /// </summary>
    internal static string ResolveThemeVariantName(ThemeVariant? variant) =>
        (variant ?? ThemeVariant.Light).ToString();

    private static bool TryGetApplicationResource(string key, out object? resource)
    {
        if (Dispatcher.UIThread.CheckAccess() &&
            Application.Current is { } application &&
            application.TryGetResource(key, application.ActualThemeVariant, out resource))
        {
            return true;
        }

        resource = null;
        return false;
    }

    private static bool TryGetApplicationThemeVariant(out ThemeVariant themeVariant)
    {
        // ActualThemeVariant is typed non-nullable but genuinely can be null before the platform has
        // resolved a variant — see ResolveThemeVariantName. Guarded here so a null never reaches a
        // caller that treats the out value as present.
        if (Dispatcher.UIThread.CheckAccess()
            && Application.Current is { } application
            && application.ActualThemeVariant is { } resolved)
        {
            themeVariant = resolved;
            return true;
        }

        themeVariant = ThemeVariant.Light;
        return false;
    }

    private Control CreateNumberedItemControl(string text, int number)
    {
        var textBlock = CreateRichText(text, _bodyFontSize, _bodyFontSize * TextLineHeightRatio, TextWrapping.Wrap, $"{number}. ");
        textBlock.Classes.Add("strata-md-bullet-text");
        return WrapWithCodeLayer(textBlock);
    }

    private void ConfigureMergedTextBlock(SelectableTextBlock tb, MdBlockGroup group, IReadOnlyList<MdBlock>? blocks = null)
    {
        tb.FontSize = _bodyFontSize;
        tb.FontWeight = FontWeight.Normal;
        tb.LineHeight = _bodyFontSize * TextLineHeightRatio;
        tb.TextWrapping = TextWrapping.Wrap;
        tb.ClipToBounds = false;
        tb.Opacity = 1d;
        tb.TextDecorations = null;
        // Margin: bullet indent, or heading top-margin when prose group starts with heading
        if (group.Kind == MdBlockKind.Bullet && group.Level > 0)
            tb.Margin = new Thickness(group.Level * 16, 0, 0, 0);
        else if (blocks != null && blocks[group.StartIndex].Kind == MdBlockKind.Heading)
        {
            var level = blocks[group.StartIndex].Level;
            tb.Margin = new Thickness(0, level switch { 1 => 14, 2 => 10, _ => 6 }, 0, 2);
        }
        else
            tb.Margin = ZeroThickness;

        tb.Classes.Remove("strata-md-paragraph");
        tb.Classes.Remove("strata-md-bullet-text");
        tb.Classes.Remove("strata-md-task-text");
        tb.Classes.Add(group.Kind switch
        {
            MdBlockKind.Bullet or MdBlockKind.NumberedItem => "strata-md-bullet-text",
            MdBlockKind.TaskItem => "strata-md-task-text",
            _ => "strata-md-paragraph",
        });
    }

    /// <summary>
    /// Creates a single SelectableTextBlock for a consecutive list/text group using
    /// LineBreak inlines to separate items. For single-block groups, delegates to
    /// the existing per-block methods.
    /// </summary>
    private Control CreateMergedTextControl(IReadOnlyList<MdBlock> blocks, MdBlockGroup group)
    {
        if (group.Kind == MdBlockKind.Footnote)
            return CreateFootnotesControl(blocks, group.StartIndex, group.Count);
        if (group.Count == 1)
            return CreateControlForBlock(blocks[group.StartIndex]);

        var tb = NewTextBlock();
        ConfigureMergedTextBlock(tb, group, blocks);

        ApplyDirectionalTextLayout(tb, FlowDirection, GetGroupDirectionSource(blocks, group));
        var hasLinks = PopulateMergedInlines(tb, blocks, group);
        if (hasLinks)
        {
            AttachLinkHandlers(tb);
        }

        return WrapWithCodeLayer(tb);
    }

    /// <summary>
    /// Updates a merged-group SelectableTextBlock in-place by clearing and re-appending
    /// all inlines. Returns false if the control isn't a compatible SelectableTextBlock.
    /// </summary>
    private bool TryUpdateMergedGroupInPlace(Control existing, IReadOnlyList<MdBlock> blocks, MdBlockGroup group)
    {
        var tb = FindSelectableTextBlock(existing);
        if (tb is null)
            return false;

        ConfigureMergedTextBlock(tb, group, blocks);
        RemoveLinkRunsForTextBlock(tb);
        tb.Text = null;
        tb.Inlines?.Clear();

        ApplyDirectionalTextLayout(tb, FlowDirection, GetGroupDirectionSource(blocks, group));
        var hasLinks = PopulateMergedInlines(tb, blocks, group);

        DetachLinkHandlers(tb);
        if (hasLinks)
        {
            AttachLinkHandlers(tb);
        }

        // The InlineCodeLayer draws rounded backgrounds behind InlineCodeRun spans.
        // Its Render is not automatically re-called when the child TextBlock's
        // inlines change, so we must explicitly invalidate it.
        (tb.Parent as Visual)?.InvalidateVisual();

        return true;
    }

    /// <summary>
    /// Appends inline content for every block in a merged group into a single
    /// SelectableTextBlock. Returns true if any link inlines were added.
    /// </summary>
    private bool PopulateMergedInlines(SelectableTextBlock tb, IReadOnlyList<MdBlock> blocks, MdBlockGroup group)
    {
        bool hasLinks = false;
        // Built apart and handed over once: see AppendFormattedInlines.
        var inlines = new InlineCollection();

        for (int i = 0; i < group.Count; i++)
        {
            var block = blocks[group.StartIndex + i];

            // Spacing between items: single LineBreak for consecutive same-kind list items,
            // double LineBreak for everything else (paragraph separation, kind transitions).
            if (i > 0)
            {
                var prev = blocks[group.StartIndex + i - 1];
                bool sameKindList = block.Kind == prev.Kind &&
                    block.Kind is MdBlockKind.Bullet or MdBlockKind.NumberedItem or MdBlockKind.TaskItem;
                inlines.Add(new LineBreak());
                if (!sameKindList)
                    inlines.Add(new LineBreak());
            }

            string? prefix = block.Kind switch
            {
                MdBlockKind.Bullet when block.Level > 0 => $"{new string(' ', block.Level * 4)}• ",
                MdBlockKind.Bullet => "• ",
                MdBlockKind.NumberedItem => $"{block.Level}. ",
                _ => null,
            };

            int inlinesBefore = inlines.Count;
            if (block.Kind == MdBlockKind.TaskItem)
                inlines.Add(CreateTaskMarker(block.Level == 1));
            hasLinks |= AppendFormattedInlines(tb, inlines, block.Content, prefix, forceInlines: true);

            // Apply heading formatting to newly added inlines (skip InlineCodeRun
            // to preserve its own FontSize and avoid shifting HitTestTextRange metrics)
            if (block.Kind == MdBlockKind.Heading)
            {
                var fontSize = block.Level switch
                {
                    1 => _bodyFontSize * 1.28,
                    2 => _bodyFontSize * 1.12,
                    _ => _bodyFontSize * 1.04
                };
                for (int j = inlinesBefore; j < inlines.Count; j++)
                {
                    if (inlines[j] is Run run and not InlineCodeRun and not CitationRun)
                    {
                        run.FontSize = fontSize;
                        run.FontWeight = FontWeight.SemiBold;
                    }
                    else if (inlines[j] is InlineMathContainer mathInline)
                    {
                        mathInline.SetFontSize(fontSize);
                    }
                }
            }

            // A done task's text is struck through and quieter; its checkbox stays as it is.
            if (block.Kind == MdBlockKind.TaskItem && block.Level == 1)
                MarkTaskDone(inlines, inlinesBefore);
        }

        ApplyFormattedInlines(tb, inlines, tb.FontSize * TextLineHeightRatio);
        return hasLinks;
    }

    private static string GetGroupDirectionSource(IReadOnlyList<MdBlock> blocks, MdBlockGroup group)
    {
        if (group.Count == 1)
            return blocks[group.StartIndex].Content;

        var source = new StringBuilder();
        for (var index = 0; index < group.Count; index++)
        {
            // The blank line keeps code and formula delimiters from pairing up across blocks.
            if (index > 0)
                source.Append("\n\n");
            source.Append(blocks[group.StartIndex + index].Content);
        }

        return source.ToString();
    }

    private static Control CreateHorizontalRuleControl()
    {
        var rule = new MarkdownBorder
        {
            Name = "MarkdownRule",
            Height = 1,
            Margin = HrMargin,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        rule.Classes.Add("strata-md-hr");
        return rule;
    }

    private Control CreateTableControl(string tableContent)
    {
        var tableLines = tableContent.Split('\n');
        int lineCount = tableLines.Length;

        // Drop trailing incomplete lines (streaming: last line may be a partial row
        // with only an opening pipe and no closing pipe).
        while (lineCount > 1)
        {
            var last = tableLines[lineCount - 1].AsSpan().Trim();
            if (last.Length > 0 && MarkdownParser.CountChar(last, '|') >= 2)
                break;
            lineCount--;
        }

        if (lineCount == 0)
            return new MarkdownBorder();

        var headerLine = tableLines[0];
        var headerCells = MarkdownParser.SplitTableCells(headerLine);
        var headers = MarkdownParser.TrimCells(headerCells);
        if (headers.Length == 0)
            return new MarkdownBorder();

        // Determine where data rows start.
        // With a valid separator on line 2 this is the normal path;
        // without one (still streaming) we treat remaining lines as data.
        var dataStartIndex = 1;
        if (lineCount >= 2 && MarkdownParser.IsTableSeparator(tableLines[1]))
            dataStartIndex = 2;

        var rows = new List<string[]>();
        for (var i = dataStartIndex; i < lineCount; i++)
        {
            if (MarkdownParser.IsTableSeparator(tableLines[i]))
                continue; // skip separators that appear mid-stream
            var cells = MarkdownParser.TrimCells(MarkdownParser.SplitTableCells(tableLines[i]));
            var padded = new string[headers.Length];
            for (var j = 0; j < headers.Length; j++)
                padded[j] = j < cells.Length ? cells[j] : string.Empty;
            rows.Add(padded);
        }

        var cacheKey = headerLine.Trim();
        _tableKeysUsed.Add(cacheKey);

        // Reuse cached DataGrid when headers match — during streaming only rows change.
        // Skip reuse when the cached control is already a child of _contentHost:
        // this means another table with the same header exists in the same document,
        // and returning the same control would steal it from the earlier position.
        if (_tableCache.TryGetValue(cacheKey, out var cached)
            && !ReferenceEquals(cached.Parent, _contentHost)
            && cached.Presentation == InlineTablePresentation)
        {
            DetachFromForeignParent(cached);
            cached.Update(this, headers, rows);
            TrackTableDiagnostics(headers.Length, rows.Count, reused: true);
            return cached;
        }

        return CreateTableView(headers, rows, cacheKey);
    }

    // Phones, browsers and hosts that ask for touch lay tables out for a finger.
    private TablePresentation InlineTablePresentation =>
        InteractionTouchMode || IsTouchFirstPlatform ? TablePresentation.Touch : TablePresentation.Pointer;

    private Control CreateTableView(string[] headers, List<string[]> rows, string cacheKey)
    {
        var tableView = new MarkdownTableView(UiLabels, InlineTablePresentation);
        tableView.Update(this, headers, rows);
        _tableCache[cacheKey] = tableView;
        TrackTableDiagnostics(headers.Length, rows.Count, reused: false);
        return tableView;
    }

    internal static (Control Table, int Row, int Column, IReadOnlyList<string> Headers)? GetSelectionTableCell(
        SelectableTextBlock block) => block.FindAncestorOfType<MarkdownTableView>()?.GetSelectionCell(block);

    private static void TrackTableDiagnostics(int columnCount, int rowCount, bool reused)
    {
        System.Threading.Interlocked.Increment(ref _diagnosticTableRenderCount);
        if (reused)
            System.Threading.Interlocked.Increment(ref _diagnosticTableReuseCount);

        System.Threading.Interlocked.Add(ref _diagnosticTableRowCount, rowCount);
        System.Threading.Interlocked.Add(ref _diagnosticTableCellCount, Math.Max(0, (rowCount + 1) * columnCount));
    }

    /// <summary>
    /// The markdown's own border, for its cells, quotes, code shells and rules. An application's
    /// <c>Border.some-class</c> styles select exactly <see cref="Border"/>, so they skip these instead of
    /// attaching to each one inactive, setters and resource bindings included: dozens per border, which
    /// made long documents slow to build. Markdown.axaml selects them with <c>:is(Border)</c>.
    /// </summary>
    private sealed class MarkdownBorder : Border;

    private sealed class MarkdownQuoteBorder(SelectableTextBlock textBlock) : Border
    {
        public SelectableTextBlock TextBlock { get; } = textBlock;
    }

    private sealed class CopyFeedback
    {
        private readonly Button _button;
        private readonly StrataLineIcon _icon;
        private readonly TextBlock _status;
        private readonly string? _copyLabel;
        private readonly string? _copiedLabel;
        private int _version;

        public CopyFeedback(Button button, StrataLineIcon icon, string? copyLabel = null, string? copiedLabel = null)
        {
            _button = button;
            _icon = icon;
            _copyLabel = copyLabel;
            _copiedLabel = copiedLabel;
            _icon.Data = StrataIcons.Copy;
            _status = new TextBlock
            {
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = false,
            };
            button.Content = new Panel { Children = { _icon, _status } };
        }

        public async Task ShowAsync(string? failure)
        {
            var version = ++_version;
            _icon.Data = failure is null ? StrataIcons.Check : StrataIcons.Copy;
            _icon.IsVisible = failure is null;
            _status.Text = failure;
            _status.IsVisible = failure is not null;
            _button.Classes.Set("copied", failure is null);
            var activeLabel = failure ?? _copiedLabel;
            if (activeLabel is not null)
            {
                AutomationProperties.SetName(_button, activeLabel);
                ToolTip.SetTip(_button, activeLabel);
            }
            await Task.Delay(1200);
            if (version == _version)
            {
                _icon.Data = StrataIcons.Copy;
                _icon.IsVisible = true;
                _status.IsVisible = false;
                _button.Classes.Remove("copied");
                if (_copyLabel is not null)
                {
                    AutomationProperties.SetName(_button, _copyLabel);
                    ToolTip.SetTip(_button, _copyLabel);
                }
            }
        }
    }

    /// <summary>How a table is laid out: for a pointer, or for touch, in a message or on a screen of its own.</summary>
    private enum TablePresentation
    {
        /// <summary>
        /// The columns share the width until one would be too narrow, then take that width and scroll; past 400
        /// the table scrolls down too. A chip in the header's corner copies it.
        /// </summary>
        Pointer,

        /// <summary>
        /// Columns sized to what they hold, the table at its full height so a swipe down scrolls the conversation,
        /// scrolling sideways as a whole when it is wider than its room, and its tools (copy, full screen) under it.
        /// </summary>
        Touch,

        /// <summary>As <see cref="Touch"/>, filling a screen of its own, its header row held at the top too.</summary>
        FullScreen,
    }

    private sealed class MarkdownTableView : Border
    {
        private readonly InteractiveLabels _labels;
        private readonly TablePresentation _presentation;
        private readonly Grid _grid;
        private readonly ScrollViewer _scrollViewer;
        private readonly CopyFeedback _copyFeedback;
        private readonly Border? _copyScrim;
        private readonly Border? _frame;
        private readonly Border? _leadingEdge;
        private readonly Border? _trailingEdge;
        private readonly Border? _headerEdge;
        private readonly Button? _closeTool;
        private readonly TranslateTransform _heldHeader = new();
        private StrataMarkdown? _owner;
        private string[] _headers = [];
        private IReadOnlyList<string[]> _rows = [];
        private int _columnCount;
        private bool _horizontalScrollMode;
        private bool _modeInitialized;
        private double[]? _cellWidths;
        private double[]? _textWidths;
        private double[]? _wordWidths;
        private double _arrangedRoom = double.NaN;

        // A pointer table: when fitting every column into the available width would shrink each
        // column below this many pixels, the table switches to fixed-width
        // columns with a horizontal scrollbar instead of cramped wrapping.
        private const double MinColumnWidth = 120;

        // The header's end keeps clear of the copy button floating over it: the button, its margin and a gap.
        internal const double CopyGutter = 36;

        public MarkdownTableView(InteractiveLabels labels, TablePresentation presentation)
        {
            _labels = labels;
            _presentation = presentation;
            _grid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };

            _scrollViewer = new ScrollViewer
            {
                Content = _grid,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = presentation switch
                {
                    // In a message a touch table is as tall as its rows, so a swipe down scrolls the conversation
                    // instead of catching in the table.
                    TablePresentation.Touch => ScrollBarVisibility.Disabled,
                    // Full screen its rows scroll under a finger, with no bar taking a strip from the width its
                    // columns were sized for.
                    TablePresentation.FullScreen => ScrollBarVisibility.Hidden,
                    _ => ScrollBarVisibility.Auto,
                },
            };
            _scrollViewer.Classes.Add("strata-md-table-scroll");
            _scrollViewer.ScrollChanged += OnTableScrollChanged;

            var layout = new Grid();
            layout.Children.Add(_scrollViewer);

            if (presentation == TablePresentation.Pointer)
            {
                Name = "MarkdownTable";
                _scrollViewer.MaxHeight = 400;

                var copyButton = new Button
                {
                    Name = "PART_CopyTableButton",
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 4, 4, 0),
                    Cursor = HandCursorLazy.Value,
                };
                _copyFeedback = new CopyFeedback(copyButton, new StrataLineIcon
                {
                    Width = 14,
                    Height = 14,
                    StrokeThickness = 1.7,
                });
                copyButton.Classes.Add("strata-md-table-copy-button");
                ToolTip.SetTip(copyButton, _labels["copyTableTip"]);
                AutomationProperties.SetName(copyButton, _labels["copyTable"]);
                AutomationProperties.SetHelpText(copyButton, _labels["copyTableHelp"]);
                copyButton.ContextMenu = CreateCopyFormatMenu();
                copyButton.Click += OnCopyButtonClick;

                // Header text running under the button fades out beside it, and stays hidden under it and past it to
                // the table's edge, instead of meeting its icon.
                _copyScrim = new MarkdownBorder
                {
                    Name = "MarkdownTableCopyScrim",
                    Width = 48,
                    Height = 26,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 4, 0, 0),
                    IsHitTestVisible = false,
                    OpacityMask = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                        GradientStops = { new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, 0.375) },
                    },
                };
                _copyScrim.Classes.Add("strata-md-table-copy-scrim");

                layout.Children.Add(_copyScrim);
                layout.Children.Add(copyButton);

                ContextMenu = CreateCopyFormatMenu();
                SizeChanged += OnTableSizeChanged;
                Child = layout;
                MaxHeight = 400;
                Margin = new Thickness(0, 4, 0, 4);
                Classes.Add("strata-md-table");
            }
            else
            {
                // A finger's drag is the table's only along a way it can scroll; see the recognizer.
                Name = "MarkdownTouchTable";
                _scrollViewer.TemplateApplied += (_, e) =>
                {
                    if (e.NameScope.Find<Avalonia.Controls.Presenters.ScrollContentPresenter>("PART_ContentPresenter")
                        is { } presenter)
                        MarkdownTableScrollGestureRecognizer.Install(presenter);
                };

                // Soft shadows where the table runs on past an edge: its start once columns have scrolled past it, its
                // end while more columns wait past it, and in full screen the header once rows have scrolled up under it.
                _leadingEdge = CreateEdge(HorizontalAlignment.Left, VerticalAlignment.Stretch,
                    new RelativePoint(0, 0.5, RelativeUnit.Relative), new RelativePoint(1, 0.5, RelativeUnit.Relative));
                _trailingEdge = CreateEdge(HorizontalAlignment.Right, VerticalAlignment.Stretch,
                    new RelativePoint(1, 0.5, RelativeUnit.Relative), new RelativePoint(0, 0.5, RelativeUnit.Relative));
                layout.Children.Add(_leadingEdge);
                layout.Children.Add(_trailingEdge);
                if (presentation == TablePresentation.FullScreen)
                {
                    _headerEdge = CreateEdge(HorizontalAlignment.Stretch, VerticalAlignment.Top,
                        new RelativePoint(0.5, 0, RelativeUnit.Relative), new RelativePoint(0.5, 1, RelativeUnit.Relative));
                    layout.Children.Add(_headerEdge);
                }

                _frame = new MarkdownBorder { Name = "MarkdownTable", Child = layout };
                _frame.Classes.Add("strata-md-table");

                var copyTool = CreateTool("PART_TableCopyTool", _labels["copyTable"]);
                _copyFeedback = new CopyFeedback(copyTool, new StrataLineIcon());
                copyTool.Click += OnCopyButtonClick;

                var fullScreen = presentation == TablePresentation.FullScreen;
                var screenTool = CreateTool(
                    fullScreen ? "PART_TableCloseTool" : "PART_TableFullScreenTool",
                    _labels[fullScreen ? "closeFullScreen" : "fullScreen"]);
                screenTool.Content = new StrataLineIcon { Data = fullScreen ? StrataIcons.Cross : StrataIcons.Expand };
                screenTool.Click += OnScreenToolClick;
                _closeTool = fullScreen ? screenTool : null;

                var toolRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { copyTool, screenTool } };
                toolRow.Classes.Add("strata-md-table-tool-row");
                var tools = new MarkdownBorder { Name = "MarkdownTableTools", Child = toolRow, HorizontalAlignment = HorizontalAlignment.Right };
                tools.Classes.Add("strata-md-table-tools");

                if (fullScreen)
                {
                    // The table rests at the top of its screen and scrolls within it; its tools stay at the bottom.
                    _frame.VerticalAlignment = VerticalAlignment.Top;
                    Grid.SetRow(tools, 1);
                    Child = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { _frame, tools } };
                }
                else
                {
                    Child = new StackPanel { Children = { _frame, tools } };
                    Margin = new Thickness(0, 4, 0, 4);
                }

                Classes.Add("strata-md-table-touch");
            }

            KeyDown += OnKeyDown;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            Focusable = true;
        }

        /// <summary>Raised when the close tool of a table shown full screen is used.</summary>
        public event EventHandler? CloseRequested;

        public TablePresentation Presentation => _presentation;

        public string[] Headers => _headers;

        public IReadOnlyList<string[]> Rows => _rows;

        public void FocusCloseTool() => _closeTool?.Focus();

        private static Button CreateTool(string name, string label)
        {
            var tool = new Button { Name = name, Cursor = HandCursorLazy.Value };
            tool.Classes.Add("strata-md-table-tool");
            AutomationProperties.SetName(tool, label);
            return tool;
        }

        private static Border CreateEdge(
            HorizontalAlignment horizontal,
            VerticalAlignment vertical,
            RelativePoint from,
            RelativePoint to)
        {
            var edge = new MarkdownBorder
            {
                Name = "MarkdownTableEdge",
                HorizontalAlignment = horizontal,
                VerticalAlignment = vertical,
                Width = horizontal == HorizontalAlignment.Stretch ? double.NaN : 14,
                Height = vertical == VerticalAlignment.Stretch ? double.NaN : 10,
                IsHitTestVisible = false,
                // A shadow falls off quickly from the edge it is cast by.
                OpacityMask = new LinearGradientBrush
                {
                    StartPoint = from,
                    EndPoint = to,
                    GradientStops =
                    {
                        new GradientStop(Colors.Black, 0),
                        new GradientStop(Color.FromArgb(0x59, 0, 0, 0), 0.35),
                        new GradientStop(Colors.Transparent, 1),
                    },
                },
            };
            edge.Classes.Add("strata-md-table-edge");
            return edge;
        }

        private void OnScreenToolClick(object? sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_presentation == TablePresentation.FullScreen)
                CloseRequested?.Invoke(this, EventArgs.Empty);
            else
                _owner?.OpenTableViewer(this);
        }

        /// <summary>The text of its cells, reachable before the table is laid out.</summary>
        public IEnumerable<SelectableTextBlock> CellTexts() =>
            _grid.GetVisualDescendants().OfType<SelectableTextBlock>();

        /// <summary>Lets go of the links its cells registered with <paramref name="owner"/>.</summary>
        public void Unlink(StrataMarkdown owner)
        {
            foreach (var textBlock in CellTexts())
            {
                owner.RemoveLinkRunsForTextBlock(textBlock);
                owner.DetachLinkHandlers(textBlock);
            }
        }

        public void Update(StrataMarkdown owner, string[] headers, IReadOnlyList<string[]> rows)
        {
            Unlink(owner);

            _owner = owner;
            _headers = headers;
            _rows = rows;
            _cellWidths = null;
            _textWidths = null;
            _wordWidths = null;
            _arrangedRoom = double.NaN;
            FlowDirection = StrataTextDirectionDetector.DetectLeading(
                GetVisibleMarkdownDirectionSource(string.Join(" ", headers))) ?? owner.FlowDirection;
            _grid.Children.Clear();
            _grid.RowDefinitions.Clear();
            _grid.ColumnDefinitions.Clear();

            if (headers.Length == 0)
                return;

            for (var columnIndex = 0; columnIndex < headers.Length; columnIndex++)
                _grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));

            _columnCount = headers.Length;
            _modeInitialized = false;

            _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            for (var headerIndex = 0; headerIndex < headers.Length; headerIndex++)
            {
                var headerCell = CreateCell(
                    owner,
                    headers[headerIndex],
                    isHeader: true,
                    TextWrapping.Wrap,
                    borderThickness: GetCellBorderThickness(headers.Length, rows.Count, headerIndex, rowIndex: -1),
                    cornerRadius: GetCellCornerRadius(headers.Length, rows.Count, headerIndex, rowIndex: -1));
                if (_presentation == TablePresentation.Pointer && headerIndex == headers.Length - 1)
                    headerCell.Padding = new Thickness(8, 6, CopyGutter, 6);
                Grid.SetRow(headerCell, 0);
                Grid.SetColumn(headerCell, headerIndex);
                _grid.Children.Add(headerCell);
            }

            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var row = rows[rowIndex];

                for (var columnIndex = 0; columnIndex < headers.Length; columnIndex++)
                {
                    var cellText = columnIndex < row.Length ? row[columnIndex] : string.Empty;
                    var cell = CreateCell(
                        owner,
                        cellText,
                        isHeader: false,
                        TextWrapping.Wrap,
                        borderThickness: GetCellBorderThickness(headers.Length, rows.Count, columnIndex, rowIndex),
                        cornerRadius: GetCellCornerRadius(headers.Length, rows.Count, columnIndex, rowIndex));
                    Grid.SetRow(cell, rowIndex + 1);
                    Grid.SetColumn(cell, columnIndex);
                    _grid.Children.Add(cell);
                }
            }

            if (_presentation == TablePresentation.Pointer)
                UpdateResponsiveLayout(Bounds.Width);
            else
            {
                // The columns are sized from these cells once they are styled, when the table is next measured.
                if (_presentation == TablePresentation.FullScreen)
                    HoldHeader();
                InvalidateMeasure();
            }
        }

        public void RefreshDirection(StrataMarkdown owner)
        {
            Update(owner, _headers, _rows);
        }

        public (Control Table, int Row, int Column, IReadOnlyList<string> Headers)? GetSelectionCell(
            SelectableTextBlock block)
        {
            var cell = _grid.Children.FirstOrDefault(child => child.IsVisualAncestorOf(block));
            return cell is null ? null : (this, Grid.GetRow(cell), Grid.GetColumn(cell), _headers);
        }

        private void OnTableSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged)
                UpdateResponsiveLayout(e.NewSize.Width);
        }

        private void OnTableScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            // Scrolled down, the header has gone and the button floats over rows of another colour: the fade goes too.
            if (_copyScrim is not null)
                _copyScrim.IsVisible = _scrollViewer.Offset.Y < 1;
            else
                UpdateEdges();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (_presentation != TablePresentation.Pointer)
            {
                ArrangeColumns(availableSize.Width);
                return base.MeasureOverride(availableSize);
            }

            // Chat content is measured broadly before its bubble arranges it more narrowly.
            // Preserve the allocated width in scroll mode so the fixed columns cannot expand
            // the table past the threshold and switch it back to fit mode during remeasure.
            if (_horizontalScrollMode && Bounds.Width > 0)
                availableSize = availableSize.WithWidth(Math.Min(availableSize.Width, Bounds.Width));

            return base.MeasureOverride(availableSize);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var arranged = base.ArrangeOverride(finalSize);
            if (_presentation != TablePresentation.Pointer)
                UpdateEdges();
            return arranged;
        }

        /// <summary>
        /// Sizes a touch table's columns for the width it has, from its cells' widths with their text on one line
        /// (see <see cref="MarkdownTableColumns"/>): read once the cells are styled, and again after an update.
        /// </summary>
        private void ArrangeColumns(double width)
        {
            if (_columnCount == 0 || _frame is null || _grid.ColumnDefinitions.Count != _columnCount)
                return;

            if (_cellWidths is null || _textWidths is null)
                MeasureColumns();

            var frame = _frame.BorderThickness;
            var room = double.IsFinite(width)
                ? Math.Max(0, width - frame.Left - frame.Right)
                : double.PositiveInfinity;
            if (room.Equals(_arrangedRoom))
                return;
            _arrangedRoom = room;

            // Only a table too wide for its cells to stay on one line is squeezed, which must not break a word.
            if (_wordWidths is null && _cellWidths!.Sum() > room)
                MeasureWords();

            var layout = MarkdownTableColumns.Arrange(
                _cellWidths!, _textWidths!, _wordWidths, room, _owner?._bodyFontSize ?? 14);
            var fixedWidths = layout.Scrolls || !double.IsFinite(room);
            for (var column = 0; column < _columnCount; column++)
            {
                _grid.ColumnDefinitions[column].Width = new GridLength(
                    layout.Widths[column],
                    fixedWidths ? GridUnitType.Pixel : GridUnitType.Star);
            }

            // The shadows at its edges show a touch table scrolls; a scroll bar would only take a strip from its rows.
            _scrollViewer.HorizontalScrollBarVisibility = layout.Scrolls
                ? ScrollBarVisibility.Hidden
                : ScrollBarVisibility.Disabled;
        }

        // Each column's widest cell, and its widest text, with the text on one line.
        private void MeasureColumns()
        {
            var cellWidths = new double[_columnCount];
            var textWidths = new double[_columnCount];
            foreach (var child in _grid.Children)
            {
                if (child is not Border cell)
                    continue;
                var column = Grid.GetColumn(cell);
                if (column >= _columnCount)
                    continue;

                cell.Measure(Size.Infinity);
                // A pixel to spare, so text laid out at exactly its own width never wraps on a rounding.
                var cellWidth = Math.Ceiling(cell.DesiredSize.Width) + 1;
                var chrome = cell.Padding.Left + cell.Padding.Right
                             + cell.BorderThickness.Left + cell.BorderThickness.Right;
                cellWidths[column] = Math.Max(cellWidths[column], cellWidth);
                textWidths[column] = Math.Max(textWidths[column], cellWidth - chrome);
            }

            _cellWidths = cellWidths;
            _textWidths = textWidths;
        }

        // Each column's widest cell with its text broken at every opportunity: its longest word, which squeezing the
        // column must never break.
        private void MeasureWords()
        {
            var wordWidths = new double[_columnCount];
            foreach (var child in _grid.Children)
            {
                if (child is not Border cell || FindSelectableTextBlock(cell) is not { } text)
                    continue;
                var column = Grid.GetColumn(cell);
                if (column >= _columnCount)
                    continue;

                text.TextWrapping = TextWrapping.WrapWithOverflow;
                text.Measure(new Size(1, double.PositiveInfinity));
                var chrome = cell.Padding.Left + cell.Padding.Right
                             + cell.BorderThickness.Left + cell.BorderThickness.Right;
                wordWidths[column] = Math.Max(wordWidths[column], Math.Ceiling(text.TextLayout.Width) + 1 + chrome);
                text.TextWrapping = TextWrapping.Wrap;
            }

            _wordWidths = wordWidths;
        }

        // In full screen the header row stays at the top while the rows scroll up beneath it; sideways it moves with
        // them.
        private void HoldHeader()
        {
            foreach (var child in _grid.Children)
            {
                if (child is Border cell && Grid.GetRow(cell) == 0)
                {
                    cell.RenderTransform = _heldHeader;
                    cell.ZIndex = 1;
                }
            }

            UpdateEdges();
        }

        // Keeps a full-screen table's header where it is as the rows scroll, and shows the shadows of whatever has
        // scrolled past an edge or waits past one.
        private void UpdateEdges()
        {
            if (_leadingEdge is null || _trailingEdge is null)
                return;

            var offset = _scrollViewer.Offset;
            var reachX = Math.Max(0, _scrollViewer.Extent.Width - _scrollViewer.Viewport.Width);
            var reachY = Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
            var x = Math.Clamp(offset.X, 0, reachX);
            var y = Math.Clamp(offset.Y, 0, reachY);
            _heldHeader.Y = y;

            _leadingEdge.Classes.Set("shown", x > 0.5);
            _trailingEdge.Classes.Set("shown", reachX - x > 0.5);
            if (_headerEdge is not null)
            {
                _headerEdge.Margin = new Thickness(0, _grid.RowDefinitions.Count > 0 ? _grid.RowDefinitions[0].ActualHeight : 0, 0, 0);
                _headerEdge.Classes.Set("shown", y > 0.5);
            }
        }

        /// <summary>
        /// Chooses between width-fitting star columns (wrap, no horizontal scroll)
        /// and fixed-width columns (horizontal scroll) based on whether every
        /// column can stay at least <see cref="MinColumnWidth"/> wide.
        /// </summary>
        private void UpdateResponsiveLayout(double availableWidth)
        {
            if (_columnCount == 0)
                return;

            // Subtract the 1px table border on each side to approximate the grid viewport.
            var contentWidth = availableWidth - 2;
            var needsScroll = contentWidth > 0 && contentWidth < _columnCount * MinColumnWidth;

            if (_modeInitialized && needsScroll == _horizontalScrollMode)
                return;

            ApplyColumnMode(needsScroll);
        }

        private void ApplyColumnMode(bool scrollMode)
        {
            _horizontalScrollMode = scrollMode;
            _modeInitialized = true;

            if (scrollMode)
            {
                _scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                // Header text scrolled under the copy chip's scrim ends a pixel inside it, not at the same
                // anti-aliased edge, where a sliver of it would show past the scrim.
                _scrollViewer.Margin = new Thickness(0, 0, 1, 0);
                foreach (var column in _grid.ColumnDefinitions)
                    column.Width = new GridLength(MinColumnWidth, GridUnitType.Pixel);
            }
            else
            {
                _scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                _scrollViewer.Margin = default;
                foreach (var column in _grid.ColumnDefinitions)
                    column.Width = new GridLength(1, GridUnitType.Star);
            }
        }

        private async void OnKeyDown(object? sender, KeyEventArgs e)
        {
            var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Handled || e.Key != Key.C || e.KeyModifiers != command)
                return;

            e.Handled = true;
            await CopyTableAsync(TableCopyFormat.Html);
        }

        private async void OnCopyButtonClick(object? sender, RoutedEventArgs e)
        {
            e.Handled = true;
            await CopyTableAsync(TableCopyFormat.Html);
        }

        private ContextMenu CreateCopyFormatMenu()
        {
            var plainItem = new MenuItem { Header = _labels["plainText"] };
            plainItem.Click += async (_, _) => await CopyTableAsync(TableCopyFormat.Text);
            var markdownItem = new MenuItem { Header = _labels["markdown"] };
            markdownItem.Click += async (_, _) => await CopyTableAsync(TableCopyFormat.Markdown);

            var htmlItem = new MenuItem { Header = _labels["richText"] };
            htmlItem.Click += async (_, _) => await CopyTableAsync(TableCopyFormat.Html);

            var formats = new[] { plainItem, markdownItem, htmlItem };
            var menu = new ContextMenu { ItemsSource = formats };
            menu.Opening += (_, _) =>
            {
                var message = this.FindAncestorOfType<StrataChatMessage>();
                plainItem.Header = message?.CopyPlainTextLabel ?? _labels["plainText"];
                markdownItem.Header = message?.CopyMarkdownLabel ?? _labels["markdown"];
                htmlItem.Header = message?.CopyRichTextLabel ?? _labels["richText"];

                // Right-clicking the table body is also a message action. Its copy button stays copy-only.
                if (message is not null && ReferenceEquals(menu, ContextMenu))
                {
                    var items = new List<object>(formats);
                    message.RaiseEvent(new StrataMessageMenuEventArgs(StrataChatMessage.PreparingContextMenuEvent, items, null));
                    menu.ItemsSource = items;
                }
            };
            return menu;
        }

        private async Task CopyTableAsync(TableCopyFormat format)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.Clipboard is null)
            {
                await _copyFeedback.ShowAsync(_labels["clipboardUnavailable"]);
                return;
            }

            try
            {
                using var data = format switch
                {
                    TableCopyFormat.Html => ChatClipboardData.CreateRichText(MarkdownText),
                    TableCopyFormat.Text => ChatClipboardData.CreateText(MarkdownClipboardFormatter.ToPlainText(MarkdownText)),
                    _ => ChatClipboardData.CreateMarkdown(MarkdownText)
                };
                await topLevel.Clipboard.SetDataAsync(data);

                await _copyFeedback.ShowAsync(null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to copy markdown table to clipboard: {ex}");
                await _copyFeedback.ShowAsync(_labels["copyFailed"]);
            }
        }

        /// <summary>
        /// What a copy button says once used: a tick in the success colour once copied; a failure says so in words,
        /// in place of the icon.
        /// </summary>
        public string MarkdownText => BuildTableMarkdownForClipboard(_headers, _rows);

        private static string BuildTableMarkdownForClipboard(string[] headers, IReadOnlyList<string[]> rows)
        {
            var builder = new StringBuilder();
            AppendMarkdownRow(builder, headers, headers.Length);
            builder.AppendLine();
            AppendMarkdownSeparatorRow(builder, headers.Length);

            foreach (var row in rows)
            {
                builder.AppendLine();
                AppendMarkdownRow(builder, row, headers.Length);
            }

            return builder.ToString();
        }

        private enum TableCopyFormat
        {
            Text,
            Markdown,
            Html,
        }

        private static void AppendMarkdownRow(StringBuilder builder, IReadOnlyList<string> cells, int columnCount)
        {
            builder.Append("| ");
            for (var columnIndex = 0; columnIndex < columnCount; columnIndex++)
            {
                if (columnIndex > 0)
                    builder.Append(" | ");

                builder.Append(EscapeMarkdownTableCell(columnIndex < cells.Count ? cells[columnIndex] : string.Empty));
            }

            builder.Append(" |");
        }

        private static void AppendMarkdownSeparatorRow(StringBuilder builder, int columnCount)
        {
            builder.Append("| ");
            for (var columnIndex = 0; columnIndex < columnCount; columnIndex++)
            {
                if (columnIndex > 0)
                    builder.Append(" | ");

                builder.Append("---");
            }

            builder.Append(" |");
        }

        private static string EscapeMarkdownTableCell(string text)
        {
            return MarkdownClipboardFormatter.EscapeTableCell(NormalizeCellForClipboard(text));
        }

        private static string NormalizeCellForClipboard(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var builder = new StringBuilder(text.Length);
            var previousWasSpace = true;
            foreach (var character in text)
            {
                var normalized = character is '\r' or '\n' or '\t' ? ' ' : character;
                if (char.IsWhiteSpace(normalized))
                {
                    if (!previousWasSpace)
                        builder.Append(' ');
                    previousWasSpace = true;
                    continue;
                }

                builder.Append(normalized);
                previousWasSpace = false;
            }

            return builder.ToString().TrimEnd();
        }

        private static Border CreateCell(
            StrataMarkdown owner,
            string text,
            bool isHeader,
            TextWrapping wrapping,
            Thickness borderThickness,
            CornerRadius cornerRadius)
        {
            var content = owner.CreateRichText(text, owner._bodyFontSize, owner._bodyFontSize * TextLineHeightRatio, wrapping);
            if (isHeader)
                content.FontWeight = FontWeight.SemiBold;

            var border = new MarkdownBorder
            {
                Name = isHeader ? "MarkdownTableHeaderCell" : "MarkdownTableCell",
                // Cells are replaced, not edited in place like streaming paragraphs.
                // Plain cells can never acquire a link or an inline-code background.
                Child = content.Inlines is { Count: > 0 } ? WrapWithCodeLayer(content) : content,
                BorderThickness = borderThickness,
                CornerRadius = cornerRadius,
                ClipToBounds = cornerRadius != default,
            };
            border.Classes.Add(isHeader ? "strata-md-table-header-cell" : "strata-md-table-cell");
            return border;
        }

        private static Thickness GetCellBorderThickness(int columnCount, int rowCount, int columnIndex, int rowIndex)
        {
            var isLastColumn = columnIndex >= columnCount - 1;
            var isHeader = rowIndex < 0;
            var isLastRow = !isHeader && rowIndex >= rowCount - 1;

            return new Thickness(0, 0, isLastColumn ? 0 : 1, isLastRow ? 0 : 1);
        }

        private static CornerRadius GetCellCornerRadius(int columnCount, int rowCount, int columnIndex, int rowIndex)
        {
            var isFirstColumn = columnIndex == 0;
            var isLastColumn = columnIndex == columnCount - 1;
            var isHeader = rowIndex < 0;
            var isLastDataRow = rowIndex == rowCount - 1;
            var noDataRows = rowCount == 0;

            var topLeft = isHeader && isFirstColumn ? 7d : 0d;
            var topRight = isHeader && isLastColumn ? 7d : 0d;
            var bottomLeft = (noDataRows && isHeader && isFirstColumn) || (!isHeader && isLastDataRow && isFirstColumn) ? 7d : 0d;
            var bottomRight = (noDataRows && isHeader && isLastColumn) || (!isHeader && isLastDataRow && isLastColumn) ? 7d : 0d;
            return new CornerRadius(topLeft, topRight, bottomRight, bottomLeft);
        }
    }

    private Control CreateMathBlockControl(string latex)
    {
        var math = new StrataMath
        {
            Latex = latex,
            DisplayMode = true,
            FontSize = _bodyFontSize * 1.15,
            Margin = new Thickness(0, 6, 0, 6),
        };
        math.Classes.Add("strata-md-math");
        return math;
    }

    private static bool TryUpdateMathBlockInPlace(Control existing, string newLatex)
    {
        if (existing is not StrataMath math)
            return false;

        math.Latex = newLatex;
        return true;
    }

    private static InlineMathContainer CreateInlineMath(
        string latex,
        string sourceMarkdown,
        bool displayStyle,
        double fontSize)
    {
        var effectiveSize = fontSize > 0 ? fontSize : 14d;
        var canvas = new StrataMath.InlineMathCanvas(latex, displayStyle, effectiveSize, foreground: null);
        return new InlineMathContainer(latex, sourceMarkdown, canvas);
    }

    /// <summary>
    /// How far a line of plain text reaches above and below its baseline, with the space that
    /// <paramref name="lineHeight"/> leaves around it (<see cref="double.NaN"/> for the font's own line height).
    /// </summary>
    internal static (double Above, double Below) TextLineAround(TextMetrics text, double lineHeight)
    {
        var space = lineHeight > text.LineHeight ? lineHeight - text.Descent + text.Ascent : text.LineGap;
        return (space / 2 - text.Ascent, space / 2 + text.Descent);
    }

    internal static bool HasInlineMath(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is InlineMathContainer)
                return true;
        }
        return false;
    }

    /// <summary>Whether a measured formula makes some of the text's lines taller than the others.</summary>
    private static bool HasTallFormula(InlineCollection inlines) =>
        inlines.Any(inline => inline is InlineMathContainer { IsTallerThanText: true });

    /// <summary>
    /// Extracts plain text for a character offset range <c>[start, end)</c> across <paramref name="inlines"/>,
    /// replacing any <see cref="InlineMathContainer"/> with its LaTeX markdown source and any
    /// <see cref="TaskMarkerRun"/> with its checkbox glyph so selection copy and accessibility read cleanly.
    /// </summary>
    internal static string GetSelectedInlineText(InlineCollection inlines, int start, int end)
    {
        if (end <= start)
            return string.Empty;

        var result = new StringBuilder();
        var offset = 0;
        foreach (var inline in inlines)
        {
            var length = inline switch
            {
                Run run => run.Text?.Length ?? 0,
                LineBreak => Environment.NewLine.Length,
                _ => 1,
            };

            var from = Math.Max(start, offset);
            var to = Math.Min(end, offset + length);
            offset += length;

            if (to <= from)
                continue;

            switch (inline)
            {
                case TaskMarkerRun marker:
                    result.Append(marker.Glyph);
                    break;
                case InlineMathContainer math:
                    result.Append(math.SourceMarkdown);
                    break;
                case LineBreak:
                    result.Append('\n');
                    break;
                case Run run when !string.IsNullOrEmpty(run.Text):
                {
                    var sliceStart = from - (offset - length);
                    var sliceLen = to - from;
                    if (sliceStart >= 0 && sliceStart + sliceLen <= run.Text.Length)
                        result.Append(StrataTextSelection.CleanSelectionText(run.Text.Substring(sliceStart, sliceLen)));
                    break;
                }
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// An <see cref="InlineUIContainer"/> hosting an inline LaTeX math formula rendered via
    /// <see cref="StrataMath.InlineMathCanvas"/>, preserving its original LaTeX and markdown source
    /// for clipboard export, selection, and screen readers.
    /// </summary>
    internal sealed class InlineMathContainer : InlineUIContainer
    {
        private readonly StrataMath.InlineMathCanvas _canvas;

        public InlineMathContainer(string latex, string sourceMarkdown, StrataMath.InlineMathCanvas canvas)
        {
            Latex = latex;
            SourceMarkdown = sourceMarkdown;
            _canvas = canvas;
            Child = canvas;
            BaselineAlignment = BaselineAlignment.Baseline;
        }

        public string Latex { get; }

        public string SourceMarkdown { get; }

        /// <summary>Whether the formula needs a taller line than the text around it, once measured.</summary>
        public bool IsTallerThanText => _canvas.IsTallerThanText;

        public void SetFontSize(double fontSize) => _canvas.SetFontSize(fontSize);

        public void SetForeground(IBrush? foreground) => _canvas.SetForeground(foreground);

        public void SetTextAround(double lineWidth, TextWrapping textWrapping, FlowDirection textDirection, string punctuation) =>
            _canvas.SetTextAround(lineWidth, textWrapping, textDirection, punctuation);
    }

    /// <summary>
    /// A <see cref="Run"/> subclass that carries its own background brush without
    /// setting <see cref="Inline.Background"/>. This prevents the default text
    /// renderer from painting a flat rectangle; instead,
    /// <see cref="InlineCodeLayer"/> draws a rounded rectangle during
    /// <see cref="InlineCodeLayer.Render"/>.
    /// </summary>
    internal sealed class InlineCodeRun : Run
    {
        public InlineCodeRun(string text) : base(text) { }

        /// <summary>Brush used by <see cref="InlineCodeLayer"/> to draw the rounded background.</summary>
        public IBrush? CodeBackground { get; init; }
    }

    /// <summary>
    /// Wraps a <see cref="SelectableTextBlock"/> in an <see cref="InlineCodeLayer"/>
    /// unconditionally. The layer's <see cref="InlineCodeLayer.Render"/> is a no-op
    /// when no <see cref="InlineCodeRun"/> inlines are present, so the cost for
    /// plain-text paragraphs is negligible (one Decorator node, one null-check
    /// on <see cref="SelectableTextBlock.Inlines"/>).
    /// <para>
    /// Always wrapping is necessary because during streaming a paragraph may
    /// initially contain no inline code, then gain backtick spans via
    /// <see cref="TryUpdateTextBlockInPlace"/>. Without the layer already in
    /// place, the rounded backgrounds would not render.
    /// </para>
    /// </summary>
    internal static Control WrapWithCodeLayer(SelectableTextBlock textBlock)
    {
        return new InlineCodeLayer { Child = textBlock, FlowDirection = textBlock.FlowDirection };
    }

    /// <summary>
    /// A <see cref="Decorator"/> that renders rounded-corner backgrounds behind
    /// <see cref="InlineCodeRun"/> spans in its child <see cref="SelectableTextBlock"/>.
    /// <para>
    /// The rounded rectangles are drawn using
    /// <see cref="TextLine.GetTextBounds"/>
    /// geometry during <see cref="Render"/>, which fires before the child
    /// paints its text. This preserves the baseline alignment that would be
    /// lost with an InlineUIContainer+Border approach.
    /// </para>
    /// </summary>
    internal sealed class InlineCodeLayer : Decorator
    {
        private const double CodeCornerRadius = 4d;
        private Run? _hoveredLink;
        private IBrush? _hoveredLinkBrush;

        /// <summary>The link the pointer is over, drawn with a soft rounded highlight behind its text.</summary>
        internal Run? HoveredLink => _hoveredLink;

        internal void SetHoveredLink(Run? link, IBrush? brush)
        {
            if (ReferenceEquals(_hoveredLink, link) && ReferenceEquals(_hoveredLinkBrush, brush))
                return;
            _hoveredLink = link;
            _hoveredLinkBrush = brush;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (Child is SelectableTextBlock tb && tb.Inlines is { Count: > 0 })
            {
                var layout = tb.TextLayout;
                if (tb.TransformToVisual(this) is not { } transform)
                    return;

                // Direction changes introduce mirror transforms between the text and its host.
                using var state = context.PushTransform(
                    Matrix.CreateTranslation(tb.Padding.Left, tb.Padding.Top) * transform);
                int charOffset = 0;
                bool? mirrored = null;

                foreach (var inline in tb.Inlines)
                {
                    if (inline is InlineCodeRun { CodeBackground: { } bg } codeRun)
                    {
                        var length = codeRun.Text?.Length ?? 0;
                        foreach (var rect in GetWordRects(tb, charOffset, length))
                        {
                            context.DrawRectangle(bg, null,
                                rect,
                                CodeCornerRadius, CodeCornerRadius);
                        }
                    }
                    else if (inline is TaskMarkerRun marker)
                    {
                        mirrored ??= TopLevel.GetTopLevel(tb) is { } top
                                     && tb.TransformToVisual(top) is { M11: < 0 };
                        foreach (var (rect, baseline) in GetRangeBoxes(layout, charOffset, 1))
                        {
                            DrawTaskBox(context, rect, baseline, tb.FontSize, marker, mirrored.Value);
                            break;
                        }
                    }
                    else if (inline is CitationRun { ChipBackground: { } chipBackground } chip)
                    {
                        var hovered = ReferenceEquals(inline, _hoveredLink) ? _hoveredLinkBrush : null;
                        foreach (var (rect, baseline) in GetRangeBoxes(layout, charOffset, chip.Text?.Length ?? 0))
                        {
                            var pill = CitationPill(rect, baseline, chip.FontSize);
                            context.DrawRectangle(chipBackground, null, pill, pill.Height / 2, pill.Height / 2);
                            if (hovered is not null)
                                context.DrawRectangle(hovered, null, pill, pill.Height / 2, pill.Height / 2);
                        }
                    }
                    else if (inline is AppLinkRun { ChipBackground: { } appChipBackground } appLink)
                    {
                        var hovered = ReferenceEquals(inline, _hoveredLink) ? _hoveredLinkBrush : null;
                        var fontSize = appLink.IsSet(TextElement.FontSizeProperty) ? appLink.FontSize : tb.FontSize;
                        foreach (var (rect, baseline) in GetRangeBoxes(layout, charOffset, appLink.Text?.Length ?? 0))
                        {
                            var pill = AppLinkPill(rect, baseline, fontSize);
                            context.DrawRectangle(appChipBackground, null, pill, 6, 6);
                            if (hovered is not null)
                                context.DrawRectangle(hovered, null, pill, 6, 6);
                        }
                        if (appLink is { Icon: { } icon, Foreground: { } iconBrush })
                        {
                            foreach (var (slot, baseline) in GetRangeBoxes(layout, charOffset + AppLinkRun.IconStart, AppLinkRun.IconSlot))
                            {
                                DrawAppLinkIcon(context, icon, iconBrush, slot, baseline, fontSize);
                                break;
                            }
                        }
                    }
                    else if (ReferenceEquals(inline, _hoveredLink) && _hoveredLinkBrush is { } hover)
                    {
                        foreach (var rect in GetWordRects(tb, charOffset, _hoveredLink.Text?.Length ?? 0))
                            context.DrawRectangle(hover, null, rect.Inflate(new Thickness(3, 0)), CodeCornerRadius, CodeCornerRadius);
                    }

                    charOffset += GetInlineTextLength(inline);
                }
            }
        }

        /// <summary>
        /// A chip's pill: around its small text where it sits on the line's baseline, narrowed a
        /// little so chips side by side stay apart.
        /// </summary>
        internal static Rect CitationPill(Rect textBounds, double baseline, double fontSize)
        {
            var height = Math.Round(fontSize * 1.5);
            var center = baseline - fontSize * 0.36;
            return new Rect(textBounds.X + 1, center - height / 2, Math.Max(0, textBounds.Width - 2), height);
        }

        /// <summary>The boxes behind a range of words, line by line. A tall formula doesn't stretch them.</summary>
        private static IEnumerable<Rect> GetWordRects(SelectableTextBlock textBlock, int start, int length)
        {
            var typeface = new Typeface(textBlock.FontFamily, textBlock.FontStyle, textBlock.FontWeight);
            var text = new TextMetrics(typeface.GlyphTypeface, textBlock.FontSize);
            var (above, below) = TextLineAround(text, textBlock.LineHeight);
            var isStretched = HasTallFormula(textBlock.Inlines!);
            foreach (var (rect, baseline) in GetRangeBoxes(textBlock.TextLayout, start, length))
            {
                yield return isStretched && rect.Height > above + below
                    ? new Rect(rect.X, baseline - above, rect.Width, above + below)
                    : rect;
            }
        }

        /// <summary>The boxes a range of text occupies, line by line, each with its line's baseline.</summary>
        private static IEnumerable<(Rect Bounds, double Baseline)> GetRangeBoxes(TextLayout layout, int start, int length)
        {
            if (length <= 0)
                yield break;

            var end = start + length;
            var lineY = 0d;

            foreach (var line in layout.TextLines)
            {
                var lineStart = line.FirstTextSourceIndex;
                var lineEnd = lineStart + line.Length;
                var lineTextEnd = Math.Max(lineStart, lineEnd - line.NewLineLength);
                var segmentStart = Math.Max(start, lineStart);
                var segmentEnd = Math.Min(end, lineTextEnd);

                if (segmentEnd > segmentStart)
                {
                    foreach (var bounds in GetDecorationBounds(line, segmentStart, segmentEnd - segmentStart))
                    {
                        var rect = bounds.Rectangle;
                        if (rect.Width > 0 && rect.Height > 0)
                            yield return (rect.Translate(new Vector(0, lineY)), lineY + line.Baseline);
                    }
                }

                lineY += line.Height;
            }
        }

        private static IReadOnlyList<TextBounds> GetDecorationBounds(TextLine line, int start, int length)
        {
            try
            {
                return line.GetTextBounds(start, length);
            }
            catch (InvalidOperationException ex) when (ex.Message == "Covered length must be greater than zero.")
            {
                // Avalonia can reject a nonempty range on a wrapped bidi line. Only its decoration is optional.
                Trace.TraceWarning($"[StrataMarkdown] Skipping inline decoration at {start} (length {length}): {ex.Message}");
                return [];
            }
        }
    }
}
