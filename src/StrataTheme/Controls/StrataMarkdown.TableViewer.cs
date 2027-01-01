using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using System.Collections.Generic;
using System.Linq;

namespace StrataTheme.Controls;

public partial class StrataMarkdown
{
    private TableViewer? _tableViewer;

    /// <summary>
    /// Shows a table on a screen of its own, with room to read it, in landscape too: it scrolls both ways, its header
    /// row held at the top as the rows pass beneath it. Its links stay this markdown's, so they open as they do in
    /// the message. It closes with its close tool, Back or Escape, or when the message leaves the screen; it stays
    /// open while the table renders again behind it.
    /// </summary>
    private void OpenTableViewer(MarkdownTableView table)
    {
        if (_tableViewer is not null)
            return;

        var view = new MarkdownTableView(this, TablePresentation.FullScreen)
        {
            Margin = new Thickness(12, 12, 12, 8),
        };
        view.Update(this, table.Headers, table.Rows);
        var root = new Grid { Name = "MarkdownTableViewer", FlowDirection = FlowDirection, Children = { view } };
        root.Themed(TextElement.ForegroundProperty, "Brush.TextPrimary");
        // A finger dragging across the cells scrolls the table here as it does in the message.
        StrataTextSelection.SetIsTouchSelectionEnabled(root, StrataTextSelection.GetIsTouchSelectionEnabled(this));

        var overlay = StrataFullScreenOverlay.Open(this, "MarkdownTableFullScreen", root, view.FocusCloseTool);
        if (overlay is null)
        {
            view.Unlink(this);
            return;
        }

        var viewer = new TableViewer(view, LinksOf(view));
        _tableViewer = viewer;
        view.CloseRequested += (_, _) => overlay.Close();
        overlay.Closed += (_, _) =>
        {
            view.Unlink(this);
            if (ReferenceEquals(_tableViewer, viewer))
                _tableViewer = null;
        };
    }

    // Starts this markdown's links over for a new rendering, keeping those of a table open full screen.
    private void ClearLinkRuns()
    {
        _linkRuns.Clear();
        if (_tableViewer is null)
            return;

        foreach (var (run, target) in _tableViewer.Links)
            _linkRuns[run] = target;
    }

    private KeyValuePair<Run, string>[] LinksOf(MarkdownTableView table) =>
        table.CellTexts()
            .Where(textBlock => textBlock.Inlines is not null)
            .SelectMany(textBlock => textBlock.Inlines!)
            .OfType<Run>()
            .Where(_linkRuns.ContainsKey)
            .Select(run => new KeyValuePair<Run, string>(run, _linkRuns[run]))
            .ToArray();

    private sealed record TableViewer(MarkdownTableView View, KeyValuePair<Run, string>[] Links);
}
