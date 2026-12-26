using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>
/// A glass chip that seamlessly expands into a card: an AI's reasoning, one of its steps, or a group of
/// steps. Collapsed, it shows a line icon, a short label and an optional detail; a click grows the chip into
/// a card that reveals its content. While <see cref="IsActive"/>, the icon takes the accent and a lone step
/// carries the Strata line under it.
/// </summary>
/// <remarks>
/// <para><b>XAML usage:</b></para>
/// <code>
/// &lt;controls:StrataThink Label="Reasoning…" IsActive="True" Icon="{x:Static controls:StrataIcons.Lightbulb}"&gt;
///     &lt;controls:StrataThink.Content&gt;
///         &lt;TextBlock TextWrapping="Wrap" Text="Step 1: analyse the query..." /&gt;
///     &lt;/controls:StrataThink.Content&gt;
/// &lt;/controls:StrataThink&gt;
/// </code>
/// <para><b>Template parts:</b> PART_Pill (Border), PART_Header (Border), PART_HeaderRow (Grid),
/// PART_Dot (Border), PART_Icon (StrataLineIcon), PART_Stratum (Border), PART_PreviewHost
/// (ContentPresenter), PART_ContentScrollViewer (ScrollViewer).</para>
/// <para><b>Pseudo-classes:</b> :active, :activity, :preview, :expanded, :has-icon, :error, :has-meta,
/// :has-progress, :complete, :has-header-command.</para>
/// </remarks>
public class StrataThink : TemplatedControl
{
    private static readonly TimeSpan ExpandedRevealDelay = TimeSpan.FromMilliseconds(340);

    private Border? _pill;
    private Border? _header;
    private Border? _contentHost;
    private TapReleaseHandler? _headerTap;
    private TapReleaseHandler? _pillTap;
    private TouchOpening? _touchOpening;
    private Control? _headerRow;
    private TextBlock? _labelText;
    private Control? _sizeParent;
    private Transitions? _savedPillTransitions;
    private CancellationTokenSource? _expandedRevealCts;
    private bool _initialWidthTransitionSuppressed;
    private bool _isUserInteractionExpand;
    private bool _isCollapsedWidthClamped;
    private bool _isMeasuredAway;
    private object? _displayedContent;
    private object? _displayedPreviewContent;
    // Whether the live activity card is shown: follows IsActive after ActivityRevealDelay/ActivitySettleDelay.
    private bool _isActivityShown;
    private DispatcherTimer? _activityTimer;

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<StrataThink, string>(nameof(Label), "Thinking\u2026");

    public static readonly StyledProperty<string?> MetaProperty =
        AvaloniaProperty.Register<StrataThink, string?>(nameof(Meta));

    /// <summary>
    /// Optional line icon (drawn on <see cref="StrataLineIcon"/>'s 24-unit grid) that says what this item is:
    /// a lightbulb for reasoning, a page for a file, a terminal for a command. Without one, a dot stands in.
    /// </summary>
    public static readonly StyledProperty<Geometry?> IconProperty =
        AvaloniaProperty.Register<StrataThink, Geometry?>(nameof(Icon));

    /// <summary>Marks a step or group in which something failed: once it is no longer at work, its icon (or dot) turns the danger colour.</summary>
    public static readonly StyledProperty<bool> HasErrorProperty =
        AvaloniaProperty.Register<StrataThink, bool>(nameof(HasError));

    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<StrataThink, object?>(nameof(Content));

    /// <summary>
    /// Maximum height of the expanded content viewport. Defaults to 240 device-independent pixels.
    /// Longer content scrolls vertically; positive infinity preserves an unbounded content layout.
    /// </summary>
    public static readonly StyledProperty<double> MaxContentHeightProperty =
        AvaloniaProperty.Register<StrataThink, double>(nameof(MaxContentHeight), 240);

    public static readonly DirectProperty<StrataThink, object?> DisplayedContentProperty =
        AvaloniaProperty.RegisterDirect<StrataThink, object?>(nameof(DisplayedContent), control => control.DisplayedContent);

    /// <summary>
    /// Optional extra content rendered in the header row after the label/meta. Use for colored inline elements.
    /// </summary>
    public static readonly StyledProperty<object?> HeaderExtraProperty =
        AvaloniaProperty.Register<StrataThink, object?>(nameof(HeaderExtra));

