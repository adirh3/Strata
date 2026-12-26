using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace StrataTheme.Controls;

/// <summary>
/// Displays a command an AI ran as a row in its work — a terminal icon, the step's name and the command
/// itself — that opens onto a console with the command and its output.
/// </summary>
/// <remarks>
/// <para><b>Template parts:</b> PART_Root, PART_Header, PART_Icon, PART_StatusText, PART_TerminalBody,
/// PART_OutputScroll, PART_OutputText.</para>
/// <para><b>Pseudo-classes:</b> :expanded, :inprogress, :completed, :failed, :stopped, :running-bg, :has-output,
/// :has-command, :unbounded.</para>
/// </remarks>
public class StrataTerminalPreview : TemplatedControl
{
    internal const int MaxRenderedOutputLength = 8_192;
    internal const int LiveLineCount = 12;
    internal static string TruncatedOutputPrefix => InteractiveLabels.Current["earlierOutputOmitted"];

    private Border? _header;
    private TapReleaseHandler? _headerTap;
    private TouchOpening? _touchOpening;
    private Border? _root;
    private TextBlock? _outputText;
    private ScrollViewer? _outputScroll;
    private bool _wasRunning = true;
    private bool _isAttached;
    private readonly RunningElapsedClock _elapsedClock;

    public static readonly StyledProperty<string> CommandProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, string>(nameof(Command), "");

    public static readonly StyledProperty<string> OutputProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, string>(nameof(Output), "");

    public static readonly StyledProperty<StrataAiToolCallStatus> StatusProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, StrataAiToolCallStatus>(nameof(Status), StrataAiToolCallStatus.InProgress);

