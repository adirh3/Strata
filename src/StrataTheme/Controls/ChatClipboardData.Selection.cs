using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

internal static partial class ChatClipboardData
{
    internal static string SelectionMarkdown(
        IReadOnlyList<StrataTextSelection.TextRange> ranges, bool includeEmbeddedBlocks = true) =>
        SelectionMarkdown(StrataTextSelection.SelectedPieces(ranges), includeEmbeddedBlocks);

    internal static string SelectionMarkdown(
        IReadOnlyList<StrataTextSelection.SelectedPiece> pieces, bool includeEmbeddedBlocks)
    {
        if (includeEmbeddedBlocks)
        {
            var spans = new List<string>();
            for (var start = 0; start < pieces.Count;)
            {
                var owner = pieces[start].Control.GetVisualAncestors().OfType<StrataMarkdown>().LastOrDefault();
                var end = start + 1;
                while (end < pieces.Count && ReferenceEquals(owner,
                    pieces[end].Control.GetVisualAncestors().OfType<StrataMarkdown>().LastOrDefault()))
                    end++;
                var span = pieces.Skip(start).Take(end - start).ToArray();
                spans.Add(owner is not null && owner.TryExportSelectedSpan(span, out var portable)
                    ? portable : SelectionMarkdown(span, includeEmbeddedBlocks: false));
                start = end;
            }
            return string.Join("\n\n", spans);
        }
        var parts = new List<string>();
        for (var index = 0; index < pieces.Count; index++)
        {
            if (pieces[index].Formula is not null)
            {
                parts.Add(pieces[index].Text);
                continue;
            }
            var range = pieces[index].Range;
            if (StrataMarkdown.GetSelectionTableCell(range.Block) is { } firstCell)
            {
                var end = index;
                var cells = new List<(int Row, int Column, StrataTextSelection.TextRange Range)>();
                while (end < pieces.Count && pieces[end] is { Formula: null, Range: var cellRange }
                    && StrataMarkdown.GetSelectionTableCell(cellRange.Block) is { } cell
                    && ReferenceEquals(cell.Table, firstCell.Table))
                {
                    cells.Add((cell.Row, cell.Column, cellRange));
                    end++;
                }
                if (cells.Count > 1)
                {
                    var columns = cells.Select(cell => cell.Column).Distinct().Order().ToArray();
                    var table = new StringBuilder();
                    MarkdownClipboardFormatter.AppendRow(table, columns.Select(column =>
                        cells.FirstOrDefault(cell => cell.Row == 0 && cell.Column == column) is { Range.Block: not null } header
                            ? RangeMarkdown(header.Range) : firstCell.Headers[column]));
                    MarkdownClipboardFormatter.AppendRow(table, columns.Select(_ => "---"));
                    foreach (var row in cells.Where(cell => cell.Row > 0).GroupBy(cell => cell.Row))
                        MarkdownClipboardFormatter.AppendRow(table, columns.Select(column =>
                            row.FirstOrDefault(cell => cell.Column == column) is { Range.Block: not null } value
                                ? RangeMarkdown(value.Range) : ""));
                    parts.Add(table.ToString().TrimEnd());
                    index = end - 1;
                    continue;
                }
            }
            parts.Add(RangeMarkdown(range));
        }
        return string.Join("\n\n", parts);
    }

    private static string RangeMarkdown(StrataTextSelection.TextRange range)
    {
        var markdown = RangeMarkdown(range, escapeDollars: false);
        return MarkdownClipboardFormatter.ReadsMath(markdown) ? RangeMarkdown(range, escapeDollars: true) : markdown;
    }

