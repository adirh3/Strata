using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Rendering;
using Avalonia.Utilities;

namespace StrataTheme.Controls;

public partial class StrataMarkdown
{
    private TaskMarkerBrushes? _taskMarkerBrushes;
    private IBrush? _taskDoneBrush;
    private TextDecorationCollection? _taskDoneDecorations;

    /// <summary>The checkbox before a task item's text, done or not.</summary>
    private TaskMarkerRun CreateTaskMarker(bool isChecked) =>
        new(isChecked, _taskMarkerBrushes ??= ResolveTaskMarkerBrushes());

    /// <summary>Fills a task item's text block: its checkbox, then its text, struck through and quieter once done.</summary>
    private bool PopulateTaskItem(SelectableTextBlock textBlock, string text, bool isChecked)
    {
        var inlines = new InlineCollection { CreateTaskMarker(isChecked) };
        var hasLinks = AppendFormattedInlines(textBlock, inlines, text, null, forceInlines: true);
        if (isChecked)
            MarkTaskDone(inlines, 1);
        ApplyFormattedInlines(textBlock, inlines, textBlock.FontSize * TextLineHeightRatio);
        return hasLinks;
    }

    /// <summary>
    /// A done item's text, from <paramref name="start"/> on, is struck through (code keeps its own look) and takes
    /// the quiet text colour unless it has a colour of its own, as a link does. Its checkbox is left as it is.
    /// </summary>
    private void MarkTaskDone(InlineCollection inlines, int start)
    {
        var done = _taskDoneBrush ??= ResolveApplicationBrush("Brush.TextTertiary", Color.FromArgb(150, 128, 128, 128));
        // Its own line, made on this control's thread: Avalonia's shared TextDecorations belong to whichever UI
        // thread touched them first, so another thread drawing them would fail.
        var struck = _taskDoneDecorations ??= new TextDecorationCollection
        {
            new TextDecoration { Location = TextDecorationLocation.Strikethrough }
        };
        for (var index = start; index < inlines.Count; index++)
        {
            if (inlines[index] is InlineMathContainer math)
            {
                math.SetForeground(done);
                continue;
            }
            if (inlines[index] is not Run run || run is TaskMarkerRun)
                continue;
            // Text struck by its own ~~ keeps markdown's decoration, which copying reads back as ~~.
            if (run is not InlineCodeRun && run.TextDecorations != TextDecorations.Strikethrough)
                run.TextDecorations = struck;
            if (!run.IsSet(TextElement.ForegroundProperty))
                run.Foreground = done;
        }
    }

    private static TaskMarkerBrushes ResolveTaskMarkerBrushes() => new(
        ResolveApplicationBrush("Brush.ControlDefault", Colors.Transparent),
        ResolveApplicationBrush("Brush.BorderStrong", Color.FromArgb(150, 128, 128, 128)),
        ResolveApplicationBrush("Brush.AccentGradient", Color.Parse("#4F46E5")),
        ResolveApplicationBrush("Brush.AccentDefault", Color.Parse("#4F46E5")),
        ResolveApplicationBrush("Brush.TextOnAccent", Colors.White));

    private static IBrush ResolveApplicationBrush(string key, Color fallback) =>
        TryGetApplicationResource(key, out var resource) && resource is IBrush brush
            ? brush
            : new SolidColorBrush(fallback);

    /// <summary>
    /// The text a selection of <paramref name="inlines"/> reads as: their text, with each task checkbox read back
    /// as ☐ or ☑, which takes the same room, so selection offsets still line up.
    /// </summary>
    internal static string GetSelectionText(InlineCollection inlines)
    {
        var text = inlines.Text ?? "";
        char[]? mapped = null;
        var offset = 0;
        foreach (var inline in inlines)
        {
            if (inline is TaskMarkerRun marker
                && string.CompareOrdinal(text, offset, TaskMarkerRun.Marker, 0, TaskMarkerRun.Marker.Length) == 0)
            {
                mapped ??= text.ToCharArray();
                marker.Glyph.CopyTo(0, mapped, offset, marker.Glyph.Length);
            }
            offset += inline switch
            {
                Run run => run.Text?.Length ?? 0,
                LineBreak => Environment.NewLine.Length,
                _ => 1,
            };
        }
        return mapped is null ? text : new string(mapped);
    }

