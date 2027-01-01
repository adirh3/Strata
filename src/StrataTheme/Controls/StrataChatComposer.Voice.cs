using System.Collections;
using System.Diagnostics;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

// Dictation: a microphone beside send starts it. While IsRecording, the voice bar takes the tools' place (a pulse, the
// time or a short status, a live waveform, the language it listens for and discard), the microphone finishes, and the
// words heard so far show in quiet text where they will land. With HoldToDictate the microphone answers touch as
// messaging apps record: a hold records until it is let go, a tap records until the next tap, and a held microphone
// slid away discards.
public partial class StrataChatComposer
{
    /// <summary>The microphone level while <see cref="IsRecording"/>, from 0 (silence) to 1 (loud), drawn by the voice bar's waveform.</summary>
    public static readonly StyledProperty<double> VoiceLevelProperty =
        AvaloniaProperty.Register<StrataChatComposer, double>(nameof(VoiceLevel));

    /// <summary>
    /// Words heard but not final yet while <see cref="IsRecording"/>, shown in quiet text where they will land: in the
    /// empty prompt, or under the text already there. The newest words stay in view.
    /// </summary>
    public static readonly StyledProperty<string?> VoicePreviewProperty =
        AvaloniaProperty.Register<StrataChatComposer, string?>(nameof(VoicePreview));

    /// <summary>A short note that takes the voice bar's timer place while set, such as "Starting…" or "Finishing…".</summary>
    public static readonly StyledProperty<string?> VoiceStatusProperty =
        AvaloniaProperty.Register<StrataChatComposer, string?>(nameof(VoiceStatus));

    /// <summary>Command run by the voice bar's discard button, and by Escape while <see cref="IsRecording"/>.</summary>
    public static readonly StyledProperty<ICommand?> VoiceCancelCommandProperty =
        AvaloniaProperty.Register<StrataChatComposer, ICommand?>(nameof(VoiceCancelCommand));

    /// <summary>The name of the voice bar's discard button.</summary>
    public static readonly StyledProperty<string> CancelDictationLabelProperty =
        AvaloniaProperty.Register<StrataChatComposer, string>(nameof(CancelDictationLabel), "Discard dictation");

    /// <summary>
    /// The languages dictation can listen for, offered by the voice bar's language button; each shows as its
    /// <see cref="object.ToString"/>. The button hides while this is null.
    /// </summary>
    public static readonly StyledProperty<IEnumerable?> VoiceLanguagesProperty =
        AvaloniaProperty.Register<StrataChatComposer, IEnumerable?>(nameof(VoiceLanguages));

