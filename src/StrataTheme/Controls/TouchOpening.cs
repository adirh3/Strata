using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>
/// Keeps a chat's place for a row a finger opened or closed. While one is open the chat stops following its tail, which
/// would carry the row off the top, and as the row fills in, however late, it scrolls only as far as leaves the row's
/// header on the reading line. Closing it leaves a reader who is back at the chat's end following it again. The reader's
/// next scroll, or the next row, ends either.
/// </summary>
internal sealed class TouchOpening
{
    private readonly Control _row;
    private readonly StrataChatShell _shell;
    private readonly bool _isOpen;
    private readonly long _generation;
    private double _height;

    private TouchOpening(Control row, StrataChatShell shell, bool isOpen)
    {
        if (isOpen)
            shell.PreserveViewport();
        (_row, _shell, _isOpen) = (row, shell, isOpen);
        (_generation, _height) = (shell.ScrollGeneration, row.Bounds.Height);
        row.LayoutUpdated += OnLayoutUpdated;
        row.DetachedFromVisualTree += OnDetached;
    }

    /// <summary>A finger just opened or closed <paramref name="row"/>. False when the row isn't in a chat.</summary>
    public static bool Begin(ref TouchOpening? current, Control row, bool isOpen)
    {
        End(ref current);
        if (row.FindAncestorOfType<StrataChatShell>() is not { } shell)
            return false;

        // A step that closes leaves the card around it open, and that is still being read.
        if (isOpen || !shell.IsFollowingTail && row.FindAncestorOfType<StrataThink>() is not { IsExpanded: true })
            current = new TouchOpening(row, shell, isOpen);
        return true;
    }

    /// <summary>The row opened or closed, by whatever means.</summary>
    public static void End(ref TouchOpening? current)
    {
        current?.Stop();
        current = null;
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        // The page gets shorter as the row closes, which the shell can take for a scroll, so its end comes first.
        if (!_isOpen && _shell.CurrentDistanceFromBottom <= ChatScrollPolicy.DefaultBottomTolerance)
        {
            Stop();
            _shell.EnterFollowTailMode();
            return;
        }

        if (_shell.ScrollGeneration != _generation)
        {
            Stop();
            return;
        }

        if (!_isOpen)
            return;

        var height = _row.Bounds.Height;
        var grew = height > _height;
        _height = height;
        if (grew)
            _shell.RevealFromTop(_row);
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Stop();

    private void Stop()
    {
        _row.LayoutUpdated -= OnLayoutUpdated;
        _row.DetachedFromVisualTree -= OnDetached;
    }
}