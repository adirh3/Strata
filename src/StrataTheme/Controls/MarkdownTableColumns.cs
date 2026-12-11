using System;
using System.Collections.Generic;

namespace StrataTheme.Controls;

/// <summary>
/// Sizes a touch table's columns from what they hold. Columns that fit on one line keep that width, so a column of
/// numbers or dates never takes a share of the screen it doesn't need. When the table is wider than its room, columns
/// of words give way first, down to a measure they still read at and never breaking a word that fits a comfortable
/// line; a table that can't keep every column at that measure scrolls sideways instead, each column as wide as its
/// content up to a comfortable line.
/// </summary>
internal static class MarkdownTableColumns
{
    // A column of words gives way until its longest text runs to about this many lines...
    private const double SqueezedLines = 3;

    // ...but never below about seven characters a line, nor a text-heavy column below about sixteen.
    private const double NarrowestEms = 4;
    private const double ReadableEms = 9;

    // A scrolling table's columns wrap at a comfortable line, and leave the next column room to show.
    private const double WidestEms = 24;
    private const double WidestShare = 0.72;

    /// <summary>How a table's columns are laid out for the width it has.</summary>
    /// <param name="Widths">Each column's width, its cells' padding and rules included.</param>
    /// <param name="Scrolls">Whether the columns are wider than the table, which then scrolls sideways.</param>
    internal readonly record struct Layout(double[] Widths, bool Scrolls);

    /// <summary>Lays out the columns for the width the table has.</summary>
    /// <param name="cellWidths">Each column's widest cell, its text on one line, padding and rules included.</param>
    /// <param name="textWidths">The width of each column's longest text on one line.</param>
    /// <param name="wordWidths">
    /// Each column's widest cell with its text broken at every opportunity, which squeezing it to fit must never go
    /// below; null where the cells fit on one line, as they need not be squeezed.
    /// </param>
    /// <param name="width">The width the columns have; infinite where the table may take what it needs.</param>
    /// <param name="fontSize">The size the cells' text is set in.</param>
    internal static Layout Arrange(
        IReadOnlyList<double> cellWidths,
        IReadOnlyList<double> textWidths,
        IReadOnlyList<double>? wordWidths,
        double width,
        double fontSize)
    {
        var count = cellWidths.Count;
        var widths = new double[count];
        if (count == 0)
            return new Layout(widths, Scrolls: false);

        var limits = new double[count];
        var floors = new double[count];
        var natural = 0d;
        var narrowest = 0d;
        for (var column = 0; column < count; column++)
        {
            var cell = cellWidths[column];
            var chrome = Math.Max(0, cell - textWidths[column]);
            var floorText = Math.Clamp(textWidths[column] / SqueezedLines, NarrowestEms * fontSize, ReadableEms * fontSize);
            var readable = Math.Min(cell, floorText + chrome);
            // A scrolling table wraps a column at a comfortable line, leaving the next column room to show; a word
            // longer than that breaks there in any case, so it never holds the table back from fitting.
            limits[column] = Math.Max(readable, Math.Min(width * WidestShare, WidestEms * fontSize + chrome));
            floors[column] = Math.Min(cell, Math.Max(readable, Math.Min(wordWidths?[column] ?? 0, limits[column])));
            natural += cell;
            narrowest += floors[column];
        }

        if (!double.IsFinite(width))
        {
            for (var column = 0; column < count; column++)
                widths[column] = Math.Min(cellWidths[column], limits[column]);
            return new Layout(widths, Scrolls: false);
        }

        if (natural <= width)
        {
            // Every cell fits on one line: the columns share the room left over evenly.
            var share = (width - natural) / count;
            for (var column = 0; column < count; column++)
                widths[column] = cellWidths[column] + share;
            return new Layout(widths, Scrolls: false);
        }

        if (narrowest <= width)
        {
            // Columns of words give way, each the same share of what it would take beyond its narrowest.
            var share = (width - narrowest) / (natural - narrowest);
            for (var column = 0; column < count; column++)
                widths[column] = floors[column] + (cellWidths[column] - floors[column]) * share;
            return new Layout(widths, Scrolls: false);
        }

        // Each column's floor is no wider than its limit, so these columns are always wider than the table.
        for (var column = 0; column < count; column++)
            widths[column] = Math.Min(cellWidths[column], limits[column]);

        return new Layout(widths, Scrolls: true);
    }
}
