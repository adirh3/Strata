using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;

namespace StrataTheme.Controls;

/// <summary>
/// Pure C#, zero-dependency, resilient LaTeX math parser.
/// Never throws on malformed or partial streaming LaTeX — unclosed braces and truncated tokens
/// degrade gracefully so equations can render live as text streams in. A construct it can't typeset
/// is shown as its LaTeX source, so a term never silently disappears from an equation.
/// </summary>
internal static class MathParser
{
    private const int MaxDepth = 64;
    private const int MaxInputLength = 16384;
    private const int MaxMatrixCells = 10_000;

    private static readonly Dictionary<string, (string Glyph, MathAtomKind Kind)> SymbolTable = CreateSymbolTable();
    private static readonly HashSet<string> FunctionNames = CreateFunctionNames();
    private static readonly Dictionary<string, (string Glyph, bool IsIntegral, bool IsWord)> BigOperators = CreateBigOperators();
    private static readonly Dictionary<string, double> ExplicitSpaces = new(StringComparer.Ordinal)
    {
        [","] = 0.167,
        ["thinspace"] = 0.167,
        [":"] = 0.222,
        [">"] = 0.222,
        ["medspace"] = 0.222,
        [";"] = 0.278,
        ["thickspace"] = 0.278,
        ["!"] = -0.167,
        ["negthinspace"] = -0.167,
        [" "] = 0.333,
        ["enspace"] = 0.5,
        ["quad"] = 1.0,
        ["qquad"] = 2.0,
    };

    private static readonly Dictionary<string, double> DelimiterScaleCommands = new(StringComparer.Ordinal)
    {
        ["big"] = 1.2,
        ["bigl"] = 1.2,
        ["bigr"] = 1.2,
        ["bigm"] = 1.2,
        ["Big"] = 1.5,
        ["Bigl"] = 1.5,
        ["Bigr"] = 1.5,
        ["Bigm"] = 1.5,
        ["bigg"] = 1.85,
        ["biggl"] = 1.85,
        ["biggr"] = 1.85,
        ["biggm"] = 1.85,
        ["Bigg"] = 2.2,
        ["Biggl"] = 2.2,
        ["Biggr"] = 2.2,
        ["Biggm"] = 2.2,
    };

    private static readonly Dictionary<string, MathAccentKind> AccentCommands = new(StringComparer.Ordinal)
    {
        ["hat"] = MathAccentKind.Hat,
        ["widehat"] = MathAccentKind.WideHat,
        ["tilde"] = MathAccentKind.Tilde,
        ["widetilde"] = MathAccentKind.WideTilde,
        ["bar"] = MathAccentKind.Bar,
        ["overline"] = MathAccentKind.Overline,
        ["underline"] = MathAccentKind.Underline,
        ["vec"] = MathAccentKind.Vec,
        ["overrightarrow"] = MathAccentKind.OverRightArrow,
        ["overleftarrow"] = MathAccentKind.OverLeftArrow,
        ["dot"] = MathAccentKind.Dot,
        ["ddot"] = MathAccentKind.DoubleDot,
        ["overbrace"] = MathAccentKind.OverBrace,
        ["underbrace"] = MathAccentKind.UnderBrace,
        ["cancel"] = MathAccentKind.Cancel,
    };

    private static readonly Dictionary<string, MathFontStyle> FontCommands = new(StringComparer.Ordinal)
    {
        ["mathrm"] = MathFontStyle.Roman,
        ["rm"] = MathFontStyle.Roman,
        ["mathbf"] = MathFontStyle.Bold,
        ["bf"] = MathFontStyle.Bold,
        ["bm"] = MathFontStyle.BoldItalic,
        ["boldsymbol"] = MathFontStyle.BoldItalic,
        ["mathit"] = MathFontStyle.Italic,
        ["it"] = MathFontStyle.Italic,
        ["mathsf"] = MathFontStyle.SansSerif,
        ["sf"] = MathFontStyle.SansSerif,
        ["mathtt"] = MathFontStyle.Monospace,
        ["tt"] = MathFontStyle.Monospace,
        ["mathbb"] = MathFontStyle.Blackboard,
        ["mathcal"] = MathFontStyle.Calligraphic,
        ["mathscr"] = MathFontStyle.Calligraphic,
        ["mathfrak"] = MathFontStyle.Fraktur,
    };

    /// <summary>TeX length units in em, for a 12pt font.</summary>
    private static readonly Dictionary<string, double> LengthUnits = new(StringComparer.Ordinal)
    {
        ["em"] = 1.0,
        ["ex"] = 0.5,
        ["pt"] = 1.0 / 12.0,
        ["bp"] = 1.0 / 12.0,
        ["px"] = 1.0 / 14.0,
        ["mm"] = 0.24,
        ["cm"] = 2.4,
        ["in"] = 6.1,
        ["pc"] = 1.0,
        ["mu"] = 1.0 / 18.0,
        ["sp"] = 0.0,
    };

    /// <summary>
    /// Parses a LaTeX math string into a <see cref="MathNode"/> AST. Input past the parser's limits
    /// is returned as its own source, because a truncated formula would read as a different one.
    /// </summary>
    public static MathNode Parse(string? latex)
    {
        if (string.IsNullOrWhiteSpace(latex))
            return MathRowNode.Empty;

        var source = latex.ReplaceLineEndings("\n");
        if (source.Length > MaxInputLength)
            return CreateSourceNode(source);

        var parser = new ParserState(source);
        var root = parser.ParseSequence(depth: 0);
        return parser.IsIncomplete ? CreateSourceNode(source) : root;
    }

    /// <summary>Shows LaTeX exactly as written, one row per line.</summary>
    private static MathNode CreateSourceNode(string source)
    {
        var lines = source.Trim('\n').Replace("\t", "    ").Split('\n')
            .Select(line => new MathTextNode(line, MathAtomKind.Text, MathFontStyle.Monospace))
            .ToArray();

        return lines.Length == 1
            ? lines[0]
            : new MathMatrixNode(
                "source",
                lines.Select(line => (IReadOnlyList<MathNode>)[line]).ToArray(),
                null,
                null,
                [MathColumnAlign.Left]);
    }

    private sealed class ParserState
    {
        private readonly string _src;
        private readonly int _lastLineBreak;
        private int _pos;
        private bool _isUnreadable;
        private string? _environment;

        public ParserState(string src)
        {
            _src = src;
            _lastLineBreak = src.LastIndexOf('\n');
        }

        private bool Eof => _pos >= _src.Length;
        private char Peek => _pos < _src.Length ? _src[_pos] : '\0';

        /// <summary>Whether the parsed nodes leave out or misplace part of the input.</summary>
        public bool IsIncomplete => _isUnreadable || !Eof;

        /// <summary>Has the whole input shown as source instead, so there is nothing left to read.</summary>
        private void GiveUp()
        {
            _isUnreadable = true;
            _pos = _src.Length;
        }

        private bool IsTooDeep(int depth)
        {
            if (depth < MaxDepth)
                return false;

            GiveUp();
            return true;
        }

        private void SkipWhitespaceAndComments()
        {
            while (!Eof)
            {
                if (char.IsWhiteSpace(Peek))
                    _pos++;
                else if (Peek == '%' && IsCommentAt(_pos))
                    _pos = _src.IndexOf('\n', _pos);
                else
                    break;
            }
        }

        /// <summary>
        /// Tells a LaTeX comment from an unescaped percentage such as "50%", which has to stay visible.
        /// A comment always ends with a line break: on the last line it would also hide the closing delimiter.
        /// </summary>
        private bool IsCommentAt(int index)
        {
            if (index > _lastLineBreak)
                return false;

            int before = index - 1;
            while (before >= 0 && _src[before] == ' ')
                before--;
            if (before < 0 || !char.IsAsciiDigit(_src[before]))
                return true;

            int after = index + 1;
            while (after < _src.Length && _src[after] == ' ')
                after++;
            return before != index - 1 && after < _src.Length && char.IsLetter(_src[after]);
        }

