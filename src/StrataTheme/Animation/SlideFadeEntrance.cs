using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StrataTheme.Animation;

/// <summary>Reveals an attached entrance host, or takes it away again, without changing its measured layout.</summary>
public static class SlideFadeEntrance
{
    private static readonly TransformOperations RestingTransform =
        TransformOperations.Parse("translateY(0px)");
    private static readonly ConditionalWeakTable<Control, CompositedMotion> CompositedMotions = new();

    /// <summary>
    /// Plays a short rise and fade on a host whose opacity, transform and transitions are owned
    /// by the entrance. Repeated calls replace the previous motion; detaching leaves the final state.
    /// A <paramref name="delay"/> holds the host hidden first, so a group of hosts can cascade in.
    /// </summary>
    public static void Play(Control host, double offsetY = 12, TimeSpan? duration = null, TimeSpan? delay = null)
    {
        if (!host.IsAttachedToVisualTree() || !host.IsEffectivelyVisible)
            return;

        var motionDuration = duration ?? TimeSpan.FromMilliseconds(260);
        var motionDelay = delay ?? TimeSpan.Zero;
        host.Transitions = null;
        host.SetCurrentValue(Visual.OpacityProperty, 0d);
        host.SetCurrentValue(Visual.RenderTransformProperty,
            TransformOperations.Parse(FormattableString.Invariant($"translateY({offsetY}px)")));

        host.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = motionDuration * 0.7,
                Delay = motionDelay,
                Easing = new CubicEaseOut(),
            },
            new TransformOperationsTransition
            {
                Property = Visual.RenderTransformProperty,
                Duration = motionDuration,
                Delay = motionDelay,
                Easing = new CubicEaseOut(),
            },
        };

        // Keep the resting values underneath the transitions so interruption never strands a host.
        host.SetCurrentValue(Visual.OpacityProperty, 1d);
        host.SetCurrentValue(Visual.RenderTransformProperty, RestingTransform);
    }

    /// <summary>
    /// Plays the same entrance on the render thread. Translation does not change the layout,
    /// effective viewport or scroll anchors, and playback continues while the UI thread is busy.
    /// The host must own its opacity and transform. Hiding, detaching or replaying cancels the motion.
    /// A <paramref name="fromScale"/> below 1 also grows the host into place from
    /// <paramref name="scaleOrigin"/> (relative to its bounds; its bottom centre by default).
    /// </summary>
    public static void PlayComposited(
        Control host, double offsetY = 12, TimeSpan? duration = null, TimeSpan? delay = null,
        double fromScale = 1, Point? scaleOrigin = null) =>
        PlayCompositedFrom(host, offsetY, duration, offsetX: 0, delay, fromScale, scaleOrigin);

    /// <summary>A page following another can also enter from the side.</summary>
    internal static void PlayCompositedFrom(
        Control host, double offsetY, TimeSpan? duration, double offsetX, TimeSpan? delay = null,
        double fromScale = 1, Point? scaleOrigin = null)
    {
        StopComposited(host);
        if (!host.IsAttachedToVisualTree() || !host.IsEffectivelyVisible)
            return;

        var entrance = new CompositedMotion(
            host, offsetY, duration ?? TimeSpan.FromMilliseconds(260), delay ?? TimeSpan.Zero,
            fromScale, scaleOrigin ?? new Point(0.5, 1))
        {
            OffsetX = offsetX
        };
        CompositedMotions.Add(host, entrance);
        entrance.Queue();
    }

    /// <summary>
    /// Takes a resting host away as <see cref="PlayComposited"/> brings one in: on the render thread it slides by
    /// <paramref name="offsetY"/> and fades out, unless what holds it fades for it (<paramref name="fades"/> false).
    /// Then <paramref name="left"/> runs, which hides or removes it. Something else hiding or detaching the host first
    /// ends the motion the same way. Stopping it, or playing another, calls it off: the host is back at rest, and
    /// <paramref name="left"/> never runs.
    /// </summary>
    public static void LeaveComposited(
        Control host, double offsetY = 12, TimeSpan? duration = null, Action? left = null, bool fades = true)
    {
        StopComposited(host);
        if (!host.IsAttachedToVisualTree() || !host.IsEffectivelyVisible)
        {
            left?.Invoke();
            return;
        }

        var exit = new CompositedMotion(
            host, offsetY, duration ?? TimeSpan.FromMilliseconds(260), TimeSpan.Zero, fromScale: 1, default)
        {
            Leaves = true, Fades = fades, Left = left
        };
        CompositedMotions.Add(host, exit);
        exit.Queue();
    }

    /// <summary>Whether a render-thread motion is queued or playing for this host.</summary>
    internal static bool IsCompositedRunning(Control host) => CompositedMotions.TryGetValue(host, out _);

    /// <summary>Stops a render-thread motion and leaves the host in its resting state.</summary>
    public static void StopComposited(Control host)
    {
        if (!CompositedMotions.TryGetValue(host, out var motion))
            return;
        CompositedMotions.Remove(host);
        motion.Dispose();
    }

    private sealed class CompositedMotion : IDisposable
    {
        private readonly Control _host;
        private readonly double _offsetY;
        private readonly TimeSpan _duration;
        private readonly TimeSpan _delay;
        private readonly double _fromScale;
        private readonly Point _scaleOrigin;
        private readonly EffectiveVisibilityObserver _visibility;
        private CompositionVisual? _visual;
        private IDisposable? _completion;
        private bool _disposed;

        public CompositedMotion(
            Control host, double offsetY, TimeSpan duration, TimeSpan delay, double fromScale, Point scaleOrigin)
        {
            _host = host;
            _offsetY = offsetY;
            _duration = duration;
            _delay = delay;
            _fromScale = fromScale;
            _scaleOrigin = scaleOrigin;
            _visibility = new EffectiveVisibilityObserver(host, () =>
            {
                if (!host.IsEffectivelyVisible)
                    Finish();
            });
            _visibility.Subscribe();
            host.DetachedFromVisualTree += OnDetached;
        }

        public double OffsetX { get; init; }

        /// <summary>The host goes away instead of coming in.</summary>
        public bool Leaves { get; init; }
        public bool Fades { get; init; } = true;
        public Action? Left { get; init; }

        public void Queue()
        {
            if (ElementComposition.GetElementVisual(_host) is { } visual)
                visual.Compositor.RequestCompositionUpdate(Start);
            else
                Dispatcher.UIThread.Post(Start, DispatcherPriority.Loaded);
        }

        private void Start()
        {
            if (_disposed)
                return;
            if (!_host.IsAttachedToVisualTree() || !_host.IsEffectivelyVisible)
            {
                Finish();
                return;
            }

            _host.Transitions = null;
            _host.SetCurrentValue(Visual.OpacityProperty, 1d);
            _host.SetCurrentValue(Visual.RenderTransformProperty, RestingTransform);
            _visual = ElementComposition.GetElementVisual(_host);
            if (_visual is null)
            {
                Finish();
                if (!Leaves)
                    Play(_host, _offsetY, _duration, _delay);
                return;
            }

            var easing = new CubicEaseOut();
            var fade = _visual.Compositor.CreateStableScalarKeyFrameAnimation();
            fade.Duration = _duration * 0.7;
            fade.DelayTime = _delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            fade.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            fade.InsertKeyFrame(0f, Leaves ? 1f : 0f, easing);
            fade.InsertKeyFrame(1f, Leaves ? 0f : 1f, easing);

            var rise = _visual.Compositor.CreateStableVector3DKeyFrameAnimation();
            rise.Duration = _duration;
            rise.DelayTime = _delay;
            rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            rise.StopBehavior = AnimationStopBehavior.SetToFinalValue;
            var away = new Vector3D(OffsetX, _offsetY, 0);
            rise.InsertKeyFrame(0f, Leaves ? default : away, easing);
            rise.InsertKeyFrame(1f, Leaves ? away : default, easing);

            _visual.Opacity = 1f;
            _visual.Translation = default;
            if (Fades)
                _visual.StartAnimation(nameof(CompositionVisual.Opacity), fade);
            _visual.StartAnimation(nameof(CompositionVisual.Translation), rise);
            if (_fromScale != 1)
            {
                var size = _host.Bounds.Size;
                _visual.CenterPoint = new Vector3D(size.Width * _scaleOrigin.X, size.Height * _scaleOrigin.Y, 0);
                var grow = _visual.Compositor.CreateStableVector3DKeyFrameAnimation();
                grow.Duration = _duration;
                grow.DelayTime = _delay;
                grow.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                grow.StopBehavior = AnimationStopBehavior.SetToFinalValue;
                grow.InsertKeyFrame(0f, new Vector3D(_fromScale, _fromScale, 1), easing);
                grow.InsertKeyFrame(1f, new Vector3D(1, 1, 1), easing);
                _visual.Scale = new Vector3D(1, 1, 1);
                _visual.StartAnimation(nameof(CompositionVisual.Scale), grow);
            }
            _completion = DispatcherTimer.RunOnce(Finish, _duration + _delay, DispatcherPriority.Background);
        }

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            // Removing a child while Avalonia is detaching its ancestor would detach the child twice.
            if (Left is not null)
                Dispatcher.UIThread.Post(Finish);
            else
                StopComposited(_host);
        }

        /// <summary>Ends the motion where it was going: at rest, or away.</summary>
        private void Finish()
        {
            if (_disposed)
                return;
            // Back at rest and gone in one commit, so a host that left never shows again.
            StopComposited(_host);
            Left?.Invoke();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _completion?.Dispose();
            _visibility.Dispose();
            _host.DetachedFromVisualTree -= OnDetached;
            if (_visual is not null)
            {
                _visual.StopAnimation(nameof(CompositionVisual.Opacity));
                _visual.StopAnimation(nameof(CompositionVisual.Translation));
                // Unchanged base values are not serialized, even after StopAnimation.
                // These writes coalesce into one commit containing only the resting values.
                var restingOpacity = (float)_host.Opacity;
                _visual.Opacity = restingOpacity == 0f ? 1f : 0f;
                _visual.Opacity = restingOpacity;
                _visual.Translation = new Vector3D(0, 1, 0);
                _visual.Translation = default;
                if (_fromScale != 1)
                {
                    _visual.StopAnimation(nameof(CompositionVisual.Scale));
                    _visual.Scale = new Vector3D(1, 1, 0.5);
                    _visual.Scale = new Vector3D(1, 1, 1);
                    _visual.CenterPoint = default;
                }
                _visual = null;
            }
        }
    }
}