    /// <summary>The theme's colours for task checkboxes, as Strata's own checkbox wears them.</summary>
    internal sealed record TaskMarkerBrushes(IBrush Box, IBrush Border, IBrush DoneBox, IBrush DoneBorder, IBrush Check);

    /// <summary>
    /// A markdown text block, styled as any other. Assistive technology reads a text's inlines, where a task's
    /// checkbox is only room, so this one reads each checkbox as ☐ or ☑, as a selection does.
    /// </summary>
    internal class MarkdownTextBlock : SelectableTextBlock
    {
        protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

        protected override AutomationPeer OnCreateAutomationPeer() => new TaskAwarePeer(this);

        /// <summary>
        /// Measures the text for whole pixels, and tells its formulas about the text around them, for the ones too wide
        /// for a line of it.
        /// </summary>
        protected override Size MeasureOverride(Size availableSize)
        {
            // A table rounds its columns to whole pixels once they're measured. A text that needed the rest of a pixel
            // would then wrap onto a line there's no height for, and its last words or formula would disappear.
            var scale = LayoutHelper.GetLayoutScale(this);
            availableSize = availableSize.WithWidth(Math.Floor(availableSize.Width * scale + 0.001) / scale);

            if (Inlines is { } inlines)
            {
                var lineWidth = availableSize.Deflate(Padding).Width;
                for (var index = 0; index < inlines.Count; index++)
                    if (inlines[index] is InlineMathContainer math)
                        math.SetTextAround(lineWidth, TextWrapping, FlowDirection, PunctuationAfter(inlines, index));
            }

            return base.MeasureOverride(availableSize);
        }

        /// <summary>
        /// The punctuation right after a formula. There's none to keep next to it when something touches its other side,
        /// such as an opening bracket: the room left for the one would take the other.
        /// </summary>
        private static string PunctuationAfter(InlineCollection inlines, int index)
        {
            if (index > 0 && inlines[index - 1] is Run { Text: [.., var before] } && !char.IsWhiteSpace(before))
                return string.Empty;
            if (index + 1 >= inlines.Count || inlines[index + 1] is not Run { Text: { } after })
                return string.Empty;
            var length = 0;
            while (length < after.Length && char.IsPunctuation(after[length]))
                length++;
            return after[..length];
        }

        /// <summary>
        /// Selected text only takes the selection's colour. Avalonia also lays it out at the block's own size and
        /// without its decorations, so a heading in one block with the text below it shrank as it was selected.
        /// A text with a formula taller than its lines has each line as tall as what's on it.
        /// </summary>
        protected override TextLayout CreateTextLayout(string? text)
        {
            var start = Math.Min(SelectionStart, SelectionEnd);
            var end = Math.Max(SelectionStart, SelectionEnd);
            if (Inlines is not { Count: > 0 } inlines)
                return base.CreateTextLayout(text);

            var foreground = start == end ? null : SelectionForegroundBrush;
            var hasTallFormula = !double.IsNaN(LineHeight) && HasTallFormula(inlines);
            if (foreground is null && !hasTallFormula)
                return base.CreateTextLayout(text);

            var selected = new List<ValueSpan<TextRunProperties>>();
            var offset = 0;
            foreach (var run in _textRuns!)
            {
                var from = Math.Max(start, offset);
                offset += run.Length;
                var length = Math.Min(end, offset) - from;
                if (foreground is not null && length > 0 && run.Properties is { } look)
                {
                    selected.Add(new(from, length, new GenericTextRunProperties(
                        look.Typeface, look.FontRenderingEmSize, look.TextDecorations, foreground,
                        baselineAlignment: look.BaselineAlignment, fontFeatures: look.FontFeatures)));
                }
            }

            // Lines are no shorter than the paragraph's own font, even without a word in it: at the size whose lines
            // are as tall as the block's, only the lines with a tall formula grow.
            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch, FontVariations);
            var fontSize = FontSize;
            var lineHeight = LineHeight;
            if (hasTallFormula)
            {
                fontSize *= Math.Max(1, lineHeight / new TextMetrics(typeface.GlyphTypeface, fontSize).LineHeight);
                lineHeight = double.NaN;
            }