        /// <summary>
        /// Reads nodes up to the end of the current scope, without consuming what ends it.
        /// Rows separated by a line break outside an environment are stacked.
        /// </summary>
        public MathNode ParseSequence(
            int depth,
            bool stopOnCloseBrace = false,
            bool stopOnRight = false,
            bool stopOnCell = false,
            bool stopOnRowBreak = false)
        {
            if (IsTooDeep(depth))
                return MathRowNode.Empty;

            var rows = new List<IReadOnlyList<MathNode>>();
            var items = new List<MathNode>();
            MathStyleLevel? style = null;
            MathFontStyle? font = null;
            string? color = null;

            while (true)
            {
                SkipWhitespaceAndComments();
                if (Eof
                    || (stopOnCloseBrace && Peek == '}')
                    || (stopOnCell && Peek == '&')
                    || (stopOnRight && IsCommandAt(_pos, "right"))
                    || (_environment is not null && IsEnvironmentTagAt(_pos, "end", _environment)))
                    break;

                if (IsRowBreakAt(_pos))
                {
                    if (stopOnCell || stopOnRowBreak)
                        break;

                    SkipRowBreak();
                    rows.Add([WrapRow(items)]);
                    items.Clear();
                    continue;
                }

                // TeX infix operators: \over, \choose, \atop
                if (IsCommandAt(_pos, "over") || IsCommandAt(_pos, "choose") || IsCommandAt(_pos, "atop"))
                {
                    var infix = ReadCommandName();
                    var numerator = WrapRow(items);
                    var denominator = ParseSequence(
                        depth + 1, stopOnCloseBrace, stopOnRight, stopOnCell, stopOnRowBreak: true);
                    var fraction = new MathFractionNode(
                        numerator,
                        denominator,
                        HasRule: infix == "over",
                        LeftDelimiter: infix == "choose" ? "(" : null,
                        RightDelimiter: infix == "choose" ? ")" : null);
                    items.Clear();
                    items.Add(ApplySwitches(fraction, style, font, color));
                    continue;
                }

                if (TryReadSwitch(ref style, ref font, ref color))
                    continue;

                int start = _pos;
                if (ParseAtomWithScripts(depth + 1) is { } atom)
                    items.Add(ApplySwitches(atom, style, font, color));
                if (_pos == start)
                    break;
            }

            if (rows.Count == 0)
                return WrapRow(items);

            if (items.Count > 0)
                rows.Add([WrapRow(items)]);

            return rows.Count == 1
                ? rows[0][0]
                : new MathMatrixNode("gathered", rows, null, null, [MathColumnAlign.Center]);
        }

        /// <summary>Reads a style, font, or color command that applies to the rest of its group.</summary>
        private bool TryReadSwitch(ref MathStyleLevel? style, ref MathFontStyle? font, ref string? color)
        {
            if (Peek != '\\')
                return false;

            int start = _pos;
            var command = ReadCommandName();
            switch (command)
            {
                case "displaystyle":
                    style = MathStyleLevel.Display;
                    return true;
                case "textstyle":
                    style = MathStyleLevel.Text;
                    return true;
                case "scriptstyle":
                    style = MathStyleLevel.Script;
                    return true;
                case "scriptscriptstyle":
                    style = MathStyleLevel.ScriptScript;
                    return true;
                case "rm" or "bf" or "it" or "sf" or "tt":
                    font = FontCommands[command];
                    return true;
                case "color":
                    SkipBracketOption();
                    if (!TryReadBraceText(out var name))
                        break;
                    if (!string.IsNullOrWhiteSpace(name))
                        color = name.Trim();
                    return true;
            }

            _pos = start;
            return false;
        }

        /// <summary>Wraps each node on its own, so a long run of switches never nests.</summary>
        private static MathNode ApplySwitches(MathNode node, MathStyleLevel? style, MathFontStyle? font, string? color)
        {
            if (style is not null || font is not null)
                node = new MathStyleNode(style, font, node);
            return color is null ? node : new MathColorNode(color, node);
        }

        private MathNode? ParseAtomWithScripts(int depth)
        {
            if (IsTooDeep(depth))
                return null;

            // A script may stand alone, as in "^2" or "_i"
            var baseNode = Peek is '^' or '_' ? MathRowNode.Empty : ParseAtom(depth);
            return baseNode is null ? null : AttachScripts(baseNode, depth);
        }

        private MathNode AttachScripts(MathNode baseNode, int depth)
        {
            MathNode? sup = null;
            MathNode? sub = null;
            int primeCount = 0;

            while (true)
            {
                SkipWhitespaceAndComments();
                if (IsCommandAt(_pos, "limits") || IsCommandAt(_pos, "nolimits"))
                {
                    bool forceLimits = ReadCommandName() == "limits";
                    if (baseNode is MathBigOpNode bigOp)
                        baseNode = bigOp with { ForceLimits = forceLimits };
                    continue;
                }

                char script = Peek;
                if (script is not ('^' or '_' or '\''))
                    break;

                // Like LaTeX, don't guess whether "2^2^n" means (2^2)^n or 2^(2^n)
                if ((script == '_' ? sub : sup) is not null)
                {
                    GiveUp();
                    break;
                }

                _pos++;
                if (script == '\'')
                    primeCount++;
                else if (script == '^')
                    sup = ParseRequiredArgument(depth + 1);
                else
                    sub = ParseRequiredArgument(depth + 1);
            }

            if (primeCount > 0)
            {
                string primes = primeCount switch
                {
                    1 => "\u2032",
                    2 => "\u2033",
                    3 => "\u2034",
                    _ => new string('\u2032', primeCount)
                };
                var primeNode = new MathTextNode(primes, MathAtomKind.Ordinary);
                sup = sup is null ? primeNode : CombineNodes(primeNode, sup);
            }

            if (sup is null && sub is null)
                return baseNode;

            return baseNode switch
            {
                // An operator that already has limits, as in "{\sum_a}_b", keeps them and takes the new ones as scripts
                MathBigOpNode { Lower: null, Upper: null } op => op with { Lower = sub, Upper = sup },

                // The label of a brace stands beyond its tip, not beside it
                MathAccentNode { Kind: MathAccentKind.UnderBrace or MathAccentKind.OverBrace } =>
                    new MathStackNode(baseNode, Above: sup, Below: sub),

                _ => new MathScriptNode(baseNode, sup, sub)
            };
        }

        private MathNode ParseGroup(int depth)
        {
            _pos++; // consume '{'
            var content = ParseSequence(depth, stopOnCloseBrace: true);
            if (Peek == '}')
                _pos++;
            return content;
        }

        private MathNode? ParseAtom(int depth)
        {
            if (Eof || IsTooDeep(depth))
                return null;

            char c = Peek;

            // Brace group: { ... }
            if (c == '{')
                return ParseGroup(depth + 1);

            // Explicit non-breaking space '~'
            if (c == '~')
            {
                _pos++;
                return new MathSpaceNode(0.333);
            }

            // LaTeX command
            if (c == '\\')
                return ParseCommand(depth);

            // Numbers: group contiguous digits and decimal dots (e.g. 3.14, 349)
            if (char.IsAsciiDigit(c))
            {
                int start = _pos;
                while (_pos < _src.Length && (char.IsAsciiDigit(_src[_pos]) ||
                       (_src[_pos] == '.' && _pos + 1 < _src.Length && char.IsAsciiDigit(_src[_pos + 1]))))
                {
                    _pos++;
                }
                return new MathTextNode(_src[start.._pos], MathAtomKind.Number);
            }

            return ClassifyCharacter(ReadTextElement());
        }