    /// <summary>The language dictation listens for, one of <see cref="VoiceLanguages"/>, shown on the voice bar's language button.</summary>
    public static readonly StyledProperty<object?> SelectedVoiceLanguageProperty =
        AvaloniaProperty.Register<StrataChatComposer, object?>(nameof(SelectedVoiceLanguage), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>Further languages, listed under <see cref="MoreVoiceLanguagesLabel"/> after <see cref="VoiceLanguages"/>.</summary>
    public static readonly StyledProperty<IEnumerable?> MoreVoiceLanguagesProperty =
        AvaloniaProperty.Register<StrataChatComposer, IEnumerable?>(nameof(MoreVoiceLanguages));

    /// <summary>The name of the voice bar's language button.</summary>
    public static readonly StyledProperty<string> VoiceLanguageLabelProperty =
        AvaloniaProperty.Register<StrataChatComposer, string>(nameof(VoiceLanguageLabel), "Dictation language");

    /// <summary>The submenu holding <see cref="MoreVoiceLanguages"/>.</summary>
    public static readonly StyledProperty<string> MoreVoiceLanguagesLabelProperty =
        AvaloniaProperty.Register<StrataChatComposer, string>(nameof(MoreVoiceLanguagesLabel), "More languages");

    /// <summary>
    /// Touch dictation, as messaging apps record: pressing the microphone runs <see cref="VoiceCommand"/> at once, and
    /// letting it go after a hold runs it again to finish; a quick tap leaves it recording until the microphone, or send
    /// (a check while recording), is tapped. Sliding a held microphone toward the start edge runs
    /// <see cref="VoiceCancelCommand"/>. Keyboard and accessibility activation still start and finish with a press.
    /// </summary>
    public static readonly StyledProperty<bool> HoldToDictateProperty =
        AvaloniaProperty.Register<StrataChatComposer, bool>(nameof(HoldToDictate));

    /// <summary>The hint beside a held microphone, telling how to discard.</summary>
    public static readonly StyledProperty<string> VoiceHoldHintProperty =
        AvaloniaProperty.Register<StrataChatComposer, string>(nameof(VoiceHoldHint), "Slide to cancel");

    /// <summary>A press held at least this long finishes dictation when it is let go; a shorter one is a tap.</summary>
    internal static readonly TimeSpan VoiceHoldDuration = TimeSpan.FromMilliseconds(350);

    /// <summary>How far a held microphone is slid toward the start edge to discard the recording.</summary>
    internal const double VoiceCancelDistance = 110;

    private static readonly TimeSpan RecordingClockInterval = TimeSpan.FromMilliseconds(250);
    private Button? _voiceButton;
    private Button? _voiceLanguageButton;
    private TextBlock? _voiceLanguageText;
    private TextBlock? _voiceElapsed;
    private TextBlock? _voicePreviewInline;
    private TextBlock? _voicePreviewBelow;
    private Control? _voiceHoldHint;
    private DispatcherTimer? _recordingClock;
    private long _recordingStarted;
    private int _shownRecordingSeconds = -1;
    // The pointer pressing the microphone, while HoldToDictate follows it.
    private IPointer? _voicePointer;
    private Point _voicePressOrigin;
    private ulong _voicePressTimestamp;
    // The press started dictation (rather than being the tap that finishes it).
    private bool _voicePressStarts;

    public double VoiceLevel { get => GetValue(VoiceLevelProperty); set => SetValue(VoiceLevelProperty, value); }
    public string? VoicePreview { get => GetValue(VoicePreviewProperty); set => SetValue(VoicePreviewProperty, value); }
    public string? VoiceStatus { get => GetValue(VoiceStatusProperty); set => SetValue(VoiceStatusProperty, value); }
    public ICommand? VoiceCancelCommand { get => GetValue(VoiceCancelCommandProperty); set => SetValue(VoiceCancelCommandProperty, value); }
    public string CancelDictationLabel { get => GetValue(CancelDictationLabelProperty); set => SetValue(CancelDictationLabelProperty, value); }
    public IEnumerable? VoiceLanguages { get => GetValue(VoiceLanguagesProperty); set => SetValue(VoiceLanguagesProperty, value); }
    public object? SelectedVoiceLanguage { get => GetValue(SelectedVoiceLanguageProperty); set => SetValue(SelectedVoiceLanguageProperty, value); }
    public IEnumerable? MoreVoiceLanguages { get => GetValue(MoreVoiceLanguagesProperty); set => SetValue(MoreVoiceLanguagesProperty, value); }
    public string VoiceLanguageLabel { get => GetValue(VoiceLanguageLabelProperty); set => SetValue(VoiceLanguageLabelProperty, value); }
    public string MoreVoiceLanguagesLabel { get => GetValue(MoreVoiceLanguagesLabelProperty); set => SetValue(MoreVoiceLanguagesLabelProperty, value); }
    public bool HoldToDictate { get => GetValue(HoldToDictateProperty); set => SetValue(HoldToDictateProperty, value); }
    public string VoiceHoldHint { get => GetValue(VoiceHoldHintProperty); set => SetValue(VoiceHoldHintProperty, value); }

    private static void RegisterVoiceClassHandlers()
    {
        IsRecordingProperty.Changed.AddClassHandler<StrataChatComposer>(static (composer, _) => composer.OnRecordingChanged());
        VoiceStatusProperty.Changed.AddClassHandler<StrataChatComposer>(static (composer, _) => composer.SyncVoice());
        VoicePreviewProperty.Changed.AddClassHandler<StrataChatComposer>(static (composer, _) => composer.SyncVoice());
        VoiceLanguagesProperty.Changed.AddClassHandler<StrataChatComposer>(static (composer, _) => composer.SyncVoice());
        SelectedVoiceLanguageProperty.Changed.AddClassHandler<StrataChatComposer>(static (composer, _) => composer.SyncVoice());
        HoldToDictateProperty.Changed.AddClassHandler<StrataChatComposer>(static (composer, _) =>
        {
            composer.EndVoiceHold();
            composer.Sync();
        });
    }

    private void ApplyVoiceTemplate(TemplateAppliedEventArgs e)
    {
        EndVoiceHold();
        if (_voiceButton is not null)
        {
            _voiceButton.RemoveHandler(PointerPressedEvent, OnVoicePointerPressed);
            _voiceButton.RemoveHandler(PointerMovedEvent, OnVoicePointerMoved);
            _voiceButton.RemoveHandler(PointerReleasedEvent, OnVoicePointerReleased);
            _voiceButton.RemoveHandler(PointerCaptureLostEvent, OnVoicePointerCaptureLost);
        }
        _voiceButton = e.NameScope.Find<Button>("PART_VoiceButton");
        _voiceLanguageButton = e.NameScope.Find<Button>("PART_VoiceLanguageButton");
        _voiceLanguageText = e.NameScope.Find<TextBlock>("PART_VoiceLanguageText");
        _voiceElapsed = e.NameScope.Find<TextBlock>("PART_VoiceElapsed");
        _voicePreviewInline = e.NameScope.Find<TextBlock>("PART_VoicePreviewInline");
        _voicePreviewBelow = e.NameScope.Find<TextBlock>("PART_VoicePreview");
        _voiceHoldHint = e.NameScope.Find<Control>("PART_VoiceHoldHint");
        if (_voiceButton is not null)
        {
            // Tunnelling, so a press HoldToDictate takes is the microphone's own and never becomes the button's click.
            _voiceButton.AddHandler(PointerPressedEvent, OnVoicePointerPressed, RoutingStrategies.Tunnel);
            _voiceButton.AddHandler(PointerMovedEvent, OnVoicePointerMoved, RoutingStrategies.Tunnel);
            _voiceButton.AddHandler(PointerReleasedEvent, OnVoicePointerReleased, RoutingStrategies.Tunnel);
            _voiceButton.AddHandler(PointerCaptureLostEvent, OnVoicePointerCaptureLost);
        }
        Wire(e, "PART_VoiceButton", HandleVoiceButton);
        Wire(e, "PART_VoiceLanguageButton", OpenVoiceLanguages);
        Wire(e, "PART_VoiceCancelButton", CancelDictation);
        _shownRecordingSeconds = -1;
        SyncVoice();
        UpdateRecordingClock();
    }

    /// <summary>
    /// Lists <see cref="VoiceLanguages"/> under the language button, the current one checked, and
    /// <see cref="MoreVoiceLanguages"/> in a submenu; choosing one returns to the prompt.
    /// </summary>
    private void OpenVoiceLanguages()
    {
        if (_voiceLanguageButton is null || VoiceLanguages is null)
            return;

        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedRight };
        foreach (var language in VoiceLanguages)
            menu.Items.Add(CreateVoiceLanguageItem(language));

        var more = new MenuItem { Header = MoreVoiceLanguagesLabel, Icon = new Panel { Width = 14, Height = 14 } };
        foreach (var language in MoreVoiceLanguages ?? Array.Empty<object>())
            more.Items.Add(CreateVoiceLanguageItem(language));
        if (more.ItemCount > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(more);
        }
        menu.ShowAt(_voiceLanguageButton);
    }