    /// <summary>Optional header action instead of expanding the card.</summary>
    public static readonly StyledProperty<ICommand?> HeaderCommandProperty =
        AvaloniaProperty.Register<StrataThink, ICommand?>(nameof(HeaderCommand));

    /// <summary>
    /// Optional lightweight activity preview shown below the header while active and collapsed.
    /// Supplying a preview gives the active or expanded control a responsive card layout, once work has run for
    /// <see cref="ActivityRevealDelay"/> and until it has stopped for <see cref="ActivitySettleDelay"/>.
    /// Finished, collapsed controls retain the compact pill presentation.
    /// </summary>
    public static readonly StyledProperty<object?> PreviewContentProperty =
        AvaloniaProperty.Register<StrataThink, object?>(nameof(PreviewContent));

    public static readonly DirectProperty<StrataThink, object?> DisplayedPreviewContentProperty =
        AvaloniaProperty.RegisterDirect<StrataThink, object?>(
            nameof(DisplayedPreviewContent), control => control.DisplayedPreviewContent);

    /// <summary>
    /// Optional progress percentage (0-100) shown as a compact progress line under the header.
    /// Set to a negative value to hide.
    /// </summary>
    public static readonly StyledProperty<double> ProgressValueProperty =
        AvaloniaProperty.Register<StrataThink, double>(nameof(ProgressValue), -1);

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<StrataThink, bool>(
            nameof(IsExpanded), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<StrataThink, bool>(nameof(IsActive));

    /// <summary>
    /// How long work must run without a break before a control with <see cref="PreviewContent"/> opens into
    /// its live activity card. Shorter work only takes the accent, so a run of quick steps never flickers
    /// open and shut. Defaults to 500 ms; zero opens at once.
    /// </summary>
    public static readonly StyledProperty<TimeSpan> ActivityRevealDelayProperty =
        AvaloniaProperty.Register<StrataThink, TimeSpan>(nameof(ActivityRevealDelay), TimeSpan.FromMilliseconds(500));

    /// <summary>
    /// How long the live activity card stays open after work stops, so a step that follows soon after keeps
    /// it open instead of folding and reopening it. Defaults to 1 s; zero folds at once.
    /// </summary>
    public static readonly StyledProperty<TimeSpan> ActivitySettleDelayProperty =
        AvaloniaProperty.Register<StrataThink, TimeSpan>(nameof(ActivitySettleDelay), TimeSpan.FromSeconds(1));

    static StrataThink()
    {
        IsActiveProperty.Changed.AddClassHandler<StrataThink>((t, _) =>
        {
            t.SyncActivityShown();
            t.UpdateActivityPresentation();
        });
        PreviewContentProperty.Changed.AddClassHandler<StrataThink>((t, _) => t.UpdateActivityPresentation());
        IsExpandedProperty.Changed.AddClassHandler<StrataThink>((t, _) =>
        {
            t.UpdateActivityPresentation();
            t.OnIsExpandedChanged();
        });
        ContentProperty.Changed.AddClassHandler<StrataThink>((t, _) => t.UpdateDisplayedContent());
        LabelProperty.Changed.AddClassHandler<StrataThink>((t, _) => t.ApplyCollapsedWidth());
        MetaProperty.Changed.AddClassHandler<StrataThink>((t, _) =>
        {
            t.UpdatePseudoClasses();
            t.ApplyCollapsedWidth();
        });
        IconProperty.Changed.AddClassHandler<StrataThink>((t, _) =>
        {
            t.UpdatePseudoClasses();
            t.ApplyCollapsedWidth();
        });
        HasErrorProperty.Changed.AddClassHandler<StrataThink>((t, _) => t.UpdatePseudoClasses());
        ProgressValueProperty.Changed.AddClassHandler<StrataThink>((t, _) => t.UpdatePseudoClasses());
        HeaderCommandProperty.Changed.AddClassHandler<StrataThink>((t, _) => t.UpdatePseudoClasses());
    }

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Meta { get => GetValue(MetaProperty); set => SetValue(MetaProperty, value); }
    /// <summary>Gets or sets the item's line icon; see <see cref="IconProperty"/>.</summary>
    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    /// <summary>Gets or sets whether something in this item failed; see <see cref="HasErrorProperty"/>.</summary>
    public bool HasError { get => GetValue(HasErrorProperty); set => SetValue(HasErrorProperty, value); }
    public object? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
    /// <summary>Gets or sets the expanded content height limit; see <see cref="MaxContentHeightProperty"/>.</summary>
    public double MaxContentHeight { get => GetValue(MaxContentHeightProperty); set => SetValue(MaxContentHeightProperty, value); }
    public object? DisplayedContent
    {
        get => _displayedContent;
        private set => SetAndRaise(DisplayedContentProperty, ref _displayedContent, value);
    }
    public object? HeaderExtra { get => GetValue(HeaderExtraProperty); set => SetValue(HeaderExtraProperty, value); }
    public ICommand? HeaderCommand { get => GetValue(HeaderCommandProperty); set => SetValue(HeaderCommandProperty, value); }
    /// <summary>Gets or sets the compact running-activity preview; see <see cref="PreviewContentProperty"/>.</summary>
    public object? PreviewContent { get => GetValue(PreviewContentProperty); set => SetValue(PreviewContentProperty, value); }
    /// <summary>The preview currently hosted by the template, or null when expanded or inactive.</summary>
    public object? DisplayedPreviewContent
    {
        get => _displayedPreviewContent;
        private set => SetAndRaise(DisplayedPreviewContentProperty, ref _displayedPreviewContent, value);
    }
    public double ProgressValue { get => GetValue(ProgressValueProperty); set => SetValue(ProgressValueProperty, value); }
    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    /// <summary>Gets or sets how long work runs before the activity card opens; see <see cref="ActivityRevealDelayProperty"/>.</summary>
    public TimeSpan ActivityRevealDelay { get => GetValue(ActivityRevealDelayProperty); set => SetValue(ActivityRevealDelayProperty, value); }
    /// <summary>Gets or sets how long the activity card stays open after work stops; see <see cref="ActivitySettleDelayProperty"/>.</summary>
    public TimeSpan ActivitySettleDelay { get => GetValue(ActivitySettleDelayProperty); set => SetValue(ActivitySettleDelayProperty, value); }

    private bool HasActivityPresentation => PreviewContent is not null && (_isActivityShown || IsExpanded);
    private bool UsesCardWidth => IsExpanded || HasActivityPresentation;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_header is not null)
            _header.PointerPressed -= OnHeaderPointerPressed;
        if (_pill is not null)
            _pill.PointerPressed -= OnPillPointerPressed;
        _headerTap?.Dispose();
        _pillTap?.Dispose();