        /// <summary>Reads a macro or script argument: a brace group, or else exactly one token.</summary>
        private MathNode ParseRequiredArgument(int depth)
        {
            SkipWhitespaceAndComments();
            if (Eof || IsScopeEndAt(_pos))
                return MathRowNode.Empty;

            if (Peek == '{')
                return ParseGroup(depth + 1);

            if (char.IsAsciiDigit(Peek))
                return new MathTextNode(_src[_pos++].ToString(), MathAtomKind.Number);

            return ParseAtom(depth + 1) ?? MathRowNode.Empty;
        }

        /// <summary>Reads an optional "[...]" argument. Without its closing bracket, "[" is content.</summary>
        private MathNode? ParseBracketArgument(int depth)
        {
            int end = Peek == '[' ? FindGroupEnd(_pos) : -1;
            if (end < 0)
                return null;

            var nested = new ParserState(_src[(_pos + 1)..(end - 1)]);
            _pos = end;
            var content = nested.ParseSequence(depth + 1);
            if (nested.IsIncomplete)
                GiveUp();
            return content;
        }

        private MathNode? ParseCommand(int depth)
        {
            int start = _pos;
            var cmd = ReadCommandName();
            if (cmd.Length == 0)
                return null;

            // Spaces, including "\" before a line break
            if (ExplicitSpaces.TryGetValue(char.IsWhiteSpace(cmd[0]) ? " " : cmd, out var spaceEm))
                return new MathSpaceNode(spaceEm);

            // Escaped literal punctuation/symbols
            switch (cmd)
            {
                case "{": return new MathTextNode("{", MathAtomKind.Open);
                case "}": return new MathTextNode("}", MathAtomKind.Close);
                case "%": return new MathTextNode("%", MathAtomKind.Ordinary);
                case "$": return new MathTextNode("$", MathAtomKind.Ordinary);
                case "&": return new MathTextNode("&", MathAtomKind.Ordinary);
                case "#": return new MathTextNode("#", MathAtomKind.Ordinary);
                case "_": return new MathTextNode("_", MathAtomKind.Ordinary);
                case "|": return new MathTextNode("\u2016", MathAtomKind.Ordinary);
            }

            // Fractions & binomials
            if (cmd is "frac" or "dfrac" or "tfrac" or "cfrac")
            {
                if (cmd == "cfrac")
                    SkipBracketOption(IsPosition);
                var num = ParseRequiredArgument(depth + 1);
                var den = ParseRequiredArgument(depth + 1);
                var style = cmd switch
                {
                    "dfrac" or "cfrac" => MathFractionStyle.Display,
                    "tfrac" => MathFractionStyle.Text,
                    _ => MathFractionStyle.Auto
                };
                return new MathFractionNode(num, den, HasRule: true, Style: style);
            }

            if (cmd is "binom" or "dbinom" or "tbinom")
            {
                var num = ParseRequiredArgument(depth + 1);
                var den = ParseRequiredArgument(depth + 1);
                var style = cmd switch
                {
                    "dbinom" => MathFractionStyle.Display,
                    "tbinom" => MathFractionStyle.Text,
                    _ => MathFractionStyle.Auto
                };
                return new MathFractionNode(num, den, HasRule: false, Style: style, LeftDelimiter: "(", RightDelimiter: ")");
            }

            // Square root / nth root: \sqrt[n]{x} or \sqrt{x}
            if (cmd == "sqrt")
            {
                SkipWhitespaceAndComments();
                var index = ParseBracketArgument(depth + 1);
                var radicand = ParseRequiredArgument(depth + 1);
                return new MathSqrtNode(radicand, index);
            }

            // Auto-scaling delimiters: \left <delim> ... \right <delim>
            if (cmd == "left")
            {
                SkipWhitespaceAndComments();
                bool isBareBrace = Peek == '{'; // "\left{ ... \right}" is a common slip for "\left\{ ... \right\}"
                string leftDelim = ReadDelimiter();
                var inner = ParseSequence(depth + 1, stopOnCloseBrace: true, stopOnRight: true);
                string rightDelim = ".";
                if (IsCommandAt(_pos, "right"))
                {
                    ReadCommandName();
                    SkipWhitespaceAndComments();
                    rightDelim = isBareBrace && Peek == '}' ? _src[_pos++].ToString() : ReadDelimiter();
                }
                return new MathDelimitedNode(leftDelim, rightDelim, inner);
            }

            if (cmd == "middle")
            {
                string midDelim = ReadDelimiter();
                return midDelim == "." ? null : new MathTextNode(midDelim, MathAtomKind.Relation, Scale: 1.25);
            }

            // Stray \right without matching \left
            if (cmd == "right")
            {
                string d = ReadDelimiter();
                return d == "." ? null : new MathTextNode(d, MathAtomKind.Close);
            }

            // Manual delimiter sizing: \big(, \Big[, \bigg\{, \Bigg|
            if (DelimiterScaleCommands.TryGetValue(cmd, out var delimScale))
            {
                string d = ReadDelimiter(allowBraces: true);
                if (d == ".") return null;
                var kind = cmd.EndsWith('l') ? MathAtomKind.Open
                    : cmd.EndsWith('r') ? MathAtomKind.Close
                    : MathAtomKind.Ordinary;
                return new MathTextNode(d, kind, Scale: delimScale);
            }

            // Environments: \begin{pmatrix} ... \end{pmatrix}, cases, aligned, matrix, array, ...
            if (cmd == "begin")
            {
                return TryReadBraceText(out var environment)
                    ? ParseEnvironment(environment.Trim(), start, depth + 1)
                    : ReadSource(start);
            }

            // The start of a closing tag that is still streaming in draws nothing. Any other \end here closes
            // something that isn't open, so there is no telling where the terms around it belong.
            if (cmd == "end")
            {
                if (!IsStartOfTagName(_src.AsSpan(_pos).Trim()))
                    GiveUp();
                _pos = _src.Length;
                return null;
            }

            // Text commands (preserve spaces verbatim!)
            if (cmd is "text" or "textrm" or "textbf" or "textit" or "texttt" or "textsf" or "mbox" or "hbox")
            {
                var rawText = ReadRawBraceText();
                var style = cmd switch
                {
                    "textbf" => MathFontStyle.Bold,
                    "textit" => MathFontStyle.Italic,
                    "texttt" => MathFontStyle.Monospace,
                    "textsf" => MathFontStyle.SansSerif,
                    _ => MathFontStyle.Roman
                };
                return new MathTextNode(rawText, MathAtomKind.Text, style);
            }

            // Custom named operators: \operatorname{Var}, \operatorname*{argmax}
            if (cmd == "operatorname")
            {
                SkipWhitespaceAndComments();
                bool isLimits = Peek == '*';
                if (isLimits)
                    _pos++;
                var opText = ReadRawBraceText().Trim();
                if (isLimits)
                    return new MathBigOpNode(opText, null, null, IsIntegral: false, IsWordOperator: true);
                return new MathTextNode(opText, MathAtomKind.FunctionName, MathFontStyle.Roman);
            }

            // Accents & over/under decorations
            if (AccentCommands.TryGetValue(cmd, out var accentKind))
            {
                var content = ParseRequiredArgument(depth + 1);
                return new MathAccentNode(accentKind, content);
            }

            // Overset / underset / stackrel
            if (cmd is "overset" or "stackrel")
            {
                var above = ParseRequiredArgument(depth + 1);
                var baseExpr = ParseRequiredArgument(depth + 1);
                return new MathStackNode(baseExpr, Above: above, Below: null);
            }

            if (cmd == "underset")
            {
                var below = ParseRequiredArgument(depth + 1);
                var baseExpr = ParseRequiredArgument(depth + 1);
                return new MathStackNode(baseExpr, Above: null, Below: below);
            }

            // \boxed{...}
            if (cmd == "boxed")
            {
                var content = ParseRequiredArgument(depth + 1);
                return new MathBoxedNode(content);
            }

            // \textcolor{color}{content}
            if (cmd == "textcolor")
            {
                SkipBracketOption();
                if (!TryReadBraceText(out var colorName))
                    return ReadSource(start);

                var content = ParseRequiredArgument(depth + 1);
                return string.IsNullOrWhiteSpace(colorName) ? content : new MathColorNode(colorName.Trim(), content);
            }

            // \phantom{...} / \hphantom / \vphantom
            if (cmd is "phantom" or "hphantom" or "vphantom")
            {
                var content = ParseRequiredArgument(depth + 1);
                return new MathPhantomNode(content);
            }

            // \hspace{...} / \hspace*{...}
            if (cmd == "hspace")
            {
                if (Peek == '*')
                    _pos++;
                return TryReadBraceText(out var length)
                    ? new MathSpaceNode(ParseLengthToEm(length))
                    : ReadSource(start);
            }

            // \not followed by a relation symbol (e.g. \not=, \not\in, \not\subset)
            if (cmd == "not")
            {
                return ParseRequiredArgument(depth + 1) switch
                {
                    MathRowNode { Children.Count: 0 } => ReadSource(start),
                    MathTextNode { Kind: not MathAtomKind.Text } symbol => symbol with { Text = Negate(symbol.Text) },
                    var other => new MathAccentNode(MathAccentKind.Cancel, other)
                };
            }

            // Font style wrappers: \mathbb{R}, \mathbf{x}, \mathrm{d}, \mathcal{L}, ...
            if (FontCommands.TryGetValue(cmd, out var fontStyle))
            {
                var content = ParseRequiredArgument(depth + 1);
                return new MathStyleNode(null, fontStyle, content);
            }

            // Big operators: \sum, \prod, \int, \lim, \max, \min, ...
            if (BigOperators.TryGetValue(cmd, out var bigOp))
                return new MathBigOpNode(bigOp.Glyph, null, null, bigOp.IsIntegral, bigOp.IsWord);

            // Modulo: a \bmod n, a \pmod{n}
            if (cmd == "bmod")
                return new MathTextNode("mod", MathAtomKind.BinaryOp, MathFontStyle.Roman);

            if (cmd == "pmod")
            {
                return new MathRowNode(
                [
                    new MathSpaceNode(1.0),
                    new MathTextNode("(", MathAtomKind.Open),
                    new MathTextNode("mod", MathAtomKind.Ordinary, MathFontStyle.Roman),
                    new MathSpaceNode(0.333),
                    ParseRequiredArgument(depth + 1),
                    new MathTextNode(")", MathAtomKind.Close)
                ]);
            }

            // Named standard functions: \sin, \cos, \log, \exp, \det, ...
            if (FunctionNames.Contains(cmd))
                return new MathTextNode(cmd, MathAtomKind.FunctionName, MathFontStyle.Roman);

            // Symbol table (Greek, binary operators, relations, arrows, sets, misc)
            if (SymbolTable.TryGetValue(cmd, out var sym))
                return new MathTextNode(sym.Glyph, sym.Kind);

            // Commands that only adjust spacing or box size around their argument
            if (cmd is "mathord" or "mathbin" or "mathrel" or "mathopen" or "mathclose" or "mathpunct" or "mathinner"
                or "mathop" or "smash" or "substack")
            {
                if (cmd == "smash")
                    SkipBracketOption(IsPosition);
                return ParseRequiredArgument(depth + 1);
            }

            // Equation number: \tag{1} reads (1), \tag*{1} reads 1
            if (cmd == "tag")
            {
                bool isBare = Peek == '*';
                if (isBare)
                    _pos++;
                if (!TryReadBraceText(out var tag))
                    return ReadSource(start);

                return new MathRowNode(
                [
                    new MathSpaceNode(2.0),
                    new MathTextNode(isBare ? tag : $"({tag})", MathAtomKind.Text, MathFontStyle.Roman)
                ]);
            }

            // Cross-reference names are never displayed
            if (cmd == "label")
                return TryReadBraceText(out _) ? null : ReadSource(start);

            // Layout commands that carry no visible glyph
            if (cmd is "nonumber" or "notag" or "allowbreak" or "strut" or "mathstrut" or "/" or "-")
                return null;

            // Anything else stays readable as source, so no term is lost
            return ReadSource(start);
        }