    private static string RangeMarkdown(StrataTextSelection.TextRange range, bool escapeDollars)
    {
        if (range.Block.FindAncestorOfType<StrataCodeBlock>() is { } code)
            return CodeBlock(range.Text, code.Language);
        if (range.Block.Inlines is not { Count: > 0 } inlines)
            return EscapeSelection(range.Text, isLabel: false, escapeDollars);

        var result = new StringBuilder();
        var start = Math.Min(range.Start, range.End);
        var end = Math.Max(range.Start, range.End);
        var offset = 0;
        var markdown = range.Block.FindAncestorOfType<StrataMarkdown>();
        foreach (var inline in inlines)
        {
            var text = inline switch
            {
                StrataMarkdown.TaskMarkerRun marker => marker.Glyph,
                Run run => run.Text ?? "",
                LineBreak => Environment.NewLine,
                _ => "\uFFFC"
            };
            var from = Math.Max(0, start - offset);
            var to = Math.Min(text.Length, end - offset);
            offset += text.Length;
            if (to <= from)
                continue;
            if (inline is StrataMarkdown.InlineMathContainer math)
            {
                result.Append(math.SourceMarkdown);
                continue;
            }
            var selected = StrataTextSelection.CleanSelectionText(text[from..to]);
            if (selected.Length == 0)
                continue;
            if (inline is StrataMarkdown.TaskMarkerRun)
            {
                // Read back as markdown's task syntax below.
                result.Append(selected);
                continue;
            }
            if (inline is StrataMarkdown.CitationRun { FootnoteId: { } footnote } footnoteChip)
            {
                result.Append(footnoteChip.IsFootnoteLabel ? $"[^{footnote}]:" : $"[^{footnote}]");
                continue;
            }
            var target = inline is Run link ? markdown?.GetLinkTarget(link) : null;
            if (inline is StrataMarkdown.InlineCodeRun)
            {
                // The code block of a quote ends with the line break before its closing fence.
                var isBlock = StrataTextSelection.CleanSelectionText(text).TrimEnd(' ').EndsWith('\n');
                var lines = selected.Trim('\n');
                selected = isBlock && lines.Contains('\n') ? $"\n{CodeBlock(lines)}\n" : CodeSpan(selected);
            }
            else if (inline is StrataMarkdown.CitationRun citation)
                selected = citation.Label;
            else if (inline is StrataMarkdown.AppLinkRun appLink)
                selected = EscapeSelection(appLink.Label, isLabel: target is not null, escapeDollars);
            else
            {
                selected = EscapeSelection(selected, isLabel: target is not null, escapeDollars);
                if (inline.FontWeight >= FontWeight.SemiBold)
                    selected = "**" + selected + "**";
                if (inline.FontStyle == FontStyle.Italic)
                    selected = "*" + selected + "*";
                if (inline.TextDecorations?.Contains(TextDecorations.Strikethrough[0]) == true)
                    selected = "~~" + selected + "~~";
            }
            if (target is not null)
                selected = $"[{selected}]({target.Replace("(", "%28").Replace(")", "%29")})";
            result.Append(selected);
        }
        var part = result.ToString();
        part = Regex.Replace(part, @"(?m)^(\s*)• ", "$1- ");
        part = Regex.Replace(part, @"(?m)^(\s*)☐ ", "$1- [ ] ");
        part = Regex.Replace(part, @"(?m)^(\s*)☑ ", "$1- [x] ");
        return part;
    }

    private static string CodeBlock(string code, string? language = null)
    {
        var fence = code.Contains("```", StringComparison.Ordinal) ? "````" : "```";
        return $"{fence}{language}\n{code}\n{fence}";
    }

    /// <summary>Writes code between more backticks when it holds some itself.</summary>
    private static string CodeSpan(string code)
    {
        var fence = code.StartsWith('`') || code.EndsWith('`') ? 2 : 1;
        while (Regex.IsMatch(code, $"(?<!`)`{{{fence}}}(?!`)"))
            fence++;
        var backticks = new string('`', fence);
        return fence > 1 ? $"{backticks} {code} {backticks}" : backticks + code + backticks;
    }

    private static string EscapeSelection(string text, bool isLabel, bool escapeDollars) =>
        MarkdownClipboardFormatter.AddBackslashes(
            MarkdownClipboardFormatter.EscapeWords(text, isLabel, escapeDollars), "~");
}