            var paragraph = new GenericTextParagraphProperties(
                FlowDirection, TextAlignment, firstLineInParagraph: true, alwaysCollapsible: false,
                new GenericTextRunProperties(
                    typeface, fontSize, TextDecorations, Foreground, fontFeatures: FontFeatures),
                TextWrapping, lineHeight, 0, LetterSpacing);
            var max = GetMaxSizeFromConstraint();
            return new TextLayout(
                new InlinesTextSource(_textRuns!, selected), paragraph, TextTrimming, max.Width, max.Height, MaxLines);
        }

        private sealed class TaskAwarePeer(MarkdownTextBlock owner) : TextBlockAutomationPeer(owner)
        {
            protected override string? GetNameCore()
            {
                if (owner.Inlines is not { } inlines)
                    return base.GetNameCore();
                if (HasInlineMath(inlines))
                    return GetSelectedInlineText(inlines, 0, int.MaxValue);
                return HasTaskMarker(inlines) ? GetSelectionText(inlines) : base.GetNameCore();
            }

            private static bool HasTaskMarker(InlineCollection inlines)
            {
                foreach (var inline in inlines)
                    if (inline is TaskMarkerRun)
                        return true;
                return false;
            }
        }
    }

    /// <summary>
    /// A markdown text block selected by a long press: a finger anywhere on it, between its lines or past a short
    /// line's end, means its words, where only the glyphs take a mouse.
    /// </summary>
    internal sealed class TouchMarkdownTextBlock : MarkdownTextBlock, ICustomHitTest
    {
        public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);
    }

    /// <summary>
    /// A task item's checkbox: an em space the width of the box, which <see cref="InlineCodeLayer"/> draws as a
    /// Strata checkbox behind the line, on its baseline. Whitespace never draws, not even in the selection colour,
    /// and a selection reads it back as ☐ or ☑, so copying keeps the task's state.
    /// </summary>
    internal sealed class TaskMarkerRun : Run
    {
        internal const string Marker = "\u2003 ";

        public TaskMarkerRun(bool isChecked, TaskMarkerBrushes brushes) : base(Marker)
        {
            IsChecked = isChecked;
            Brushes = brushes;
        }

        public bool IsChecked { get; }

        public TaskMarkerBrushes Brushes { get; }

        /// <summary>The character it stands for, in the room it takes.</summary>
        public string Glyph => IsChecked ? "☑ " : "☐ ";
    }

    /// <summary>
    /// Draws a task's checkbox in the box of its em space: a rounded square sitting on the line like a capital,
    /// filled with the accent and ticked once done. <paramref name="mirrored"/> keeps the tick pointing the same
    /// way on screen when the text is drawn mirrored, as right-to-left text inside a left-to-right host is.
    /// </summary>
    internal static void DrawTaskBox(DrawingContext context, Rect space, double baseline, double fontSize,
        TaskMarkerRun marker, bool mirrored)
    {
        var size = Math.Round(fontSize * 0.88);
        var box = new Rect(
            space.X + (space.Width - size) / 2,
            baseline - fontSize * 0.34 - size / 2,
            size,
            size);
        var radius = Math.Max(3, size * 0.27);
        var brushes = marker.Brushes;
        if (!marker.IsChecked)
        {
            context.DrawRectangle(brushes.Box, new Pen(brushes.Border, 1), box.Deflate(0.5), radius, radius);
            return;
        }

        context.DrawRectangle(brushes.DoneBox, new Pen(brushes.DoneBorder, 1), box.Deflate(0.5), radius, radius);

        // Strata's checkbox tick (M1,4.5 L4.5,8 L11,1), at the same share of the box.
        var width = size * 0.58;
        var height = width * 0.7;
        var left = box.X + (size - width) / 2;
        var top = box.Y + (size - height) / 2 + size * 0.02;
        Point At(double x, double y)
        {
            var point = new Point(left + x * width, top + y * height);
            return mirrored ? new Point(box.X * 2 + size - point.X, point.Y) : point;
        }

        var tick = new StreamGeometry();
        using (var geometry = tick.Open())
        {
            geometry.BeginFigure(At(0, 0.5), false);
            geometry.LineTo(At(0.35, 1));
            geometry.LineTo(At(1, 0));
            geometry.EndFigure(false);
        }
        context.DrawGeometry(null,
            new Pen(brushes.Check, Math.Max(1.4, size * 0.12), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round),
            tick);
    }
}
