using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Media.TextFormatting;

namespace StrataTheme.Controls;

/// <summary>
/// TeX box-model layout and Avalonia <see cref="DrawingContext"/> rendering engine for parsed
/// <see cref="MathNode"/> trees. Zero external dependencies, zero reflection, AOT/trimming safe.
/// </summary>
internal static class MathLayoutEngine
{
    private static readonly FontFamily MathSerifFont =
        new("Georgia, Times New Roman, Cambria Math, serif");

    private static readonly FontFamily MathMonoFont =
        new("Cascadia Mono, Consolas, Courier New, monospace");

    // Georgia's usual digits are shaped like small letters: its 0 reads as an o, and its 3 drops below the line.
    private static readonly OpenTypeTag LiningDigits = OpenTypeTag.Parse("lnum");
    private static readonly FontFeatureCollection MathFontFeatures = new() { FontFeature.Parse("lnum") };

    private static readonly Dictionary<string, Color> NamedLatexColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["red"] = Color.FromRgb(0xDC, 0x26, 0x26),
        ["blue"] = Color.FromRgb(0x25, 0x63, 0xEB),
        ["green"] = Color.FromRgb(0x16, 0xA3, 0x4A),
        ["orange"] = Color.FromRgb(0xEA, 0x58, 0x0C),
        ["purple"] = Color.FromRgb(0x93, 0x33, 0xEA),
        ["violet"] = Color.FromRgb(0x7C, 0x3A, 0xED),
        ["teal"] = Color.FromRgb(0x0D, 0x94, 0x88),
        ["cyan"] = Color.FromRgb(0x08, 0x91, 0xB2),
        ["magenta"] = Color.FromRgb(0xC0, 0x26, 0xD3),
        ["pink"] = Color.FromRgb(0xDB, 0x27, 0x77),
        ["yellow"] = Color.FromRgb(0xCA, 0x8A, 0x04),
        ["amber"] = Color.FromRgb(0xD9, 0x77, 0x06),
        ["brown"] = Color.FromRgb(0x92, 0x40, 0x0E),
        ["olive"] = Color.FromRgb(0x65, 0xA3, 0x0D),
        ["gray"] = Color.FromRgb(0x6B, 0x72, 0x80),
        ["grey"] = Color.FromRgb(0x6B, 0x72, 0x80),
        ["black"] = Color.FromRgb(0x11, 0x18, 0x27),
        ["white"] = Color.FromRgb(0xF9, 0xFA, 0xFB),
    };

    /// <summary>Base class for a positioned TeX layout box whose vertical origin is the math baseline.</summary>
    internal abstract class MathBox
    {
        public double Width { get; protected set; }
        public double Ascent { get; protected set; }
        public double Descent { get; protected set; }
        public double Height => Ascent + Descent;

        /// <summary>Draws the box with its left edge at <paramref name="originX"/> and math baseline at <paramref name="baselineY"/>.</summary>
        public abstract void Draw(DrawingContext ctx, double originX, double baselineY);

        /// <summary>
        /// Splits the box into lines of at most <paramref name="width"/>, where it has places to end one. A part
        /// without any keeps its width, so a line can still be wider.
        /// </summary>
        public virtual IReadOnlyList<MathBox> BreakLines(double width) => [this];
    }

    /// <summary>A box placed in a row. A line can end just before it when it follows an operator or a relation.</summary>
    private readonly record struct RowItem(MathBox Box, double X, bool CanStartLine = false);

    internal readonly record struct LayoutContext(
        double BaseFontSize,
        MathStyleLevel Style,
        MathFontStyle FontStyle,
        IBrush Foreground,
        FontFamily TextFontFamily)
    {
        public double FontSize => Style switch
        {
            MathStyleLevel.Display => BaseFontSize,
            MathStyleLevel.Text => BaseFontSize,
            MathStyleLevel.Script => Math.Max(8.5, BaseFontSize * 0.72),
            MathStyleLevel.ScriptScript => Math.Max(7.5, BaseFontSize * 0.56),
            _ => BaseFontSize
        };

        /// <summary>Vertical distance from math baseline up to the math axis (center of +, -, =, fraction rule).</summary>
        public double AxisHeight => FontSize * 0.28;

        public double RuleThickness => Math.Max(1.0, FontSize * 0.064);

        public LayoutContext ForScript() => this with
        {
            Style = Style switch
            {
                MathStyleLevel.Display or MathStyleLevel.Text => MathStyleLevel.Script,
                _ => MathStyleLevel.ScriptScript
            }
        };

        public LayoutContext ForFractionPart(MathFractionStyle fracStyle)
        {
            var effective = fracStyle switch
            {
                MathFractionStyle.Display => MathStyleLevel.Display,
                MathFractionStyle.Text => MathStyleLevel.Text,
                _ => Style
            };

            return this with
            {
                Style = effective switch
                {
                    MathStyleLevel.Display => MathStyleLevel.Text,
                    MathStyleLevel.Text => MathStyleLevel.Script,
                    _ => MathStyleLevel.ScriptScript
                }
            };
        }
    }

    /// <summary>Builds a renderable <see cref="MathBox"/> tree for a parsed <see cref="MathNode"/>.</summary>
    public static MathBox Layout(
        MathNode node,
        double fontSize,
        bool displayMode,
        IBrush foreground,
        FontFamily? textFontFamily = null)
    {
        var ctx = new LayoutContext(
            BaseFontSize: Math.Max(8.0, fontSize),
            Style: displayMode ? MathStyleLevel.Display : MathStyleLevel.Text,
            FontStyle: MathFontStyle.Default,
            Foreground: foreground,
            TextFontFamily: textFontFamily ?? FontFamily.Default);

        return LayoutNode(node, ctx);
    }

    /// <summary>
    /// Stacks the lines of a formula like the lines of the text it's in, which rise to
    /// <paramref name="textAscent"/> and drop to <paramref name="textDescent"/>, with a little space between tall ones.
    /// The last line has a side of its own, so that it can end next to the text after it.
    /// </summary>
    public static MathBox StackLines(
        IReadOnlyList<MathBox> lines,
        double width,
        double textAscent,
        double textDescent,
        bool alignRight,
        bool alignLastRight) =>
        new LinesMathBox(lines, width, textAscent, textDescent, alignRight, alignLastRight);

    /// <summary>Lays out a formula's LaTeX itself, over as many lines as <paramref name="width"/> takes.</summary>
    public static MathBox LayoutSource(string latex, double fontSize, IBrush foreground, double width, double lineHeight) =>
        new SourceMathBox(new TextLayout(
            latex.ReplaceLineEndings(" "),
            new Typeface(MathMonoFont),
            fontSize,
            foreground,
            textWrapping: TextWrapping.Wrap,
            maxWidth: width,
            lineHeight: lineHeight));

    private static MathBox LayoutNode(MathNode node, LayoutContext ctx) => node switch
    {
        MathRowNode row => LayoutRow(row, ctx),
        MathTextNode text => LayoutText(text, ctx),
        MathScriptNode script => LayoutScript(script, ctx),
        MathFractionNode frac => LayoutFraction(frac, ctx),
        MathSqrtNode sqrt => LayoutSqrt(sqrt, ctx),
        MathBigOpNode bigOp => LayoutBigOp(bigOp, ctx),
        MathDelimitedNode delim => LayoutDelimited(delim, ctx),
        MathMatrixNode matrix => LayoutMatrix(matrix, ctx),
        MathAccentNode accent => LayoutAccent(accent, ctx),
        MathSpaceNode space => new SpaceMathBox(space.EmWidth * ctx.FontSize),
        MathPhantomNode phantom => LayoutPhantom(phantom, ctx),
        MathColorNode color => LayoutColor(color, ctx),
        MathBoxedNode boxed => LayoutBoxed(boxed, ctx),
        MathStyleNode style => LayoutStyle(style, ctx),
        MathStackNode stack => LayoutStack(stack, ctx),
        _ => EmptyMathBox.Instance
    };

    private static MathBox LayoutRow(MathRowNode row, LayoutContext ctx)
    {
        if (row.Children.Count == 0)
            return EmptyMathBox.Instance;

        if (row.Children.Count == 1)
            return LayoutNode(row.Children[0], ctx);

        var items = new List<RowItem>(row.Children.Count);
        double cursorX = 0;
        double maxAscent = 0;
        double maxDescent = 0;

        MathAtomKind? prevKind = null;
        bool isCompact = ctx.Style is MathStyleLevel.Script or MathStyleLevel.ScriptScript;
        double em = ctx.FontSize;

        for (int i = 0; i < row.Children.Count; i++)
        {
            var child = row.Children[i];
            var kind = GetLeadingAtomKind(child);

            // Detect unary +/- (at start of row or after Open/BinaryOp/Relation/Punctuation)
            bool isUnarySign = kind == MathAtomKind.BinaryOp &&
                (prevKind is null || prevKind is MathAtomKind.Open or MathAtomKind.BinaryOp
                    or MathAtomKind.Relation or MathAtomKind.Punctuation);

            if (isUnarySign)
                kind = MathAtomKind.Ordinary;

            if (prevKind is not null)
            {
                double gap = ComputeAtomSpacing(prevKind.Value, kind, em, isCompact);
                cursorX += gap;
            }

            var box = LayoutNode(child, ctx);
            if (box is SpaceMathBox)
            {
                cursorX = Math.Max(0, cursorX + box.Width);
                // Spaces don't reset binary/unary context like operators do
                continue;
            }

            // Where TeX ends a line of inline math: after a binary operator or a relation, but not between two relations
            bool canStartLine = prevKind is MathAtomKind.BinaryOp or MathAtomKind.Relation && kind != MathAtomKind.Relation;
            items.Add(new RowItem(box, cursorX, canStartLine));
            cursorX += box.Width;
            if (box.Ascent > maxAscent) maxAscent = box.Ascent;
            if (box.Descent > maxDescent) maxDescent = box.Descent;

            // Nothing separates a sign from its number, but a group that starts with one ends like any other
            var trailingKind = GetTrailingAtomKind(child);
            prevKind = isUnarySign && trailingKind == MathAtomKind.BinaryOp ? MathAtomKind.Open : trailingKind;
        }

        return new HorizontalMathBox(items, Math.Max(0, cursorX), maxAscent, maxDescent);
    }

    private static MathBox LayoutText(MathTextNode node, LayoutContext ctx)
    {
        if (string.IsNullOrEmpty(node.Text))
            return EmptyMathBox.Instance;

        var effectiveFontStyle = node.FontStyle != MathFontStyle.Default
            ? node.FontStyle
            : ctx.FontStyle;

        string displayText = ApplyUnicodeMathAlphabet(node.Text, effectiveFontStyle);
        double size = ctx.FontSize * node.Scale;

        var (fontFamily, fontWeight, fontStyle) = ResolveTypeface(node.Kind, effectiveFontStyle, ctx.TextFontFamily);
        var typeface = new Typeface(fontFamily, fontStyle, fontWeight);

        var formatted = new FormattedText(
            displayText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            size,
            ctx.Foreground);
        formatted.SetFontFeatures(MathFontFeatures);

        var (visualAscent, visualDescent) = EstimateVisualMetrics(displayText, node.Kind, typeface, size, formatted);

        // Italic math glyphs can slightly overhang on the right; give a subtle pad when italic
        double width = formatted.WidthIncludingTrailingWhitespace;
        if (fontStyle == FontStyle.Italic && node.Kind == MathAtomKind.Variable && displayText.Length == 1)
            width += size * 0.04;

        // Tall scaled delimiters (\big(, \Big[, etc.) center around the math axis
        double yAdjust = 0;
        if (node.Scale > 1.05)
        {
            double naturalMid = (visualAscent - visualDescent) * 0.5;
            double desiredMid = ctx.AxisHeight;
            yAdjust = naturalMid - desiredMid;
            visualAscent -= yAdjust;
            visualDescent += yAdjust;
        }

        return new GlyphMathBox(formatted, width, visualAscent, visualDescent, yAdjust);
    }

    private static MathBox LayoutScript(MathScriptNode node, LayoutContext ctx)
    {
        var baseBox = LayoutNode(node.Base, ctx);
        var scriptCtx = ctx.ForScript();
        var supBox = node.Superscript is not null ? LayoutNode(node.Superscript, scriptCtx) : null;
        var subBox = node.Subscript is not null ? LayoutNode(node.Subscript, scriptCtx) : null;

        double fs = ctx.FontSize;
        double rule = ctx.RuleThickness;

        // Subtle italic correction: superscript shifts slightly right of tall italic bases, subscript tucks closer
        bool italicBase = IsItalicVariableNode(node.Base);
        double supXOffset = italicBase ? fs * 0.05 : fs * 0.02;
        double subXOffset = italicBase ? -fs * 0.03 : fs * 0.02;

        // Base shift values following TeX rules (Rule 18)
        double supShift = 0;
        double subShift = 0;

        if (supBox is not null)
        {
            double minSupShift = ctx.Style == MathStyleLevel.Display ? fs * 0.44 : fs * 0.39;
            supShift = Math.Max(minSupShift, baseBox.Ascent - scriptCtx.FontSize * 0.34);
            // Ensure superscript's own descender stays above baseline + small fraction
            supShift = Math.Max(supShift, supBox.Descent + fs * 0.14);
        }

        if (subBox is not null)
        {
            double minSubShift = supBox is not null ? fs * 0.27 : fs * 0.21;
            subShift = Math.Max(minSubShift, baseBox.Descent + scriptCtx.FontSize * 0.20);
            // Ensure subscript's top stays below top of x-height
            subShift = Math.Max(subShift, subBox.Ascent - fs * 0.44);
        }

        // Prevent vertical overlap when BOTH superscript and subscript are present (e.g. \sigma^2_Q)
        if (supBox is not null && subBox is not null)
        {
            double supBottom = supShift - supBox.Descent; // positive = above baseline
            double subTop = -subShift + subBox.Ascent;    // positive = above baseline
            double minClearance = Math.Max(1.5, rule * 2.4);
            double gap = supBottom - subTop;
            if (gap < minClearance)
            {
                double delta = minClearance - gap;
                supShift += delta * 0.55;
                subShift += delta * 0.45;
            }
        }

        double scriptsStartX = baseBox.Width;
        double supX = Math.Max(baseBox.Width * 0.85, scriptsStartX + supXOffset);
        double subX = Math.Max(baseBox.Width * 0.80, scriptsStartX + subXOffset);

        double rightEdge = baseBox.Width;
        if (supBox is not null) rightEdge = Math.Max(rightEdge, supX + supBox.Width);
        if (subBox is not null) rightEdge = Math.Max(rightEdge, subX + subBox.Width);
        double totalWidth = rightEdge + fs * 0.04;

        double totalAscent = baseBox.Ascent;
        if (supBox is not null) totalAscent = Math.Max(totalAscent, supShift + supBox.Ascent);

        double totalDescent = baseBox.Descent;
        if (subBox is not null) totalDescent = Math.Max(totalDescent, subShift + subBox.Descent);

        return new ScriptMathBox(baseBox, supBox, subBox, supX, supShift, subX, subShift, totalWidth, totalAscent, totalDescent);
    }

    private static MathBox LayoutFraction(MathFractionNode node, LayoutContext ctx)
    {
        var partCtx = ctx.ForFractionPart(node.Style);
        var numBox = LayoutNode(node.Numerator, partCtx);
        var denBox = LayoutNode(node.Denominator, partCtx);

        double fs = ctx.FontSize;
        double axis = ctx.AxisHeight;
        double rule = node.HasRule ? ctx.RuleThickness : 0;

        bool displayFrac = node.Style == MathFractionStyle.Display ||
            (node.Style == MathFractionStyle.Auto && ctx.Style == MathStyleLevel.Display);

        double gap = displayFrac
            ? Math.Max(2.4, fs * 0.17)
            : Math.Max(1.6, fs * 0.12);

        double sidePad = fs * 0.12;
        double innerWidth = Math.Max(numBox.Width, denBox.Width) + sidePad * 2;

        // Rule sits centered on the math axis (y = baselineY - axis)
        double numShiftUp = axis + rule * 0.5 + gap + numBox.Descent;
        double denShiftDown = -axis + rule * 0.5 + gap + denBox.Ascent;

        double ascent = numShiftUp + numBox.Ascent;
        double descent = Math.Max(0, denShiftDown + denBox.Descent);

        double outerPad = fs * 0.08;
        MathBox fracBox = new FractionMathBox(
            numBox,
            denBox,
            ctx.Foreground,
            rule,
            axis,
            numShiftUp,
            denShiftDown,
            outerPad,
            innerWidth,
            ascent,
            descent);

        if (!string.IsNullOrEmpty(node.LeftDelimiter) || !string.IsNullOrEmpty(node.RightDelimiter))
        {
            return WrapWithDelimiters(
                fracBox,
                node.LeftDelimiter ?? ".",
                node.RightDelimiter ?? ".",
                ctx);
        }

        return fracBox;
    }

    private static MathBox LayoutSqrt(MathSqrtNode node, LayoutContext ctx)
    {
        var radicandBox = LayoutNode(node.Radicand, ctx);
        MathBox? indexBox = node.Index is not null
            ? LayoutNode(node.Index, ctx with { Style = MathStyleLevel.ScriptScript })
            : null;

        double fs = ctx.FontSize;
        double rule = ctx.RuleThickness;

        // Clearance between top of radicand ink and the horizontal vinculum bar
        double topClearance = Math.Max(2.8, fs * 0.20);
        double vinculumTopOffset = radicandBox.Ascent + topClearance + rule;
        double bottomDepth = Math.Max(radicandBox.Descent, fs * 0.08);
        double radicalHeight = vinculumTopOffset + bottomDepth;

        // Radical check-mark width scales gracefully with height
        double radicalWidth = Math.Max(fs * 0.62, Math.Min(fs * 1.15, radicalHeight * 0.42));
        double innerLeftPad = fs * 0.07;
        double rightOverhang = fs * 0.10;

        // Optional root index (e.g. \sqrt[3]{x}) sits tucked above the left hook
        double indexLeftOffset = 0;
        double indexRaise = 0;
        double extraTopForIndex = 0;
        if (indexBox is not null)
        {
            indexRaise = Math.Max(fs * 0.32, radicalHeight * 0.42 - bottomDepth);
            double indexSpaceOnHook = radicalWidth * 0.45;
            indexLeftOffset = Math.Max(0, indexBox.Width - indexSpaceOnHook + fs * 0.04);
            double indexTop = indexRaise + indexBox.Ascent;
            if (indexTop > vinculumTopOffset)
                extraTopForIndex = indexTop - vinculumTopOffset;
        }

        double totalWidth = indexLeftOffset + radicalWidth + innerLeftPad + radicandBox.Width + rightOverhang;
        double totalAscent = vinculumTopOffset + extraTopForIndex + rule * 0.5;
        double totalDescent = bottomDepth;

        return new SqrtMathBox(
            radicandBox,
            indexBox,
            ctx.Foreground,
            rule,
            indexLeftOffset,
            indexRaise,
            radicalWidth,
            innerLeftPad,
            vinculumTopOffset,
            bottomDepth,
            totalWidth,
            totalAscent,
            totalDescent);
    }

    private static MathBox LayoutBigOp(MathBigOpNode node, LayoutContext ctx)
    {
        bool useStackedLimits = node.ForceLimits ??
            (ctx.Style == MathStyleLevel.Display && !node.IsIntegral);

        double fs = ctx.FontSize;
        double opSize = node.IsWordOperator
            ? fs
            : (ctx.Style == MathStyleLevel.Display
                ? fs * (node.IsIntegral ? 1.85 : 1.55)
                : fs * (node.IsIntegral ? 1.30 : 1.18));

        var opTypeface = node.IsWordOperator
            ? new Typeface(MathSerifFont, FontStyle.Normal, FontWeight.Normal)
            : new Typeface(MathSerifFont, FontStyle.Normal, FontWeight.Normal);

        var opFormatted = new FormattedText(
            node.Symbol,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            opTypeface,
            opSize,
            ctx.Foreground);
        opFormatted.SetFontFeatures(MathFontFeatures);

        var (opAsc, opDesc) = EstimateVisualMetrics(node.Symbol, MathAtomKind.Ordinary, opTypeface, opSize, opFormatted);
        double opWidth = opFormatted.WidthIncludingTrailingWhitespace;

        // Center large symbol operators (\sum, \prod, \int) vertically on the math axis
        double yAdjust = 0;
        if (!node.IsWordOperator)
        {
            double naturalMid = (opAsc - opDesc) * 0.5;
            yAdjust = naturalMid - ctx.AxisHeight;
            opAsc -= yAdjust;
            opDesc += yAdjust;
        }

        var opBox = new GlyphMathBox(opFormatted, opWidth, opAsc, opDesc, yAdjust);

        if (node.Lower is null && node.Upper is null)
            return opBox;

        var limitCtx = ctx.ForScript();
        var lowerBox = node.Lower is not null ? LayoutNode(node.Lower, limitCtx) : null;
        var upperBox = node.Upper is not null ? LayoutNode(node.Upper, limitCtx) : null;

        if (!useStackedLimits)
        {
            // Inline or integral side limits
            double italicSlant = node.IsIntegral ? fs * 0.14 : fs * 0.04;
            double supShift = upperBox is not null
                ? Math.Max(opBox.Ascent - limitCtx.FontSize * 0.35, fs * 0.45)
                : 0;
            double subShift = lowerBox is not null
                ? Math.Max(opBox.Descent + limitCtx.FontSize * 0.15, fs * 0.25)
                : 0;

            double supX = opBox.Width + italicSlant;
            double subX = opBox.Width + (node.IsIntegral ? -fs * 0.04 : fs * 0.03);
            double width = opBox.Width;
            if (upperBox is not null) width = Math.Max(width, supX + upperBox.Width);
            if (lowerBox is not null) width = Math.Max(width, subX + lowerBox.Width);

            double asc = upperBox is not null ? Math.Max(opBox.Ascent, supShift + upperBox.Ascent) : opBox.Ascent;
            double desc = lowerBox is not null ? Math.Max(opBox.Descent, subShift + lowerBox.Descent) : opBox.Descent;

            return new ScriptMathBox(opBox, upperBox, lowerBox, supX, supShift, subX, subShift, width + fs * 0.06, asc, desc);
        }

        // Display stacked limits directly above/below the operator
        double vGap = Math.Max(2.0, fs * 0.14);
        double totalWidth = opBox.Width;
        if (upperBox is not null) totalWidth = Math.Max(totalWidth, upperBox.Width);
        if (lowerBox is not null) totalWidth = Math.Max(totalWidth, lowerBox.Width);
        totalWidth += fs * 0.12;

        double upperShift = upperBox is not null ? opBox.Ascent + vGap + upperBox.Descent : 0;
        double lowerShift = lowerBox is not null ? opBox.Descent + vGap + lowerBox.Ascent : 0;

        double totalAscent = upperBox is not null ? upperShift + upperBox.Ascent : opBox.Ascent;
        double totalDescent = lowerBox is not null ? lowerShift + lowerBox.Descent : opBox.Descent;

        return new StackedLimitsMathBox(opBox, upperBox, lowerBox, upperShift, lowerShift, totalWidth, totalAscent, totalDescent);
    }

    private static MathBox LayoutDelimited(MathDelimitedNode node, LayoutContext ctx)
    {
        var contentBox = LayoutNode(node.Content, ctx);
        return WrapWithDelimiters(contentBox, node.LeftDelimiter, node.RightDelimiter, ctx);
    }

    private static MathBox WrapWithDelimiters(MathBox content, string leftDelim, string rightDelim, LayoutContext ctx)
    {
        double fs = ctx.FontSize;
        double axis = ctx.AxisHeight;

        // Symmetric extent above & below the math axis so matching delimiters align cleanly
        double maxHalf = Math.Max(content.Ascent - axis, content.Descent + axis);
        maxHalf = Math.Max(maxHalf, fs * 0.52);
        double targetHeight = maxHalf * 2.0 + fs * 0.10;
        double delimAscent = axis + targetHeight * 0.5;
        double delimDescent = Math.Max(0, targetHeight * 0.5 - axis);

        MathBox? leftBox = leftDelim != "." ? CreateScaledDelimiterBox(leftDelim, delimAscent, delimDescent, ctx) : null;
        MathBox? rightBox = rightDelim != "." ? CreateScaledDelimiterBox(rightDelim, delimAscent, delimDescent, ctx) : null;

        var items = new List<RowItem>(3);
        double x = 0;
        double pad = fs * 0.06;

        if (leftBox is not null)
        {
            items.Add(new RowItem(leftBox, x));
            x += leftBox.Width + pad;
        }

        items.Add(new RowItem(content, x));
        x += content.Width;

        if (rightBox is not null)
        {
            x += pad;
            items.Add(new RowItem(rightBox, x));
            x += rightBox.Width;
        }

        double asc = content.Ascent;
        double desc = content.Descent;
        if (leftBox is not null) { asc = Math.Max(asc, leftBox.Ascent); desc = Math.Max(desc, leftBox.Descent); }
        if (rightBox is not null) { asc = Math.Max(asc, rightBox.Ascent); desc = Math.Max(desc, rightBox.Descent); }

        return new HorizontalMathBox(items, x, asc, desc);
    }

    private static MathBox CreateScaledDelimiterBox(string delim, double ascent, double descent, LayoutContext ctx)
    {
        double totalHeight = ascent + descent;
        double fs = ctx.FontSize;
        double stroke = Math.Max(1.05, Math.Min(2.2, ctx.RuleThickness * 1.15));
        double width = delim switch
        {
            "(" or ")" => Math.Clamp(totalHeight * 0.20, fs * 0.34, fs * 0.72),
            "[" or "]" or "\u230A" or "\u230B" or "\u2308" or "\u2309" => Math.Clamp(totalHeight * 0.16, fs * 0.30, fs * 0.56),
            "{" or "}" => Math.Clamp(totalHeight * 0.24, fs * 0.42, fs * 0.85),
            "|" => Math.Max(fs * 0.22, stroke * 2.5),
            "\u2016" => Math.Max(fs * 0.34, stroke * 4.5),
            "\u27E8" or "\u27E9" => Math.Clamp(totalHeight * 0.22, fs * 0.36, fs * 0.75),
            "/" or "\\" => Math.Clamp(totalHeight * 0.28, fs * 0.36, fs * 0.90),
            _ => 0
        };

        // Normal single-line height, or a delimiter without a drawn shape (e.g. \uparrow): use the crisp native glyph
        if (width == 0 || totalHeight <= fs * 1.35)
            return LayoutText(new MathTextNode(delim, MathAtomKind.Ordinary), ctx);

        // Tall expression: draw crisp vector StreamGeometry delimiter
        return new VectorDelimiterMathBox(delim, width, ascent, descent, stroke, ctx.Foreground);
    }

    private static MathBox LayoutMatrix(MathMatrixNode node, LayoutContext ctx)
    {
        var cellCtx = node.IsSmall ? ctx.ForScript() : ctx;
        int rowCount = node.Rows.Count;
        int colCount = 0;
        for (int r = 0; r < rowCount; r++)
            colCount = Math.Max(colCount, node.Rows[r].Count);

        if (rowCount == 0 || colCount == 0)
            return EmptyMathBox.Instance;

        var cellBoxes = new MathBox[rowCount, colCount];
        var colWidths = new double[colCount];
        var rowAscents = new double[rowCount];
        var rowDescents = new double[rowCount];

        double fs = cellCtx.FontSize;
        double minRowAsc = fs * 0.68;
        double minRowDesc = fs * 0.22;

        for (int r = 0; r < rowCount; r++)
        {
            rowAscents[r] = minRowAsc;
            rowDescents[r] = minRowDesc;
            var row = node.Rows[r];
            for (int c = 0; c < colCount; c++)
            {
                var box = c < row.Count ? LayoutNode(row[c], cellCtx) : EmptyMathBox.Instance;
                cellBoxes[r, c] = box;
                if (box.Width > colWidths[c]) colWidths[c] = box.Width;
                if (box.Ascent > rowAscents[r]) rowAscents[r] = box.Ascent;
                if (box.Descent > rowDescents[r]) rowDescents[r] = box.Descent;
            }
        }

        bool isAligned = node.Environment is "aligned" or "align" or "align*" or "split"
            or "alignedat" or "alignat" or "alignat*" or "flalign" or "flalign*" or "eqnarray" or "eqnarray*";
        bool isCases = node.Environment is "cases" or "dcases" or "rcases";

        double colGap = isAligned ? fs * 0.18 : (isCases ? fs * 0.90 : fs * 0.72);
        double rowGap = node.IsSmall ? fs * 0.24 : fs * 0.42;

        // Each pair of columns is one equation, so the next pair needs a visible separation
        if (node.Environment is "aligned" or "align" or "align*" or "flalign" or "flalign*")
        {
            for (int c = 1; c + 1 < colCount; c += 2)
                colWidths[c] += fs * 1.5;
        }

        var rowHeights = new double[rowCount];
        for (int r = 0; r < rowCount; r++)
            rowHeights[r] = rowAscents[r] + rowDescents[r];

        var colLefts = PlaceTracks(colWidths, colGap, node.ColumnRules, out double totalWidth);
        var rowTops = PlaceTracks(rowHeights, rowGap, node.RowRules, out double totalHeight);
        double rule = ctx.RuleThickness;

        // Center matrix vertically on the math axis
        double axis = ctx.AxisHeight;
        double ascent = axis + totalHeight * 0.5;
        double descent = Math.Max(0, totalHeight * 0.5 - axis);

        MathBox gridBox = new MatrixMathBox(
            cellBoxes,
            colLefts,
            colWidths,
            rowTops,
            rowAscents,
            node.ColumnAlignments,
            PlaceRules(node.ColumnRules, colLefts, totalWidth, colGap, rule),
            PlaceRules(node.RowRules, rowTops, totalHeight, rowGap, rule),
            ctx.Foreground,
            rule,
            totalWidth,
            ascent,
            descent);

        if (!string.IsNullOrEmpty(node.LeftDelimiter) || !string.IsNullOrEmpty(node.RightDelimiter))
        {
            return WrapWithDelimiters(
                gridBox,
                node.LeftDelimiter ?? ".",
                node.RightDelimiter ?? ".",
                ctx);
        }

        return gridBox;
    }

    /// <summary>Returns where each column or row starts, leaving half a gap beside a rule at an outer edge.</summary>
    private static double[] PlaceTracks(double[] sizes, double gap, IReadOnlyList<int>? rules, out double extent)
    {
        var starts = new double[sizes.Length];
        double position = HasRule(rules, 0) ? gap * 0.5 : 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            starts[i] = position;
            position += sizes[i] + gap;
        }

        extent = position - (HasRule(rules, sizes.Length) ? gap * 0.5 : gap);
        return starts;
    }

    /// <summary>Returns the center of every rule, in the middle of its gap; a doubled one is drawn as two lines.</summary>
    private static List<double> PlaceRules(
        IReadOnlyList<int>? rules, double[] starts, double extent, double gap, double thickness)
    {
        var positions = new List<double>();
        double edge = thickness * 0.5;
        for (int boundary = 0; boundary <= starts.Length; boundary++)
        {
            if (!HasRule(rules, boundary))
                continue;

            double center = boundary < starts.Length ? starts[boundary] - gap * 0.5 : extent;
            double span = rules![boundary] > 1 ? thickness * 3 : 0;
            double first = Math.Clamp(center - span * 0.5, edge, Math.Max(edge, extent - edge - span));
            positions.Add(first);
            if (span > 0)
                positions.Add(first + span);
        }

        return positions;
    }

    private static bool HasRule(IReadOnlyList<int>? rules, int boundary) =>
        rules is not null && boundary < rules.Count && rules[boundary] > 0;

    private static MathBox LayoutAccent(MathAccentNode node, LayoutContext ctx)
    {
        var contentBox = LayoutNode(node.Content, ctx);
        double fs = ctx.FontSize;
        double rule = ctx.RuleThickness;
        double gap = Math.Max(2.0, fs * 0.16);

        return node.Kind switch
        {
            MathAccentKind.Underline => new AccentMathBox(
                node.Kind, contentBox, ctx.Foreground, rule, gap,
                contentBox.Width, contentBox.Ascent, contentBox.Descent + gap + rule * 1.5),

            MathAccentKind.UnderBrace => new AccentMathBox(
                node.Kind, contentBox, ctx.Foreground, rule, gap,
                contentBox.Width, contentBox.Ascent, contentBox.Descent + gap + Math.Max(4.5, fs * 0.34)),

            MathAccentKind.OverBrace => new AccentMathBox(
                node.Kind, contentBox, ctx.Foreground, rule, gap,
                contentBox.Width, contentBox.Ascent + gap + Math.Max(4.5, fs * 0.34), contentBox.Descent),

            MathAccentKind.Cancel => new AccentMathBox(
                node.Kind, contentBox, ctx.Foreground, rule, gap,
                contentBox.Width, contentBox.Ascent + rule, contentBox.Descent + rule),

            _ => new AccentMathBox(
                node.Kind, contentBox, ctx.Foreground, rule, gap,
                contentBox.Width,
                contentBox.Ascent + gap + Math.Max(3.0, fs * 0.24),
                contentBox.Descent)
        };
    }

    private static MathBox LayoutPhantom(MathPhantomNode node, LayoutContext ctx)
    {
        var inner = LayoutNode(node.Content, ctx);
        return new InvisibleMathBox(inner.Width, inner.Ascent, inner.Descent);
    }

    private static MathBox LayoutColor(MathColorNode node, LayoutContext ctx)
    {
        IBrush brush = ctx.Foreground;
        if (TryResolveColor(node.ColorName, out var color))
            brush = new SolidColorBrush(color);

        return LayoutNode(node.Content, ctx with { Foreground = brush });
    }

    private static MathBox LayoutBoxed(MathBoxedNode node, LayoutContext ctx)
    {
        var inner = LayoutNode(node.Content, ctx);
        double pad = Math.Max(3.0, ctx.FontSize * 0.22);
        double stroke = ctx.RuleThickness;
        return new BoxedMathBox(inner, ctx.Foreground, pad, stroke);
    }

    private static MathBox LayoutStyle(MathStyleNode node, LayoutContext ctx)
    {
        var next = ctx;
        if (node.ForcedStyle is { } s) next = next with { Style = s };
        if (node.FontStyle is { } f) next = next with { FontStyle = f };
        return LayoutNode(node.Content, next);
    }

    private static MathBox LayoutStack(MathStackNode node, LayoutContext ctx)
    {
        var baseBox = LayoutNode(node.Base, ctx);
        var scriptCtx = ctx.ForScript();
        var aboveBox = node.Above is not null ? LayoutNode(node.Above, scriptCtx) : null;
        var belowBox = node.Below is not null ? LayoutNode(node.Below, scriptCtx) : null;

        double gap = Math.Max(1.8, ctx.FontSize * 0.13);
        double totalWidth = baseBox.Width;
        if (aboveBox is not null) totalWidth = Math.Max(totalWidth, aboveBox.Width);
        if (belowBox is not null) totalWidth = Math.Max(totalWidth, belowBox.Width);

        double aboveShift = aboveBox is not null ? baseBox.Ascent + gap + aboveBox.Descent : 0;
        double belowShift = belowBox is not null ? baseBox.Descent + gap + belowBox.Ascent : 0;

        double asc = aboveBox is not null ? aboveShift + aboveBox.Ascent : baseBox.Ascent;
        double desc = belowBox is not null ? belowShift + belowBox.Descent : baseBox.Descent;

        return new StackedLimitsMathBox(baseBox, aboveBox, belowBox, aboveShift, belowShift, totalWidth, asc, desc);
    }

    // ─── Typography & TeX Spacing Helpers ───

    private static double ComputeAtomSpacing(MathAtomKind prev, MathAtomKind next, double em, bool compact)
    {
        double thin = compact ? em * 0.04 : em * 0.15;
        double med = compact ? em * 0.06 : em * 0.21;
        double thick = compact ? em * 0.08 : em * 0.27;

        if (prev == MathAtomKind.Open || next == MathAtomKind.Close)
            return 0;

        if (prev == MathAtomKind.Relation || next == MathAtomKind.Relation)
            return thick;

        if (prev == MathAtomKind.BinaryOp || next == MathAtomKind.BinaryOp)
            return med;

        if (prev == MathAtomKind.Punctuation)
            return thin;

        if (prev == MathAtomKind.FunctionName &&
            next is MathAtomKind.Variable or MathAtomKind.Number or MathAtomKind.Ordinary or MathAtomKind.FunctionName)
            return thin;

        return 0;
    }

    private static MathAtomKind GetLeadingAtomKind(MathNode node) => node switch
    {
        MathTextNode t => t.Kind,
        MathScriptNode s => GetLeadingAtomKind(s.Base),
        MathBigOpNode => MathAtomKind.FunctionName,
        MathDelimitedNode => MathAtomKind.Ordinary,
        MathRowNode { Children.Count: > 0 } r => GetLeadingAtomKind(r.Children[0]),
        MathStyleNode st => GetLeadingAtomKind(st.Content),
        MathColorNode co => GetLeadingAtomKind(co.Content),
        _ => MathAtomKind.Ordinary
    };

    private static MathAtomKind GetTrailingAtomKind(MathNode node) => node switch
    {
        MathTextNode t => t.Kind,
        MathScriptNode s => GetTrailingAtomKind(s.Base),
        MathBigOpNode => MathAtomKind.FunctionName,
        MathDelimitedNode => MathAtomKind.Close,
        MathRowNode { Children.Count: > 0 } r => GetTrailingAtomKind(r.Children[^1]),
        MathStyleNode st => GetTrailingAtomKind(st.Content),
        MathColorNode co => GetTrailingAtomKind(co.Content),
        _ => MathAtomKind.Ordinary
    };

    private static bool IsItalicVariableNode(MathNode node) => node switch
    {
        MathTextNode { Kind: MathAtomKind.Variable, FontStyle: MathFontStyle.Default or MathFontStyle.Italic or MathFontStyle.BoldItalic } => true,
        MathStyleNode { FontStyle: MathFontStyle.Italic or MathFontStyle.BoldItalic } => true,
        _ => false
    };

    private static (FontFamily Family, FontWeight Weight, FontStyle Style) ResolveTypeface(
        MathAtomKind kind,
        MathFontStyle requestedStyle,
        FontFamily textFontFamily)
    {
        return requestedStyle switch
        {
            MathFontStyle.Roman => (kind == MathAtomKind.Text ? textFontFamily : MathSerifFont, FontWeight.Normal, FontStyle.Normal),
            MathFontStyle.Bold => (kind == MathAtomKind.Text ? textFontFamily : MathSerifFont, FontWeight.Bold, FontStyle.Normal),
            MathFontStyle.Italic => (kind == MathAtomKind.Text ? textFontFamily : MathSerifFont, FontWeight.Normal, FontStyle.Italic),
            MathFontStyle.BoldItalic => (MathSerifFont, FontWeight.Bold, FontStyle.Italic),
            MathFontStyle.SansSerif => (textFontFamily, FontWeight.Normal, FontStyle.Normal),
            MathFontStyle.Monospace => (MathMonoFont, FontWeight.Normal, FontStyle.Normal),
            MathFontStyle.Blackboard or MathFontStyle.Calligraphic or MathFontStyle.Fraktur => (MathSerifFont, FontWeight.Normal, FontStyle.Normal),
            _ => kind switch
            {
                MathAtomKind.Variable => (MathSerifFont, FontWeight.Normal, FontStyle.Italic),
                MathAtomKind.Text => (textFontFamily, FontWeight.Normal, FontStyle.Normal),
                _ => (MathSerifFont, FontWeight.Normal, FontStyle.Normal)
            }
        };
    }

    /// <summary>
    /// Computes tight visual ascent &amp; descent relative to the typographic baseline so radical bars,
    /// accents, superscripts, and inline line-boxes hug the actual ink instead of inflated fallback
    /// font line-box heights (e.g. Cambria Math's oversized OS/2 metrics).
    /// </summary>
    private static (double Ascent, double Descent) EstimateVisualMetrics(
        string text,
        MathAtomKind kind,
        Typeface typeface,
        double fontSize,
        FormattedText formatted)
    {
        double ascRatio = 0.56;
        double descRatio = 0.04;

        foreach (char c in text)
        {
            if (char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c))
            {
                ascRatio = Math.Max(ascRatio, 0.74);
                if (c is '3' or '4' or '5' or '7' or '9' && !typeface.GlyphTypeface.SupportedFeatures.Contains(LiningDigits))
                    descRatio = Math.Max(descRatio, 0.18);
            }
            else if (c is 'b' or 'd' or 'f' or 'h' or 'k' or 'l' or 't'
                     or '\u03B2' or '\u03B4' or '\u03B8' or '\u03BB' or '\u03BE' or '\u03B6'
                     or '(' or ')' or '[' or ']' or '{' or '}' or '|' or '/' or '\\' or '!' or '?')
            {
                ascRatio = Math.Max(ascRatio, 0.76);
                if (c is '(' or ')' or '[' or ']' or '{' or '}' or '|' or '/' or '\\' or 'f')
                    descRatio = Math.Max(descRatio, 0.18);
            }
            else if (c is 'g' or 'j' or 'p' or 'q' or 'y'
                     or '\u03B3' or '\u03B7' or '\u03BC' or '\u03C1' or '\u03C6' or '\u03C7' or '\u03C8' or '\u03B6' or '\u03BE')
            {
                descRatio = Math.Max(descRatio, 0.24);
            }
            else if (c is '\u222B' or '\u222C' or '\u222D' or '\u222E') // integrals
            {
                ascRatio = Math.Max(ascRatio, 0.88);
                descRatio = Math.Max(descRatio, 0.34);
            }
            else if (c is '\u2211' or '\u220F' or '\u2210' or '\u22C2' or '\u22C3') // big ops
            {
                ascRatio = Math.Max(ascRatio, 0.82);
                descRatio = Math.Max(descRatio, 0.22);
            }
            else if (c is ',' or ';')
            {
                descRatio = Math.Max(descRatio, 0.16);
            }
            else if (c >= '\u0391' && c <= '\u03A9') // Uppercase Greek
            {
                ascRatio = Math.Max(ascRatio, 0.74);
            }
            else if (c > 0x7F && !(c >= '\u03B1' && c <= '\u03C9'))
            {
                // Other math symbols (+, -, =, \infty, \mathbb, etc.)
                ascRatio = Math.Max(ascRatio, 0.70);
                descRatio = Math.Max(descRatio, 0.12);
            }
        }

        if (kind == MathAtomKind.Text)
        {
            ascRatio = Math.Max(ascRatio, 0.74);
            descRatio = Math.Max(descRatio, 0.20);
        }

        double estAscent = fontSize * ascRatio;
        double estDescent = fontSize * descRatio;

        // Clamp against actual FormattedText metrics when the font is tighter
        if (formatted.Baseline > 0 && formatted.Baseline < estAscent)
            estAscent = formatted.Baseline;

        return (estAscent, estDescent);
    }

    private static string ApplyUnicodeMathAlphabet(string text, MathFontStyle style)
    {
        if (style is not (MathFontStyle.Blackboard or MathFontStyle.Calligraphic or MathFontStyle.Fraktur))
            return text;

        var sb = new StringBuilder(text.Length * 2);
        foreach (char c in text)
        {
            if (style == MathFontStyle.Blackboard)
            {
                string? mapped = c switch
                {
                    'C' => "\u2102",
                    'H' => "\u210D",
                    'N' => "\u2115",
                    'P' => "\u2119",
                    'Q' => "\u211A",
                    'R' => "\u211D",
                    'Z' => "\u2124",
                    >= 'A' and <= 'Z' => char.ConvertFromUtf32(0x1D538 + (c - 'A')),
                    >= 'a' and <= 'z' => char.ConvertFromUtf32(0x1D552 + (c - 'a')),
                    >= '0' and <= '9' => char.ConvertFromUtf32(0x1D7D8 + (c - '0')),
                    _ => null
                };
                if (mapped is not null) { sb.Append(mapped); continue; }
            }
            else if (style == MathFontStyle.Calligraphic)
            {
                string? mapped = c switch
                {
                    'B' => "\u212C",
                    'E' => "\u2130",
                    'F' => "\u2131",
                    'H' => "\u210B",
                    'I' => "\u2110",
                    'L' => "\u2112",
                    'M' => "\u2133",
                    'R' => "\u211B",
                    >= 'A' and <= 'Z' => char.ConvertFromUtf32(0x1D49C + (c - 'A')),
                    _ => null
                };
                if (mapped is not null) { sb.Append(mapped); continue; }
            }
            else if (style == MathFontStyle.Fraktur)
            {
                string? mapped = c switch
                {
                    'C' => "\u212D",
                    'H' => "\u210C",
                    'I' => "\u2111",
                    'R' => "\u211C",
                    'Z' => "\u2128",
                    >= 'A' and <= 'Z' => char.ConvertFromUtf32(0x1D504 + (c - 'A')),
                    >= 'a' and <= 'z' => char.ConvertFromUtf32(0x1D51E + (c - 'a')),
                    _ => null
                };
                if (mapped is not null) { sb.Append(mapped); continue; }
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static bool TryResolveColor(string name, out Color color)
    {
        if (NamedLatexColors.TryGetValue(name, out color))
            return true;
        return Color.TryParse(name, out color);
    }

    // ─── Concrete MathBox Implementations ───

    private sealed class EmptyMathBox : MathBox
    {
        public static readonly EmptyMathBox Instance = new();
        public override void Draw(DrawingContext ctx, double originX, double baselineY) { }
    }

    private sealed class SpaceMathBox : MathBox
    {
        public SpaceMathBox(double width) => Width = width;
        public override void Draw(DrawingContext ctx, double originX, double baselineY) { }

        /// <summary>Like the space at the end of a line of text, it takes what room is left.</summary>
        public override IReadOnlyList<MathBox> BreakLines(double width) => [EmptyMathBox.Instance];
    }

    private sealed class InvisibleMathBox : MathBox
    {
        public InvisibleMathBox(double width, double ascent, double descent)
        {
            Width = width;
            Ascent = ascent;
            Descent = descent;
        }
        public override void Draw(DrawingContext ctx, double originX, double baselineY) { }
    }

    private sealed class GlyphMathBox : MathBox
    {
        private readonly FormattedText _formatted;
        private readonly double _yAdjust;

        public GlyphMathBox(FormattedText formatted, double width, double ascent, double descent, double yAdjust)
        {
            _formatted = formatted;
            _yAdjust = yAdjust;
            Width = width;
            Ascent = ascent;
            Descent = descent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            // Align the glyph's true typographic baseline directly onto baselineY
            ctx.DrawText(_formatted, new Point(originX, baselineY - _formatted.Baseline + _yAdjust));
        }
    }

    private sealed class HorizontalMathBox : MathBox
    {
        private readonly IReadOnlyList<RowItem> _items;

        public HorizontalMathBox(IReadOnlyList<RowItem> items, double width, double ascent, double descent)
        {
            _items = items;
            Width = width;
            Ascent = ascent;
            Descent = descent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var (box, x, _) = _items[i];
                box.Draw(ctx, originX + x, baselineY);
            }
        }

        public override IReadOnlyList<MathBox> BreakLines(double width)
        {
            var items = new List<RowItem>();
            AddItemsTo(items, 0, canStartLine: false);

            // Only spaces, as in a blank to fill in.
            if (items.Count == 0)
                return [EmptyMathBox.Instance];

            // Lines fill up from the last one, so the short line comes first: the text after the formula follows a
            // full line, and never a lone last term.
            var lines = new List<MathBox>();
            for (int end = items.Count; end > 0;)
            {
                int start = end;
                double right = 0;
                for (int i = end - 1; i >= 0; i--)
                {
                    var (box, x, canStartLine) = items[i];
                    right = Math.Max(right, x + box.Width);
                    if (i > 0 && !canStartLine)
                        continue;
                    if (start < end && right - x > width)
                        break;
                    start = i;
                }

                lines.Insert(0, CreateLine(items.GetRange(start, end - start)));
                end = start;
            }

            return lines;
        }

        /// <summary>Adds the row's items, and those of the rows inside it: colours, styles, braces and delimiters.</summary>
        private void AddItemsTo(List<RowItem> items, double offset, bool canStartLine)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                bool startsLine = i == 0 ? canStartLine : item.CanStartLine;
                if (item.Box is HorizontalMathBox row)
                    row.AddItemsTo(items, offset + item.X, startsLine);
                else
                    items.Add(new RowItem(item.Box, offset + item.X, startsLine));
            }
        }

        private static HorizontalMathBox CreateLine(List<RowItem> items)
        {
            double left = items[0].X;
            double width = 0, ascent = 0, descent = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var (box, x, _) = items[i];
                items[i] = new RowItem(box, x - left);
                width = Math.Max(width, x - left + box.Width);
                ascent = Math.Max(ascent, box.Ascent);
                descent = Math.Max(descent, box.Descent);
            }

            return new HorizontalMathBox(items, width, ascent, descent);
        }
    }

    /// <summary>A formula over several lines. Its baseline is the last line's, which the text after it continues.</summary>
    private sealed class LinesMathBox : MathBox
    {
        private readonly (MathBox Line, double X, double Rise)[] _lines;

        public LinesMathBox(
            IReadOnlyList<MathBox> lines,
            double width,
            double textAscent,
            double textDescent,
            bool alignRight,
            bool alignLastRight)
        {
            _lines = new (MathBox, double, double)[lines.Count];
            Width = width;
            Descent = lines[^1].Descent;
            double tallLineGap = (textAscent + textDescent) * 0.1;
            double rise = 0;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var line = lines[i];
                bool isLast = i == lines.Count - 1;
                if (!isLast)
                {
                    var below = lines[i + 1];
                    rise += Math.Max(
                        Math.Max(textAscent, below.Ascent) + Math.Max(textDescent, line.Descent),
                        below.Ascent + tallLineGap + line.Descent);
                }

                bool atRight = isLast ? alignLastRight : alignRight;
                _lines[i] = (line, atRight ? width - line.Width : 0, rise);
            }

            Ascent = rise + Math.Max(textAscent, lines[0].Ascent);
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            foreach (var (line, x, rise) in _lines)
                line.Draw(ctx, originX + x, baselineY - rise);
        }
    }

    /// <summary>LaTeX shown as written, on lines whose last baseline is the box's.</summary>
    private sealed class SourceMathBox : MathBox
    {
        private readonly TextLayout _source;

        public SourceMathBox(TextLayout source)
        {
            _source = source;
            var lastLine = source.TextLines[^1];
            Width = source.Width;
            Ascent = source.Height - lastLine.Height + lastLine.Baseline;
            Descent = lastLine.Height - lastLine.Baseline;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY) =>
            _source.Draw(ctx, new Point(originX, baselineY - Ascent));
    }

    private sealed class ScriptMathBox : MathBox
    {
        private readonly MathBox _baseBox;
        private readonly MathBox? _supBox;
        private readonly MathBox? _subBox;
        private readonly double _supX;
        private readonly double _supShift;
        private readonly double _subX;
        private readonly double _subShift;

        public ScriptMathBox(
            MathBox baseBox,
            MathBox? supBox,
            MathBox? subBox,
            double supX,
            double supShift,
            double subX,
            double subShift,
            double width,
            double ascent,
            double descent)
        {
            _baseBox = baseBox;
            _supBox = supBox;
            _subBox = subBox;
            _supX = supX;
            _supShift = supShift;
            _subX = subX;
            _subShift = subShift;
            Width = width;
            Ascent = ascent;
            Descent = descent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            _baseBox.Draw(ctx, originX, baselineY);
            _supBox?.Draw(ctx, originX + _supX, baselineY - _supShift);
            _subBox?.Draw(ctx, originX + _subX, baselineY + _subShift);
        }
    }

    private sealed class FractionMathBox : MathBox
    {
        private readonly MathBox _num;
        private readonly MathBox _den;
        private readonly IBrush _brush;
        private readonly double _ruleThickness;
        private readonly double _axis;
        private readonly double _numShiftUp;
        private readonly double _denShiftDown;
        private readonly double _outerPad;
        private readonly double _innerWidth;

        public FractionMathBox(
            MathBox num,
            MathBox den,
            IBrush brush,
            double ruleThickness,
            double axis,
            double numShiftUp,
            double denShiftDown,
            double outerPad,
            double innerWidth,
            double ascent,
            double descent)
        {
            _num = num;
            _den = den;
            _brush = brush;
            _ruleThickness = ruleThickness;
            _axis = axis;
            _numShiftUp = numShiftUp;
            _denShiftDown = denShiftDown;
            _outerPad = outerPad;
            _innerWidth = innerWidth;
            Width = innerWidth + outerPad * 2;
            Ascent = ascent;
            Descent = descent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            double innerLeft = originX + _outerPad;
            double numX = innerLeft + (_innerWidth - _num.Width) * 0.5;
            double denX = innerLeft + (_innerWidth - _den.Width) * 0.5;

            _num.Draw(ctx, numX, baselineY - _numShiftUp);
            _den.Draw(ctx, denX, baselineY + _denShiftDown);

            if (_ruleThickness > 0)
            {
                double ruleY = baselineY - _axis;
                var pen = new Pen(_brush, _ruleThickness, lineCap: PenLineCap.Flat);
                ctx.DrawLine(pen, new Point(innerLeft, ruleY), new Point(innerLeft + _innerWidth, ruleY));
            }
        }
    }

    private sealed class SqrtMathBox : MathBox
    {
        private readonly MathBox _radicand;
        private readonly MathBox? _index;
        private readonly IBrush _brush;
        private readonly double _ruleThickness;
        private readonly double _indexLeftOffset;
        private readonly double _indexRaise;
        private readonly double _radicalWidth;
        private readonly double _innerLeftPad;
        private readonly double _vinculumTopOffset;
        private readonly double _bottomDepth;

        public SqrtMathBox(
            MathBox radicand,
            MathBox? index,
            IBrush brush,
            double ruleThickness,
            double indexLeftOffset,
            double indexRaise,
            double radicalWidth,
            double innerLeftPad,
            double vinculumTopOffset,
            double bottomDepth,
            double totalWidth,
            double totalAscent,
            double totalDescent)
        {
            _radicand = radicand;
            _index = index;
            _brush = brush;
            _ruleThickness = ruleThickness;
            _indexLeftOffset = indexLeftOffset;
            _indexRaise = indexRaise;
            _radicalWidth = radicalWidth;
            _innerLeftPad = innerLeftPad;
            _vinculumTopOffset = vinculumTopOffset;
            _bottomDepth = bottomDepth;
            Width = totalWidth;
            Ascent = totalAscent;
            Descent = totalDescent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            double radLeft = originX + _indexLeftOffset;
            double topY = baselineY - _vinculumTopOffset;
            double botY = baselineY + _bottomDepth;
            double totalH = botY - topY;

            // Authentic TeX radical sign: subtle serif hook -> firm downstroke -> crisp upstroke -> seamless vinculum
            double hookStartX = radLeft + _radicalWidth * 0.04;
            double hookStartY = topY + totalH * 0.56;
            double hookPeakX = radLeft + _radicalWidth * 0.24;
            double hookPeakY = topY + totalH * 0.48;
            double valleyX = radLeft + _radicalWidth * 0.48;
            double valleyY = botY - _ruleThickness * 0.4;
            double topCornerX = radLeft + _radicalWidth;
            double barEndX = originX + Width;

            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(new Point(hookStartX, hookStartY), isFilled: false);
                gc.LineTo(new Point(hookPeakX, hookPeakY));
                gc.LineTo(new Point(valleyX, valleyY));
                gc.LineTo(new Point(topCornerX, topY));
                gc.LineTo(new Point(barEndX, topY));
                gc.EndFigure(isClosed: false);
            }

            var pen = new Pen(_brush, _ruleThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Miter);
            ctx.DrawGeometry(null, pen, geo);

            // Slightly reinforce the downstroke for authentic TeX weight contrast
            var downPen = new Pen(_brush, _ruleThickness * 1.45, lineCap: PenLineCap.Round);
            ctx.DrawLine(downPen, new Point(hookPeakX, hookPeakY), new Point(valleyX, valleyY));

            if (_index is not null)
            {
                double idxX = Math.Max(originX, radLeft + _radicalWidth * 0.40 - _index.Width);
                _index.Draw(ctx, idxX, baselineY - _indexRaise);
            }

            _radicand.Draw(ctx, radLeft + _radicalWidth + _innerLeftPad, baselineY);
        }
    }

    private sealed class StackedLimitsMathBox : MathBox
    {
        private readonly MathBox _core;
        private readonly MathBox? _upper;
        private readonly MathBox? _lower;
        private readonly double _upperShift;
        private readonly double _lowerShift;

        public StackedLimitsMathBox(
            MathBox core,
            MathBox? upper,
            MathBox? lower,
            double upperShift,
            double lowerShift,
            double width,
            double ascent,
            double descent)
        {
            _core = core;
            _upper = upper;
            _lower = lower;
            _upperShift = upperShift;
            _lowerShift = lowerShift;
            Width = width;
            Ascent = ascent;
            Descent = descent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            _core.Draw(ctx, originX + (Width - _core.Width) * 0.5, baselineY);
            _upper?.Draw(ctx, originX + (Width - _upper.Width) * 0.5, baselineY - _upperShift);
            _lower?.Draw(ctx, originX + (Width - _lower.Width) * 0.5, baselineY + _lowerShift);
        }
    }

    private sealed class VectorDelimiterMathBox : MathBox
    {
        private readonly string _delim;
        private readonly double _stroke;
        private readonly IBrush _brush;

        public VectorDelimiterMathBox(string delim, double width, double ascent, double descent, double stroke, IBrush brush)
        {
            _delim = delim;
            _stroke = stroke;
            _brush = brush;
            Width = width;
            Ascent = ascent;
            Descent = descent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            double top = baselineY - Ascent;
            double bot = baselineY + Descent;
            double mid = (top + bot) * 0.5;
            double left = originX + _stroke * 0.8;
            double right = originX + Width - _stroke * 0.8;
            double midX = (left + right) * 0.5;

            var pen = new Pen(_brush, _stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var geo = new StreamGeometry();

            switch (_delim)
            {
                case "(":
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(right, top), false);
                        gc.CubicBezierTo(new Point(left, top + (bot - top) * 0.25),
                                         new Point(left, bot - (bot - top) * 0.25),
                                         new Point(right, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case ")":
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(left, top), false);
                        gc.CubicBezierTo(new Point(right, top + (bot - top) * 0.25),
                                         new Point(right, bot - (bot - top) * 0.25),
                                         new Point(left, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "[":
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(right, top), false);
                        gc.LineTo(new Point(left, top));
                        gc.LineTo(new Point(left, bot));
                        gc.LineTo(new Point(right, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "]":
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(left, top), false);
                        gc.LineTo(new Point(right, top));
                        gc.LineTo(new Point(right, bot));
                        gc.LineTo(new Point(left, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "{":
                {
                    double armH = Math.Min((bot - top) * 0.16, Width * 0.85);
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(right, top), false);
                        gc.QuadraticBezierTo(new Point(midX, top), new Point(midX, top + armH));
                        gc.LineTo(new Point(midX, mid - armH));
                        gc.QuadraticBezierTo(new Point(midX, mid), new Point(left, mid));
                        gc.QuadraticBezierTo(new Point(midX, mid), new Point(midX, mid + armH));
                        gc.LineTo(new Point(midX, bot - armH));
                        gc.QuadraticBezierTo(new Point(midX, bot), new Point(right, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;
                }

                case "}":
                {
                    double armH = Math.Min((bot - top) * 0.16, Width * 0.85);
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(left, top), false);
                        gc.QuadraticBezierTo(new Point(midX, top), new Point(midX, top + armH));
                        gc.LineTo(new Point(midX, mid - armH));
                        gc.QuadraticBezierTo(new Point(midX, mid), new Point(right, mid));
                        gc.QuadraticBezierTo(new Point(midX, mid), new Point(midX, mid + armH));
                        gc.LineTo(new Point(midX, bot - armH));
                        gc.QuadraticBezierTo(new Point(midX, bot), new Point(left, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;
                }

                case "|":
                    ctx.DrawLine(pen, new Point(midX, top), new Point(midX, bot));
                    break;

                case "\u2016":
                {
                    double offset = Math.Max(1.8, _stroke * 1.3);
                    ctx.DrawLine(pen, new Point(midX - offset, top), new Point(midX - offset, bot));
                    ctx.DrawLine(pen, new Point(midX + offset, top), new Point(midX + offset, bot));
                    break;
                }

                case "\u27E8": // \langle
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(right, top), false);
                        gc.LineTo(new Point(left, mid));
                        gc.LineTo(new Point(right, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "\u27E9": // \rangle
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(left, top), false);
                        gc.LineTo(new Point(right, mid));
                        gc.LineTo(new Point(left, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "\u230A": // \lfloor
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(left, top), false);
                        gc.LineTo(new Point(left, bot));
                        gc.LineTo(new Point(right, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "\u230B": // \rfloor
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(right, top), false);
                        gc.LineTo(new Point(right, bot));
                        gc.LineTo(new Point(left, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "\u2308": // \lceil
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(right, top), false);
                        gc.LineTo(new Point(left, top));
                        gc.LineTo(new Point(left, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "\u2309": // \rceil
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(left, top), false);
                        gc.LineTo(new Point(right, top));
                        gc.LineTo(new Point(right, bot));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;

                case "/":
                    ctx.DrawLine(pen, new Point(right, top), new Point(left, bot));
                    break;

                case "\\":
                    ctx.DrawLine(pen, new Point(left, top), new Point(right, bot));
                    break;
            }
        }
    }

    private sealed class MatrixMathBox : MathBox
    {
        private readonly MathBox[,] _cells;
        private readonly double[] _colLefts;
        private readonly double[] _colWidths;
        private readonly double[] _rowTops;
        private readonly double[] _rowAscents;
        private readonly IReadOnlyList<MathColumnAlign>? _aligns;
        private readonly IReadOnlyList<double> _colRules;
        private readonly IReadOnlyList<double> _rowRules;
        private readonly IBrush _brush;
        private readonly double _ruleThickness;

        public MatrixMathBox(
            MathBox[,] cells,
            double[] colLefts,
            double[] colWidths,
            double[] rowTops,
            double[] rowAscents,
            IReadOnlyList<MathColumnAlign>? aligns,
            IReadOnlyList<double> colRules,
            IReadOnlyList<double> rowRules,
            IBrush brush,
            double ruleThickness,
            double width,
            double ascent,
            double descent)
        {
            _cells = cells;
            _colLefts = colLefts;
            _colWidths = colWidths;
            _rowTops = rowTops;
            _rowAscents = rowAscents;
            _aligns = aligns;
            _colRules = colRules;
            _rowRules = rowRules;
            _brush = brush;
            _ruleThickness = ruleThickness;
            Width = width;
            Ascent = ascent;
            Descent = descent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            double top = baselineY - Ascent;
            for (int r = 0; r < _rowTops.Length; r++)
            {
                double rowBaseline = top + _rowTops[r] + _rowAscents[r];
                for (int c = 0; c < _colLefts.Length; c++)
                {
                    var box = _cells[r, c];
                    var align = _aligns is { Count: > 0 }
                        ? _aligns[c % _aligns.Count]
                        : MathColumnAlign.Center;

                    double offsetX = align switch
                    {
                        MathColumnAlign.Left => 0,
                        MathColumnAlign.Right => _colWidths[c] - box.Width,
                        _ => (_colWidths[c] - box.Width) * 0.5
                    };

                    box.Draw(ctx, originX + _colLefts[c] + offsetX, rowBaseline);
                }
            }

            if (_colRules.Count == 0 && _rowRules.Count == 0)
                return;

            var pen = new Pen(_brush, _ruleThickness);
            foreach (double x in _colRules)
                ctx.DrawLine(pen, new Point(originX + x, top), new Point(originX + x, baselineY + Descent));
            foreach (double y in _rowRules)
                ctx.DrawLine(pen, new Point(originX, top + y), new Point(originX + Width, top + y));
        }
    }

    private sealed class AccentMathBox : MathBox
    {
        private readonly MathAccentKind _kind;
        private readonly MathBox _content;
        private readonly IBrush _brush;
        private readonly double _rule;
        private readonly double _gap;

        public AccentMathBox(
            MathAccentKind kind,
            MathBox content,
            IBrush brush,
            double rule,
            double gap,
            double width,
            double ascent,
            double descent)
        {
            _kind = kind;
            _content = content;
            _brush = brush;
            _rule = rule;
            _gap = gap;
            Width = width;
            Ascent = ascent;
            Descent = descent;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            _content.Draw(ctx, originX, baselineY);

            double left = originX;
            double right = originX + Math.Max(4.0, _content.Width);
            double midX = (left + right) * 0.5;
            double overY = baselineY - _content.Ascent - _gap;
            double underY = baselineY + _content.Descent + _gap;
            var pen = new Pen(_brush, _rule, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

            switch (_kind)
            {
                case MathAccentKind.Bar:
                case MathAccentKind.Overline:
                {
                    double inset = _kind == MathAccentKind.Bar ? Math.Min(_content.Width * 0.12, 2.0) : 0;
                    ctx.DrawLine(pen, new Point(left + inset, overY), new Point(right - inset, overY));
                    break;
                }

                case MathAccentKind.Underline:
                    ctx.DrawLine(pen, new Point(left, underY), new Point(right, underY));
                    break;

                case MathAccentKind.Hat:
                case MathAccentKind.WideHat:
                {
                    double halfW = _kind == MathAccentKind.WideHat
                        ? Math.Max(3.5, _content.Width * 0.48)
                        : Math.Clamp(_content.Width * 0.42, 3.0, 5.5);
                    double peakH = Math.Clamp(halfW * 0.55, 2.2, 4.5);
                    var geo = new StreamGeometry();
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(midX - halfW, overY), false);
                        gc.LineTo(new Point(midX, overY - peakH));
                        gc.LineTo(new Point(midX + halfW, overY));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;
                }

                case MathAccentKind.Tilde:
                case MathAccentKind.WideTilde:
                {
                    double halfW = _kind == MathAccentKind.WideTilde
                        ? Math.Max(4.0, _content.Width * 0.48)
                        : Math.Clamp(_content.Width * 0.45, 3.2, 6.0);
                    double amp = Math.Clamp(halfW * 0.35, 1.5, 3.2);
                    double cy = overY - amp * 0.6;
                    var geo = new StreamGeometry();
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(midX - halfW, cy + amp * 0.5), false);
                        gc.CubicBezierTo(
                            new Point(midX - halfW * 0.35, cy - amp * 1.4),
                            new Point(midX + halfW * 0.35, cy + amp * 1.4),
                            new Point(midX + halfW, cy - amp * 0.5));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;
                }

                case MathAccentKind.Vec:
                case MathAccentKind.OverRightArrow:
                {
                    double head = Math.Clamp(_rule * 2.6, 2.5, 4.2);
                    double y = overY - head * 0.72;
                    ctx.DrawLine(pen, new Point(left, y), new Point(right, y));
                    ctx.DrawLine(pen, new Point(right - head, y - head * 0.65), new Point(right, y));
                    ctx.DrawLine(pen, new Point(right - head, y + head * 0.65), new Point(right, y));
                    break;
                }

                case MathAccentKind.OverLeftArrow:
                {
                    double y = overY - _rule;
                    double head = Math.Clamp(_rule * 2.6, 2.5, 4.2);
                    ctx.DrawLine(pen, new Point(left, y), new Point(right, y));
                    ctx.DrawLine(pen, new Point(left + head, y - head * 0.65), new Point(left, y));
                    ctx.DrawLine(pen, new Point(left + head, y + head * 0.65), new Point(left, y));
                    break;
                }

                case MathAccentKind.Dot:
                {
                    double r = Math.Max(1.0, _rule * 1.05);
                    ctx.DrawEllipse(_brush, null, new Point(midX, overY - r), r, r);
                    break;
                }

                case MathAccentKind.DoubleDot:
                {
                    double r = Math.Max(1.0, _rule * 1.0);
                    double sep = Math.Max(2.2, r * 2.2);
                    ctx.DrawEllipse(_brush, null, new Point(midX - sep * 0.5, overY - r), r, r);
                    ctx.DrawEllipse(_brush, null, new Point(midX + sep * 0.5, overY - r), r, r);
                    break;
                }

                case MathAccentKind.OverBrace:
                {
                    double h = Math.Max(4.0, _gap * 2.2);
                    double midY = overY - h * 0.5;
                    var geo = new StreamGeometry();
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(left, overY), false);
                        gc.QuadraticBezierTo(new Point(left, midY), new Point(left + h, midY));
                        gc.LineTo(new Point(midX - h, midY));
                        gc.QuadraticBezierTo(new Point(midX, midY), new Point(midX, overY - h));
                        gc.QuadraticBezierTo(new Point(midX, midY), new Point(midX + h, midY));
                        gc.LineTo(new Point(right - h, midY));
                        gc.QuadraticBezierTo(new Point(right, midY), new Point(right, overY));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;
                }

                case MathAccentKind.UnderBrace:
                {
                    double h = Math.Max(4.0, _gap * 2.2);
                    double midY = underY + h * 0.5;
                    var geo = new StreamGeometry();
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(new Point(left, underY), false);
                        gc.QuadraticBezierTo(new Point(left, midY), new Point(left + h, midY));
                        gc.LineTo(new Point(midX - h, midY));
                        gc.QuadraticBezierTo(new Point(midX, midY), new Point(midX, underY + h));
                        gc.QuadraticBezierTo(new Point(midX, midY), new Point(midX + h, midY));
                        gc.LineTo(new Point(right - h, midY));
                        gc.QuadraticBezierTo(new Point(right, midY), new Point(right, underY));
                        gc.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    break;
                }

                case MathAccentKind.Cancel:
                {
                    ctx.DrawLine(
                        pen,
                        new Point(left - 1, baselineY + _content.Descent + 1),
                        new Point(right + 1, baselineY - _content.Ascent - 1));
                    break;
                }
            }
        }
    }

    private sealed class BoxedMathBox : MathBox
    {
        private readonly MathBox _inner;
        private readonly IBrush _brush;
        private readonly double _pad;
        private readonly double _stroke;

        public BoxedMathBox(MathBox inner, IBrush brush, double pad, double stroke)
        {
            _inner = inner;
            _brush = brush;
            _pad = pad;
            _stroke = stroke;
            Width = inner.Width + pad * 2 + stroke * 2;
            Ascent = inner.Ascent + pad + stroke;
            Descent = inner.Descent + pad + stroke;
        }

        public override void Draw(DrawingContext ctx, double originX, double baselineY)
        {
            _inner.Draw(ctx, originX + _pad + _stroke, baselineY);
            var rect = new Rect(
                originX + _stroke * 0.5,
                baselineY - Ascent + _stroke * 0.5,
                Width - _stroke,
                Height - _stroke);
            ctx.DrawRectangle(null, new Pen(_brush, _stroke), rect);
        }
    }
}
