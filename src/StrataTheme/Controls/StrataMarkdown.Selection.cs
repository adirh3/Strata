using Avalonia.Controls;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

public partial class StrataMarkdown
{
    internal bool TryExportSelectedSpan(IReadOnlyList<StrataTextSelection.SelectedPiece> pieces, out string markdown)
    {
        markdown = "";
        if (pieces.Count == 0 || _previousGroups.Count != _contentHost.Children.Count)
            return false;

        int GroupIndex(Control piece)
        {
            for (var index = 0; index < _contentHost.Children.Count; index++)
            {
                if (_contentHost.Children[index].IsVisualAncestorOf(piece)
                    || ReferenceEquals(_contentHost.Children[index], piece))
                    return index;
            }
            return -1;
        }

        var first = GroupIndex(pieces[0].Control);
        var last = GroupIndex(pieces[^1].Control);
        bool IsEmbedded(int index) => _previousGroups[index].Kind is MdBlockKind.Chart or MdBlockKind.Mermaid
            or MdBlockKind.Card or MdBlockKind.Comparison or MdBlockKind.Confidence or MdBlockKind.Interactive
            or MdBlockKind.Sources or MdBlockKind.Image;
        if (first < 0 || last <= first
            || !Enumerable.Range(first + 1, last - first - 1).Any(IsEmbedded))
            return false;

        var parts = new List<string>();
        for (var index = first; index <= last; index++)
        {
            if (index > first && index < last && IsEmbedded(index))
            {
                var group = _previousGroups[index];
                var block = _previousBlocks[group.StartIndex];
                var endIndex = group.StartIndex + group.Count;
                var end = endIndex < _previousBlocks.Count
                    ? _previousBlocks[endIndex].SourceStart : _previousMarkdownNormalized!.Length;
                var source = _previousMarkdownNormalized![block.SourceStart..end];
                parts.Add(MarkdownClipboardFormatter.ToPortableMarkdown(source, GetCopyInteractionStates()));
            }
            else
            {
                var control = _contentHost.Children[index];
                var selected = pieces.Where(piece => ReferenceEquals(control, piece.Control)
                    || control.IsVisualAncestorOf(piece.Control)).ToArray();
                if (selected.Length > 0)
                    parts.Add(ChatClipboardData.SelectionMarkdown(selected, includeEmbeddedBlocks: false));
            }
        }
        markdown = string.Join("\n\n", parts.Select(part => part.TrimEnd()));
        return true;
    }
}