    private MenuItem CreateVoiceLanguageItem(object? language)
    {
        var item = new MenuItem
        {
            Header = language?.ToString(),
            // Every row keeps the check's column, so the names line up.
            Icon = Equals(language, SelectedVoiceLanguage)
                ? new StrataLineIcon { Width = 14, Height = 14, StrokeThickness = 2.4, Data = StrataIcons.Check }
                : new Panel { Width = 14, Height = 14 },
        };
        item.Click += (_, _) =>
        {
            SelectedVoiceLanguage = language;
            FocusInput();
        };
        return item;
    }

    /// <summary>The microphone: starts dictation, and finishes it while listening.</summary>
    private void HandleVoiceButton()
    {
        RaiseEvent(new RoutedEventArgs(VoiceRequestedEvent));
        CommandHelper.Execute(VoiceCommand, VoiceCommandParameter);
    }

    /// <summary>
    /// A press on the microphone with <see cref="HoldToDictate"/>: one that starts dictation does so at once, so no
    /// word is lost to a long-press delay; one on a recording microphone finishes it when let go, as a tap would.
    /// </summary>
    private void OnVoicePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!HoldToDictate || _voiceButton is not { IsEffectivelyEnabled: true } button)
            return;

        // A second finger on a held microphone changes nothing.
        if (_voicePointer is not null || !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
        {
            e.Handled = _voicePointer is not null;
            return;
        }

        e.Handled = true;
        // The press is the microphone's alone: a drawer's swipe along the route never takes a slide to discard.
        e.PreventGestureRecognition();
        _voicePointer = e.Pointer;
        _voicePressOrigin = e.GetPosition(this);
        _voicePressTimestamp = e.Timestamp;
        _voicePressStarts = !IsRecording;
        e.Pointer.Capture(button);
        if (!_voicePressStarts)
            return;

        PseudoClasses.Set(":voice-holding", true);
        HandleVoiceButton();
    }

    private void OnVoicePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _voicePointer))
            return;

        e.Handled = true;
        e.PreventGestureRecognition();
        if (!_voicePressStarts || !IsRecording)
            return;

        var travel = TravelTowardStart(e.GetPosition(this));
        if (travel < VoiceCancelDistance)
        {
            ShowVoiceSlide(Math.Max(0, travel));
            return;
        }

        EndVoiceHold();
        CancelDictation();
    }

    private void OnVoicePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _voicePointer))
            return;

        e.Handled = true;
        e.PreventGestureRecognition();
        var startedDictation = _voicePressStarts;
        var held = e.Timestamp > _voicePressTimestamp
            && e.Timestamp - _voicePressTimestamp >= (ulong)VoiceHoldDuration.TotalMilliseconds;
        var overButton = _voiceButton is { } button && new Rect(button.Bounds.Size).Contains(e.GetPosition(button));
        EndVoiceHold();
        // A hold let go finishes; a quick tap leaves it recording until the next tap, which finishes where it lands.
        if (IsRecording && (startedDictation ? held : overButton))
            HandleVoiceButton();
    }

    /// <summary>The platform took the touch away (a system gesture, say): the recording carries on until tapped.</summary>
    private void OnVoicePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (ReferenceEquals(e.Pointer, _voicePointer))
            EndVoiceHold();
    }

    private double TravelTowardStart(Point position)
        => (_voicePressOrigin.X - position.X) * (FlowDirection == FlowDirection.RightToLeft ? -1 : 1);

    private void EndVoiceHold()
    {
        var pointer = _voicePointer;
        _voicePointer = null;
        PseudoClasses.Set(":voice-holding", false);
        SyncVoiceButton();
        ShowVoiceSlide(0);
        if (pointer?.Captured is { } captured && ReferenceEquals(captured, _voiceButton))
            pointer.Capture(null);
    }

    /// <summary>A held microphone slid toward discarding moves with the finger, and its hint fades as it goes.</summary>
    private void ShowVoiceSlide(double travel)
    {
        var direction = FlowDirection == FlowDirection.RightToLeft ? 1 : -1;
        Slide(_voiceButton, direction * travel);
        Slide(_voiceHoldHint, direction * travel / 2);
        if (_voiceHoldHint is null)
            return;
        if (travel > 0)
            _voiceHoldHint.Opacity = 1 - Math.Clamp(travel / VoiceCancelDistance, 0, 1);
        else
            _voiceHoldHint.ClearValue(OpacityProperty);

        // At rest the styles' own transforms apply again.
        static void Slide(Control? control, double offset)
        {
            if (control is null)
                return;
            if (offset != 0)
                control.RenderTransform = new TranslateTransform(offset, 0);
            else
                control.ClearValue(RenderTransformProperty);
        }
    }

    private void SyncVoiceButton()
    {
        if (_voiceButton is null)
            return;
        var label = IsRecording ? StopDictatingLabel : DictateLabel;
        AutomationProperties.SetName(_voiceButton, label);
        ToolTip.SetTip(_voiceButton, label);
        // The button's theme draws a held microphone's swell, and a theme sees the button, not the composer around it.
        _voiceButton.Classes.Set("held", IsRecording && PseudoClasses.Contains(":voice-holding"));
    }

    private void OnRecordingChanged()
    {
        if (IsRecording)
        {
            _recordingStarted = Stopwatch.GetTimestamp();
            _shownRecordingSeconds = -1;
        }
        else
        {
            // The host stopped listening under a held microphone (it asked for something first, say): the hold is over.
            EndVoiceHold();
        }

        UpdateRecordingClock();
    }

    private void SyncVoice()
    {
        PseudoClasses.Set(":voice-status", !string.IsNullOrEmpty(VoiceStatus));
        PseudoClasses.Set(":has-voice-languages", VoiceLanguages is not null);
        if (_voiceLanguageText is not null)
            _voiceLanguageText.Text = SelectedVoiceLanguage?.ToString();
        var preview = VoicePreview;
        PseudoClasses.Set(":voice-preview", !string.IsNullOrWhiteSpace(preview));

        // Heard words read in their own direction, like the prompt itself.
        var rightToLeft = StrataTextDirectionDetector.Detect(preview) == FlowDirection.RightToLeft;
        foreach (var block in new[] { _voicePreviewInline, _voicePreviewBelow })
        {
            if (block is null)
                continue;
            block.FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            block.TextAlignment = rightToLeft ? TextAlignment.Right : TextAlignment.Left;
        }
    }

    private void CancelDictation() => CommandHelper.Execute(VoiceCancelCommand, null);

    /// <summary>Runs the recording clock only while recording in a live template, so it never ticks in the background.</summary>
    private void UpdateRecordingClock()
    {
        if (IsRecording && _voiceElapsed is not null && this.IsAttachedToVisualTree())
        {
            ShowRecordingTime();
            if (_recordingClock is null)
            {
                _recordingClock = new DispatcherTimer(RecordingClockInterval, DispatcherPriority.Normal, (_, _) => ShowRecordingTime());
                _recordingClock.Start();
            }
            return;
        }

        StopRecordingClock();
    }

    private void StopRecordingClock()
    {
        _recordingClock?.Stop();
        _recordingClock = null;
    }

    private void ShowRecordingTime()
    {
        if (_voiceElapsed is null)
            return;

        var seconds = (int)Stopwatch.GetElapsedTime(_recordingStarted).TotalSeconds;
        if (seconds == _shownRecordingSeconds)
            return;

        _shownRecordingSeconds = seconds;
        _voiceElapsed.Text = $"{seconds / 60}:{seconds % 60:00}";
    }
}
