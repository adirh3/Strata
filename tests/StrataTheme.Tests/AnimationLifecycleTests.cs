using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Animation.Easings;
using Avalonia.Headless;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Animation;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class AnimationLifecycleTests
{
    private readonly AvaloniaFixture _fixture;

    public AnimationLifecycleTests(AvaloniaFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task InheritedPauseStopsLivePresenceAndMovingBarsWithoutClearingTheirActivity()
    {
        await _fixture.Dispatch(() =>
        {
            using var presence = new StrataPresence
            {
                State = PresenceState.Streaming, AnimateWhileWorking = true
            };
            var canvas = new StrataCanvas { IsGenerating = true, Template = BuildCanvasTemplate() };
            var stream = new StrataStream { IsStreaming = true, Template = BuildStreamTemplate() };
            var host = new StackPanel { Children = { presence, canvas, stream } };
            var window = new Window { Width = 480, Height = 360, Content = host };
            try
            {
                window.Show();
                canvas.ApplyTemplate();
                stream.ApplyTemplate();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                AssertRunning(true);
                LifecycleOpacityPulse.SetIsPaused(host, true);
                Dispatcher.UIThread.RunJobs();
                AssertRunning(false);
                Assert.True(presence.AnimateWhileWorking);
                Assert.True(canvas.IsGenerating);
                Assert.True(stream.IsStreaming);
                LifecycleOpacityPulse.SetIsPaused(host, false);
                Dispatcher.UIThread.RunJobs();
                AssertRunning(true);

                void AssertRunning(bool running)
                {
                    Assert.Equal(running, presence.HasContinuousAnimationForTest);
                    Assert.Equal(running, canvas.IsGeneratingAnimationRunningForTest);
                    Assert.Equal(running, stream.IsStreamAnimationRunningForTest);
                }
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task AnchoredPresenceCompanionFollowsLiveIntensityWithoutReplayingItsSplit()
    {
        await _fixture.Dispatch(async () =>
        {
            using var presence = new StrataPresence { Intensity = 0.26, State = PresenceState.Idle };
            var window = new Window { Width = 360, Height = 640, Content = presence };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var target = new Point(0.5, 0.95);
                Assert.True(presence.SplitToIsland(target, followFieldHeight: false));
                var companion = Assert.IsType<Border>(Assert.IsType<Border>(presence.Children[^1]).Child);
                await SettleAsync(1200);
                var initial = companion.Opacity;
                var anchor = presence.Children[^1].Bounds;
                Assert.True(initial > 0.10);

                presence.Intensity = 0.56;
                await SettleAsync(650);
                Assert.InRange(companion.Opacity / initial, 2.10, 2.20);
                Assert.Equal(anchor, presence.Children[^1].Bounds);

                presence.Intensity = 0.26;
                await SettleAsync(650);
                Assert.Equal(initial, companion.Opacity, 3);
                Assert.True(presence.SplitToIsland(target, followFieldHeight: false));
                Assert.Equal(initial, companion.Opacity, 3);

            }
            finally
            {
                window.Close();
            }

            static async Task SettleAsync(int milliseconds)
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < milliseconds)
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(16);
                }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
        });
    }

    [Fact]
    public async Task CompositedEntranceCancelsQueuedReplayAndReleasesHiddenOrDetachedHosts()
    {
        await _fixture.Dispatch(async () =>
        {
            var target = new Border { Width = 80, Height = 40 };
            var parent = new Border { Child = target };
            var window = new Window { Width = 200, Height = 160, Content = parent };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                SlideFadeEntrance.PlayComposited(target, duration: TimeSpan.FromMilliseconds(40));
                SlideFadeEntrance.StopComposited(target);
                SlideFadeEntrance.PlayComposited(target, duration: TimeSpan.FromMilliseconds(500));
                using (window.CaptureRenderedFrame())
                    Dispatcher.UIThread.RunJobs();
                await Task.Delay(80);
                Assert.True(SlideFadeEntrance.IsCompositedRunning(target));
                Assert.Equal(1, target.Opacity);
                Assert.Equal(0, target.RenderTransform!.Value.M32);

                parent.IsVisible = false;
                Assert.False(SlideFadeEntrance.IsCompositedRunning(target));
                parent.IsVisible = true;
                SlideFadeEntrance.PlayComposited(target);
                parent.Child = null;
                Assert.False(SlideFadeEntrance.IsCompositedRunning(target));
                using (window.CaptureRenderedFrame())
                    Dispatcher.UIThread.RunJobs();
                Assert.False(SlideFadeEntrance.IsCompositedRunning(target));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task CompositedEntranceCompletesAtRestAndDoesNotMoveMeasuredLayout()
    {
        await _fixture.Dispatch(async () =>
        {
            var target = new Border { Width = 80, Height = 40 };
            var window = new Window { Width = 200, Height = 160, Content = target };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var bounds = target.Bounds;
                SlideFadeEntrance.PlayComposited(target, offsetY: 16,
                    duration: TimeSpan.FromMilliseconds(80));
                using (window.CaptureRenderedFrame())
                    Dispatcher.UIThread.RunJobs();
                await Task.Delay(160);
                Dispatcher.UIThread.RunJobs();
                using (window.CaptureRenderedFrame())
                    Dispatcher.UIThread.RunJobs();
                Assert.False(SlideFadeEntrance.IsCompositedRunning(target));
                Assert.Equal(bounds, target.Bounds);
                Assert.Equal(1, target.Opacity);
                var visual = ElementComposition.GetElementVisual(target)!;
                Assert.Equal(default, visual.Translation);
                Assert.Equal(1f, GetRenderedVisualValue<float>(visual, "Opacity"));
                Assert.Equal(default, GetRenderedVisualValue<Vector3D>(visual, "Translation"));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public Task CompositedEntranceGrowsFromItsOriginAndRestsAtFullSize() =>
        _fixture.Dispatch(() =>
        {
            var target = new Border { Width = 80, Height = 40 };
            var window = new Window { Width = 200, Height = 160, Content = target };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                SlideFadeEntrance.PlayComposited(target, offsetY: 16, duration: TimeSpan.FromMinutes(1),
                    fromScale: 0.9, scaleOrigin: new Point(1, 1));
                RenderFrame();
                var visual = ElementComposition.GetElementVisual(target)!;
                Assert.Equal(new Vector3D(80, 40, 0), visual.CenterPoint);
                Assert.True(GetRenderedVisualValue<Vector3D>(visual, "Scale").X < 1);

                SlideFadeEntrance.StopComposited(target);
                RenderFrame();
                Assert.Equal(default, visual.CenterPoint);
                Assert.Equal(new Vector3D(1, 1, 1), GetRenderedVisualValue<Vector3D>(visual, "Scale"));
                Assert.Equal(default, GetRenderedVisualValue<Vector3D>(visual, "Translation"));
            }
            finally
            {
                window.Close();
            }

            void RenderFrame()
            {
                using var frame = window.CaptureRenderedFrame();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData("stop")]
    [InlineData("hide")]
    [InlineData("detach")]
    [InlineData("replay")]
    public Task CompositedEntranceInterruptionRestoresRenderedValues(string interruption) =>
        _fixture.Dispatch(() =>
        {
            var target = new Border { Width = 80, Height = 40 };
            var parent = new Border { Child = target };
            var window = new Window { Width = 200, Height = 160, Content = parent };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                SlideFadeEntrance.PlayComposited(target, offsetY: 16,
                    duration: TimeSpan.FromMinutes(1));
                RenderFrame();
                var visual = ElementComposition.GetElementVisual(target)!;
                Assert.Equal(1, target.Opacity);
                Assert.Equal(1f, visual.Opacity);
                Assert.True(GetRenderedVisualValue<float>(visual, "Opacity") < 1f);
                Assert.True(GetRenderedVisualValue<Vector3D>(visual, "Translation").Y > 0);

                switch (interruption)
                {
                    case "stop":
                        SlideFadeEntrance.StopComposited(target);
                        break;
                    case "hide":
                        parent.IsVisible = false;
                        parent.IsVisible = true;
                        break;
                    case "detach":
                        parent.Child = null;
                        parent.Child = target;
                        break;
                    case "replay":
                        SlideFadeEntrance.PlayComposited(target);
                        SlideFadeEntrance.StopComposited(target);
                        break;
                }

                RenderFrame();
                Assert.False(SlideFadeEntrance.IsCompositedRunning(target));
                Assert.Equal(1, target.Opacity);
                visual = ElementComposition.GetElementVisual(target)!;
                Assert.Equal(1f, visual.Opacity);
                Assert.Equal(default, visual.Translation);
                Assert.Equal(1f, GetRenderedVisualValue<float>(visual, "Opacity"));
                Assert.Equal(default, GetRenderedVisualValue<Vector3D>(visual, "Translation"));
            }
            finally
            {
                window.Close();
            }

            void RenderFrame()
            {
                using var frame = window.CaptureRenderedFrame();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task CompositedExitDrawsTheWayOutAndThenLetsItsOwnerHideTheHost(bool fades) =>
        _fixture.Dispatch(async () =>
        {
            var target = new Border { Width = 80, Height = 40 };
            var window = new Window { Width = 200, Height = 160, Content = target };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var bounds = target.Bounds;
                var left = 0;
                SlideFadeEntrance.LeaveComposited(target, offsetY: 16, duration: TimeSpan.FromMilliseconds(400),
                    left: () => { left++; target.IsVisible = false; }, fades: fades);
                RenderFrame();
                await Task.Delay(60);
                RenderFrame();
                var visual = ElementComposition.GetElementVisual(target)!;
                Assert.InRange(GetRenderedVisualValue<Vector3D>(visual, "Translation").Y, 0.1, 15.9);
                var opacity = GetRenderedVisualValue<float>(visual, "Opacity");
                Assert.True(fades ? opacity is > 0 and < 1 : opacity == 1, $"Opacity {opacity}");
                Assert.Equal(bounds, target.Bounds);
                Assert.Equal(0, left);

                for (var wait = Stopwatch.StartNew(); left == 0 && wait.Elapsed < TimeSpan.FromSeconds(5);)
                {
                    await Task.Delay(20);
                    RenderFrame();
                }
                Assert.Equal(1, left);
                Assert.False(target.IsVisible);
                Assert.False(SlideFadeEntrance.IsCompositedRunning(target));

                // Shown again, it is where it was before it left.
                target.IsVisible = true;
                RenderFrame();
                Assert.Equal(1f, GetRenderedVisualValue<float>(visual, "Opacity"));
                Assert.Equal(default, GetRenderedVisualValue<Vector3D>(visual, "Translation"));
            }
            finally
            {
                window.Close();
            }

            void RenderFrame()
            {
                using var frame = window.CaptureRenderedFrame();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData("stop", 0)]
    [InlineData("replay", 0)]
    [InlineData("hide", 1)]
    [InlineData("detach", 1)]
    [InlineData("detach and replay", 0)]
    [InlineData("never shown", 1)]
    public Task CompositedExitIsCalledOffByItsOwnerAndEndedByAnyoneElse(string interruption, int expectedLeft) =>
        _fixture.Dispatch(() =>
        {
            var target = new Border { Width = 80, Height = 40 };
            var parent = new Border { Child = target, IsVisible = interruption != "never shown" };
            var window = new Window { Width = 200, Height = 160, Content = parent };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var left = 0;
                SlideFadeEntrance.LeaveComposited(target, offsetY: 16, duration: TimeSpan.FromMinutes(1), left: () => left++);
                RenderFrame();
                switch (interruption)
                {
                    case "stop":
                        SlideFadeEntrance.StopComposited(target);
                        break;
                    case "replay":
                        SlideFadeEntrance.PlayComposited(target);
                        SlideFadeEntrance.StopComposited(target);
                        break;
                    case "hide":
                        parent.IsVisible = false;
                        break;
                    case "detach":
                    case "detach and replay":
                        parent.Child = null;
                        parent.Child = target;
                        if (interruption == "detach and replay")
                        {
                            SlideFadeEntrance.PlayCompositedFrom(target, 0, TimeSpan.FromMinutes(1), offsetX: 16);
                            SlideFadeEntrance.StopComposited(target);
                        }
                        Dispatcher.UIThread.RunJobs();
                        break;
                }

                Assert.Equal(expectedLeft, left);
                Assert.False(SlideFadeEntrance.IsCompositedRunning(target));
                parent.IsVisible = true;
                RenderFrame();
                Assert.Equal(expectedLeft, left);
                Assert.Equal(1, target.Opacity);
                var visual = ElementComposition.GetElementVisual(target)!;
                Assert.Equal(1f, GetRenderedVisualValue<float>(visual, "Opacity"));
                Assert.Equal(default, GetRenderedVisualValue<Vector3D>(visual, "Translation"));
            }
            finally
            {
                window.Close();
            }

            void RenderFrame()
            {
                using var frame = window.CaptureRenderedFrame();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public Task DetachingAnAncestorDuringExitLetsTheOwnerRemoveTheChildOnce() =>
        _fixture.Dispatch(() =>
        {
            var target = new Border();
            var hosts = new Panel { Children = { target } };
            var window = new Window { Content = hosts, Width = 200, Height = 160 };
            try
            {
                window.Show();
                var detached = 0;
                var completed = 0;
                target.DetachedFromVisualTree += (_, _) => detached++;
                SlideFadeEntrance.LeaveComposited(target, duration: TimeSpan.FromMinutes(1), left: () =>
                {
                    completed++;
                    hosts.Children.Remove(target);
                });
                window.Content = null;
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(hosts.Children);
                Assert.Equal((1, 1), (detached, completed));
            }
            finally { window.Close(); }
        });

    private static T GetRenderedVisualValue<T>(CompositionVisual visual, string property)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        // The public composition properties report UI-side base values, not the rendered values.
        var serverProperty = typeof(CompositionObject).GetProperty("Server", flags);
        Assert.NotNull(serverProperty);
        var server = serverProperty.GetValue(visual);
        Assert.NotNull(server);
        var renderedProperty = server.GetType().GetProperty(property, flags);
        Assert.NotNull(renderedProperty);
        return Assert.IsType<T>(renderedProperty.GetValue(server));
    }

    [Fact]
    public async Task LifecycleOpacityPulse_FollowsAttachVisibilityStateAndReattach()
    {
        var result = await _fixture.Dispatch(() =>
        {
            var target = CreatePulsingBorder();
            var host = new Border { Child = target };
            var window = new Window { Width = 320, Height = 200, Content = host };

            window.Show();
            Dispatcher.UIThread.RunJobs();
            var runningWhileAttached = LifecycleOpacityPulse.IsRunning(target);

            host.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            var stoppedWhileHidden = !LifecycleOpacityPulse.IsRunning(target);

            host.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            var restartedWhenVisible = LifecycleOpacityPulse.IsRunning(target);

            host.Child = null;
            Dispatcher.UIThread.RunJobs();
            var stoppedWhenDetached = !LifecycleOpacityPulse.IsRunning(target);

            LifecycleOpacityPulse.SetIsActive(target, false);
            LifecycleOpacityPulse.SetIsActive(target, true);
            Dispatcher.UIThread.RunJobs();
            var refusedDetachedRestart = !LifecycleOpacityPulse.IsRunning(target);

            host.Child = target;
            Dispatcher.UIThread.RunJobs();
            var restartedWhenReattached = LifecycleOpacityPulse.IsRunning(target);

            LifecycleOpacityPulse.SetIsActive(target, false);
            Dispatcher.UIThread.RunJobs();
            var stoppedWhenInactive = !LifecycleOpacityPulse.IsRunning(target);

            window.Close();
            return (
                runningWhileAttached,
                stoppedWhileHidden,
                restartedWhenVisible,
                stoppedWhenDetached,
                refusedDetachedRestart,
                restartedWhenReattached,
                stoppedWhenInactive);
        });

        Assert.True(result.runningWhileAttached);
        Assert.True(result.stoppedWhileHidden);
        Assert.True(result.restartedWhenVisible);
        Assert.True(result.stoppedWhenDetached);
        Assert.True(result.refusedDetachedRestart);
        Assert.True(result.restartedWhenReattached);
        Assert.True(result.stoppedWhenInactive);
    }

    [Fact]
    public async Task LifecycleOpacityPulse_StoppingBeforeCommitClearsTheRenderClock()
    {
        await _fixture.Dispatch(() =>
        {
            var target = new Border { Background = Avalonia.Media.Brushes.Blue };
            var window = new Window { Width = 320, Height = 200, Content = target };
            try
            {
                window.Show();
                using var initial = window.CaptureRenderedFrame();
                var visual = ElementComposition.GetElementVisual(target)!;

                LifecycleOpacityPulse.SetIsActive(target, true);
                LifecycleOpacityPulse.SetIsActive(target, false);

                using var settled = window.CaptureRenderedFrame();
                Assert.False(LifecycleOpacityPulse.IsRunning(target));
                Assert.False(HasLiveAnimation(visual));
                Assert.Equal(1f, GetRenderedVisualValue<float>(visual, "Opacity"));

                LifecycleOpacityPulse.SetIsActive(target, true);
                using var restarted = window.CaptureRenderedFrame();
                Assert.True(HasLiveAnimation(visual));

                LifecycleOpacityPulse.SetIsActive(target, false);
                using var stopped = window.CaptureRenderedFrame();
                Assert.False(HasLiveAnimation(visual));
            }
            finally
            {
                window.Close();
            }
            return true;
        });

        static bool HasLiveAnimation(CompositionVisual visual)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var server = typeof(CompositionObject).GetProperty("Server", flags)!.GetValue(visual)!;
            var compositor = server.GetType().GetProperty("Compositor", flags)!.GetValue(server)!;
            var clock = compositor.GetType().GetProperty("Animations", flags)!.GetValue(compositor)!;
            var items = (System.Collections.IEnumerable)clock.GetType().GetField("_clockItems", flags)!.GetValue(clock)!;
            return items.Cast<object>().Any(item =>
                ReferenceEquals(item.GetType().GetProperty("TargetObject", flags)?.GetValue(item), server));
        }
    }

    [Fact]
    public async Task LifecycleOpacityPulse_DetachedStressLeavesNoRetainedVisuals()
    {
        const int visualCount = 256;

        var result = await _fixture.Dispatch(() =>
        {
            var panel = new StackPanel();
            var targets = new List<Border>(visualCount);
            var window = new Window { Width = 480, Height = 720, Content = panel };

            for (var i = 0; i < visualCount; i++)
            {
                var target = CreatePulsingBorder();
                targets.Add(target);
                panel.Children.Add(target);
            }

            window.Show();
            Dispatcher.UIThread.RunJobs();
            var runningCount = targets.Count(LifecycleOpacityPulse.IsRunning);

            panel.Children.Clear();
            Dispatcher.UIThread.RunJobs();
            var stoppedCount = targets.Count(target => !LifecycleOpacityPulse.IsRunning(target));
            var weakTargets = targets.Select(target => new WeakReference(target)).ToArray();

            targets.Clear();
            for (var i = 0; i < 3; i++)
            {
                using var frame = window.CaptureRenderedFrame();
                Dispatcher.UIThread.RunJobs();
            }

            return (runningCount, stoppedCount, weakTargets, window);
        });

        try
        {
            ForceFullGc();
            var retainedCount = result.weakTargets.Count(reference => reference.IsAlive);

            Assert.Equal(visualCount, result.runningCount);
            Assert.Equal(visualCount, result.stoppedCount);
            Assert.Equal(0, retainedCount);
        }
        finally
        {
            await _fixture.Dispatch(() =>
            {
                result.window.Close();
                Dispatcher.UIThread.RunJobs();
            });
        }
    }

    [Fact]
    public void LifecycleOpacityPulse_PreservesStyleAndCompositorEasingModes()
    {
        const double fromOpacity = 1d;
        const double toOpacity = 0.25d;
        var styleEasing = new SineEaseInOut();

        Assert.IsType<LinearEasing>(LifecycleOpacityPulse.CreateSegmentEasing(
            LifecycleOpacityPulseEasing.Linear,
            0d,
            0.5d,
            0d,
            0.5d));
        Assert.Null(LifecycleOpacityPulse.CreateSegmentEasing(
            LifecycleOpacityPulseEasing.CompositorDefault,
            0d,
            0.5d,
            0d,
            0.5d));

        AssertSinePulseMatchesStyle(0.38d);
        AssertSinePulseMatchesStyle(0.5d);
        Assert.True(Math.Abs(
            LifecycleOpacityPulse.MapTimelineCue(
                LifecycleOpacityPulseEasing.SineEaseInOut,
                0.38d) - 0.38d) > 0.01d);
        Assert.Equal(
            0.7803300858899107d,
            EvaluateReplacementOpacity(0.5d, 0.25d),
            precision: 10);

        void AssertSinePulseMatchesStyle(double peakCue)
        {
            foreach (var timelineProgress in new[]
                     {
                         0d, 0.1d, 0.25d, 0.38d, 0.5d, 0.625d, 0.75d, 0.875d, 1d,
                     })
            {
                var globallyEasedProgress = styleEasing.Ease(timelineProgress);
                var expectedOpacity = globallyEasedProgress <= peakCue
                    ? Interpolate(
                        fromOpacity,
                        toOpacity,
                        globallyEasedProgress / peakCue)
                    : Interpolate(
                        toOpacity,
                        fromOpacity,
                        (globallyEasedProgress - peakCue) / (1d - peakCue));

                Assert.Equal(
                    expectedOpacity,
                    EvaluateReplacementOpacity(peakCue, timelineProgress),
                    precision: 10);
            }
        }

        static double EvaluateReplacementOpacity(double peakCue, double timelineProgress)
        {
            const double fromOpacity = 1d;
            const double toOpacity = 0.25d;
            var peakAnimationCue = LifecycleOpacityPulse.MapTimelineCue(
                LifecycleOpacityPulseEasing.SineEaseInOut,
                peakCue);

            if (timelineProgress <= peakAnimationCue)
            {
                return Interpolate(
                    fromOpacity,
                    toOpacity,
                    LifecycleOpacityPulse.EaseTimelineSegment(
                        LifecycleOpacityPulseEasing.SineEaseInOut,
                        0d,
                        peakCue,
                        0d,
                        peakAnimationCue,
                        timelineProgress / peakAnimationCue));
            }

            return Interpolate(
                toOpacity,
                fromOpacity,
                LifecycleOpacityPulse.EaseTimelineSegment(
                    LifecycleOpacityPulseEasing.SineEaseInOut,
                    peakCue,
                    1d,
                    peakAnimationCue,
                    1d,
                    (timelineProgress - peakAnimationCue) / (1d - peakAnimationCue)));
        }
    }

    [Fact]
    public async Task MovingBarAnimations_StopOnDetachRefuseLateRestartAndResumeOnReattach()
    {
        var result = await _fixture.Dispatch(() =>
        {
            var canvas = new StrataCanvas
            {
                IsGenerating = true,
                Template = BuildCanvasTemplate(),
            };
            var stream = new StrataStream
            {
                IsStreaming = true,
                Template = BuildStreamTemplate(),
            };
            var panel = new StackPanel { Children = { canvas, stream } };
            var window = new Window { Width = 480, Height = 320, Content = panel };

            window.Show();
            canvas.ApplyTemplate();
            stream.ApplyTemplate();
            Dispatcher.UIThread.RunJobs();
            var runningWhileAttached =
                canvas.IsGeneratingAnimationRunningForTest &&
                stream.IsStreamAnimationRunningForTest;

            panel.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            var stoppedWhileHidden =
                !canvas.IsGeneratingAnimationRunningForTest &&
                !stream.IsStreamAnimationRunningForTest;

            canvas.IsGenerating = false;
            canvas.IsGenerating = true;
            stream.IsStreaming = false;
            stream.IsStreaming = true;
            Dispatcher.UIThread.RunJobs();
            var refusedHiddenRestart =
                !canvas.IsGeneratingAnimationRunningForTest &&
                !stream.IsStreamAnimationRunningForTest;

            panel.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            var resumedWhenVisible =
                canvas.IsGeneratingAnimationRunningForTest &&
                stream.IsStreamAnimationRunningForTest;

            panel.Children.Clear();
            Dispatcher.UIThread.RunJobs();
            var stoppedWhenDetached =
                !canvas.IsGeneratingAnimationRunningForTest &&
                !stream.IsStreamAnimationRunningForTest;

            canvas.IsGenerating = false;
            canvas.IsGenerating = true;
            stream.IsStreaming = false;
            stream.IsStreaming = true;
            Dispatcher.UIThread.RunJobs();
            var refusedDetachedRestart =
                !canvas.IsGeneratingAnimationRunningForTest &&
                !stream.IsStreamAnimationRunningForTest;

            panel.Children.Add(canvas);
            panel.Children.Add(stream);
            Dispatcher.UIThread.RunJobs();
            var resumedWhenReattached =
                canvas.IsGeneratingAnimationRunningForTest &&
                stream.IsStreamAnimationRunningForTest;

            var oldCanvasBar = canvas.GetVisualDescendants()
                .OfType<Border>()
                .Single(control => control.Name == "PART_ActivityBar");
            var oldStreamBar = stream.GetVisualDescendants()
                .OfType<Border>()
                .Single(control => control.Name == "PART_StreamBar");
            var oldCanvasBarReference = new WeakReference(oldCanvasBar);
            var oldStreamBarReference = new WeakReference(oldStreamBar);
            var canvasStopCountBeforeReplacement = canvas.GeneratingAnimationStopCountForTest;
            var streamStopCountBeforeReplacement = stream.StreamAnimationStopCountForTest;

            canvas.Template = BuildCanvasTemplate();
            stream.Template = BuildStreamTemplate();
            canvas.ApplyTemplate();
            stream.ApplyTemplate();
            Dispatcher.UIThread.RunJobs();
            var survivedTemplateReplacement =
                canvas.IsGeneratingAnimationRunningForTest &&
                stream.IsStreamAnimationRunningForTest;
            var stoppedOldTemplateAnimations =
                canvas.GeneratingAnimationStopCountForTest > canvasStopCountBeforeReplacement &&
                stream.StreamAnimationStopCountForTest > streamStopCountBeforeReplacement;
            oldCanvasBar = null!;
            oldStreamBar = null!;
            for (var i = 0; i < 3; i++)
            {
                using var frame = window.CaptureRenderedFrame();
                Dispatcher.UIThread.RunJobs();
            }

            return (
                runningWhileAttached,
                stoppedWhileHidden,
                refusedHiddenRestart,
                resumedWhenVisible,
                stoppedWhenDetached,
                refusedDetachedRestart,
                resumedWhenReattached,
                survivedTemplateReplacement,
                stoppedOldTemplateAnimations,
                oldCanvasBarReference,
                oldStreamBarReference,
                canvas,
                stream,
                panel,
                window);
        });

        ForceFullGc();
        var oldCanvasBarCollected = !result.oldCanvasBarReference.IsAlive;
        var oldStreamBarCollected = !result.oldStreamBarReference.IsAlive;
        var stoppedAfterTemplateReplacement = await _fixture.Dispatch(() =>
        {
            result.panel.Children.Clear();
            Dispatcher.UIThread.RunJobs();
            var stopped =
                !result.canvas.IsGeneratingAnimationRunningForTest &&
                !result.stream.IsStreamAnimationRunningForTest;
            result.window.Close();
            Dispatcher.UIThread.RunJobs();
            return stopped;
        });

        Assert.True(result.runningWhileAttached);
        Assert.True(result.stoppedWhileHidden);
        Assert.True(result.refusedHiddenRestart);
        Assert.True(result.resumedWhenVisible);
        Assert.True(result.stoppedWhenDetached);
        Assert.True(result.refusedDetachedRestart);
        Assert.True(result.resumedWhenReattached);
        Assert.True(result.survivedTemplateReplacement);
        Assert.True(result.stoppedOldTemplateAnimations);
        Assert.True(stoppedAfterTemplateReplacement);
        Assert.True(oldCanvasBarCollected);
        Assert.True(oldStreamBarCollected);
    }

    [Fact]
    public async Task CanvasQueuedStart_DoesNotRestartAfterClose()
    {
        var stayedStopped = await _fixture.Dispatch(() =>
        {
            var canvas = new StrataCanvas
            {
                IsGenerating = true,
                Template = BuildCanvasTemplate(),
            };
            var window = new Window { Width = 320, Height = 180, Content = canvas };

            window.Show();
            canvas.ApplyTemplate();
            canvas.IsOpen = false;
            Dispatcher.UIThread.RunJobs();

            var result = !canvas.IsGeneratingAnimationRunningForTest;
            window.Close();
            return result;
        });

        Assert.True(stayedStopped);
    }

    [Fact]
    public async Task MovingBarAnimations_InactiveTemplatesNormalizeNewBars()
    {
        var result = await _fixture.Dispatch(() =>
        {
            var canvas = new StrataCanvas
            {
                IsGenerating = false,
                Template = BuildCanvasTemplate(),
            };
            var stream = new StrataStream
            {
                IsStreaming = false,
                Template = BuildStreamTemplate(),
            };
            var window = new Window
            {
                Width = 480,
                Height = 320,
                Content = new StackPanel { Children = { canvas, stream } },
            };

            window.Show();
            canvas.ApplyTemplate();
            stream.ApplyTemplate();
            Dispatcher.UIThread.RunJobs();
            var initialBarsHidden =
                GetCompositionOpacity(canvas, "PART_ActivityBar") == 0f &&
                GetCompositionOpacity(stream, "PART_StreamBar") == 0f;

            canvas.Template = BuildCanvasTemplate();
            stream.Template = BuildStreamTemplate();
            canvas.ApplyTemplate();
            stream.ApplyTemplate();
            Dispatcher.UIThread.RunJobs();
            var replacementBarsHidden =
                GetCompositionOpacity(canvas, "PART_ActivityBar") == 0f &&
                GetCompositionOpacity(stream, "PART_StreamBar") == 0f;

            window.Close();
            return (initialBarsHidden, replacementBarsHidden);
        });

        Assert.True(result.initialBarsHidden);
        Assert.True(result.replacementBarsHidden);
    }

    private static double Interpolate(double from, double to, double progress) =>
        from + ((to - from) * progress);

    private static float GetCompositionOpacity(Control control, string partName)
    {
        var part = control.GetVisualDescendants()
            .OfType<Border>()
            .Single(candidate => candidate.Name == partName);
        return ElementComposition.GetElementVisual(part)?.Opacity
               ?? throw new InvalidOperationException($"Template part '{partName}' has no composition visual.");
    }

    private static Border CreatePulsingBorder()
    {
        var target = new Border { Width = 12, Height = 12, Opacity = 0.8 };
        LifecycleOpacityPulse.SetFromOpacity(target, 0.8);
        LifecycleOpacityPulse.SetToOpacity(target, 0.3);
        LifecycleOpacityPulse.SetDuration(target, TimeSpan.FromMilliseconds(250));
        LifecycleOpacityPulse.SetIsActive(target, true);
        return target;
    }

    private static FuncControlTemplate<StrataCanvas> BuildCanvasTemplate() =>
        new((_, scope) =>
        {
            var activityBar = new Border { Name = "PART_ActivityBar", Width = 96, Height = 2 };
            var activityTrack = new Border
            {
                Name = "PART_ActivityTrack",
                Width = 240,
                Height = 2,
                Child = activityBar,
            };
            var root = new Border { Name = "PART_Root", Child = activityTrack };

            scope.Register("PART_Root", root);
            scope.Register("PART_ActivityTrack", activityTrack);
            scope.Register("PART_ActivityBar", activityBar);
            return root;
        });

    private static FuncControlTemplate<StrataStream> BuildStreamTemplate() =>
        new((_, scope) =>
        {
            var streamBar = new Border { Name = "PART_StreamBar", Width = 90, Height = 2 };
            var streamTrack = new Border
            {
                Name = "PART_StreamTrack",
                Width = 240,
                Height = 2,
                Child = streamBar,
            };
            var statusArea = new Border { Name = "PART_StatusArea", Height = 24 };
            var root = new StackPanel { Children = { streamTrack, statusArea } };

            scope.Register("PART_StreamTrack", streamTrack);
            scope.Register("PART_StreamBar", streamBar);
            scope.Register("PART_StatusArea", statusArea);
            return root;
        });

    private static void ForceFullGc()
    {
        for (var i = 0; i < 5; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
    }
}