        private MathNode ParseEnvironment(string name, int start, int depth)
        {
            if (IsTooDeep(depth))
                return MathRowNode.Empty;

            (string? Left, string? Right, MathColumnAlign[]? Alignments)? layout = name switch
            {
                "matrix" or "smallmatrix" or "array" => (null, null, null),
                "pmatrix" => ("(", ")", null),
                "bmatrix" => ("[", "]", null),
                "Bmatrix" => ("{", "}", null),
                "vmatrix" => ("|", "|", null),
                "Vmatrix" => ("\u2016", "\u2016", null),
                "cases" or "dcases" => ("{", ".", [MathColumnAlign.Left, MathColumnAlign.Left]),
                "rcases" => (".", "}", [MathColumnAlign.Left, MathColumnAlign.Left]),
                "aligned" or "align" or "align*" or "split" or "eqnarray" or "eqnarray*" or "alignedat" or "alignat"
                    or "alignat*" or "flalign" or "flalign*"
                    => (null, null, [MathColumnAlign.Right, MathColumnAlign.Left]),
                "gathered" or "gather" or "gather*" or "equation" or "equation*" or "multline" or "multline*"
                    => (null, null, [MathColumnAlign.Center]),
                _ => null
            };
            if (layout is not { } format)
                return ReadEnvironmentSource(name, start);

            if (name is "array" or "aligned" or "gathered" or "alignedat")
                SkipBracketOption(IsPosition);

            // The columns of an array, or a number of equations that the "&" separators already show
            string? columnSpec = null;
            if (name is "array" or "alignedat" or "alignat" or "alignat*")
            {
                SkipWhitespaceAndComments();
                if (Peek == '{' && !TryReadBraceText(out columnSpec))
                    return ReadEnvironmentSource(name, start);
            }

            IReadOnlyList<MathColumnAlign>? alignments = format.Alignments;
            List<int>? columnRules = null;
            if (name == "array" && columnSpec is not null)
            {
                var columns = new List<MathColumnAlign>();
                columnRules = [0];
                if (!new ParserState(columnSpec).TryParseColumns(columns, columnRules, depth))
                    return ReadEnvironmentSource(name, start);
                if (columns.Count > 0)
                    alignments = columns;
            }

            var rows = new List<IReadOnlyList<MathNode>>();
            var rowRules = new List<int> { 0 };
            var row = new List<MathNode>();
            var outerEnvironment = _environment;
            _environment = name;

            while (true)
            {
                SkipWhitespaceAndComments();
                if (Eof || IsEnvironmentTagAt(_pos, "end", name))
                    break;

                if (row.Count == 0 && (IsCommandAt(_pos, "hline") || IsCommandAt(_pos, "hdashline")))
                {
                    ReadCommandName();
                    rowRules[^1]++;
                    continue;
                }

                row.Add(ParseSequence(depth + 1, stopOnCell: true));
                if (Peek == '&')
                {
                    _pos++;
                }
                else if (IsRowBreakAt(_pos))
                {
                    SkipRowBreak();
                    rows.Add(row);
                    rowRules.Add(0);
                    row = [];
                }
                else
                {
                    break;
                }
            }

            _environment = outerEnvironment;
            if (IsEnvironmentTagAt(_pos, "end", name))
            {
                ReadCommandName();
                TryReadBraceText(out _);
            }

            // An empty matrix still shows its delimiters, but a trailing "\\" doesn't start another row
            if (rows.Count == 0 && row.Count == 0)
                row.Add(MathRowNode.Empty);
            if (rows.Count == 0 || row is not ([] or [MathRowNode { Children.Count: 0 }]))
            {
                rows.Add(row);
                rowRules.Add(0);
            }

            // One long row of "&" and many short rows would ask for millions of empty cells
            if (rows.Count * rows.Max(cells => cells.Count) > MaxMatrixCells)
                GiveUp();

            return new MathMatrixNode(
                name,
                rows,
                format.Left,
                format.Right,
                alignments,
                IsSmall: name == "smallmatrix",
                columnRules,
                rowRules);
        }

