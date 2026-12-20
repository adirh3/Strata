using System;
using System.Collections.Generic;
using System.Text;

namespace StrataTheme.Controls;

/// <summary>
/// Pure C#, zero-dependency, resilient LaTeX math parser.
/// Never throws on malformed or partial streaming LaTeX — unclosed braces, unknown macros,
/// and truncated tokens degrade gracefully so equations can render live as text streams in.
/// </summary>
internal static class MathParser
{
    private const int MaxDepth = 64;
    private const int MaxInputLength = 16384;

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

    /// <summary>Parses a LaTeX math string into a <see cref="MathNode"/> AST.</summary>
    public static MathNode Parse(string? latex)
    {
        if (string.IsNullOrWhiteSpace(latex))
            return MathRowNode.Empty;

        var input = latex.Length > MaxInputLength ? latex[..MaxInputLength] : latex;
        var parser = new ParserState(input);
        return parser.ParseSequence(stopOnCloseBrace: false, stopOnRight: false, stopOnEnvEnd: null, depth: 0);
    }

    private sealed class ParserState
    {
        private readonly string _src;
        private int _pos;

        public ParserState(string src) => _src = src;

        private bool Eof => _pos >= _src.Length;
        private char Peek => _pos < _src.Length ? _src[_pos] : '\0';

        private void SkipWhitespaceAndComments()
        {
            while (_pos < _src.Length)
            {
                char c = _src[_pos];
                if (char.IsWhiteSpace(c))
                {
                    _pos++;
                }
                else if (c == '%')
                {
                    // LaTeX line comment
                    while (_pos < _src.Length && _src[_pos] != '\n')
                        _pos++;
                }
                else
                {
                    break;
                }
            }
        }

        public MathNode ParseSequence(
            bool stopOnCloseBrace,
            bool stopOnRight,
            string? stopOnEnvEnd,
            int depth,
            bool stopOnCellDelimiter = false)
        {
            if (depth >= MaxDepth)
                return MathRowNode.Empty;

            var items = new List<MathNode>();
            MathStyleLevel? activeStyle = null;
            string? activeColor = null;

            while (!Eof)
            {
                SkipWhitespaceAndComments();
                if (Eof) break;

                char c = Peek;

                if (stopOnCloseBrace && c == '}')
                {
                    _pos++;
                    break;
                }

                if (stopOnCellDelimiter && c == '&')
                    break;

                if (stopOnCellDelimiter && c == '\\' && _pos + 1 < _src.Length && _src[_pos + 1] == '\\')
                    break;

                if (stopOnRight && IsCommandAt(_pos, "right"))
                    break;

                if (stopOnEnvEnd is not null && IsEndEnvAt(_pos, stopOnEnvEnd))
                    break;

                // TeX infix operators: \over, \choose, \atop
                if (IsCommandAt(_pos, "over") || IsCommandAt(_pos, "choose") || IsCommandAt(_pos, "atop"))
                {
                    var cmd = ReadCommandName();
                    var numerator = WrapRow(items);
                    items.Clear();
                    var denominator = ParseSequence(stopOnCloseBrace, stopOnRight, stopOnEnvEnd, depth + 1, stopOnCellDelimiter);
                    bool hasRule = cmd == "over";
                    string? leftD = cmd == "choose" ? "(" : null;
                    string? rightD = cmd == "choose" ? ")" : null;
                    var frac = new MathFractionNode(numerator, denominator, hasRule, MathFractionStyle.Auto, leftD, rightD);
                    return ApplyPendingWrappers(frac, activeStyle, activeColor);
                }

                // Style switches that apply to the rest of the current group
                if (IsCommandAt(_pos, "displaystyle") || IsCommandAt(_pos, "textstyle") ||
                    IsCommandAt(_pos, "scriptstyle") || IsCommandAt(_pos, "scriptscriptstyle"))
                {
                    var styleCmd = ReadCommandName();
                    activeStyle = styleCmd switch
                    {
                        "displaystyle" => MathStyleLevel.Display,
                        "textstyle" => MathStyleLevel.Text,
                        "scriptstyle" => MathStyleLevel.Script,
                        _ => MathStyleLevel.ScriptScript,
                    };
                    continue;
                }

                // Scoped \color{name} switch for remainder of current group
                if (IsCommandAt(_pos, "color"))
                {
                    ReadCommandName();
                    var colorName = ReadRawBraceText();
                    if (!string.IsNullOrWhiteSpace(colorName))
                        activeColor = colorName.Trim();
                    continue;
                }

                // Handle \limits / \nolimits applied to the previous big operator
                if (IsCommandAt(_pos, "limits") || IsCommandAt(_pos, "nolimits"))
                {
                    var limCmd = ReadCommandName();
                    bool force = limCmd == "limits";
                    if (items.Count > 0 && items[^1] is MathBigOpNode prevOp)
                    {
                        items[^1] = prevOp with { ForceLimits = force };
                        // Attach any scripts immediately following \limits
                        items[^1] = AttachScripts(items[^1], depth + 1);
                    }
                    continue;
                }

                int posBefore = _pos;
                var atom = ParseAtomWithScripts(depth + 1);
                if (atom is not null)
                    items.Add(atom);
                if (_pos == posBefore)
                    break;
            }

            var result = WrapRow(items);
            return ApplyPendingWrappers(result, activeStyle, activeColor);
        }

