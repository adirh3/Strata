using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Media;

namespace StrataTheme.Controls;

/// <summary>
/// A touch table's scroll gesture. The table takes a finger's drag only along a way it can still scroll, judged in its
/// reading direction, and a table that scrolls only sideways takes only a drag that runs more across than down, which
/// leaves a swipe down to the conversation around it. Once it takes a drag, Avalonia's own gesture scrolls it, with its
/// inertia. Avalonia's gesture alone judges the edges by the finger's direction on the screen, which in a right-to-left
/// table is the way it can't scroll, and gives up on a swipe across that drifts towards an edge it can't scroll past.
/// </summary>
internal sealed class MarkdownTableScrollGestureRecognizer : ScrollGestureRecognizer
{
    private Point _pressed;
    private bool _taken;

    /// <summary>Takes the place of the scroll gesture the scroll viewer's template gave its presenter.</summary>
    public static void Install(ScrollContentPresenter presenter)
    {
        foreach (var recognizer in presenter.GestureRecognizers.OfType<ScrollGestureRecognizer>().ToList())
            presenter.GestureRecognizers.Remove(recognizer);

        var table = new MarkdownTableScrollGestureRecognizer();
        table.Bind(IsScrollInertiaEnabledProperty, presenter.GetObservable(ScrollViewer.IsScrollInertiaEnabledProperty));
        presenter.GestureRecognizers.Add(table);
    }

    protected override void PointerPressed(PointerPressedEventArgs e)
    {
        _pressed = e.GetPosition(null);
        _taken = false;
        // The ways the table scrolls, again after a fling kept only its own. Its offset, extent and viewport stay unset,
        // which turns Avalonia's own edge checks off: Takes judges them.
        if (Target is ScrollContentPresenter presenter)
        {
            CanHorizontallyScroll = presenter.CanHorizontallyScroll;
            CanVerticallyScroll = presenter.CanVerticallyScroll;
        }
        base.PointerPressed(e);
    }

    protected override void PointerMoved(PointerEventArgs e)
    {
        if (!_taken && Target is ScrollContentPresenter presenter)
            _taken = Takes(presenter, _pressed - e.GetPosition(null));
        if (_taken)
            base.PointerMoved(e);
    }

    protected override void PointerReleased(PointerReleasedEventArgs e)
    {
        // Avalonia's fling stops once either way it scrolls is slow, so on a table that scrolls both ways a fling along
        // one would stop at once. It keeps only the way the finger moved most: the table still glides both ways, until
        // that way is slow.
        if (_taken && CanHorizontallyScroll && CanVerticallyScroll)
        {
            var drag = _pressed - e.GetPosition(null);
            if (Math.Abs(drag.X) >= Math.Abs(drag.Y))
                CanVerticallyScroll = false;
            else
                CanHorizontallyScroll = false;
        }
        base.PointerReleased(e);
    }

    // The drag runs as Avalonia's scroll gesture measures it, from where the finger is to where it was.
    private bool Takes(ScrollContentPresenter presenter, Vector drag)
    {
        var across = presenter.FlowDirection == FlowDirection.RightToLeft ? -drag.X : drag.X;
        var takesAcross = CanHorizontallyScroll
                          && Math.Abs(drag.X) > ScrollStartDistance
                          && (CanVerticallyScroll || Math.Abs(drag.X) > Math.Abs(drag.Y))
                          && CanScroll(presenter.Offset.X, presenter.Extent.Width - presenter.Viewport.Width, across);
        var takesDown = CanVerticallyScroll
                        && Math.Abs(drag.Y) > ScrollStartDistance
                        && CanScroll(presenter.Offset.Y, presenter.Extent.Height - presenter.Viewport.Height, drag.Y);
        return takesAcross || takesDown;
    }

    private static bool CanScroll(double offset, double reach, double delta) =>
        delta > 0 ? offset < reach - 0.5 : offset > 0.5;
}