        /// <summary>Reads an array's column specification. Returns false when part of it can't be typeset.</summary>
        private bool TryParseColumns(List<MathColumnAlign> alignments, List<int> rules, int depth, bool allowRepeat = true)
        {
            while (true)
            {
                SkipWhitespaceAndComments();
                if (Eof)
                    return true;

                char column = _src[_pos++];
                switch (column)
                {
                    case 'l' or 'c' or 'r':
                        alignments.Add(column switch
                        {
                            'l' => MathColumnAlign.Left,
                            'c' => MathColumnAlign.Center,
                            _ => MathColumnAlign.Right
                        });
                        rules.Add(0);
                        break;

                    case '|' or ':':
                        rules[^1]++;
                        break;

                    // Repeated columns, as in *{3}{r}
                    case '*' when allowRepeat:
                        if (!TryReadBraceText(out var count)
                            || !TryReadBraceText(out var repeated)
                            || !int.TryParse(count.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int times)
                            || times is < 1 or > 100)
                            return false;

                        for (int i = 0; i < times; i++)
                        {
                            if (!new ParserState(repeated).TryParseColumns(alignments, rules, depth, allowRepeat: false))
                                return false;
                        }
                        break;

                    // A custom separator is only ignored when it draws nothing, as in @{} or @{\quad}
                    case '@' or '!':
                        if (!TryReadBraceText(out var separator))
                            return false;

                        var content = new ParserState(separator);
                        if (content.ParseSequence(depth + 1) is not (MathSpaceNode or MathRowNode { Children.Count: 0 })
                            || content.IsIncomplete)
                            return false;
                        break;

                    default:
                        return false;
                }
            }
        }

        /// <summary>Shows an unsupported environment as source, up to its matching <c>\end</c>.</summary>
        private MathNode ReadEnvironmentSource(string name, int start)
        {
            int nesting = 1;
            while (!Eof)
            {
                if (IsEnvironmentTagAt(_pos, "end", name) && --nesting == 0)
                {
                    _pos = _src.IndexOf('}', _pos) + 1;
                    break;
                }

                if (IsEnvironmentTagAt(_pos, "begin", name))
                    nesting++;
                _pos += Peek == '\\' ? 2 : 1;
            }

            _pos = Math.Min(_pos, _src.Length);
            return CreateSourceNode(_src[start.._pos]);
        }

        /// <summary>
        /// Reads a command and the arguments that directly follow it as source, for a construct
        /// that can't be typeset: showing what was written beats dropping or misreading a term.
        /// </summary>
        private MathNode ReadSource(int start)
        {
            _pos = start;
            ReadCommandName();
            while (Peek is '[' or '{')
            {
                int end = FindGroupEnd(_pos);
                if (end < 0 && Peek == '[')
                    break;
                _pos = end < 0 ? _src.Length : end;
            }

            var source = _src[start.._pos];
            return CreateSourceNode(char.IsWhiteSpace(Peek) ? source + " " : source);
        }

        /// <summary>Whether a macro has run out of arguments, because what follows closes its scope.</summary>
        private bool IsScopeEndAt(int index) =>
            _src[index] is '}' or '&' || IsRowBreakAt(index) || IsCommandAt(index, "right") || IsCommandAt(index, "end");

        private bool IsRowBreakAt(int index) =>
            (index + 1 < _src.Length && _src[index] == '\\' && _src[index + 1] == '\\') || IsCommandAt(index, "cr");

        private void SkipRowBreak()
        {
            ReadCommandName();
            if (Peek == '*')
                _pos++;

            // "\\[2pt]" sets the row gap, whereas "\\ [b, c]" starts the next row with a bracket
            SkipWhitespaceAndComments();
            SkipBracketOption(static option => TryParseLength(option, out _));
        }

        /// <summary>Skips a short "[...]" option; one that isn't recognized is left as content.</summary>
        private void SkipBracketOption(Func<string, bool>? isOption = null)
        {
            const int maxOptionLength = 40;
            if (Peek != '[')
                return;

            int close = _src.IndexOf(']', _pos, Math.Min(maxOptionLength, _src.Length - _pos));
            if (close > 0 && (isOption is null || isOption(_src[(_pos + 1)..close])))
                _pos = close + 1;
        }

        private static bool IsPosition(string option) => option is "l" or "c" or "r" or "t" or "b";

        /// <summary>Returns the index just past the bracket matching the one at <paramref name="open"/>, or -1.</summary>
        private int FindGroupEnd(int open)
        {
            char close = _src[open] == '{' ? '}' : ']';
            int braceDepth = 0;
            for (int i = open + 1; i < _src.Length; i++)
            {
                char c = _src[i];
                if (c == close && braceDepth == 0)
                    return i + 1;

                if (c == '\\')
                    i++;
                else if (c == '{')
                    braceDepth++;
                else if (c == '}' && --braceDepth < 0)
                    return -1;
            }

            return -1;
        }

        /// <summary>
        /// Reads a "{...}" text argument, or returns false without consuming anything. One that never closes
        /// isn't read either, because it would swallow the rest of the formula.
        /// </summary>
        private bool TryReadBraceText([NotNullWhen(true)] out string? text)
        {
            int start = _pos;
            SkipWhitespaceAndComments();
            if (Peek == '{' && FindGroupEnd(_pos) >= 0)
            {
                text = ReadRawBraceText();
                return true;
            }

            _pos = start;
            text = null;
            return false;
        }