        private MathNode? ParseAtomWithScripts(int depth)
        {
            if (depth >= MaxDepth)
                return null;

            SkipWhitespaceAndComments();
            if (Eof) return null;

            // Standalone script with empty base (e.g. "^2" or "_i")
            if (Peek is '^' or '_')
            {
                return AttachScripts(MathRowNode.Empty, depth);
            }

            var baseNode = ParseAtom(depth);
            if (baseNode is null)
                return null;

            return AttachScripts(baseNode, depth);
        }

        private MathNode AttachScripts(MathNode baseNode, int depth)
        {
            MathNode? sup = null;
            MathNode? sub = null;
            int primeCount = 0;

            while (!Eof)
            {
                SkipWhitespaceAndComments();
                if (Eof) break;

                char c = Peek;
                if (c == '\'')
                {
                    _pos++;
                    primeCount++;
                    continue;
                }

                // \limits or \nolimits right after a big operator before scripts
                if (baseNode is MathBigOpNode bigOp && (IsCommandAt(_pos, "limits") || IsCommandAt(_pos, "nolimits")))
                {
                    var cmd = ReadCommandName();
                    baseNode = bigOp with { ForceLimits = cmd == "limits" };
                    continue;
                }

                if (c == '^')
                {
                    _pos++;
                    var parsedSup = ParseRequiredArgument(depth + 1);
                    sup = sup is null ? parsedSup : CombineNodes(sup, parsedSup);
                    continue;
                }

                if (c == '_')
                {
                    _pos++;
                    var parsedSub = ParseRequiredArgument(depth + 1);
                    sub = sub is null ? parsedSub : CombineNodes(sub, parsedSub);
                    continue;
                }

                break;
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

            if (baseNode is MathBigOpNode op)
            {
                return op with
                {
                    Lower = sub ?? op.Lower,
                    Upper = sup ?? op.Upper
                };
            }

            return new MathScriptNode(baseNode, sup, sub);
        }

        private MathNode? ParseAtom(int depth)
        {
            if (depth >= MaxDepth)
                return null;

            SkipWhitespaceAndComments();
            if (Eof) return null;

            char c = Peek;

            // Brace group: { ... }
            if (c == '{')
            {
                _pos++;
                return ParseSequence(stopOnCloseBrace: true, stopOnRight: false, stopOnEnvEnd: null, depth + 1);
            }

            // Stray closing brace: consume to avoid infinite loop
            if (c == '}')
            {
                _pos++;
                return null;
            }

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

            // Consume single character
            _pos++;
            return ClassifyCharacter(c);
        }

        private MathNode? ParseCommand(int depth)
        {
            var cmd = ReadCommandName();
            if (cmd.Length == 0)
                return null;

            // Explicit line break outside matrix/aligned (e.g. display multi-line without \begin{aligned})
            if (cmd == "\\")
            {
                SkipOptionalBracketArg();
                return new MathSpaceNode(0.5);
            }

            // Spaces
            if (ExplicitSpaces.TryGetValue(cmd, out var spaceEm))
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
                MathNode? index = null;
                SkipWhitespaceAndComments();
                if (!Eof && Peek == '[')
                {
                    index = ParseBracketArgument(depth + 1);
                }
                var radicand = ParseRequiredArgument(depth + 1);
                return new MathSqrtNode(radicand, index);
            }

            // Auto-scaling delimiters: \left <delim> ... \right <delim>
            if (cmd == "left")
            {
                string leftDelim = ReadDelimiter();
                var inner = ParseSequence(stopOnCloseBrace: false, stopOnRight: true, stopOnEnvEnd: null, depth + 1);
                string rightDelim = ".";
                if (IsCommandAt(_pos, "right"))
                {
                    ReadCommandName();
                    rightDelim = ReadDelimiter();
                }
                return new MathDelimitedNode(leftDelim, rightDelim, inner);
            }

            if (cmd == "middle")
            {
                string midDelim = ReadDelimiter();
                return new MathTextNode(NormalizeDelimiterGlyph(midDelim), MathAtomKind.Relation, Scale: 1.25);
            }

            // Stray \right without matching \left
            if (cmd == "right")
            {
                string d = ReadDelimiter();
                return d == "." ? null : new MathTextNode(NormalizeDelimiterGlyph(d), MathAtomKind.Close);
            }

            // Manual delimiter sizing: \big(, \Big[, \bigg\{, \Bigg|
            if (DelimiterScaleCommands.TryGetValue(cmd, out var delimScale))
            {
                string d = ReadDelimiter();
                if (d == ".") return null;
                var kind = cmd.EndsWith('l') ? MathAtomKind.Open
                    : cmd.EndsWith('r') ? MathAtomKind.Close
                    : MathAtomKind.Ordinary;
                return new MathTextNode(NormalizeDelimiterGlyph(d), kind, Scale: delimScale);
            }

            // Environments: \begin{pmatrix} ... \end{pmatrix}, cases, aligned, matrix, array, ...
            if (cmd == "begin")
            {
                var envName = ReadRawBraceText().Trim();
                return ParseEnvironment(envName, depth + 1);
            }

            // Stray \end{...}
            if (cmd == "end")
            {
                ReadRawBraceText();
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
                bool isLimits = false;
                if (!Eof && Peek == '*')
                {
                    _pos++;
                    isLimits = true;
                }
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
                var colorName = ReadRawBraceText().Trim();
                var content = ParseRequiredArgument(depth + 1);
                return string.IsNullOrEmpty(colorName) ? content : new MathColorNode(colorName, content);
            }

            // \phantom{...} / \hphantom / \vphantom
            if (cmd is "phantom" or "hphantom" or "vphantom")
            {
                var content = ParseRequiredArgument(depth + 1);
                return new MathPhantomNode(content);
            }

            // \hspace{...} / \kern
            if (cmd is "hspace" or "hspace*")
            {
                var spec = ReadRawBraceText().Trim();
                return new MathSpaceNode(ParseLengthToEm(spec));
            }

            // \not followed by a relation symbol (e.g. \not=, \not\in, \not\subset)
            if (cmd == "not")
            {
                var next = ParseAtom(depth + 1);
                if (next is MathTextNode t)
                {
                    var negated = t.Text switch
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
                        _ => t.Text + "\u0338"
                    };
                    return t with { Text = negated };
                }
                return next;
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

            // Named standard functions: \sin, \cos, \log, \exp, \det, ...
            if (FunctionNames.Contains(cmd))
                return new MathTextNode(cmd, MathAtomKind.FunctionName, MathFontStyle.Roman);

            // Symbol table (Greek, binary operators, relations, arrows, sets, misc)
            if (SymbolTable.TryGetValue(cmd, out var sym))
                return new MathTextNode(sym.Glyph, sym.Kind);

            // Layout/formatting no-op commands that carry no visible glyph
            if (cmd is "mathord" or "mathbin" or "mathrel" or "mathopen" or "mathclose" or "mathpunct" or "mathinner" or "mathop")
            {
                var inner = ParseRequiredArgument(depth + 1);
                return inner;
            }

            if (cmd is "tag" or "label" or "nonumber" or "notag" or "allowbreak" or "strut" or "mathstrut" or "smash" or "cr")
            {
                if (cmd is "tag" or "label" or "smash")
                    ReadRawBraceText();
                return null;
            }

            // Graceful fallback for unknown commands: render name subtly as upright ordinary text
            return new MathTextNode(cmd, MathAtomKind.Ordinary, MathFontStyle.Roman);
        }