        _pill = e.NameScope.Find<Border>("PART_Pill");
        _header = e.NameScope.Find<Border>("PART_Header");
        _contentHost = e.NameScope.Find<Border>("PART_ContentHost");
        _headerRow = e.NameScope.Find<Control>("PART_HeaderRow");
        _labelText = e.NameScope.Find<TextBlock>("PART_LabelText");

        if (_header is not null)
            _header.PointerPressed += OnHeaderPointerPressed;
        if (_pill is not null)
            _pill.PointerPressed += OnPillPointerPressed;
        _headerTap = _header is null ? null : new TapReleaseHandler(_header, ActivateByFinger, fingersOnly: true);
        _pillTap = _pill is null ? null : new TapReleaseHandler(_pill, OpenFromPill, fingersOnly: true);

        if (_pill is not null && !UsesCardWidth)
        {
            // Seed with a safe compact width so first paint is never full-width.
            _pill.Width = 56;
            SuppressInitialWidthTransition();
        }

        // Apply immediately to avoid one-frame full-width flash on initial render.
        ApplyWidthForState();

        // Run one corrective pass after layout settles.
        Dispatcher.UIThread.Post(() =>
        {
            RestoreWidthTransitionIfNeeded();
            ApplyWidthForState();
        }, DispatcherPriority.Loaded);

        UpdateDisplayedContent();
        UpdatePseudoClasses();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _sizeParent = Parent as Control;
        if (_sizeParent is not null)
            _sizeParent.SizeChanged += OnParentSizeChanged;

        LayoutUpdated += OnLayoutUpdated;

