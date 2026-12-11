using System.Reflection;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public class StrataChatComposerVoiceTests
{
    private readonly AvaloniaFixture _fixture;

    public StrataChatComposerVoiceTests(AvaloniaFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Escape_WhileRecording_DiscardsDictation()
    {
        await _fixture.Dispatch(() =>
        {
            var discard = new CountingCommand();
            var composer = new StrataChatComposer
            {
                IsRecording = true,
                CanVoice = true,
                VoiceCancelCommand = discard
            };
            var args = KeyDown(Key.Escape);

            InvokeKeyDown(composer, args);

            Assert.True(args.Handled);
            Assert.Equal(1, discard.ExecuteCount);
        });
    }

    [Fact]
    public async Task Escape_WithoutRecording_LeavesDictationAlone()
    {
        await _fixture.Dispatch(() =>
        {
            var discard = new CountingCommand();
            var composer = new StrataChatComposer { VoiceCancelCommand = discard };
            var args = KeyDown(Key.Escape);

            InvokeKeyDown(composer, args);

            Assert.False(args.Handled);
            Assert.Equal(0, discard.ExecuteCount);
        });
    }

    [Fact]
    public async Task Enter_WhileRecordingWithNothingTypedYet_SendsSoTheHostCanFinishFirst()
    {
        await _fixture.Dispatch(() =>
        {
            var send = new CountingCommand();
            var composer = new StrataChatComposer
            {
                PromptText = "",
                IsRecording = true,
                CanVoice = true,
                SendCommand = send
            };
            var args = KeyDown(Key.Enter);

            InvokeKeyDown(composer, args);

            Assert.True(args.Handled);
            Assert.Equal(1, send.ExecuteCount);
        });
    }

    [Fact]
    public async Task VoiceStatusAndPreview_AreShownAsPseudoClasses()
    {
        await _fixture.Dispatch(() =>
        {
            var composer = new StrataChatComposer { IsRecording = true };
            Assert.DoesNotContain(":voice-status", composer.Classes);
            Assert.DoesNotContain(":voice-preview", composer.Classes);

            composer.VoiceStatus = "Starting…";
            composer.VoicePreview = "שלום";
            Assert.Contains(":voice-status", composer.Classes);
            Assert.Contains(":voice-preview", composer.Classes);
            Assert.Contains(":recording", composer.Classes);

            composer.VoiceStatus = "";
            composer.VoicePreview = "  ";
            Assert.DoesNotContain(":voice-status", composer.Classes);
            Assert.DoesNotContain(":voice-preview", composer.Classes);
        });
    }

    [Fact]
    public async Task Waveform_AddsTheLoudestLevelOfEachMomentAndStartsAfreshWhenListeningAgain()
    {
        await _fixture.Dispatch(() =>
        {
            var waveform = new StrataVoiceWaveform { IsActive = true };
            waveform.Level = 0.2;
            waveform.Level = 0.9;
            waveform.Level = 0.4;
            waveform.Sample();
            waveform.Sample();
            Assert.Equal(2, waveform.HeardCount);

            waveform.Level = 7;
            Assert.Equal(1, waveform.Level);
            waveform.Level = double.NaN;
            Assert.Equal(0, waveform.Level);

            waveform.IsActive = false;
            Assert.Equal(2, waveform.HeardCount);
            waveform.IsActive = true;
            Assert.Equal(0, waveform.HeardCount);
        });
    }

    [Fact]
    public async Task TailPanel_KeepsTheNewestLinesInView()
    {
        await _fixture.Dispatch(() =>
        {
            var text = new TextBlock { Text = "one two three four five six seven", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Width = 40 };
            var panel = new ComposerTailPanel { Child = text, MaxHeight = 20 };
            panel.Measure(new Size(40, double.PositiveInfinity));
            panel.Arrange(new Rect(panel.DesiredSize));

            Assert.True(text.DesiredSize.Height > 20);
            Assert.Equal(20, panel.Bounds.Height);
            Assert.Equal(20 - text.DesiredSize.Height, text.Bounds.Y, precision: 3);
            Assert.Contains(":clipped", panel.Classes);
        });
    }

    [Fact]
    public async Task HeldMicrophone_RecordsUntilLetGo()
    {
        await _fixture.Dispatch(() =>
        {
            var touch = TouchComposer.Create();
            try
            {
                var pointer = NewTouch();
                Press(touch, pointer, touch.MicrophoneCenter, 1_000);
                Assert.Equal(1, touch.Voice.ExecuteCount);
                Assert.True(touch.Composer.IsRecording);
                Assert.Contains(":voice-holding", touch.Composer.Classes);
                Assert.True(touch.Part<Control>("PART_VoiceHoldHint").IsEffectivelyVisible);
                Assert.False(touch.Part<Control>("PART_VoiceWaveform").IsEffectivelyVisible);
                Assert.False(touch.Part<Control>("PART_VoiceCancelButton").IsEffectivelyVisible);
                Assert.True(touch.Part<Control>("PART_VoiceMicIcon").IsVisible);

                // The disc swells around its centre and stays whole inside the microphone, which clips.
                for (var frame = 0; frame < 20; frame++)
                {
                    System.Threading.Thread.Sleep(20);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                }
                var disc = touch.Microphone.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_Surface");
                var near = disc.TranslatePoint(default, touch.Microphone)!.Value;
                var far = disc.TranslatePoint(new Point(disc.Bounds.Width, disc.Bounds.Height), touch.Microphone)!.Value;
                Assert.True(far.X - near.X > disc.Bounds.Width + 4);
                Assert.Equal(touch.Microphone.Bounds.Width / 2, (near.X + far.X) / 2, precision: 1);
                Assert.Equal(touch.Microphone.Bounds.Height / 2, (near.Y + far.Y) / 2, precision: 1);
                Assert.True(near.X >= 0 && near.Y >= 0
                    && far.X <= touch.Microphone.Bounds.Width && far.Y <= touch.Microphone.Bounds.Height);

                Release(touch, pointer, touch.MicrophoneCenter, 1_600);

                Assert.Equal(2, touch.Voice.ExecuteCount);
                Assert.False(touch.Composer.IsRecording);
                Assert.DoesNotContain(":voice-holding", touch.Composer.Classes);
                Assert.Null(pointer.Captured);
            }
            finally { touch.Window.Close(); }
        });
    }

    [Fact]
    public async Task TappedMicrophone_KeepsRecordingUntilTappedAgain()
    {
        await _fixture.Dispatch(() =>
        {
            var touch = TouchComposer.Create();
            try
            {
                var restingAt = touch.MicrophoneCenter;
                var send = touch.Part<Button>("PART_SendButton");
                // The microphone pairs with send: their 48dp targets meet, with neither a gap nor an overlap.
                Assert.Equal(48, touch.Microphone.Bounds.Width);
                Assert.Equal(
                    send.TranslatePoint(default, touch.Window)!.Value.X,
                    touch.Microphone.TranslatePoint(new Point(touch.Microphone.Bounds.Width, 0), touch.Window)!.Value.X,
                    precision: 1);
                var pointer = NewTouch();
                Press(touch, pointer, touch.MicrophoneCenter, 1_000);
                Release(touch, pointer, touch.MicrophoneCenter, 1_120);

                Assert.Equal(1, touch.Voice.ExecuteCount);
                Assert.True(touch.Composer.IsRecording);
                Assert.DoesNotContain(":voice-holding", touch.Composer.Classes);
                Assert.True(touch.Part<Control>("PART_VoiceCancelButton").IsEffectivelyVisible);
                // Nothing moves under the thumb: the microphone stays put and send stays as the check that finishes.
                Assert.Equal(restingAt.X, touch.MicrophoneCenter.X, precision: 1);
                Assert.True(touch.Part<Control>("PART_VoiceMicIcon").IsVisible);
                Assert.True(send.IsEffectivelyVisible);
                Assert.True(touch.Part<Control>("PART_OrbEditIcon").IsEffectivelyVisible);
                Assert.Equal("Stop dictating", Avalonia.Automation.AutomationProperties.GetName(send));

                // A press on the recording microphone finishes only where it is let go.
                pointer = NewTouch();
                Press(touch, pointer, touch.MicrophoneCenter, 3_000);
                Assert.Equal(1, touch.Voice.ExecuteCount);
                Release(touch, pointer, touch.MicrophoneCenter - new Vector(200, 0), 3_100);
                Assert.Equal(1, touch.Voice.ExecuteCount);
                Assert.True(touch.Composer.IsRecording);

                pointer = NewTouch();
                Press(touch, pointer, touch.MicrophoneCenter, 4_000);
                Release(touch, pointer, touch.MicrophoneCenter, 4_080);
                Assert.Equal(2, touch.Voice.ExecuteCount);
                Assert.False(touch.Composer.IsRecording);

                // Keyboard and accessibility still start it with a click, and the check finishes it.
                touch.Microphone.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(3, touch.Voice.ExecuteCount);
                Assert.True(touch.Composer.IsRecording);
                send.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(4, touch.Voice.ExecuteCount);
                Assert.False(touch.Composer.IsRecording);
                Assert.Equal(0, touch.Send.ExecuteCount);
            }
            finally { touch.Window.Close(); }
        });
    }

    [Fact]
    public async Task SlidingAHeldMicrophoneAway_Discards_AndTheDrawerNeverTakesTheSlide()
    {
        await _fixture.Dispatch(() =>
        {
            // A right-to-left drawer opens with a leftward swipe from anywhere: the very direction that discards.
            var touch = TouchComposer.Create();
            try
            {
                var pointer = NewTouch();
                Press(touch, pointer, touch.MicrophoneCenter, 1_000);
                Move(touch, pointer, touch.MicrophoneCenter - new Vector(40, 0), 1_050);

                Assert.Equal(0, touch.Discard.ExecuteCount);
                Assert.True(touch.Composer.IsRecording);
                var hint = touch.Part<Control>("PART_VoiceHoldHint");
                Assert.True(hint.Opacity is > 0 and < 1);
                Assert.IsType<TranslateTransform>(touch.Microphone.RenderTransform);

                Move(touch, pointer, touch.MicrophoneCenter - new Vector(StrataChatComposer.VoiceCancelDistance + 5, 0), 1_100);

                Assert.Equal(1, touch.Discard.ExecuteCount);
                Assert.False(touch.Composer.IsRecording);
                Assert.DoesNotContain(":voice-holding", touch.Composer.Classes);
                Assert.IsNotType<TranslateTransform>(touch.Microphone.RenderTransform);

                Release(touch, pointer, touch.MicrophoneCenter - new Vector(StrataChatComposer.VoiceCancelDistance + 5, 0), 1_200);
                Assert.Equal(1, touch.Voice.ExecuteCount);
                Assert.Equal(0, touch.DrawerDrags);
            }
            finally { touch.Window.Close(); }
        });
    }

    [Fact]
    public async Task RecordingStoppedByTheHost_EndsTheHold()
    {
        await _fixture.Dispatch(() =>
        {
            var touch = TouchComposer.Create();
            try
            {
                var pointer = NewTouch();
                Press(touch, pointer, touch.MicrophoneCenter, 1_000);
                // The host asked for something first (setting up its speech model, say).
                touch.Composer.IsRecording = false;

                Assert.DoesNotContain(":voice-holding", touch.Composer.Classes);
                Assert.Null(pointer.Captured);
                Release(touch, pointer, touch.MicrophoneCenter, 1_600);
                Assert.Equal(1, touch.Voice.ExecuteCount);
            }
            finally { touch.Window.Close(); }
        });
    }

    [Fact]
    public async Task VoiceBar_ShowsOnlyOnceThePromptHasMovedClearOfItsRow()
    {
        await _fixture.Dispatch(() =>
        {
            var touch = TouchComposer.Create();
            try
            {
                var layout = touch.Composer.GetVisualDescendants().OfType<ComposerLayoutPanel>().Single();
                var bar = touch.Part<Control>("PART_VoiceBar");
                Assert.Equal(0d, layout.GetBaseValue(ComposerLayoutPanel.ExpansionProperty).Value);

                touch.Composer.IsRecording = true;
                Dispatcher.UIThread.RunJobs();
                // Touch recording opens the compact composer to its two rows.
                Assert.Equal(1d, layout.GetBaseValue(ComposerLayoutPanel.ExpansionProperty).Value);

                layout.Transitions = null;
                layout.Expansion = 0;
                touch.Window.UpdateLayout();
                var discard = touch.Part<Button>("PART_VoiceCancelButton");
                Assert.Equal(0, bar.Opacity);
                Assert.False(bar.IsHitTestVisible);
                Assert.False(discard.IsEffectivelyEnabled);

                layout.Expansion = 1;
                touch.Window.UpdateLayout();
                Assert.Equal(1, bar.Opacity);
                Assert.True(bar.IsHitTestVisible);
                Assert.True(discard.IsEffectivelyEnabled);
            }
            finally { touch.Window.Close(); }
        });
    }

    private static IPointer NewTouch() => new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Touch, isPrimary: true);

    private static void Press(TouchComposer touch, IPointer pointer, Point at, ulong timestamp)
    {
        touch.Microphone.RaiseEvent(new PointerPressedEventArgs(touch.Microphone, pointer, touch.Window, at, timestamp,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None, 1));
        Dispatcher.UIThread.RunJobs();
        touch.Window.UpdateLayout();
    }

    private static void Move(TouchComposer touch, IPointer pointer, Point at, ulong timestamp)
    {
        touch.Microphone.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, touch.Microphone, pointer,
            touch.Window, at, timestamp,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
        Dispatcher.UIThread.RunJobs();
        touch.Window.UpdateLayout();
    }

    private static void Release(TouchComposer touch, IPointer pointer, Point at, ulong timestamp)
    {
        touch.Microphone.RaiseEvent(new PointerReleasedEventArgs(touch.Microphone, pointer, touch.Window, at, timestamp,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None, MouseButton.Left));
        Dispatcher.UIThread.RunJobs();
        touch.Window.UpdateLayout();
        pointer.Capture(null);
    }

    /// <summary>A touch composer that dictates on hold, inside a right-to-left drawer that opens from anywhere.</summary>
    private sealed class TouchComposer
    {
        public required Window Window { get; init; }
        public required StrataChatComposer Composer { get; init; }
        public required CountingCommand Voice { get; init; }
        public required CountingCommand Discard { get; init; }
        public required CountingCommand Send { get; init; }
        public int DrawerDrags { get; private set; }

        public Button Microphone => Part<Button>("PART_VoiceButton");

        public Point MicrophoneCenter =>
            Microphone.TranslatePoint(new Point(Microphone.Bounds.Width / 2, Microphone.Bounds.Height / 2), Window)!.Value;

        public T Part<T>(string name) where T : Control =>
            Composer.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

        public static TouchComposer Create()
        {
            var composer = new StrataChatComposer
            {
                CanVoice = true,
                CanAttach = false,
                HoldToDictate = true,
                IsCompact = true,
                Width = 360
            };
            composer.Classes.Add("mobile");
            var voice = new CountingCommand(() => composer.IsRecording = !composer.IsRecording);
            var discard = new CountingCommand(() => composer.IsRecording = false);
            var send = new CountingCommand();
            composer.VoiceCommand = voice;
            composer.VoiceCancelCommand = discard;
            composer.SendCommand = send;

            var drawer = new EdgeDragGestureRecognizer { CanOpenFromAnywhere = true, IsRightToLeft = true };
            var surface = new Border { Padding = new Thickness(0, 200, 0, 0), Child = composer };
            surface.GestureRecognizers.Add(drawer);
            var window = new Window { Width = 400, Height = 400 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Content = surface;
            window.Show();
            composer.ApplyTemplate();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var touch = new TouchComposer { Window = window, Composer = composer, Voice = voice, Discard = discard, Send = send };
            surface.AddHandler(EdgeDragGestureRecognizer.EdgeDragEvent, (_, _) => touch.DrawerDrags++);
            return touch;
        }
    }

    private static KeyEventArgs KeyDown(Key key) => new()
    {
        RoutedEvent = InputElement.KeyDownEvent,
        Key = key
    };

    private static void InvokeKeyDown(StrataChatComposer composer, KeyEventArgs args)
        => typeof(StrataChatComposer)
            .GetMethod("OnInputKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(composer, [composer, args]);

    private sealed class CountingCommand(Action? execute = null) : ICommand
    {
        public int ExecuteCount { get; private set; }

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            ExecuteCount++;
            execute?.Invoke();
        }
    }
}