        private MathNode ParseEnvironment(string envName, int depth)
        {
            if (depth >= MaxDepth)
                return MathRowNode.Empty;

            IReadOnlyList<MathColumnAlign>? colAligns = null;

            // \begin{array}{lcr} or \begin{alignedat}{2}
            if (envName == "array")
            {
                var spec = ReadRawBraceText();
                colAligns = ParseArrayColumnSpec(spec);
            }
            else if (envName is "alignedat" or "alignat" or "alignat*")
            {
                ReadRawBraceText();
            }

            var rows = new List<IReadOnlyList<MathNode>>();
            var currentRow = new List<MathNode>();

            while (!Eof)
            {
                SkipWhitespaceAndComments();
                if (Eof) break;

                if (IsEndEnvAt(_pos, envName))
                {
                    ReadCommandName(); // \end
                    ReadRawBraceText(); // {envName}
                    break;
                }

                int posBefore = _pos;
                var cell = ParseSequence(
                    stopOnCloseBrace: false,
                    stopOnRight: false,
                    stopOnEnvEnd: envName,
                    depth: depth + 1,
                    stopOnCellDelimiter: true);
                currentRow.Add(cell);

                SkipWhitespaceAndComments();
                if (Eof) break;

                if (Peek == '&')
                {
                    _pos++;
                    continue;
                }

                if (Peek == '\\' && _pos + 1 < _src.Length && _src[_pos + 1] == '\\')
                {
                    _pos += 2;
                    SkipOptionalBracketArg();
                    rows.Add(currentRow);
                    currentRow = new List<MathNode>();
                    continue;
                }

                if (IsEndEnvAt(_pos, envName))
                {
                    ReadCommandName();
                    ReadRawBraceText();
                    break;
                }

                if (_pos == posBefore)
                    break;
            }

            if (currentRow.Count > 0)
            {
                // Avoid adding an empty trailing row after a trailing "\\" before "\end{...}"
                bool isTrailingEmpty = currentRow.Count == 1 && IsEmptyNode(currentRow[0]) && rows.Count > 0;
                if (!isTrailingEmpty)
                    rows.Add(currentRow);
            }

            if (rows.Count == 0)
                return MathRowNode.Empty;

            var (leftDelim, rightDelim, defaultAligns, isSmall) = envName switch
            {
                "pmatrix" => ("(", ")", null, false),
                "bmatrix" => ("[", "]", null, false),
                "Bmatrix" => ("{", "}", null, false),
                "vmatrix" => ("|", "|", null, false),
                "Vmatrix" => ("\u2016", "\u2016", null, false),
                "smallmatrix" => (null, null, null, true),
                "cases" or "dcases" => ("{", ".", new[] { MathColumnAlign.Left, MathColumnAlign.Left }, false),
                "rcases" => (".", "}", new[] { MathColumnAlign.Left, MathColumnAlign.Left }, false),
                "aligned" or "align" or "align*" or "split" or "eqnarray" or "eqnarray*" or "alignedat" or "alignat" or "alignat*"
                    => (null, null, new[] { MathColumnAlign.Right, MathColumnAlign.Left }, false),
                "gathered" or "gather" or "gather*" or "equation" or "equation*" or "multline" or "multline*"
                    => (null, null, new[] { MathColumnAlign.Center }, false),
                _ => ((string?)null, (string?)null, (MathColumnAlign[]?)null, false)
            };

            return new MathMatrixNode(
                envName,
                rows,
                leftDelim,
                rightDelim,
                colAligns ?? defaultAligns,
                isSmall);
        }