    /// <summary>
    /// True when the underlying tool call has finished (the launch returned) but the OS process it
    /// started is still running in the background — e.g. an <c>async</c> shell the agent left running
    /// after ending its turn. The row keeps its live "running" affordance (accent icon + elapsed
    /// clock, labelled "Running in background") instead of falsely collapsing to "Completed", so a
    /// long-lived background process never looks stuck or finished before it actually is.
    /// </summary>
    public static readonly StyledProperty<bool> IsRunningInBackgroundProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, bool>(nameof(IsRunningInBackground), false);

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, bool>(
            nameof(IsExpanded), true, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> DurationMsProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, double>(nameof(DurationMs), 0);

    /// <summary>
    /// How tall the output grows before it scrolls by itself. Unbounded, it scrolls with the page: a running command
    /// then shows only its latest lines, and all of its output once it ends.
    /// </summary>
    public static readonly StyledProperty<double> MaxOutputHeightProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, double>(nameof(MaxOutputHeight), 260);

    /// <summary>
    /// The instant the background process actually started (its authoritative start time). When set,
    /// the live "running in background" elapsed readout is computed from this fixed point rather than
    /// from when the control loaded, so the clock stays correct across control recreation (chat
    /// switch, list virtualization) and manual collapse instead of resetting to zero.
    /// </summary>
    public static readonly StyledProperty<DateTimeOffset?> RunningSinceProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, DateTimeOffset?>(nameof(RunningSince));

    public static readonly StyledProperty<string> ToolNameProperty =
        AvaloniaProperty.Register<StrataTerminalPreview, string>(nameof(ToolName), "Terminal");

    public static readonly DirectProperty<StrataTerminalPreview, string> StatusTextProperty =
        AvaloniaProperty.RegisterDirect<StrataTerminalPreview, string>(nameof(StatusText), c => c.StatusText);

    /// <summary>Live "how long it has been running" readout, shown while the command is in
    /// progress (e.g. "8s", "1m 04s"). Empty until it has been running for at least a second, and
    /// cleared the moment it finishes.</summary>
    public static readonly DirectProperty<StrataTerminalPreview, string> ElapsedTextProperty =
        AvaloniaProperty.RegisterDirect<StrataTerminalPreview, string>(nameof(ElapsedText), c => c.ElapsedText);

    /// <summary>Frozen "how long it took" readout, once the command has finished (e.g. "2.68s",
    /// "559 ms"). Empty while it is still running, or when no duration was measured — so it never
    /// shows a fabricated time.</summary>
    public static readonly DirectProperty<StrataTerminalPreview, string> DurationTextProperty =
        AvaloniaProperty.RegisterDirect<StrataTerminalPreview, string>(nameof(DurationText), c => c.DurationText);

    /// <summary>What the row says about the command at a glance: how long it has been running, how long it
    /// took, or the word for a command that failed, stopped or still runs in the background.</summary>
    public static readonly DirectProperty<StrataTerminalPreview, string> GlanceTextProperty =
        AvaloniaProperty.RegisterDirect<StrataTerminalPreview, string>(nameof(GlanceText), c => c.GlanceText);

    static StrataTerminalPreview()
    {
        StatusProperty.Changed.AddClassHandler<StrataTerminalPreview>((c, _) => c.UpdateState());
        IsRunningInBackgroundProperty.Changed.AddClassHandler<StrataTerminalPreview>((c, _) => c.UpdateState());
        IsExpandedProperty.Changed.AddClassHandler<StrataTerminalPreview>((c, _) =>
        {
            TouchOpening.End(ref c._touchOpening);
            c.UpdateState();
        });
        MaxOutputHeightProperty.Changed.AddClassHandler<StrataTerminalPreview>((c, _) => c.UpdateState());
        OutputProperty.Changed.AddClassHandler<StrataTerminalPreview>((c, _) => c.UpdateState());
        DurationMsProperty.Changed.AddClassHandler<StrataTerminalPreview>((c, _) => c.UpdateState());
        CommandProperty.Changed.AddClassHandler<StrataTerminalPreview>((c, _) =>
            c.PseudoClasses.Set(":has-command", !string.IsNullOrWhiteSpace(c.Command)));
        RunningSinceProperty.Changed.AddClassHandler<StrataTerminalPreview>((c, _) => c.OnElapsedTick());
    }

    public StrataTerminalPreview()
    {
        _elapsedClock = new RunningElapsedClock(OnElapsedTick);
    }

    public string Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public string Output
    {
        get => GetValue(OutputProperty);
        set => SetValue(OutputProperty, value);
    }

    public StrataAiToolCallStatus Status
    {
        get => GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    public double MaxOutputHeight
    {
        get => GetValue(MaxOutputHeightProperty);
        set => SetValue(MaxOutputHeightProperty, value);
    }

    public bool IsRunningInBackground
    {
        get => GetValue(IsRunningInBackgroundProperty);
        set => SetValue(IsRunningInBackgroundProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public double DurationMs
    {
        get => GetValue(DurationMsProperty);
        set => SetValue(DurationMsProperty, value);
    }

    public DateTimeOffset? RunningSince
    {
        get => GetValue(RunningSinceProperty);
        set => SetValue(RunningSinceProperty, value);
    }

    public string ToolName
    {
        get => GetValue(ToolNameProperty);
        set => SetValue(ToolNameProperty, value);
    }

    public string StatusText => IsRunningInBackground && Status != StrataAiToolCallStatus.InProgress
        ? InteractiveLabels.Current["statusBackground"]
        : Status switch
        {
            StrataAiToolCallStatus.InProgress => InteractiveLabels.Current["statusRunning"],
            StrataAiToolCallStatus.Completed => InteractiveLabels.Current["statusCompleted"],
            StrataAiToolCallStatus.Failed => InteractiveLabels.Current["statusFailed"],
            StrataAiToolCallStatus.Stopped => InteractiveLabels.Current["stopped"],
            _ => ""
        };

    private string _elapsedText = "";

    public string ElapsedText
    {
        get => _elapsedText;
        private set
        {
            if (SetAndRaise(ElapsedTextProperty, ref _elapsedText, value))
                RaisePropertyChanged(GlanceTextProperty, default!, GlanceText);
        }
    }

    public string DurationText
        => IsRunningInBackground || Status == StrataAiToolCallStatus.InProgress || DurationMs <= 0
            ? ""
            : DurationMs >= 1000
                ? InteractiveLabels.Current.Format("durationPreciseSeconds", DurationMs / 1000d)
                : InteractiveLabels.Current.Format("durationMilliseconds", DurationMs);

    public string GlanceText
    {
        get
        {
            if (IsRunningInBackground && Status != StrataAiToolCallStatus.InProgress)
                return string.IsNullOrEmpty(ElapsedText) ? StatusText : $"{StatusText} \u00b7 {ElapsedText}";

            return Status switch
            {
                StrataAiToolCallStatus.InProgress => ElapsedText,
                StrataAiToolCallStatus.Completed => RunningElapsedClock.FormatDuration(DurationMs),
                _ => StatusText,
            };
        }
    }

    private void OnElapsedTick()
    {
        // Only a live command shows a running readout; a finished one reports its frozen DurationText.
        if (Status != StrataAiToolCallStatus.InProgress && !IsRunningInBackground)
        {
            ElapsedText = "";
            return;
        }

        // Prefer the authoritative start time when supplied: it's a fixed instant, so the readout is
        // immune to control recreation / restarts (chat switch, collapse) that would otherwise reset
        // a freshly-started local clock back to zero. Fall back to the local clock when unset.
        var elapsed = RunningSince is { } since
            ? DateTimeOffset.UtcNow - since
            : _elapsedClock.Elapsed;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        ElapsedText = elapsed.TotalSeconds >= 1 ? RunningElapsedClock.Format(elapsed) : "";
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_header is not null)
            _header.PointerPressed -= OnHeaderPointerPressed;
        _headerTap?.Dispose();

        base.OnApplyTemplate(e);

        _header = e.NameScope.Find<Border>("PART_Header");
        _root = e.NameScope.Find<Border>("PART_Root");
        _outputText = e.NameScope.Find<TextBlock>("PART_OutputText");
        _outputScroll = e.NameScope.Find<ScrollViewer>("PART_OutputScroll");

        if (_header is not null)
            _header.PointerPressed += OnHeaderPointerPressed;
        _headerTap = _header is null ? null : new TapReleaseHandler(_header, ToggleByFinger, fingersOnly: true);

        PseudoClasses.Set(":has-command", !string.IsNullOrWhiteSpace(Command));
        UpdateState();

        Dispatcher.UIThread.Post(() =>
        {
            if (Status == StrataAiToolCallStatus.InProgress || IsRunningInBackground)
                StartRunningActivity();
        }, DispatcherPriority.Loaded);
    }

    private void ToggleByFinger()
    {
        IsExpanded = !IsExpanded;
        TouchOpening.Begin(ref _touchOpening, this, IsExpanded);
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs pe)
    {
        if (pe.Pointer.Type == PointerType.Mouse && pe.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            IsExpanded = !IsExpanded;
            pe.Handled = true;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        // Resume the live affordance when a recycled/virtualized container comes back while still
        // running (OnApplyTemplate's deferred start does not re-fire on an already-templated container).
        if (Status == StrataAiToolCallStatus.InProgress || IsRunningInBackground)
            StartRunningActivity();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        StopRunningActivity();
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateState()
    {
        // "Running" is true while the tool call is in progress OR while the OS process it launched
        // is still alive in the background. This keeps the live affordance (accent + elapsed clock)
        // going and defers the collapse-to-completed until the process has actually finished.
        var running = Status == StrataAiToolCallStatus.InProgress || IsRunningInBackground;

        if (_wasRunning && !running)
            IsExpanded = false;
        _wasRunning = running;

        RaisePropertyChanged(StatusTextProperty, default!, StatusText);
        RaisePropertyChanged(DurationTextProperty, default!, DurationText);
        RaisePropertyChanged(GlanceTextProperty, default!, GlanceText);

        PseudoClasses.Set(":inprogress", running);
        PseudoClasses.Set(":completed", !running && Status == StrataAiToolCallStatus.Completed);
        PseudoClasses.Set(":failed", !running && Status == StrataAiToolCallStatus.Failed);
        PseudoClasses.Set(":stopped", !running && Status == StrataAiToolCallStatus.Stopped);
        PseudoClasses.Set(":running-bg", IsRunningInBackground && Status != StrataAiToolCallStatus.InProgress);
        PseudoClasses.Set(":expanded", IsExpanded);
        PseudoClasses.Set(":has-output", !string.IsNullOrEmpty(Output));
        PseudoClasses.Set(":unbounded", double.IsPositiveInfinity(MaxOutputHeight));

        if (_outputText is not null)
            _outputText.Text = running && double.IsInfinity(MaxOutputHeight) ? LatestLines(Output) : BuildOutputPreview(Output);

        if (running)
            StartRunningActivity();
        else
            StopRunningActivity();

        // Auto-scroll output to bottom when new content arrives
        if (_outputScroll is not null && !string.IsNullOrEmpty(Output))
        {
            Dispatcher.UIThread.Post(() =>
            {
                _outputScroll.ScrollToEnd();
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>The last lines of what a command printed so far.</summary>
    internal static string LatestLines(string? output)
    {
        var text = output.AsSpan().TrimEnd("\r\n");
        var start = text.Length;
        for (var line = 0; line < LiveLineCount; line++)
        {
            start = text[..start].LastIndexOf('\n');
            if (start < 0)
                return BuildOutputPreview(output);
        }

        return BuildOutputPreview(string.Concat(TruncatedOutputPrefix, text[(start + 1)..]));
    }

    internal static string BuildOutputPreview(string? output)
    {
        if (string.IsNullOrEmpty(output) || output.Length <= MaxRenderedOutputLength)
            return output ?? "";

        var tailLength = MaxRenderedOutputLength - TruncatedOutputPrefix.Length;
        var start = output.Length - tailLength;

        if (char.IsLowSurrogate(output[start]) && char.IsHighSurrogate(output[start - 1]))
            start++;

        return TruncatedOutputPrefix + output[start..];
    }

    private void StartRunningActivity()
    {
        // Never arm the elapsed-clock timer on a control that is not in the visual tree. A running
        // DispatcherTimer is a GC root (its tick closure captures this control), so a detached control
        // whose pulse got started here — e.g. the OnApplyTemplate Loaded-priority post firing after the
        // container was already recycled during a fast chat switch — would be retained forever and keep
        // ticking every second. OnAttachedToVisualTree restarts it when the control comes back.
        if (!_isAttached)
            return;

        _elapsedClock.Start();
        OnElapsedTick();
    }

    private void StopRunningActivity()
    {
        _elapsedClock.Stop();
        ElapsedText = "";
    }
}
