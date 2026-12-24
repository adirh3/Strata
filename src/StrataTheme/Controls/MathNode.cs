using System.Collections.Generic;

namespace StrataTheme.Controls;

/// <summary>Semantic TeX atom class used for authentic spacing and typography.</summary>
internal enum MathAtomKind
{
    Ordinary,
    Variable,
    Number,
    BinaryOp,
    Relation,
    Punctuation,
    Open,
    Close,
    FunctionName,
    Text
}

/// <summary>Explicit math font style requested via LaTeX commands.</summary>
internal enum MathFontStyle
{
    Default,
    Roman,
    Bold,
    Italic,
    BoldItalic,
    SansSerif,
    Monospace,
    Blackboard,
    Calligraphic,
    Fraktur
}

/// <summary>TeX math style nesting level controlling scaling and limit placement.</summary>
internal enum MathStyleLevel
{
    Display,
    Text,
    Script,
    ScriptScript
}

internal enum MathFractionStyle
{
    Auto,
    Display,
    Text
}

internal enum MathColumnAlign
{
    Left,
    Center,
    Right
}

internal enum MathAccentKind
{
    Hat,
    WideHat,
    Tilde,
    WideTilde,
    Bar,
    Overline,
    Underline,
    Vec,
    OverRightArrow,
    OverLeftArrow,
    Dot,
    DoubleDot,
    OverBrace,
    UnderBrace,
    Cancel
}

/// <summary>Base class for immutable LaTeX math AST nodes.</summary>
internal abstract record MathNode;

/// <summary>Horizontal sequence of child nodes.</summary>
internal sealed record MathRowNode(IReadOnlyList<MathNode> Children) : MathNode
{
    public static readonly MathRowNode Empty = new(System.Array.Empty<MathNode>());
}

/// <summary>Leaf glyph/text atom with semantic kind and optional font style.</summary>
internal sealed record MathTextNode(
    string Text,
    MathAtomKind Kind,
    MathFontStyle FontStyle = MathFontStyle.Default,
    double Scale = 1.0) : MathNode;

/// <summary>Base expression with optional superscript and/or subscript attached simultaneously.</summary>
internal sealed record MathScriptNode(
    MathNode Base,
    MathNode? Superscript,
    MathNode? Subscript) : MathNode;

/// <summary>Vertical fraction, binomial, or stacked overset/underset expression.</summary>
internal sealed record MathFractionNode(
    MathNode Numerator,
    MathNode Denominator,
    bool HasRule = true,
    MathFractionStyle Style = MathFractionStyle.Auto,
    string? LeftDelimiter = null,
    string? RightDelimiter = null) : MathNode;

/// <summary>Square root or nth-root radical expression.</summary>
internal sealed record MathSqrtNode(
    MathNode Radicand,
    MathNode? Index = null) : MathNode;

/// <summary>Large operator (\sum, \prod, \int, \lim, etc.) with optional lower and upper limits.</summary>
internal sealed record MathBigOpNode(
    string Symbol,
    MathNode? Lower,
    MathNode? Upper,
    bool IsIntegral = false,
    bool IsWordOperator = false,
    bool? ForceLimits = null) : MathNode;

/// <summary>Expression wrapped in auto-scaling left and right delimiters (\left ... \right).</summary>
internal sealed record MathDelimitedNode(
    string LeftDelimiter,
    string RightDelimiter,
    MathNode Content) : MathNode;

/// <summary>
/// Matrix, cases, aligned, gathered, or array environment. <paramref name="ColumnRules"/> and
/// <paramref name="RowRules"/> count the lines drawn at each boundary, from the leading edge to the trailing one.
/// </summary>
internal sealed record MathMatrixNode(
    string Environment,
    IReadOnlyList<IReadOnlyList<MathNode>> Rows,
    string? LeftDelimiter,
    string? RightDelimiter,
    IReadOnlyList<MathColumnAlign>? ColumnAlignments = null,
    bool IsSmall = false,
    IReadOnlyList<int>? ColumnRules = null,
    IReadOnlyList<int>? RowRules = null) : MathNode;

/// <summary>Accented, overlined, underlined, braced, or cancelled expression.</summary>
internal sealed record MathAccentNode(
    MathAccentKind Kind,
    MathNode Content) : MathNode;

/// <summary>Explicit horizontal spacing (em units; may be negative for \!).</summary>
internal sealed record MathSpaceNode(double EmWidth) : MathNode;

/// <summary>Invisible phantom occupying the exact bounding box of its content.</summary>
internal sealed record MathPhantomNode(MathNode Content) : MathNode;

/// <summary>Colored sub-expression (\color, \textcolor).</summary>
internal sealed record MathColorNode(string ColorName, MathNode Content) : MathNode;

/// <summary>Framed sub-expression (\boxed).</summary>
internal sealed record MathBoxedNode(MathNode Content) : MathNode;

/// <summary>Style/font wrapper (\displaystyle, \mathbf, \mathrm, etc.).</summary>
internal sealed record MathStyleNode(
    MathStyleLevel? ForcedStyle,
    MathFontStyle? FontStyle,
    MathNode Content) : MathNode;

/// <summary>Explicit overset or underset stacking (\overset{a}{b}, \underset{a}{b}, \stackrel{a}{b}).</summary>
internal sealed record MathStackNode(
    MathNode Base,
    MathNode? Above,
    MathNode? Below) : MathNode;