        private MathNode ParseRequiredArgument(int depth)
        {
            if (depth >= MaxDepth)
                return MathRowNode.Empty;

            SkipWhitespaceAndComments();
            if (Eof) return MathRowNode.Empty;

            if (Peek == '{')
            {
                _pos++;
                return ParseSequence(stopOnCloseBrace: true, stopOnRight: false, stopOnEnvEnd: null, depth + 1);
            }

            return ParseAtom(depth + 1) ?? MathRowNode.Empty;
        }

        private MathNode ParseBracketArgument(int depth)
        {
            if (Eof || Peek != '[')
                return MathRowNode.Empty;

            _pos++; // consume '['
            int start = _pos;
            int braceDepth = 0;
            while (_pos < _src.Length)
            {
                char c = _src[_pos];
                if (c == '\\' && _pos + 1 < _src.Length)
                {
                    _pos += 2;
                    continue;
                }
                if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0) braceDepth--;
                else if (c == ']' && braceDepth == 0)
                {
                    var inner = _src[start.._pos];
                    _pos++; // consume ']'
                    return new ParserState(inner).ParseSequence(false, false, null, depth + 1);
                }
                _pos++;
            }

            var rest = _src[start..];
            return new ParserState(rest).ParseSequence(false, false, null, depth + 1);
        }