        if (_isActivityShown != IsActive)
        {
            SyncActivityShown();
            UpdateActivityPresentation();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Its parts have their sizes by now, which don't resolve outside the tree.
        if (_isMeasuredAway && this.IsAttachedToVisualTree())
            ApplyWidthForState();
        return base.MeasureOverride(availableSize);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // The PART_Header / PART_Pill pointer handlers are intentionally NOT detached here.
        // They are subscribed only in OnApplyTemplate, which does not run again when a retained
        // transcript view is re-parented across the visual tree (chat switch, virtualization,
        // turn host adopt/release). Detaching them on every visual-tree exit left the control
        // permanently unclickable after the first detach/reattach. The handlers live on this
        // control's own template parts, so keeping them subscribed for the control's lifetime is
        // leak-safe (the cycle is self-contained) and matches the sibling collapsible controls.
        // Removing a row can clear Parent before visual detachment. Its panel may
        // continue to host other rows, so unsubscribe from the original instance.
        if (_sizeParent is not null)
        {
            _sizeParent.SizeChanged -= OnParentSizeChanged;
            _sizeParent = null;
        }

        LayoutUpdated -= OnLayoutUpdated;

        _activityTimer?.Stop();
        CancelExpandedReveal();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            ActivateHeader();
        }
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ActivateHeader();
            e.Handled = true;
        }
    }

    private void OnPillPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // When collapsed, clicking anywhere on the pill should expand.
        // When expanded, only the PART_Header area handles toggling — this
        // prevents clicks on child content from collapsing the parent.
        if (!IsExpanded && e.Pointer.Type == PointerType.Mouse && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ActivateHeader();
            e.Handled = true;
        }
    }

    private void OpenFromPill()
    {
        if (!IsExpanded)
            ActivateByFinger();
    }

    private void ActivateByFinger()
    {
        var wasExpanded = IsExpanded;
        ActivateHeader();
        // In a chat the card opens where it is; revealing it whole could carry its header away.
        if (IsExpanded != wasExpanded && TouchOpening.Begin(ref _touchOpening, this, IsExpanded))
            CancelExpandedReveal();
    }

    private void ActivateHeader()
    {
        if (HeaderCommand is { } command)
        {
            if (command.CanExecute(null))
                command.Execute(null);
            return;
        }

        _isUserInteractionExpand = !IsExpanded;
        IsExpanded = !IsExpanded;
    }

    private void UpdatePseudoClasses()
    {
        // A card, or a pill narrowed to fit, fills its width; a collapsed pill otherwise hugs its row.
        // When it fills, the detail takes the slack and trims first, so the label (what this is) stays
        // readable; only a label without detail, or a live activity's status line, stretches instead.
        if (_headerRow is Grid { ColumnDefinitions.Count: > 4 } headerGrid)
        {
            var fills = UsesCardWidth || _isCollapsedWidthClamped;
            var metaFills = fills && !HasActivityPresentation && !string.IsNullOrWhiteSpace(Meta);
            headerGrid.ColumnDefinitions[2].Width = fills && !metaFills
                ? new GridLength(1, GridUnitType.Star)
                : GridLength.Auto;
            headerGrid.ColumnDefinitions[4].Width = metaFills
                ? new GridLength(1, GridUnitType.Star)
                : GridLength.Auto;
        }

        PseudoClasses.Set(":active", IsActive);
        PseudoClasses.Set(":activity", HasActivityPresentation);
        PseudoClasses.Set(":preview", PreviewContent is not null && _isActivityShown && !IsExpanded);
        PseudoClasses.Set(":expanded", IsExpanded);
        PseudoClasses.Set(":has-icon", Icon is not null);
        PseudoClasses.Set(":error", HasError);
        PseudoClasses.Set(":has-meta", !string.IsNullOrWhiteSpace(Meta));
        PseudoClasses.Set(":has-progress", ProgressValue >= 0);
        PseudoClasses.Set(":complete", ProgressValue >= 99.999);
        PseudoClasses.Set(":has-header-command", HeaderCommand is not null);
    }

    private void UpdateDisplayedContent()
    {
        DisplayedContent = IsExpanded ? Content : null;
        DisplayedPreviewContent = _isActivityShown && !IsExpanded ? PreviewContent : null;
    }

    /// <summary>
    /// Moves the shown activity toward <see cref="IsActive"/>: at once when its delay is zero, otherwise once
    /// the state has held for that delay. A change back before then cancels the pending move.
    /// </summary>
    private void SyncActivityShown()
    {
        if (_isActivityShown == IsActive)
        {
            _activityTimer?.Stop();
            return;
        }

        // A pending move always heads toward the current IsActive, so let it run.
        if (_activityTimer is { IsEnabled: true })
            return;

        var delay = IsActive ? ActivityRevealDelay : ActivitySettleDelay;
        if (delay <= TimeSpan.Zero)
        {
            _isActivityShown = IsActive;
            return;
        }

        if (_activityTimer is null)
        {
            _activityTimer = new DispatcherTimer(DispatcherPriority.Normal);
            _activityTimer.Tick += OnActivityTimerTick;
        }

        _activityTimer.Interval = delay;
        _activityTimer.Start();
    }

    private void OnActivityTimerTick(object? sender, EventArgs e)
    {
        _activityTimer?.Stop();
        if (_isActivityShown == IsActive)
            return;

        _isActivityShown = IsActive;
        UpdateActivityPresentation();
    }

    private void UpdateActivityPresentation()
    {
        UpdateDisplayedContent();
        UpdatePseudoClasses();
        ApplyWidthForState();
    }

    private void OnIsExpandedChanged()
    {
        CancelExpandedReveal();
        TouchOpening.End(ref _touchOpening);

        if (!IsExpanded)
        {
            _isUserInteractionExpand = false;
            // Clear any local MaxHeight override so the style/template defaults
            // take over and the collapse animation (5000 → 0) plays smoothly.
            _contentHost?.ClearValue(MaxHeightProperty);
            return;
        }

        // Only scroll into view when the user expanded via click/keyboard.
        // Programmatic expansions (e.g. streaming tool calls setting IsExpanded
        // via data binding) must not steal the scroll position.
        if (_isUserInteractionExpand)
        {
            _isUserInteractionExpand = false;
            ScheduleExpandedReveal();
        }

        ScheduleExpandedWidthRefresh();
        ScheduleMaxHeightUncap();
    }

    private void OnParentSizeChanged(object? sender, SizeChangedEventArgs e)
        => ApplyWidthForState();

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (UsesCardWidth)
            ApplyExpandedWidth();
    }

    private void ApplyWidthForState()
    {
        if (UsesCardWidth)
        {
            ApplyExpandedWidth();
            return;
        }

        ApplyCollapsedWidth();
    }

    private void ApplyCollapsedWidth()
    {
        if (_pill is null || _headerRow is null || UsesCardWidth)
            return;

        // Measure the row's natural width, without the label stretch a narrowed pill uses.
        if (_isCollapsedWidthClamped)
            SetCollapsedWidthClamped(false);
        FitLabel(double.PositiveInfinity);

        _headerRow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Outside the tree it measures too narrow, and is measured again once it is back.
        _isMeasuredAway = !this.IsAttachedToVisualTree();
        var width = Math.Max(56, _headerRow.DesiredSize.Width + HorizontalChrome);

        if (Parent is Control parent && parent.Bounds.Width > 1 && width > parent.Bounds.Width)
        {
            // Keep the collapsed pill inside the available transcript width; the label then trims.
            width = parent.Bounds.Width;
            SetCollapsedWidthClamped(true);
            FitLabel(width);
        }

        _pill.Width = width;
    }

    private double HorizontalChrome => _pill is null ? 0
        : _pill.Padding.Left + _pill.Padding.Right
          + _pill.BorderThickness.Left + _pill.BorderThickness.Right
          + (_header?.Padding.Left ?? 0) + (_header?.Padding.Right ?? 0);

    /// <summary>
    /// The detail beside a label gives way first (see <see cref="UpdatePseudoClasses"/>). A label that doesn't fit a pill
    /// this wide even without it trims as well, rather than push the chevron out. Any other label's column trims it.
    /// </summary>
    private void FitLabel(double pillWidth)
    {
        if (_labelText is null || _headerRow is not Grid { ColumnDefinitions.Count: > 4 } row)
            return;

        var room = double.PositiveInfinity;
        if (row.ColumnDefinitions[4].Width.IsStar)
        {
            room = pillWidth - HorizontalChrome;
            foreach (var column in row.ColumnDefinitions)
                room -= column.Width.IsAbsolute ? column.Width.Value : 0;
            foreach (var child in row.Children)
                room -= child is TextBlock ? 0 : child.DesiredSize.Width;
            room = room < _labelText.DesiredSize.Width ? Math.Max(0, room) : double.PositiveInfinity;
        }

        var label = row.ColumnDefinitions[2];
        if (Math.Abs(label.MaxWidth - room) > 0.5)
            label.MaxWidth = room;
    }

    private void SetCollapsedWidthClamped(bool clamped)
    {
        _isCollapsedWidthClamped = clamped;
        UpdatePseudoClasses();
    }

    private void ApplyExpandedWidth()
    {
        if (_pill is null)
            return;

        var width = GetAvailableWidth();
        width = Math.Min(width, GetExpandedMaxWidth());
        FitLabel(width);

        if (width > 1 && (double.IsNaN(_pill.Width) || Math.Abs(_pill.Width - width) > 0.5))
            _pill.Width = width;
    }

    private double GetAvailableWidth()
    {
        for (var ancestor = Parent as Control; ancestor is not null; ancestor = ancestor.Parent as Control)
        {
            var ancestorWidth = ancestor.Bounds.Width;
            if (ancestorWidth > 1)
                return ancestorWidth;
        }

        if (Bounds.Width > 1)
            return Bounds.Width;

        return 420;
    }

    private double GetExpandedMaxWidth()
    {
        var maxWidth = MaxWidth;
        if (!double.IsNaN(maxWidth) && !double.IsInfinity(maxWidth) && maxWidth > 0)
            return maxWidth;

        return 480;
    }

    private void ScheduleExpandedReveal()
    {
        var cancellationTokenSource = new CancellationTokenSource();
        _expandedRevealCts = cancellationTokenSource;
        _ = RunExpandedRevealAsync(cancellationTokenSource);
    }

    private async Task RunExpandedRevealAsync(CancellationTokenSource cancellationTokenSource)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);

            if (cancellationTokenSource.IsCancellationRequested || !IsExpanded)
                return;

            RequestExpandedReveal();

            await Task.Delay(ExpandedRevealDelay, cancellationTokenSource.Token);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            if (cancellationTokenSource.IsCancellationRequested || !IsExpanded)
                return;

            RequestExpandedReveal();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_expandedRevealCts, cancellationTokenSource))
                _expandedRevealCts = null;

            cancellationTokenSource.Dispose();
        }
    }

    /// <summary>
    /// After the expand animation completes (~300ms), remove its temporary height cap.
    /// The content ScrollViewer continues to enforce MaxContentHeight.
    /// </summary>
    private async void ScheduleMaxHeightUncap()
    {
        await Task.Delay(360); // slightly longer than the 300ms MaxHeight transition

        if (!IsExpanded || _contentHost is null)
            return;

        _contentHost.MaxHeight = double.PositiveInfinity;
    }

    private void ScheduleExpandedWidthRefresh()
    {
        Dispatcher.UIThread.Post(ApplyExpandedWidth, DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(ApplyExpandedWidth, DispatcherPriority.Render);
        Dispatcher.UIThread.Post(ApplyExpandedWidth, DispatcherPriority.Background);
    }

    private void RequestExpandedReveal()
    {
        Control target = _pill is not null
            ? _pill
            : _contentHost is not null
                ? _contentHost
                : this;
        target.BringIntoView();
    }

    private void CancelExpandedReveal()
    {
        var expandedRevealCts = _expandedRevealCts;
        _expandedRevealCts = null;
        if (expandedRevealCts is null)
            return;

        expandedRevealCts.Cancel();
        expandedRevealCts.Dispose();
    }

    private void SuppressInitialWidthTransition()
    {
        if (_pill is null || _pill.Transitions is not Transitions transitions || transitions.Count == 0)
            return;

        var filtered = new Transitions();
        var removedWidthTransition = false;

        foreach (var transition in transitions)
        {
            if (transition is DoubleTransition dt && dt.Property == WidthProperty)
            {
                removedWidthTransition = true;
                continue;
            }

            filtered.Add(transition);
        }

        if (!removedWidthTransition)
            return;

        _savedPillTransitions = transitions;
        _pill.Transitions = filtered;
        _initialWidthTransitionSuppressed = true;
    }

    private void RestoreWidthTransitionIfNeeded()
    {
        if (!_initialWidthTransitionSuppressed || _pill is null)
            return;

        _pill.Transitions = _savedPillTransitions;
        _savedPillTransitions = null;
        _initialWidthTransitionSuppressed = false;
    }
}