        private string ReadRawBraceText()
        {
            SkipWhitespaceAndComments();
            if (Eof || IsScopeEndAt(_pos))
                return string.Empty;

            if (Peek != '{')
            {
                int start = _pos;
                if (Peek == '\\')
                    ReadCommandName();
                else
                    ReadTextElement();
                return _src[start.._pos];
            }

            _pos++; // consume '{'
            var sb = new StringBuilder();
            int braceDepth = 1;

            while (!Eof)
            {
                char c = _src[_pos++];
                if (c == '{')
                    braceDepth++;
                else if (c == '}' && --braceDepth == 0)
                    break;

                if (c is '\n' or '\t')
                {
                    sb.Append(' ');
                }
                else if (c == '\\' && Peek is '{' or '}' or '%' or '$' or '&' or '#' or '_' or ' ')
                {
                    sb.Append(_src[_pos++]);
                }
                else if (c == '\\' && Peek == ',')
                {
                    sb.Append('\u2009'); // thin space
                    _pos++;
                }
                else if (c == '\\' && Peek == '\\')
                {
                    sb.Append(@"\\");
                    _pos++;
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        /// <summary>Reads a delimiter glyph, or "." (none) when no delimiter follows.</summary>
        private string ReadDelimiter(bool allowBraces = false)
        {
            SkipWhitespaceAndComments();
            if (Eof || IsScopeEndAt(_pos))
                return ".";

            // \big{(} is accepted like \big(, but any other group is content
            if (allowBraces && Peek == '{')
            {
                int end = FindGroupEnd(_pos);
                if (end < 0)
                    return ".";

                var nested = new ParserState(_src[(_pos + 1)..(end - 1)]);
                var delimiter = nested.ReadDelimiter();
                nested.SkipWhitespaceAndComments();
                if (!nested.Eof)
                    return ".";

                _pos = end;
                return delimiter;
            }

            if (Peek == '\\')
            {
                int start = _pos;
                var cmd = ReadCommandName();
                return cmd switch
                {
                    "{" or "}" => cmd,
                    "|" => "\u2016",
                    _ => SymbolTable.TryGetValue(cmd, out var symbol) ? symbol.Glyph : _src[start.._pos]
                };
            }

            return ReadTextElement() switch
            {
                "<" => "\u27E8",
                ">" => "\u27E9",
                var delimiter => delimiter
            };
        }

        private string ReadCommandName()
        {
            if (Peek != '\\')
                return string.Empty;

            _pos++; // consume '\'
            if (Eof)
                return string.Empty;

            if (!char.IsAsciiLetter(Peek))
                return ReadTextElement();

            int start = _pos;
            while (char.IsAsciiLetter(Peek))
                _pos++;

            return _src[start.._pos];
        }

        /// <summary>Reads one user-perceived character, so surrogate pairs and combining marks stay together.</summary>
        private string ReadTextElement()
        {
            int start = _pos;
            _pos += StringInfo.GetNextTextElementLength(_src.AsSpan(start));
            return _src[start.._pos];
        }

        private bool IsCommandAt(int index, string name)
        {
            if (index >= _src.Length || _src[index] != '\\')
                return false;

            int cmdStart = index + 1;
            if (cmdStart + name.Length > _src.Length)
                return false;

            if (!_src.AsSpan(cmdStart, name.Length).Equals(name.AsSpan(), StringComparison.Ordinal))
                return false;

            int after = cmdStart + name.Length;
            return after >= _src.Length || !char.IsAsciiLetter(_src[after]);
        }

        /// <summary>Whether <c>\begin{name}</c> or <c>\end{name}</c> starts at <paramref name="index"/>.</summary>
        private bool IsEnvironmentTagAt(int index, string tag, string name)
        {
            if (!IsCommandAt(index, tag))
                return false;

            int open = index + 1 + tag.Length;
            while (open < _src.Length && char.IsWhiteSpace(_src[open]))
                open++;

            if (open >= _src.Length || _src[open] != '{')
                return false;

            int close = _src.IndexOf('}', open);
            return close > 0
                && _src.AsSpan(open + 1, close - open - 1).Trim().Equals(name.AsSpan(), StringComparison.Ordinal);
        }

        /// <summary>Whether the input stops in the middle of a tag, as in <c>\end{pmat</c>.</summary>
        private static bool IsStartOfTagName(ReadOnlySpan<char> argument)
        {
            if (argument.IsEmpty)
                return true;
            if (argument[0] != '{')
                return false;

            foreach (char c in argument[1..])
            {
                if (!char.IsAsciiLetter(c) && c != '*')
                    return false;
            }

            return true;
        }

        private static MathNode ClassifyCharacter(string element)
        {
            char c = element[0];
            var node = c switch
            {
                '+' => new MathTextNode("+", MathAtomKind.BinaryOp),
                '-' => new MathTextNode("\u2212", MathAtomKind.BinaryOp), // true mathematical minus sign
                '*' => new MathTextNode("\u2217", MathAtomKind.BinaryOp),
                '/' => new MathTextNode("/", MathAtomKind.Ordinary),
                '=' => new MathTextNode("=", MathAtomKind.Relation),
                '<' => new MathTextNode("<", MathAtomKind.Relation),
                '>' => new MathTextNode(">", MathAtomKind.Relation),
                ',' => new MathTextNode(",", MathAtomKind.Punctuation),
                ';' => new MathTextNode(";", MathAtomKind.Punctuation),
                ':' => new MathTextNode(":", MathAtomKind.Relation),
                '(' => new MathTextNode("(", MathAtomKind.Open),
                '[' => new MathTextNode("[", MathAtomKind.Open),
                ')' => new MathTextNode(")", MathAtomKind.Close),
                ']' => new MathTextNode("]", MathAtomKind.Close),
                '|' => new MathTextNode("|", MathAtomKind.Ordinary),
                '!' => new MathTextNode("!", MathAtomKind.Close),
                '.' => new MathTextNode(".", MathAtomKind.Number),
                _ when char.IsAsciiLetter(c) => new MathTextNode(c.ToString(), MathAtomKind.Variable),
                _ => new MathTextNode(c.ToString(), MathAtomKind.Ordinary)
            };

            return element.Length == 1 ? node : node with { Text = node.Text + element[1..] };
        }

        private static string Negate(string symbol) => symbol switch
        {
            "=" => "\u2260",
            "\u2208" => "\u2209",
            "\u2282" => "\u2284",
            "\u2286" => "\u2288",
            "\u2261" => "\u2262",
            "\u2248" => "\u2249",
            "<" => "\u226E",
            ">" => "\u226F",
            "\u2264" => "\u2270",
            "\u2265" => "\u2271",
            _ => symbol + "\u0338"
        };

        private static MathNode WrapRow(List<MathNode> items) => items.Count switch
        {
            0 => MathRowNode.Empty,
            1 => items[0],
            _ => new MathRowNode(items.ToArray())
        };

        private static MathNode CombineNodes(MathNode a, MathNode b)
        {
            var list = new List<MathNode>(4);
            if (a is MathRowNode ra) list.AddRange(ra.Children); else list.Add(a);
            if (b is MathRowNode rb) list.AddRange(rb.Children); else list.Add(b);
            return new MathRowNode(list);
        }

        private static double ParseLengthToEm(string spec) =>
            TryParseLength(spec, out double em) ? Math.Clamp(em, -2.0, 10.0) : 0.5;

        private static bool TryParseLength(string text, out double em)
        {
            em = 0;
            var length = text.Trim();
            return length.Length > 2
                && LengthUnits.TryGetValue(length[^2..].ToLowerInvariant(), out double unit)
                && double.TryParse(length[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                && double.IsFinite(em = value * unit);
        }
    }

    private static HashSet<string> CreateFunctionNames() => new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "cot", "sec", "csc",
        "arcsin", "arccos", "arctan",
        "sinh", "cosh", "tanh", "coth",
        "log", "ln", "lg", "exp",
        "det", "dim", "gcd", "lcm", "hom", "ker", "deg", "arg",
        "Pr", "Re", "Im", "mod",
        "Var", "Cov", "Corr", "Bias", "MSE", "RMSE", "SE", "CI", "SD", "IQR",
        "softmax", "sigmoid", "relu", "sgn", "sign", "tr", "diag", "rank", "span"
    };

    private static Dictionary<string, (string Glyph, bool IsIntegral, bool IsWord)> CreateBigOperators() => new(StringComparer.Ordinal)
    {
        ["sum"] = ("\u2211", false, false),
        ["prod"] = ("\u220F", false, false),
        ["coprod"] = ("\u2210", false, false),
        ["int"] = ("\u222B", true, false),
        ["iint"] = ("\u222C", true, false),
        ["iiint"] = ("\u222D", true, false),
        ["oint"] = ("\u222E", true, false),
        ["bigcup"] = ("\u22C3", false, false),
        ["bigcap"] = ("\u22C2", false, false),
        ["bigoplus"] = ("\u2A01", false, false),
        ["bigotimes"] = ("\u2A02", false, false),
        ["bigvee"] = ("\u22C1", false, false),
        ["bigwedge"] = ("\u22C0", false, false),
        ["bigsqcup"] = ("\u2A06", false, false),
        ["biguplus"] = ("\u2A04", false, false),
        ["lim"] = ("lim", false, true),
        ["limsup"] = ("lim sup", false, true),
        ["liminf"] = ("lim inf", false, true),
        ["max"] = ("max", false, true),
        ["min"] = ("min", false, true),
        ["sup"] = ("sup", false, true),
        ["inf"] = ("inf", false, true),
        ["argmax"] = ("arg max", false, true),
        ["argmin"] = ("arg min", false, true),
    };

    private static Dictionary<string, (string Glyph, MathAtomKind Kind)> CreateSymbolTable() => new(StringComparer.Ordinal)
    {
        // Lowercase Greek (italic math variables)
        ["alpha"] = ("\u03B1", MathAtomKind.Variable),
        ["beta"] = ("\u03B2", MathAtomKind.Variable),
        ["gamma"] = ("\u03B3", MathAtomKind.Variable),
        ["delta"] = ("\u03B4", MathAtomKind.Variable),
        ["epsilon"] = ("\u03F5", MathAtomKind.Variable),
        ["varepsilon"] = ("\u03B5", MathAtomKind.Variable),
        ["zeta"] = ("\u03B6", MathAtomKind.Variable),
        ["eta"] = ("\u03B7", MathAtomKind.Variable),
        ["theta"] = ("\u03B8", MathAtomKind.Variable),
        ["vartheta"] = ("\u03D1", MathAtomKind.Variable),
        ["iota"] = ("\u03B9", MathAtomKind.Variable),
        ["kappa"] = ("\u03BA", MathAtomKind.Variable),
        ["lambda"] = ("\u03BB", MathAtomKind.Variable),
        ["mu"] = ("\u03BC", MathAtomKind.Variable),
        ["nu"] = ("\u03BD", MathAtomKind.Variable),
        ["xi"] = ("\u03BE", MathAtomKind.Variable),
        ["omicron"] = ("\u03BF", MathAtomKind.Variable),
        ["pi"] = ("\u03C0", MathAtomKind.Variable),
        ["varpi"] = ("\u03D6", MathAtomKind.Variable),
        ["rho"] = ("\u03C1", MathAtomKind.Variable),
        ["varrho"] = ("\u03F1", MathAtomKind.Variable),
        ["sigma"] = ("\u03C3", MathAtomKind.Variable),
        ["varsigma"] = ("\u03C2", MathAtomKind.Variable),
        ["tau"] = ("\u03C4", MathAtomKind.Variable),
        ["upsilon"] = ("\u03C5", MathAtomKind.Variable),
        ["phi"] = ("\u03D5", MathAtomKind.Variable),
        ["varphi"] = ("\u03C6", MathAtomKind.Variable),
        ["chi"] = ("\u03C7", MathAtomKind.Variable),
        ["psi"] = ("\u03C8", MathAtomKind.Variable),
        ["omega"] = ("\u03C9", MathAtomKind.Variable),

        // Uppercase Greek (upright ordinary in TeX)
        ["Gamma"] = ("\u0393", MathAtomKind.Ordinary),
        ["Delta"] = ("\u0394", MathAtomKind.Ordinary),
        ["Theta"] = ("\u0398", MathAtomKind.Ordinary),
        ["Lambda"] = ("\u039B", MathAtomKind.Ordinary),
        ["Xi"] = ("\u039E", MathAtomKind.Ordinary),
        ["Pi"] = ("\u03A0", MathAtomKind.Ordinary),
        ["Sigma"] = ("\u03A3", MathAtomKind.Ordinary),
        ["Upsilon"] = ("\u03A5", MathAtomKind.Ordinary),
        ["Phi"] = ("\u03A6", MathAtomKind.Ordinary),
        ["Psi"] = ("\u03A8", MathAtomKind.Ordinary),
        ["Omega"] = ("\u03A9", MathAtomKind.Ordinary),

        // Binary operators
        ["pm"] = ("\u00B1", MathAtomKind.BinaryOp),
        ["mp"] = ("\u2213", MathAtomKind.BinaryOp),
        ["times"] = ("\u00D7", MathAtomKind.BinaryOp),
        ["div"] = ("\u00F7", MathAtomKind.BinaryOp),
        ["cdot"] = ("\u22C5", MathAtomKind.BinaryOp),
        ["ast"] = ("\u2217", MathAtomKind.BinaryOp),
        ["star"] = ("\u22C6", MathAtomKind.BinaryOp),
        ["circ"] = ("\u2218", MathAtomKind.BinaryOp),
        ["bullet"] = ("\u2022", MathAtomKind.BinaryOp),
        ["oplus"] = ("\u2295", MathAtomKind.BinaryOp),
        ["ominus"] = ("\u2296", MathAtomKind.BinaryOp),
        ["otimes"] = ("\u2297", MathAtomKind.BinaryOp),
        ["oslash"] = ("\u2298", MathAtomKind.BinaryOp),
        ["odot"] = ("\u2299", MathAtomKind.BinaryOp),
        ["cup"] = ("\u222A", MathAtomKind.BinaryOp),
        ["cap"] = ("\u2229", MathAtomKind.BinaryOp),
        ["uplus"] = ("\u228E", MathAtomKind.BinaryOp),
        ["sqcap"] = ("\u2293", MathAtomKind.BinaryOp),
        ["sqcup"] = ("\u2294", MathAtomKind.BinaryOp),
        ["vee"] = ("\u2228", MathAtomKind.BinaryOp),
        ["lor"] = ("\u2228", MathAtomKind.BinaryOp),
        ["wedge"] = ("\u2227", MathAtomKind.BinaryOp),
        ["land"] = ("\u2227", MathAtomKind.BinaryOp),
        ["setminus"] = ("\u2216", MathAtomKind.BinaryOp),
        ["wr"] = ("\u2240", MathAtomKind.BinaryOp),
        ["diamond"] = ("\u22C4", MathAtomKind.BinaryOp),
        ["dagger"] = ("\u2020", MathAtomKind.BinaryOp),
        ["ddagger"] = ("\u2021", MathAtomKind.BinaryOp),

        // Relations
        ["le"] = ("\u2264", MathAtomKind.Relation),
        ["leq"] = ("\u2264", MathAtomKind.Relation),
        ["leqslant"] = ("\u2A7D", MathAtomKind.Relation),
        ["ge"] = ("\u2265", MathAtomKind.Relation),
        ["geq"] = ("\u2265", MathAtomKind.Relation),
        ["geqslant"] = ("\u2A7E", MathAtomKind.Relation),
        ["ne"] = ("\u2260", MathAtomKind.Relation),
        ["neq"] = ("\u2260", MathAtomKind.Relation),
        ["approx"] = ("\u2248", MathAtomKind.Relation),
        ["equiv"] = ("\u2261", MathAtomKind.Relation),
        ["cong"] = ("\u2245", MathAtomKind.Relation),
        ["sim"] = ("\u223C", MathAtomKind.Relation),
        ["simeq"] = ("\u2243", MathAtomKind.Relation),
        ["asymp"] = ("\u224D", MathAtomKind.Relation),
        ["propto"] = ("\u221D", MathAtomKind.Relation),
        ["ll"] = ("\u226A", MathAtomKind.Relation),
        ["gg"] = ("\u226B", MathAtomKind.Relation),
        ["prec"] = ("\u227A", MathAtomKind.Relation),
        ["succ"] = ("\u227B", MathAtomKind.Relation),
        ["preceq"] = ("\u2AAF", MathAtomKind.Relation),
        ["succeq"] = ("\u2AB0", MathAtomKind.Relation),
        ["subset"] = ("\u2282", MathAtomKind.Relation),
        ["supset"] = ("\u2283", MathAtomKind.Relation),
        ["subseteq"] = ("\u2286", MathAtomKind.Relation),
        ["supseteq"] = ("\u2287", MathAtomKind.Relation),
        ["subsetneq"] = ("\u228A", MathAtomKind.Relation),
        ["supsetneq"] = ("\u228B", MathAtomKind.Relation),
        ["nsubseteq"] = ("\u2288", MathAtomKind.Relation),
        ["in"] = ("\u2208", MathAtomKind.Relation),
        ["notin"] = ("\u2209", MathAtomKind.Relation),
        ["ni"] = ("\u220B", MathAtomKind.Relation),
        ["owns"] = ("\u220B", MathAtomKind.Relation),
        ["mid"] = ("\u2223", MathAtomKind.Relation),
        ["nmid"] = ("\u2224", MathAtomKind.Relation),
        ["parallel"] = ("\u2225", MathAtomKind.Relation),
        ["perp"] = ("\u22A5", MathAtomKind.Relation),
        ["vdash"] = ("\u22A2", MathAtomKind.Relation),
        ["dashv"] = ("\u22A3", MathAtomKind.Relation),
        ["models"] = ("\u22A8", MathAtomKind.Relation),
        ["coloneqq"] = ("\u2254", MathAtomKind.Relation),
        ["eqqcolon"] = ("\u2255", MathAtomKind.Relation),
        ["triangleq"] = ("\u225C", MathAtomKind.Relation),
        ["doteq"] = ("\u2250", MathAtomKind.Relation),

        // Arrows
        ["to"] = ("\u2192", MathAtomKind.Relation),
        ["gets"] = ("\u2190", MathAtomKind.Relation),
        ["rightarrow"] = ("\u2192", MathAtomKind.Relation),
        ["leftarrow"] = ("\u2190", MathAtomKind.Relation),
        ["leftrightarrow"] = ("\u2194", MathAtomKind.Relation),
        ["Rightarrow"] = ("\u21D2", MathAtomKind.Relation),
        ["Leftarrow"] = ("\u21D0", MathAtomKind.Relation),
        ["Leftrightarrow"] = ("\u21D4", MathAtomKind.Relation),
        ["implies"] = ("\u27F9", MathAtomKind.Relation),
        ["impliedby"] = ("\u27F8", MathAtomKind.Relation),
        ["iff"] = ("\u27FA", MathAtomKind.Relation),
        ["mapsto"] = ("\u21A6", MathAtomKind.Relation),
        ["longmapsto"] = ("\u27FC", MathAtomKind.Relation),
        ["longrightarrow"] = ("\u27F6", MathAtomKind.Relation),
        ["longleftarrow"] = ("\u27F5", MathAtomKind.Relation),
        ["longleftrightarrow"] = ("\u27F7", MathAtomKind.Relation),
        ["Longrightarrow"] = ("\u27F9", MathAtomKind.Relation),
        ["Longleftarrow"] = ("\u27F8", MathAtomKind.Relation),
        ["Longleftrightarrow"] = ("\u27FA", MathAtomKind.Relation),
        ["uparrow"] = ("\u2191", MathAtomKind.Relation),
        ["downarrow"] = ("\u2193", MathAtomKind.Relation),
        ["updownarrow"] = ("\u2195", MathAtomKind.Relation),
        ["Uparrow"] = ("\u21D1", MathAtomKind.Relation),
        ["Downarrow"] = ("\u21D3", MathAtomKind.Relation),
        ["nearrow"] = ("\u2197", MathAtomKind.Relation),
        ["searrow"] = ("\u2198", MathAtomKind.Relation),
        ["swarrow"] = ("\u2199", MathAtomKind.Relation),
        ["nwarrow"] = ("\u2196", MathAtomKind.Relation),
        ["hookrightarrow"] = ("\u21AA", MathAtomKind.Relation),
        ["hookleftarrow"] = ("\u21A9", MathAtomKind.Relation),
        ["rightharpoonup"] = ("\u21C0", MathAtomKind.Relation),
        ["rightharpoondown"] = ("\u21C1", MathAtomKind.Relation),

        // Logic, calculus, sets, misc
        ["infty"] = ("\u221E", MathAtomKind.Ordinary),
        ["partial"] = ("\u2202", MathAtomKind.Ordinary),
        ["nabla"] = ("\u2207", MathAtomKind.Ordinary),
        ["forall"] = ("\u2200", MathAtomKind.Ordinary),
        ["exists"] = ("\u2203", MathAtomKind.Ordinary),
        ["nexists"] = ("\u2204", MathAtomKind.Ordinary),
        ["neg"] = ("\u00AC", MathAtomKind.Ordinary),
        ["lnot"] = ("\u00AC", MathAtomKind.Ordinary),
        ["emptyset"] = ("\u2205", MathAtomKind.Ordinary),
        ["varnothing"] = ("\u2205", MathAtomKind.Ordinary),
        ["top"] = ("\u22A4", MathAtomKind.Ordinary),
        ["bot"] = ("\u22A5", MathAtomKind.Ordinary),
        ["aleph"] = ("\u2135", MathAtomKind.Ordinary),
        ["hbar"] = ("\u210F", MathAtomKind.Variable),
        ["ell"] = ("\u2113", MathAtomKind.Variable),
        ["imath"] = ("\u0131", MathAtomKind.Variable),
        ["jmath"] = ("\u0237", MathAtomKind.Variable),
        ["wp"] = ("\u2118", MathAtomKind.Ordinary),
        ["prime"] = ("\u2032", MathAtomKind.Ordinary),
        ["angle"] = ("\u2220", MathAtomKind.Ordinary),
        ["measuredangle"] = ("\u2221", MathAtomKind.Ordinary),
        ["triangle"] = ("\u25B3", MathAtomKind.Ordinary),
        ["square"] = ("\u25A1", MathAtomKind.Ordinary),
        ["blacksquare"] = ("\u25A0", MathAtomKind.Ordinary),
        ["checkmark"] = ("\u2713", MathAtomKind.Ordinary),
        ["degree"] = ("\u00B0", MathAtomKind.Ordinary),
        ["therefore"] = ("\u2234", MathAtomKind.Relation),
        ["because"] = ("\u2235", MathAtomKind.Relation),
        ["dots"] = ("\u2026", MathAtomKind.Ordinary),
        ["ldots"] = ("\u2026", MathAtomKind.Ordinary),
        ["cdots"] = ("\u22EF", MathAtomKind.Ordinary),
        ["vdots"] = ("\u22EE", MathAtomKind.Ordinary),
        ["ddots"] = ("\u22F1", MathAtomKind.Ordinary),
        ["cdotp"] = ("\u22C5", MathAtomKind.Punctuation),
        ["colon"] = (":", MathAtomKind.Punctuation),
        ["backslash"] = ("\\", MathAtomKind.Ordinary),

        // Explicit delimiters
        ["langle"] = ("\u27E8", MathAtomKind.Open),
        ["rangle"] = ("\u27E9", MathAtomKind.Close),
        ["lfloor"] = ("\u230A", MathAtomKind.Open),
        ["rfloor"] = ("\u230B", MathAtomKind.Close),
        ["lceil"] = ("\u2308", MathAtomKind.Open),
        ["rceil"] = ("\u2309", MathAtomKind.Close),
        ["lbrace"] = ("{", MathAtomKind.Open),
        ["rbrace"] = ("}", MathAtomKind.Close),
        ["lbrack"] = ("[", MathAtomKind.Open),
        ["rbrack"] = ("]", MathAtomKind.Close),
        ["lvert"] = ("|", MathAtomKind.Open),
        ["rvert"] = ("|", MathAtomKind.Close),
        ["vert"] = ("|", MathAtomKind.Ordinary),
        ["lVert"] = ("\u2016", MathAtomKind.Open),
        ["rVert"] = ("\u2016", MathAtomKind.Close),
        ["Vert"] = ("\u2016", MathAtomKind.Ordinary),
    };
}