        private void SkipOptionalBracketArg()
        {
            SkipWhitespaceAndComments();
            if (Eof || Peek != '[') return;
            _pos++;
            while (_pos < _src.Length && _src[_pos] != ']')
                _pos++;
            if (_pos < _src.Length) _pos++;
        }

        private string ReadRawBraceText()
        {
            SkipWhitespaceAndComments();
            if (Eof) return string.Empty;

            if (Peek != '{')
            {
                char ch = _src[_pos++];
                return ch.ToString();
            }

            _pos++; // consume '{'
            var sb = new StringBuilder();
            int braceDepth = 1;

            while (_pos < _src.Length && braceDepth > 0)
            {
                char c = _src[_pos++];
                if (c == '{')
                {
                    braceDepth++;
                    sb.Append(c);
                }
                else if (c == '}')
                {
                    braceDepth--;
                    if (braceDepth > 0)
                        sb.Append(c);
                }
                else if (c == '\\' && _pos < _src.Length)
                {
                    char next = _src[_pos];
                    if (next is '{' or '}' or '%' or '$' or '&' or '#' or '_' or ' ')
                    {
                        sb.Append(next);
                        _pos++;
                    }
                    else
                    {
                        // Keep recognizable short text escapes like \, -> thin space
                        if (next == ',')
                        {
                            sb.Append('\u2009');
                            _pos++;
                        }
                        else
                        {
                            sb.Append(c);
                        }
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private string ReadDelimiter()
        {
            SkipWhitespaceAndComments();
            if (Eof) return ".";

            if (Peek == '\\')
            {
                var cmd = ReadCommandName();
                return cmd switch
                {
                    "{" or "lbrace" => "{",
                    "}" or "rbrace" => "}",
                    "|" or "Vert" or "lVert" or "rVert" => "\u2016",
                    "vert" or "lvert" or "rvert" => "|",
                    "langle" => "\u27E8",
                    "rangle" => "\u27E9",
                    "lfloor" => "\u230A",
                    "rfloor" => "\u230B",
                    "lceil" => "\u2308",
                    "rceil" => "\u2309",
                    "backslash" => "\\",
                    "uparrow" => "\u2191",
                    "downarrow" => "\u2193",
                    "updownarrow" => "\u2195",
                    _ => NormalizeDelimiterGlyph(cmd)
                };
            }

            return _src[_pos++].ToString();
        }

        private string ReadCommandName()
        {
            if (Eof || _src[_pos] != '\\')
                return string.Empty;

            _pos++; // consume '\'
            if (Eof)
                return string.Empty;

            if (!char.IsAsciiLetter(_src[_pos]))
                return _src[_pos++].ToString();

            int start = _pos;
            while (_pos < _src.Length && char.IsAsciiLetter(_src[_pos]))
                _pos++;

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

        private bool IsEndEnvAt(int index, string envName)
        {
            if (!IsCommandAt(index, "end"))
                return false;

            int scan = index + 4; // after "\end"
            while (scan < _src.Length && char.IsWhiteSpace(_src[scan]))
                scan++;

            if (scan >= _src.Length || _src[scan] != '{')
                return false;

            scan++;
            int endBrace = _src.IndexOf('}', scan);
            if (endBrace < 0)
                return false;

            return _src.AsSpan(scan, endBrace - scan).Trim().Equals(envName.AsSpan(), StringComparison.Ordinal);
        }

        private static MathNode ClassifyCharacter(char c) => c switch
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

        private static MathNode ApplyPendingWrappers(MathNode node, MathStyleLevel? style, string? color)
        {
            if (color is not null)
                node = new MathColorNode(color, node);
            if (style is not null)
                node = new MathStyleNode(style, null, node);
            return node;
        }

        private static bool IsEmptyNode(MathNode node) =>
            node is MathRowNode { Children.Count: 0 };

        private static IReadOnlyList<MathColumnAlign> ParseArrayColumnSpec(string spec)
        {
            var aligns = new List<MathColumnAlign>();
            foreach (char c in spec)
            {
                switch (c)
                {
                    case 'l': aligns.Add(MathColumnAlign.Left); break;
                    case 'c': aligns.Add(MathColumnAlign.Center); break;
                    case 'r': aligns.Add(MathColumnAlign.Right); break;
                }
            }
            return aligns.Count > 0 ? aligns : new[] { MathColumnAlign.Center };
        }

        private static double ParseLengthToEm(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec))
                return 0.5;

            var s = spec.Trim().ToLowerInvariant();
            double factor = 1.0;
            if (s.EndsWith("em", StringComparison.Ordinal)) { s = s[..^2]; factor = 1.0; }
            else if (s.EndsWith("ex", StringComparison.Ordinal)) { s = s[..^2]; factor = 0.5; }
            else if (s.EndsWith("pt", StringComparison.Ordinal)) { s = s[..^2]; factor = 1.0 / 12.0; }
            else if (s.EndsWith("px", StringComparison.Ordinal)) { s = s[..^2]; factor = 1.0 / 14.0; }
            else if (s.EndsWith("mm", StringComparison.Ordinal)) { s = s[..^2]; factor = 0.24; }
            else if (s.EndsWith("cm", StringComparison.Ordinal)) { s = s[..^2]; factor = 2.4; }
            else if (s.EndsWith("mu", StringComparison.Ordinal)) { s = s[..^2]; factor = 1.0 / 18.0; }

            if (double.TryParse(s.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var val))
            {
                return Math.Clamp(val * factor, -2.0, 10.0);
            }

            return 0.5;
        }

        private static string NormalizeDelimiterGlyph(string delim) => delim switch
        {
            "(" or ")" or "[" or "]" or "{" or "}" or "|" or "/" or "\\"
                or "\u2016" or "\u27E8" or "\u27E9" or "\u230A" or "\u230B"
                or "\u2308" or "\u2309" or "\u2191" or "\u2193" or "\u2195" => delim,
            _ => delim
        };
    }

    private static HashSet<string> CreateFunctionNames() => new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "cot", "sec", "csc",
        "arcsin", "arccos", "arctan",
        "sinh", "cosh", "tanh", "coth",
        "log", "ln", "lg", "exp",
        "det", "dim", "gcd", "lcm", "hom", "ker", "deg", "arg",
        "Pr", "Re", "Im", "mod", "bmod", "pmod",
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
        ["lvert"] = ("|", MathAtomKind.Open),
        ["rvert"] = ("|", MathAtomKind.Close),
        ["vert"] = ("|", MathAtomKind.Ordinary),
        ["lVert"] = ("\u2016", MathAtomKind.Open),
        ["rVert"] = ("\u2016", MathAtomKind.Close),
        ["Vert"] = ("\u2016", MathAtomKind.Ordinary),
    };
}
