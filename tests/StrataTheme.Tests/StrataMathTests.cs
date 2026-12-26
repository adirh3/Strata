using System.Linq;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

/// <summary>
/// Unit and headless Avalonia UI tests covering LaTeX math delimiter scanning,
/// parsing, TeX box-model layout, <see cref="StrataMath"/> rendering,
/// <see cref="StrataMarkdown"/> inline/display integration, streaming updates,
/// currency/code false-positive guards, selection, and clipboard export.
/// </summary>
public class StrataMathUnitTests
{
    private const string ReportedBugSentence =
        @"Tes chiffres mesurent l'IC total de généralisation ($\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}$). Le plancher de ±3,0 pts vient de la taille finie du benchmark (349 questions), pas d'un plafonnement de la consistance des runs.";

    // ─── MathDelimiterParser: Detection & Inline Matching ───────

    [Fact]
    public void ContainsMath_ReportedFrenchSentence_ReturnsTrue()
    {
        Assert.True(MathDelimiterParser.ContainsMath(ReportedBugSentence));
    }

    [Theory]
    [InlineData("$x^2$")]
    [InlineData(@"$\alpha + \beta = \gamma$")]
    [InlineData(@"Inline \(\frac{a+b}{c-d}\) here")]
    [InlineData(@"Inline $$E = mc^2$$ here")]
    [InlineData("$$\n\\sum_{i=1}^n i\n$$")]
    [InlineData("\\[\n\\int_0^1 x\\,dx\n\\]")]
    [InlineData("```math\nE = mc^2\n```")]
    [InlineData(@"$2 + 3 = 5$")]
    [InlineData(@"$100\%$")]
    [InlineData(@"$\text{price} = \$5$")]
    public void ContainsMath_ValidMathInputs_ReturnsTrue(string markdown)
    {
        Assert.True(MathDelimiterParser.ContainsMath(markdown));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Plain prose with no math.")]
    [InlineData("The price is $5 to $10 per user.")]
    [InlineData("between $10 and $20 (ou 50 $ par mois).")]
    [InlineData("between $10 and $20 (ou 50 $ par mois). Code inline : `$\\sqrt{x}$`.")]
    [InlineData("Costs ($50-$60) or $5/$10.")]
    [InlineData("Total cost is $100 today.")]
    [InlineData("Cost is $5 (approx) and $20.")]
    [InlineData("The deal is $5 million at $10 million.")]
    [InlineData(@"Escaped \$5 and \$10 stay literal.")]
    [InlineData("Inline code `$x^2 + y^2$` must not trigger math.")]
    [InlineData("```\n$$\\frac{1}{2}$$\n```")]
    [InlineData("~~~latex\n$x + y$\n~~~")]
    [InlineData("````markdown\n```math\nx^2\n```\n````")]
    [InlineData(@"Open C:\Users\jesama\Documents\report.pdf or \\server\share")]
    [InlineData("Empty dollars $$ and single $ stay text.")]
    public void ContainsMath_CurrencyCodeAndPlainText_ReturnsFalse(string markdown)
    {
        Assert.False(MathDelimiterParser.ContainsMath(markdown));
    }

    [Fact]
    public void TryMatchInlineMath_ReportedSentence_ExtractsExactLatex()
    {
        int start = ReportedBugSentence.IndexOf('$');
        Assert.True(MathDelimiterParser.TryMatchInlineMath(
            ReportedBugSentence.AsSpan(),
            start,
            out int end,
            out string latex,
            out string sourceMarkdown,
            out bool isDisplayStyle));

        Assert.Equal(@"\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}", latex);
        Assert.Equal(@"$\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}$", sourceMarkdown);
        Assert.False(isDisplayStyle);
        Assert.Equal(')', ReportedBugSentence[end]);
    }

    [Fact]
    public void TryMatchInlineMath_CurrencyBeforeInlineCodeMath_DoesNotCrossBacktick()
    {
        const string input = @"between $10 and $20 (ou 50 $ par mois). Code inline : `$\sqrt{x}$`.";
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] != '$')
                continue;

            int codeStart = input.IndexOf('`');
            if (i < codeStart)
            {
                Assert.False(
                    MathDelimiterParser.TryMatchInlineMath(input.AsSpan(), i, out _, out _, out _, out _),
                    $"Dollar at index {i} before inline code should not match math.");
            }
        }
    }

    [Fact]
    public void TryMatchInlineMath_CurrencyFollowedByRealMath_RejectsCurrencyAndMatchesMath()
    {
        const string input = "Cost $5-$10 or $x + 1$.";

        Assert.False(MathDelimiterParser.TryMatchInlineMath(input.AsSpan(), input.IndexOf("$5", StringComparison.Ordinal), out _, out _, out _, out _));
        Assert.False(MathDelimiterParser.TryMatchInlineMath(input.AsSpan(), input.IndexOf("$10", StringComparison.Ordinal), out _, out _, out _, out _));

        int mathPos = input.IndexOf("$x", StringComparison.Ordinal);
        Assert.True(MathDelimiterParser.TryMatchInlineMath(input.AsSpan(), mathPos, out _, out string latex, out _, out bool display));
        Assert.Equal("x + 1", latex);
        Assert.False(display);
    }

    [Fact]
    public void TryMatchInlineMath_LatexParenAndInlineDoubleDollar()
    {
        const string paren = @"See \(E = mc^2\) now.";
        Assert.True(MathDelimiterParser.TryMatchInlineMath(paren.AsSpan(), paren.IndexOf(@"\(", StringComparison.Ordinal), out _, out string latex1, out string src1, out bool display1));
        Assert.Equal("E = mc^2", latex1);
        Assert.Equal(@"\(E = mc^2\)", src1);
        Assert.False(display1);

        const string dbl = @"See $$E = mc^2$$ now.";
        Assert.True(MathDelimiterParser.TryMatchInlineMath(dbl.AsSpan(), dbl.IndexOf("$$", StringComparison.Ordinal), out _, out string latex2, out string src2, out bool display2));
        Assert.Equal("E = mc^2", latex2);
        Assert.Equal("$$E = mc^2$$", src2);
        Assert.True(display2);
    }

    // ─── MarkdownParser: Display Math Blocks ────────────────────

    [Fact]
    public void MarkdownParser_SingleLineAndMultiLineDollarBlocks_ParsedAsMath()
    {
        const string md = """
            Intro text.

            $$E = mc^2$$

            $$
            \text{IC}_{95\%} = \pm 1.96 \sqrt{\frac{\sigma_Q^2}{N} + \frac{\sigma_E^2}{N \cdot k}}
            $$
            """;

        var blocks = MarkdownParser.Parse(md);
        Assert.Equal(3, blocks.Count);
        Assert.Equal(MdBlockKind.Paragraph, blocks[0].Kind);
        Assert.Equal(MdBlockKind.Math, blocks[1].Kind);
        Assert.Equal("E = mc^2", blocks[1].Content);
        Assert.Equal(MdBlockKind.Math, blocks[2].Kind);
        Assert.Contains(@"\sigma_Q^2", blocks[2].Content);
    }

    [Fact]
    public void MarkdownParser_BracketDisplayBlockAndMathFence_ParsedAsMath()
    {
        const string md = """
            \[
            \sum_{i=1}^{n} \frac{1}{i^2} = \frac{\pi^2}{6}
            \]

            ```math
            A = \begin{pmatrix} 1 & 0 \\ 0 & 1 \end{pmatrix}
            ```
            """;

        var blocks = MarkdownParser.Parse(md);
        Assert.Equal(2, blocks.Count);
        Assert.All(blocks, b => Assert.Equal(MdBlockKind.Math, b.Kind));
        Assert.Contains(@"\sum_{i=1}^{n}", blocks[0].Content);
        Assert.Contains(@"\begin{pmatrix}", blocks[1].Content);
    }

    [Fact]
    public void MarkdownParser_UnclosedDisplayBlockDuringStreaming_ParsedAsMath()
    {
        var dollarBlocks = MarkdownParser.Parse("$$\nx^2 + y^2");
        Assert.Single(dollarBlocks);
        Assert.Equal(MdBlockKind.Math, dollarBlocks[0].Kind);
        Assert.Equal("x^2 + y^2", dollarBlocks[0].Content);

        var bracketBlocks = MarkdownParser.Parse("\\[\n\\alpha + \\beta");
        Assert.Single(bracketBlocks);
        Assert.Equal(MdBlockKind.Math, bracketBlocks[0].Kind);
        Assert.Equal(@"\alpha + \beta", bracketBlocks[0].Content);
    }

    [Fact]
    public void MarkdownParser_DisplayMathInsideCodeFence_StaysCodeBlock()
    {
        const string md = """
            ```latex
            $$
            \frac{1}{2}
            $$
            ```
            """;

        var blocks = MarkdownParser.Parse(md);
        Assert.Single(blocks);
        Assert.Equal(MdBlockKind.CodeBlock, blocks[0].Kind);
        Assert.Equal("latex", blocks[0].Language);
    }

    // ─── MathParser: AST Structure & Resilience ─────────────────

    [Fact]
    public void MathParser_ReportedFormula_ParsesSqrtWithScriptsAndCdot()
    {
        var root = MathParser.Parse(@"\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}");
        var sqrt = Assert.IsType<MathSqrtNode>(root);
        Assert.Null(sqrt.Index);

        var radicand = Assert.IsType<MathRowNode>(sqrt.Radicand);
        var scripts = radicand.Children.OfType<MathScriptNode>().ToList();
        Assert.Equal(2, scripts.Count);
        Assert.All(scripts, s =>
        {
            Assert.NotNull(s.Superscript);
            Assert.NotNull(s.Subscript);
            var baseText = Assert.IsType<MathTextNode>(s.Base);
            Assert.Equal("σ", baseText.Text);
        });
    }

    [Fact]
    public void MathParser_CoreConstructs_ProduceExpectedNodes()
    {
        var frac = Assert.IsType<MathFractionNode>(MathParser.Parse(@"\frac{a+b}{c-d}"));
        Assert.True(frac.HasRule);

        var binom = Assert.IsType<MathFractionNode>(MathParser.Parse(@"\binom{n}{k}"));
        Assert.False(binom.HasRule);
        Assert.Equal("(", binom.LeftDelimiter);
        Assert.Equal(")", binom.RightDelimiter);

        var root3 = Assert.IsType<MathSqrtNode>(MathParser.Parse(@"\sqrt[3]{x}"));
        Assert.NotNull(root3.Index);

        var bigOp = Assert.IsType<MathBigOpNode>(MathParser.Parse(@"\sum_{i=1}^{n}"));
        Assert.Equal("∑", bigOp.Symbol);
        Assert.NotNull(bigOp.Lower);
        Assert.NotNull(bigOp.Upper);

        var matrix = Assert.IsType<MathMatrixNode>(MathParser.Parse(@"\begin{pmatrix} a & b \\ c & d \end{pmatrix}"));
        Assert.Equal(2, matrix.Rows.Count);
        Assert.Equal(2, matrix.Rows[0].Count);
        Assert.Equal("(", matrix.LeftDelimiter);
        Assert.Equal(")", matrix.RightDelimiter);

        var cases = Assert.IsType<MathMatrixNode>(MathParser.Parse(@"\begin{cases} 1 & x > 0 \\ 0 & x \le 0 \end{cases}"));
        Assert.Equal(2, cases.Rows.Count);
        Assert.Equal("{", cases.LeftDelimiter);
        Assert.Equal(".", cases.RightDelimiter);

        var hat = Assert.IsType<MathAccentNode>(MathParser.Parse(@"\hat{y}"));
        Assert.Equal(MathAccentKind.Hat, hat.Kind);

        var vec = Assert.IsType<MathAccentNode>(MathParser.Parse(@"\vec{x}"));
        Assert.Equal(MathAccentKind.Vec, vec.Kind);

        var delim = Assert.IsType<MathDelimitedNode>(MathParser.Parse(@"\left(\frac{a}{b}\right)"));
        Assert.Equal("(", delim.LeftDelimiter);
        Assert.Equal(")", delim.RightDelimiter);
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"\frac{1")]
    [InlineData(@"\sqrt{x +")]
    [InlineData(@"\begin{pmatrix} 1 & 2")]
    [InlineData(@"\left( x + 1")]
    [InlineData(@"\unknownmacro{foo}")]
    [InlineData("{{{")]
    [InlineData("}}}")]
    [InlineData("^2_3")]
    public void MathParser_MalformedOrPartialStreamingLatex_NeverThrows(string partialLatex)
    {
        var node = MathParser.Parse(partialLatex);
        Assert.NotNull(node);
    }

    [Theory]
    [InlineData("{", "}", 8000)]
    [InlineData(@"\frac{1}{", "}", 1600)]
    [InlineData(@"\begin{pmatrix} a & ", @" \end{pmatrix}", 450)]
    public void MathParser_DeeplyNestedInput_RespectsDepthGuardWithoutStackOverflow(string open, string close, int depth)
    {
        string latex = string.Concat(Enumerable.Repeat(open, depth)) + "x" + string.Concat(Enumerable.Repeat(close, depth));

        Assert.Equal($"‹{latex}›", Describe(MathParser.Parse(latex)));
    }

    [Theory]
    [InlineData(@"\frac12", "(1)/(2)")]
    [InlineData(@"\frac12x", "(1)/(2)x")]
    [InlineData(@"\frac1{23}", "(1)/(23)")]
    [InlineData(@"\sqrt23", "√(2)3")]
    [InlineData("10^12", "10^{1}2")]
    [InlineData(@"x^\frac12y", "x^{(1)/(2)}y")]
    [InlineData(@"\frac{a^}{b}", "(a^{})/(b)")]
    [InlineData(@"\frac{\left( a}{b}", "((a)/(b)")]
    public void MathParser_ArgumentWithoutBraces_TakesExactlyOneToken(string latex, string expected)
    {
        Assert.Equal(expected, Describe(MathParser.Parse(latex)));
    }

    [Theory]
    [InlineData(@"x=y+\smash{z}", "x=y+z")]
    [InlineData(@"\smash[b]{z}+1", "z+1")]
    [InlineData(@"x=y \tag{3}", "x=y (3)")]
    [InlineData(@"a \pmod{n}", "a (mod n)")]
    [InlineData(@"{\sum_a}_b", "∑_{a}_{b}")]
    [InlineData(@"\sum_{\substack{i \\ j}} x", "∑_{gathered(i ; j)}x")]
    [InlineData(@"a \\ [b, c]", "gathered(a ; [b,c])")]
    [InlineData(@"a \\[2pt] b", "gathered(a ; b)")]
    [InlineData("x = 50% y", "x=50%y")]
    [InlineData("x = 50 % y", "x=50%y")]
    [InlineData("x % note\n+ y", "x+y")]
    [InlineData("a}+b", "a}+b")]
    [InlineData("x'^2+x^{2'}", "x^{′2}+x^{2^{′}}")]
    [InlineData(@"\begin{pmatrix} a \\ b \end{pmat", "pmatrix(a ; b)")]
    [InlineData(@"\underbrace{a+b}_{c}^2 + \overbrace{x}^n", "stack(UnderBrace(a+b); ^{2}_{c})+stack(OverBrace(x); ^{n})")]
    [InlineData(@"\big{(}x\big{)}", "(x)")]
    [InlineData(@"\hspace*{1em}x", " x")]
    public void MathParser_ValidOrRecoverableLatex_KeepsEveryTerm(string latex, string expected)
    {
        Assert.Equal(expected, Describe(MathParser.Parse(latex)));
    }

    [Theory]
    [InlineData(@"a \xrightarrow[n]{f} b", @"a‹\xrightarrow[n]{f} ›b")]
    [InlineData(@"\ce{H2O}", @"‹\ce{H2O}›")]
    [InlineData(@"\begin{tikzcd} A \arrow[r] & B \end{tikzcd}=C", @"‹\begin{tikzcd} A \arrow[r] & B \end{tikzcd}›=C")]
    [InlineData(@"\begin{array}{>{\bf}c} a \end{array}", @"‹\begin{array}{>{\bf}c} a \end{array}›")]
    public void MathParser_UnsupportedConstruct_StaysReadableAsSource(string latex, string expected)
    {
        Assert.Equal(expected, Describe(MathParser.Parse(latex)));
    }

    [Theory]
    // An argument that never closes doesn't take the rest of the formula with it.
    [InlineData(@"E = mc^2 + \color{red x + y", @"E=mc^{2}+‹\color{red x + y›")]
    [InlineData(@"x + \label{eq y = 1", @"x+‹\label{eq y = 1›")]
    [InlineData(@"\begin{array}{c x + y", @"‹\begin{array}{c x + y›")]
    [InlineData(@"\begin{alignedat}{2 x &= 1", @"‹\begin{alignedat}{2 x &= 1›")]
    // A closing tag for something else would move what follows it.
    [InlineData(@"\begin{pmatrix} a \\ b \end{bmatrix} + c", @"‹\begin{pmatrix} a \\ b \end{bmatrix} + c›")]
    [InlineData(@"x \end{matrix} + y", @"‹x \end{matrix} + y›")]
    [InlineData(@"x \end{matrix + y", @"‹x \end{matrix + y›")]
    // The second script could belong to the base or to the first one.
    [InlineData("a + 2^2^n", "‹a + 2^2^n›")]
    [InlineData("x_1_2", "‹x_1_2›")]
    [InlineData("x^2'", "‹x^2'›")]
    [InlineData(@"\sqrt[2^2^n]{x}", @"‹\sqrt[2^2^n]{x}›")]
    public void MathParser_InvalidLatex_StaysReadableAsSource(string latex, string expected)
    {
        Assert.Equal(expected, Describe(MathParser.Parse(latex)));
    }

    [Fact]
    public void MathParser_InputPastItsLimits_IsShownAsSourceInsteadOfTruncated()
    {
        string tooLong = string.Concat(Enumerable.Repeat("x+", 9000)) + "y";
        Assert.Equal($"‹{tooLong}›", Describe(MathParser.Parse(tooLong)));

        string tooWide = @"\begin{matrix}" + new string('&', 200) + string.Concat(Enumerable.Repeat(@"a\\", 200)) + @"\end{matrix}";
        Assert.Equal($"‹{tooWide}›", Describe(MathParser.Parse(tooWide)));
    }

    [Fact]
    public void MathParser_CharacterOutsideTheBasicPlane_StaysOneAtom()
    {
        var row = Assert.IsType<MathRowNode>(MathParser.Parse("\U0001D465+1"));

        Assert.Equal(["\U0001D465", "+", "1"], row.Children.Select(Describe));
    }

    [Fact]
    public void MathParser_ArrayRules_AreKeptAtTheirBoundaries()
    {
        var array = Assert.IsType<MathMatrixNode>(MathParser.Parse(
            @"\begin{array}{c|*{2}{r}|} \hline a & b & c \\ \hline d & e & f \\ \end{array}"));

        Assert.Equal("array(a & b & c ; d & e & f)", Describe(array));
        Assert.Equal([MathColumnAlign.Center, MathColumnAlign.Right, MathColumnAlign.Right], array.ColumnAlignments);
        Assert.Equal([0, 1, 0, 1], array.ColumnRules);
        Assert.Equal([1, 1, 0], array.RowRules);
    }

    /// <summary>Writes a parsed formula as one compact line; ‹…› marks what is displayed as source.</summary>
    private static string Describe(MathNode? node)
    {
        return node switch
        {
            null => "",
            MathRowNode row => string.Concat(row.Children.Select(Describe)),
            MathTextNode { FontStyle: MathFontStyle.Monospace } source => $"‹{source.Text}›",
            MathTextNode text => text.Text,
            MathSpaceNode => " ",
            MathScriptNode script => Describe(script.Base) + Scripts(script.Superscript, script.Subscript),
            MathBigOpNode bigOp => bigOp.Symbol + Scripts(bigOp.Upper, bigOp.Lower),
            MathFractionNode fraction => $"({Describe(fraction.Numerator)})/({Describe(fraction.Denominator)})",
            MathSqrtNode root => $"√({Describe(root.Radicand)})",
            MathDelimitedNode pair => $"{pair.LeftDelimiter}{Describe(pair.Content)}{pair.RightDelimiter}".Replace(".", ""),
            MathMatrixNode matrix =>
                $"{matrix.Environment}({string.Join(" ; ", matrix.Rows.Select(row => string.Join(" & ", row.Select(Describe))))})",
            MathStyleNode style => Describe(style.Content),
            MathAccentNode accent => $"{accent.Kind}({Describe(accent.Content)})",
            MathStackNode stack => $"stack({Describe(stack.Base)}; {Scripts(stack.Above, stack.Below)})",
            _ => throw new NotSupportedException(node.GetType().Name)
        };

        static string Scripts(MathNode? superscript, MathNode? subscript) =>
            (superscript is null ? "" : $"^{{{Describe(superscript)}}}")
            + (subscript is null ? "" : $"_{{{Describe(subscript)}}}");
    }

    [Theory]
    // A closer inside a complete code fence belongs to the code.
    [InlineData("$$\n\n```text\n$$\n```\n# After", "Paragraph($$) CodeBlock($$) Heading(After)")]
    [InlineData("$$\n```text\nE = mc^2\n$$\n```", "Paragraph($$) CodeBlock(E = mc^2⏎$$)")]
    [InlineData("\\[\n```text\n\\]\n```\nAfter", "Paragraph(\\[) CodeBlock(\\]) Paragraph(After)")]
    // Only a fence as long as the one that opened the code ends it.
    [InlineData("````markdown\n```latex\n$$x^2$$\n```\n````\n# After", "CodeBlock(```latex⏎$$x^2$$⏎```) Heading(After)")]
    [InlineData("~~~text\n$$x^2$$\n\n```\n$$y^2$$\n~~~\n# After", "CodeBlock($$x^2$$⏎⏎```⏎$$y^2$$) Heading(After)")]
    [InlineData("- Run\n   ~~~sh\n   ls\n   ~~~\n- Then", "Bullet(Run) CodeBlock(   ls) Bullet(Then)")]
    // Python and compilers underline code with tildes, further from the margin.
    [InlineData("  File \"a.py\"\n    x = c[\"a\"] + 1\n        ~^^^^^\n\t~~~~\n    ~~~~\nKeyError\n# Why?",
        "Paragraph(File \"a.py\"⏎    x = c[\"a\"] + 1⏎        ~^^^^^⏎\t~~~~⏎    ~~~~⏎KeyError) Heading(Why?)")]
    // The first delimiter decides, so a block never runs on to a later one across the answer.
    [InlineData("$$\nx = 1\n$$ where x is real.\n\nThen:\n\n$$\ny = 2\n$$",
        "Paragraph($$⏎x = 1⏎$$ where x is real.) Paragraph(Then:) Math(y = 2)")]
    [InlineData("\\[\nx = 1\n\\].\n\n\\[\ny = 2\n\\]", "Paragraph(\\[⏎x = 1⏎\\].) Math(y = 2)")]
    [InlineData("$$\nOne tier up:\n\n$$$\n\n$$\ny = 2\n$$", "Paragraph($$⏎One tier up:) Paragraph($$$) Math(y = 2)")]
    [InlineData("\\[\nx = 1\n\n\\[\ny = 2\n\\]", "Paragraph(\\[⏎x = 1) Math(y = 2)")]
    [InlineData("$$\nx = 1\n \ny = 2", "Paragraph($$⏎x = 1) Paragraph(y = 2)")]
    [InlineData("\\[\na \\\\[2pt]\nb\n\\]", "Math(a \\\\[2pt]⏎b)")]
    // Words between price signs stay words, formulas may spell their terms out.
    [InlineData("$$ Great deal $$", "Paragraph($$ Great deal $$)")]
    [InlineData("$$ · Thai · $$", "Paragraph($$ · Thai · $$)")]
    [InlineData("$$ 0, 1, 1, 2, ... $$", "Math(0, 1, 1, 2, ...)")]
    [InlineData("$$\n\nRegular paragraph\n\n$$", "Paragraph($$) Paragraph(Regular paragraph) Paragraph($$)")]
    [InlineData("\\[See the next section\\]", "Paragraph(\\[See the next section\\])")]
    [InlineData("$$ Net Income = Revenue - Expenses $$", "Math(Net Income = Revenue - Expenses)")]
    [InlineData("$$\n\nx = 1\n\n$$", "Math(x = 1)")]
    [InlineData("$$ad - bc$$", "Math(ad - bc)")]
    [InlineData("$$\nab\n$$", "Math(ab)")]
    [InlineData("$$\nx = 5\\$$$", "Math(x = 5\\$)")]
    // A formula inside a paragraph keeps its lines together, whatever they look like.
    [InlineData("$$\nx = a\n+ c\n$$, where x is real.\n- After", "Paragraph($$⏎x = a⏎+ c⏎$$, where x is real.) Bullet(After)")]
    [InlineData("So $$x = a\n- b$$ holds.", "Paragraph(So $$x = a⏎- b$$ holds.)")]
    [InlineData("Budget $$\n- a\n- b$$", "Paragraph(Budget $$) Bullet(a) Bullet(b$$)")]
    [InlineData("With x = 1 $$\n---\ny = 2 $$", "Paragraph(With x = 1 $$) HorizontalRule() Paragraph(y = 2 $$)")]
    [InlineData("The result is $$\nx = 1\n$$\nwhere y = 2", "Paragraph(The result is $$⏎x = 1⏎$$⏎where y = 2)")]
    [InlineData("Between $5\n- first\n- and $6", "Paragraph(Between $5) Bullet(first) Bullet(and $6)")]
    [InlineData("$$\n$$", "Paragraph($$⏎$$)")]
    public void MarkdownParser_DisplayMath_LeavesTheRestOfTheAnswerAlone(string markdown, string blocks)
    {
        var parsed = MarkdownParser.Parse(markdown)
            .Select(block => $"{block.Kind}({block.Content.Replace("\n", "⏎")})");

        Assert.Equal(blocks, string.Join(" ", parsed));
    }

    [Fact]
    public void MarkdownParser_EscapedDoubleDollarInsideSingleLineMath_ParsesSingleMathBlock()
    {
        const string md = @"$$a \$$ b$$";
        var blocks = MarkdownParser.Parse(md);
        var math = Assert.Single(blocks);
        Assert.Equal(MdBlockKind.Math, math.Kind);
        Assert.True(math.IsClosed);
        Assert.Equal(@"a \$$ b", math.Content);
    }

    [Theory]
    [InlineData("\\[1] First reference\n\nSecond paragraph.")]
    [InlineData("\\[Note]\nNext line of prose")]
    [InlineData("\\[link](https://example.com)\nAfter link")]
    [InlineData("$$100 budget\nNormal text\n\nMore text")]
    [InlineData("$$\n\nRegular paragraph\n\nAnother paragraph")]
    [InlineData("\\[TODO\\]\n\nNext paragraph")]
    [InlineData("\\[YOUR\\_NAME\\]\nNext line of prose")]
    [InlineData("\\[[edit](https://example.com/?title=Foo&action=edit)\\]")]
    [InlineData("[^1\\]: words that were copied")]
    public void MarkdownParser_UnclosedOrEscapedBlockOpeners_DoNotSwallowDocument(string md)
    {
        Assert.False(MathDelimiterParser.ContainsMath(md));
        var blocks = MarkdownParser.Parse(md);
        Assert.NotEmpty(blocks);
        Assert.All(blocks, b => Assert.Equal(MdBlockKind.Paragraph, b.Kind));
    }

    [Theory]
    [InlineData("$$\n\\frac{a}{b}", "\\frac{a}{b}")]
    [InlineData("\\[\nE = mc^2", "E = mc^2")]
    public void MarkdownParser_StreamingUnclosedPureDisplayMathAtEof_ParsesAsOpenMathBlock(string md, string expectedContent)
    {
        Assert.True(MathDelimiterParser.ContainsMath(md));
        var blocks = MarkdownParser.Parse(md);
        var math = Assert.Single(blocks);
        Assert.Equal(MdBlockKind.Math, math.Kind);
        Assert.False(math.IsClosed);
        Assert.Equal(expectedContent, math.Content);
    }

    [Theory]
    [InlineData("# Example\n\n$$x =\n- y\n$$")]
    [InlineData("$$\nx =\n\n- a\n\n1. b\n\n> c\n$$\nDone.\n\n- $$z$$")]
    [InlineData("\\[\nx = \\{\n\n- a\n\\]\n\nAfter \\[y\\]")]
    [InlineData("So \\(a\n- b\\) and $$c\n+ d\n$$, then\n- $$e$$")]
    [InlineData("\\(a\n- b $$c\n- d$$ e\\) f")]
    [InlineData("$$a =\n- \\$$b\n- c\n$$")]
    [InlineData("\\[\nthe value\n- b = c")]
    [InlineData("$$\nabc d\n- x\n= y")]
    [InlineData("So\n$$\nx\n\n$$y$$ z")]
    [InlineData("Note\n***Important***\n![a](b) is an image")]
    [InlineData("So $$x =\n~~~\ny\n~~~\nz$$ + 1")]
    [InlineData("For $5 \\(a\n- b\\)\n> c\n- d$ e")]
    public void MarkdownParser_AppendedText_MatchesFreshParse(string markdown)
    {
        var parser = new MarkdownParser();
        var appended = new List<MdBlock>();
        for (var start = 1; start < markdown.Length; start++)
        {
            var previousBlocks = MarkdownParser.Parse(markdown[..start]);
            for (var end = start + 1; end <= markdown.Length; end++)
            {
                parser.ParseIncrementalAppendPooled(markdown[..start], previousBlocks, markdown[..end], appended);

                var fresh = Describe(MarkdownParser.Parse(markdown[..end]));
                Assert.Equal(fresh, Describe(appended));
                Assert.Equal(fresh, Describe(MarkdownParser.ParseIncrementalAppend(markdown[..start], previousBlocks, markdown[..end])));
            }
        }

        static string Describe(IEnumerable<MdBlock> blocks) => string.Join("\n", blocks.Select(block =>
            $"{block.SourceStart} {block.Kind} {block.Level} {block.Language} {block.IsClosed} {block.Content}"));
    }

    [Fact]
    public void MarkdownParser_MultilineBracketMathWithBracketArray_ParsesAsClosedMathBlock()
    {
        const string md = "\\[ a = [1, 2]\n+ b \\]";
        var blocks = MarkdownParser.Parse(md);
        var math = Assert.Single(blocks);
        Assert.Equal(MdBlockKind.Math, math.Kind);
        Assert.True(math.IsClosed);
        Assert.Contains("a = [1, 2]", math.Content);
        Assert.Contains("+ b", math.Content);
    }

    [Theory]
    [InlineData("$$100 budget line ")]
    [InlineData(@"\[100 budget line ")]
    [InlineData(@"\(100 budget line ")]
    public void MarkdownParser_ManyUnclosedOpeners_StaysLinearTime(string opener)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 20_000; i++)
            sb.Append(opener).Append(i).Append('\n');
        var md = sb.ToString();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(MathDelimiterParser.ContainsMath(md));
        var blocks = MarkdownParser.Parse(md);
        sw.Stop();

        Assert.DoesNotContain(blocks, b => b.Kind == MdBlockKind.Math);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Expected linear-time parsing, took {sw.Elapsed}");
    }

    [Theory]
    [InlineData("`", "a``", " and $x$")]
    [InlineData("$x", " ^2", "$")]
    public void ContainsMath_RepeatedPatterns_StaysLinearTime(string start, string repeated, string end)
    {
        var markdown = start + string.Concat(Enumerable.Repeat(repeated, 200_000)) + end;

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(MathDelimiterParser.ContainsMath(markdown));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Took {stopwatch.Elapsed}");
    }

    // ─── Clipboard Export ───────────────────────────────────────

    [Fact]
    public void MarkdownClipboardFormatter_PreservesInlineAndDisplayMath()
    {
        const string markdown =
            "Formule inline : $a_1 * b_1 * c$ et bloc :\n\n$$\nE_1 = m * c_1 * c\n$$";

        var html = MarkdownClipboardFormatter.ToHtmlFragment(markdown);

        Assert.Contains("$a_1 * b_1 * c$", html);
        Assert.Contains("E_1 = m * c_1 * c", html);
    }
}

[Collection("Avalonia UI")]
public sealed class StrataMathUiTests(AvaloniaFixture fixture)
{
    private const string ReportedBugSentence =
        @"Tes chiffres mesurent l'IC total de généralisation ($\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}$). Le plancher de ±3,0 pts vient de la taille finie du benchmark (349 questions), pas d'un plafonnement de la consistance des runs.";

    [Fact]
    public async Task RequiresMarkdownRendering_DetectsMathAndIgnoresCurrency()
    {
        await fixture.Dispatch(() =>
        {
            Assert.True(StrataMarkdown.RequiresMarkdownRendering(ReportedBugSentence));
            Assert.True(StrataMarkdown.RequiresMarkdownRendering(@"See \(E = mc^2\)"));
            Assert.True(StrataMarkdown.RequiresMarkdownRendering("$$\nx + 1\n$$"));
            Assert.True(StrataMarkdown.RequiresMarkdownRendering("\\[\nx + 1\n\\]"));

            Assert.False(StrataMarkdown.RequiresMarkdownRendering("Price is $5 to $10 per month."));
            Assert.False(StrataMarkdown.RequiresMarkdownRendering(@"Path C:\Users\jesama\file.txt"));
        });
    }

    [Theory]
    // Code keeps its dollars, whatever the length of its backtick runs.
    [InlineData("Use ``$x^2$`` as source", "")]
    [InlineData("Use `` `$x^2$` `` for $y^2$", "y^2")]
    [InlineData("A lone ` before $x^2$", "x^2")]
    [InlineData("`$x^2$ and `` $y^2$` then $z^2$", "z^2")]
    [InlineData(@"\(x `\) + y` \)", "")]
    // In a quote, a code block can hold blank lines, but not a sentence.
    [InlineData("Run:\n  ```sh\n  CC=gcc\n\n  echo $x_1$ y\n  ```", "")]
    [InlineData("Open it with ``` first.\n\nThen $x^2$.\n\nClose it with ```.", "x^2")]
    [InlineData("` opens it.\n\nThen $x^2$.\n\n` closes it.", "x^2")]
    [InlineData(@"Escaped $\`x^2\`$ and \(\`x_1\`\), but $\text{o\`u}$", @"\text{o\`u}")]
    // Price tiers
    [InlineData("Price tier: $$$ vs $$", "")]
    [InlineData("Price tier: $$ vs $$", "")]
    [InlineData("Cheap ($$) and pricey ($$)", "")]
    [InlineData("Bistro · $$ · Thai · $$", "")]
    [InlineData("From $$ to $$$ and back to $$", "")]
    [InlineData("Between $$ - $$ a head", "")]
    // Amounts, before and after the sign
    [InlineData("$5 million ($x)", "")]
    [InlineData("$20/month (US$)", "")]
    [InlineData("$1 000$ de budget", "")]
    [InlineData("20$/mois ou 200$/an", "")]
    [InlineData("20$-30$ par tête, (20$) et (30$)", "")]
    [InlineData("20$CA et 30$CA", "")]
    [InlineData("$.50/$.75 each", "")]
    [InlineData("Plans cost $5-$", "")]
    [InlineData("Look in $HOME/$", "")]
    [InlineData("US$/HK$ parity", "")]
    [InlineData("A ($) and B ($)", "")]
    [InlineData("The \"$\" and \"$\" signs", "")]
    // Variables and names
    [InlineData("Set $HOME/bin:$PATH first", "")]
    [InlineData("$AAPL,$MSFT and $AAPL ($MSFT)", "")]
    [InlineData("${a}${b}", "")]
    [InlineData("if ($a == 1 && ($b == 2))", "")]
    [InlineData("Variables '$a' and '$b', '$a','$b'", "")]
    [InlineData("Symbols: '$' = USD, 'C$' = CAD, “$” = USD, “C$” = CAD, „$“ = USD, „C$“ = CAD, «$» = USD, «C$» = CAD", "")]
    [InlineData("'$' = USD, C$ = CAD, ‘$’ = USD, C$ = CAD, „$“ = \"USD\", C$ = \"CAD\"", "")]
    [InlineData("变量 $a 是“$”，$b 是“C$”. Sätt $a = ”$” eller $b = ”C$”", "")]
    [InlineData("{\"symbol\": \"$\", \"code\": \"USD\"}, {\"symbol\": \"C$\", \"code\": \"CAD\"}", "")]
    [InlineData("Set $currency = \"$\", $price = 'US$', $sign = “$”, $rates=['USD'=>'$'] or $total.'$'", "")]
    [InlineData("$a_1=\"$\", $b_1(\"$\"), $c_1[\"$\"], $d_1:\"$\", $e_1,\"$\", $f_1+\"$\"", "")]
    [InlineData("**$** and **C$**, <b>$</b> or <b>$</b>, $<br>in C$", "")]
    [InlineData("Costs (a=5$) or (b=10$), low=1$; high=2$. Then c=3$", "")]
    [InlineData("Is it 5$? Set max_price to 10$: it's CA_DOLLAR, C$! Not US_DOLLAR, US$", "")]
    [InlineData("<string>%1$s %2$s</string>, page %1$d/%2$d, from %1$.2f to %12$.2f, %1$s=5$ or $x=%1$s", "")]
    [InlineData("Print %1$-5d=%2$-5d, %1$+d=%2$+d, $%1$,d, $%1$,.2f or %1$.2f$", "")]
    [InlineData(@"If $n\%2$ is 1 or $n%2$ is, the $i\%3$-th gets 50%$x$", @"n\%2 | n%2 | i\%3 | x")]
    [InlineData("Outer$Middle$Inner", "")]
    [InlineData("$HOME$PATH, $MY_VAR$OTHER", "")]
    [InlineData("**$AAPL** and **$MSFT**", "")]
    [InlineData("AS $$\nBEGIN\n  RETURN x = 1;\nEND;\n$$ LANGUAGE plpgsql;", "")]
    [InlineData(@"Copy \\srv1\c$\temp\a.txt to \\srv2\c$\temp\a.txt, for $5 or \\10.0.0.2\it-dept$", "")]
    [InlineData(@"Open \\$server\c$\temp, \\$env:HOST\$drive$\temp or \\srv\d$\backup\old$", "")]
    [InlineData(@"Copy \\\\srv_1\\c$\\temp to \\\\srv_2\\c$\\temp, \\\\srv1\d$\temp to \\\\srv2\d$\temp", "")]
    [InlineData(@"Copy \\?\UNC\srv1\c$\temp to \\?\UNC\srv2\c$\temp", "")]
    [InlineData("Build $(SRC)/$(OBJ), $(A)$(B)$(C), $HOME$(pwd) and $x=$(cmd)", "")]
    [InlineData("Run $(cat $x)$y, $a[$b]$c, ${a[$i]}$b and $@$#", "")]
    [InlineData(@"Print $x%$y, $x!$y, '$a'$b, $a||$b and $x\n$y", "")]
    [InlineData("Call $.get/$.post", "")]
    [InlineData("Then $n = [int]$env:COUNT, $ip = [Net.IPAddress]$text, $now = [string]$(date), $id = (int)$_GET['id'] and $sum = (float)$price * $qty", "")]
    [InlineData("The $(AB=CD)$s, $p=P(win)$s, $y=sin (ab)$s and $y=sin (a+b)$s", "(AB=CD) | p=P(win) | y=sin (ab) | y=sin (a+b)")]
    [InlineData(@"Then $names = [string[]]$list and $user\_id = (int)$token['user\_id']", "")]
    [InlineData("Run df$unit_cost=df$price, df$total = df$price * df$qty, then df[df$age == df$max, ]", "")]
    [InlineData("Run plot(d$x, d$y), cor(x$a,y$b), lm(d$y ~ d$x) or df$x2 = df$x^2; df$y2 = df$y^2", "")]
    [InlineData("Run mv /tmp/a_$$ /tmp/b_$$", "")]
    [InlineData("$F=ma$(Newton), $n=2k$th, $k=10$s, $AB=5$cm and let$AB=x^2$be", "F=ma | n=2k | k=10 | AB=5 | AB=x^2")]
    [InlineData("Run \"$cmd\"; exit_code=$?, \"$cmd\" || local rc=$?, \"$cmd\" & pid=$! or\n\"$cmd\"\nstatus=$?", "")]
    [InlineData(@"What is $AB + CD=$? Or $|AB| =$? $|k|a=$? $a=1; b=$? $3\;kg=$? In $ABC; AB=$ 5", @"AB + CD= | |AB| = | |k|a= | a=1; b= | 3\;kg= | ABC; AB=")]
    // Regular expressions, and the delimiters themselves
    [InlineData(@"Match ^abc$|^def$, ^(a|b)$|^(c|d)$, \.js$|\.ts$ or /^a$/ and /^b$/", "")]
    [InlineData(@"Use '^\d+$' for digits, ^\w+$: words, **^\d+$** and **^\w+$**", "")]
    [InlineData(@"The $name must match ^[a-z]+$, for $5 or ^\d+$ or $2=^\s+$, not $x|^[abc]$", "")]
    [InlineData(@"Set $x = re.match(r'^\d+$', s), $y = re.match(r""^\w+$"", s), $z.match(/^\d+$/) or $n:^\d+$", "")]
    [InlineData("Match $x with (^[a-z]+$), $y with **^[0-9]+$**", "")]
    [InlineData("if [[ $x =~ ^(yes|no)$ ]]; then echo ok; fi. For $5 the regex ^a+b$ matches, for $6 the regex ^(a|b)$", "")]
    [InlineData("if ($method !~ ^(GET|HEAD)$) { return 405; }", "")]
    [InlineData("^表示行首，$表示行尾，^$表示空行", "")]
    [InlineData(@"RewriteCond $1 !\.(gif|jpe?g|png)$ [NC], test: /\.jsx?$|\.tsx?$/", "")]
    [InlineData(@"Write $...$, $$...$$, \(...\) or \[ … \]", "")]
    // Formulas pair their braces, or only miss one
    [InlineData(@"Try { $group: { \_id: ""$\_id""} }, $x = {sign: ""$""}, {$a\_1}$, $\d{2$, $^$ or $_$", "")]
    [InlineData(@"So $x \geqslant 3}$, $\boxed{C)$, $70_{10$, $n^{d/2$ or $\fbox{$\pi$}$", @"x \geqslant 3} | \boxed{C) | 70_{10 | n^{d/2 | \pi")]
    [InlineData(@"Fill in $x+y=\_\_\_$, $\_\_$, $f(7.5) = ____$ and $$2x = \_\_$$", @"x+y=\_\_\_ | \_\_ | f(7.5) = ____ | 2x = \_\_")]
    [InlineData(@"Nothing after $T _$, $x = __$, $\sqrt{5}^$ or $C_{1} C_$", "")]
    [InlineData("At least [$___] per claim and [$___] in total.", "")]
    // The amount after an equals sign, still to come or left out
    [InlineData("Each book cost $6, so the total is 17*6=$____.", "")]
    [InlineData("Each book cost $6, so the total is 17*6=$?", "")]
    [InlineData("She bought 5 shorts at $7 each, 5*7=$", "")]
    [InlineData(@"Is $17*6=$ 102, $5ab - 3ac =$ 0, $ABC=$ 7, $2\cos x + 3abc=$ 1, $$8abc=$$ 2 or $3abc + 1$?", @"17*6= | 5ab - 3ac = | ABC= | 2\cos x + 3abc= | 8abc= | 3abc + 1")]
    [InlineData(@"With $\{x \mid x > 0\}$, $\left\{ y \right.$ or $a \\{b}$", @"\{x \mid x > 0\} | \left\{ y \right. | a \\{b}")]
    // Words would lose their spaces
    [InlineData("$net income$ and \\(see section two\\)", "")]
    [InlineData(@"$\$5 million$, \(\# of items\), \(price \$5 per unit\), $\$5$, $\#S$ and $x\_1$", @"\$5 | \#S | x\_1")]
    [InlineData("$O(n log n)$", "")]
    [InlineData("$net income (a, b)$, $cost(five each)$, $due(now), or later$ and \\(see (now), or later\\)", "")]
    // Chinese, Japanese and Korean have no spaces around the signs
    [InlineData("100$和200$的区别, 100$と200$の違い, 100$와 200$의 차이, $和$.fn的区别", "")]
    [InlineData("$，$。$、$；$：$？$！$）$】$》$」$, $由+变-，则$由+变-。则$由+变-、则$由+变-；则$由+变-：则$", "")]
    [InlineData(@"半径$\rho $有如下关系：$\rho =\frac{1}{k}$，$ a $，$ b $由“+”变“-”，则$x$", @"\rho =\frac{1}{k} | x")]
    [InlineData("$x轴$, $n边形$, $A和B$, $P(晴天)$, $P（晴天）$, $底×高÷2$, $f(x）$", "x轴 | n边形 | A和B | P(晴天) | P（晴天） | 底×高÷2 | f(x）")]
    [InlineData("$速度=5，时间=3$, $f(x)=1，当x为有理数$, $面积=长×宽$", "速度=5，时间=3 | f(x)=1，当x为有理数 | 面积=长×宽")]
    // Brackets escaped to show as such, as in web pages turned into markdown
    [InlineData(@"Paris\[1\]\[2, 3\], \[sic\], \[C++\], \[YOUR\_NAME\] and \[\#12\]", "")]
    [InlineData(@"- \[x\] done, see [\[1\]](https://example.com)", "")]
    [InlineData(@"Match ""\\\[a=b\\\]"" or write \\\[x^2\]", "")]
    [InlineData(@"History \[[edit](https://example.com/?title=Foo&action=edit)\]", "")]
    [InlineData(@"Career \[[edit](/wiki/Foo_bar)\] and life \[[edit](#life_=)\]", "")]
    [InlineData(@"\[x^2\], \[x_1\], \[x = 5\], \[\alpha\], \[ x + 1 \] and \[ \mathcal{F}[f](k) \]", @"x^2 | x_1 | x = 5 | \alpha | x + 1 | \mathcal{F}[f](k)")]
    // Formulas touching text, or made of a single sign
    [InlineData(@"3$\sigma$, 2$x$, 5$\times$, 2$(n+1)$, 90$°$, 25$°$C", @"\sigma | x | \times | (n+1) | ° | °")]
    [InlineData("A$_{i, j}$B, so$$x + y$$is", "_{i, j} | x + y")]
    [InlineData("the $n$th, $x^*$s and $|V|$th", "n | x^* | |V|")]
    [InlineData(@"$v$(m/s), the $(n+1)$th, $a[i]$s and $|\psi\rangle$", @"v | (n+1) | a[i] | |\psi\rangle")]
    [InlineData("a $($ or $+$ sign", "( | +")]
    [InlineData("\"$x$\", '$y$', **$z$** and **$t$**, <b>$u$</b>", "x | y | z | t | u")]
    [InlineData(@"$f'(x)$, $y'' + y' = 0$, $f^{'}$, $x^\star$, 25 $^\circ$C, $f^[n]$, $a ^\dagger$ and Li$^[1]$", @"f'(x) | y'' + y' = 0 | f^{'} | x^\star | ^\circ | f^[n] | a ^\dagger | ^[1]")]
    [InlineData(@"$:=$, $* \to X$, $*$-algebra, $\text{is ""x"" or ""y}$ and $50\%$", @":= | * \to X | * | \text{is ""x"" or ""y} | 50\%")]
    [InlineData(@"As $f\,'(x)$, $f(x_0)$, $a ^n$, $\beta ^n$, $~^{12}C ~ ^{14}C$ and $sin ^2 x$", @"f\,'(x) | f(x_0) | a ^n | \beta ^n | ~^{12}C ~ ^{14}C | sin ^2 x")]
    [InlineData(@"$$ \frac{a}{b} $$where $(x+1)^n$(for $n>0$) and $(\cos x)^n$($n>1$)", @"\frac{a}{b} | (x+1)^n | n>0 | (\cos x)^n | n>1")]
    // Names and numbers separated by commas
    [InlineData("Is $dp(i, j)$ or $T(root; u)$ in $(now, rem)$ or $[left, right)$?", "dp(i, j) | T(root; u) | (now, rem) | [left, right)")]
    [InlineData(@"For $low, high$ in $1, 2, 3$, $$dist(src, dst)$$ is \( dist(dst, src) \), like \(PAB, PBC, PCA\).", "low, high | 1, 2, 3 | dist(src, dst) | dist(dst, src) | PAB, PBC, PCA")]
    [InlineData("$x=1,$则", "x=1,")]
    [InlineData("With $p$ $<0.05$ or $.5x$, and $w = \"ab\"$", "p | <0.05 | .5x | w = \"ab\"")]
    [InlineData(@"\$$x$", "x")]
    [InlineData(@"$a \\\alpha\beta$, $x\\y\\z$, $x\\\\y\\$ and $0^-$", @"a \\\alpha\beta | x\\y\\z | x\\\\y\\ | 0^-")]
    // Formulas without LaTeX syntax
    [InlineData("$2x - 1$, $2 x$, $3 × 4$, $10 - 5$, $𝑥 + 𝑦$", "2x - 1 | 2 x | 3 × 4 | 10 - 5 | 𝑥 + 𝑦")]
    [InlineData(@"Over \(dx dy\), \(1 000\) times", "dx dy | 1 000")]
    [InlineData("$[0, 1)$, $(0, 1]$, $]0, 1[$", "[0, 1) | (0, 1] | ]0, 1[")]
    [InlineData("Then $$ad - bc$$, $$ab$$ and $$nRT / V$$.", "ad - bc | ab | nRT / V")]
    [InlineData(@"So $$a \$$ b$$ and $$\text{if $x$}$$.", @"a \$$ b | \text{if $x$}")]
    [InlineData("$$\nx = 1\n$$ where x is real, \\[\ny\n\\].", "x = 1 | y")]
    // A formula's own characters close no emphasis
    [InlineData("*Note: $x^* = 1$ is optimal*", "x^* = 1")]
    [InlineData("**Dual $p^{**}$ and _$a_1$ is_ first**", "p^{**} | a_1")]
    public async Task StrataMarkdown_InlineMath_KeepsCodePricesAndProseLiteral(string markdown, string formulas)
    {
        await fixture.Dispatch(() =>
        {
            Assert.Equal(formulas, FormulasIn(markdown));
            Assert.Equal(formulas.Length > 0, MathDelimiterParser.ContainsMath(markdown));
        });
    }

    private static string FormulasIn(string paragraph)
    {
        var target = new SelectableTextBlock { FontSize = 14, Inlines = [] };
        new StrataMarkdown().AppendFormattedInlines(target, paragraph, forceInlines: true);
        return string.Join(" | ", target.Inlines!.OfType<StrataMarkdown.InlineMathContainer>().Select(math => math.Latex.Trim()));
    }

    [Fact]
    public async Task StrataMarkdown_EmphasisAroundStarredFormula_KeepsBoth()
    {
        await fixture.Dispatch(() =>
        {
            const string markdown = "*Note: $x^* = 1$ is optimal*";
            var target = new SelectableTextBlock { FontSize = 14, Inlines = [] };
            new StrataMarkdown().AppendFormattedInlines(target, markdown);

            var runs = target.Inlines!.OfType<Run>().ToList();
            Assert.Equal(["Note: ", " is optimal"], runs.Select(run => run.Text));
            Assert.All(runs, run => Assert.Equal(FontStyle.Italic, run.FontStyle));
            Assert.Contains("<em>Note: $x^* = 1$ is optimal</em>", MarkdownClipboardFormatter.ToHtmlFragment(markdown));
        });
    }

    [Theory]
    [InlineData("Use ``$x^2$`` here", "$x^2$", "Use `$x^2$` here")]
    [InlineData("Use `` `$x^2$` `` here", "`$x^2$`", "Use `` `$x^2$` `` here")]
    [InlineData("Use ``a`b`` here", "a`b", "Use `` a`b `` here")]
    public async Task StrataMarkdown_CodeInLongerBacktickRuns_RendersAndCopiesExactly(string markdown, string code, string copied)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(markdown, ThemeVariant.Light);
            try
            {
                var block = Assert.Single(md.GetVisualDescendants().OfType<SelectableTextBlock>());
                var run = Assert.Single(block.Inlines!.OfType<StrataMarkdown.InlineCodeRun>());
                Assert.Equal(code, StrataTextSelection.CleanSelectionText(run.Text!));

                var range = new StrataTextSelection.TextRange(block, 0, block.Inlines!.Text!.Length);
                Assert.Equal(copied, ChatClipboardData.SelectionMarkdown([range]));
                Assert.Contains($"<code>{code}</code>", MarkdownClipboardFormatter.ToHtmlFragment(markdown));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("> ```python\n> import my_mod\n>\n> y = a_b * 2 * 3\n> ```", "python\nimport my_mod\n\ny = a_b * 2 * 3")]
    [InlineData("> Run:\n> ```\n> # Load\n>\n> - a_b * 2\n> ```\n> then $x_1$", "Run:\n\n# Load\n\n- a_b * 2\n\nthen $x_1$")]
    [InlineData("> ````\n> ```\n> a_b\n>\n> c_d_e\n> ```\n> ````", "```\na_b\n\nc_d_e\n```")]
    public async Task StrataMarkdown_CodeBlockInAQuote_RendersAndCopiesExactly(string markdown, string text)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(markdown, ThemeVariant.Light);
            try
            {
                var block = Assert.Single(md.GetVisualDescendants().OfType<SelectableTextBlock>());
                Assert.Single(block.Inlines!.OfType<StrataMarkdown.InlineCodeRun>());
                Assert.DoesNotContain(block.Inlines!, inline => inline.FontStyle == FontStyle.Italic);
                Assert.Equal(text, MarkdownClipboardFormatter.ToPlainText(markdown));

                block.SelectAll();
                var range = new StrataTextSelection.TextRange(block, block.SelectionStart, block.SelectionEnd);
                var copied = ChatClipboardData.SelectionMarkdown([range]);
                Assert.Equal(text, MarkdownClipboardFormatter.ToPlainText(copied));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("a_b * 2", "`a_b * 2`")]
    [InlineData("my_mod\n\ny = a_b", "\n```\nmy_mod\n\ny = a_b\n```\n")]
    public async Task StrataMarkdown_PartOfACodeBlockInAQuote_CopiesAsCode(string selected, string copied)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown("> ```\n> import my_mod\n>\n> y = a_b * 2 * 3\n>   ```", ThemeVariant.Light);
            try
            {
                var block = Assert.Single(md.GetVisualDescendants().OfType<SelectableTextBlock>());
                var start = Assert.Single(block.Inlines!.OfType<StrataMarkdown.InlineCodeRun>()).Text!.IndexOf(selected);
                var range = new StrataTextSelection.TextRange(block, start, start + selected.Length);
                Assert.Equal(copied, ChatClipboardData.SelectionMarkdown([range]));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("See [note], arr[i_0] and [mode=fast]", @"See [note\], arr[i\_0\] and [mode=fast\]")]
    [InlineData("- [ TODO ] **[Draft]** [a_b](https://example.com/)", @"- [ TODO \] **[Draft\]** [a\_b](https://example.com/)")]
    [InlineData(@"Costs \$5, see \[1] and \[x]", @"Costs \\$5, see \\[1\] and \\[x\]")]
    [InlineData("echo $USER_NAME$HOST_NAME", @"echo \$USER\_NAME\$HOST\_NAME")]
    [InlineData("A $5 fee, [a] and $x^2$", @"A \$5 fee, [a\] and $x^2$")]
    [InlineData("From $5 to $10 a month", "From $5 to $10 a month")]
    [InlineData("Run `a_b\nc_d` now", "Run `a_b\nc_d` now")]
    [InlineData("Read [The $B_s$ meson](https://example.com/)", @"Read [The \$B\_s\$ meson](https://example.com/)")]
    [InlineData(@"**[\(B_s~x\) for $5](https://example.com/)** or ~~\(a_1\)~~", @"[**\(B_s~x\) for \$5**](https://example.com/) or ~~\(a_1\)~~")]
    [InlineData("Read [\\(x_1\n+ y_1\\)](https://example.com/)", "Read [\\(x_1\n+ y_1\\)](https://example.com/)")]
    [InlineData(@"\\(x_1\)_y", @"\\(x\_1\)\_y")]
    public async Task StrataMarkdown_CopiedWords_ReadBackAsTheyAreOnScreen(string markdown, string copied)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(markdown, ThemeVariant.Light);
            try
            {
                var block = Assert.Single(md.GetVisualDescendants().OfType<SelectableTextBlock>());
                block.SelectAll();
                var range = new StrataTextSelection.TextRange(block, block.SelectionStart, block.SelectionEnd);
                Assert.Equal(copied, ChatClipboardData.SelectionMarkdown([range]));
                Assert.Equal(range.Text.Replace("• ", "- "), MarkdownClipboardFormatter.ToPlainText(copied));
                Assert.Equal(FormulasIn(markdown), FormulasIn(copied));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(@"grep '\(https*://[^ ]*\)\|\(error codes*\)' access_log.txt, sed 's/\(a_b\)~\(c_d\)~/\1/'")]
    [InlineData(@"See \(https://example.com/a_b~c\), a_b and \(x_1\)")]
    [InlineData(@"Always use `\(` and `\)` around formulas, or \(`a_b`\)")]
    [InlineData("Use `$x_1$` here")]
    [InlineData("Use `` $x_1$ `` or $y_1$ here")]
    [InlineData(@"Match ""\\[(.*?)\\]"" or ""\\[a=b\\]"", then a \\[6pt] b \\[\baselineskip] c \\[x=1]")]
    [InlineData(@"Match [a\](b) or set PS1='\[\e[96m\](\D{%j})\[\e[0m\]'")]
    public async Task TypedText_CopiedAsMarkdown_ReadsBackAsItWasTyped(string text)
    {
        await fixture.Dispatch(() =>
        {
            var block = new SelectableTextBlock { Text = text };
            var copied = ChatClipboardData.SelectionMarkdown([new StrataTextSelection.TextRange(block, 0, text.Length)]);
            Assert.Equal(text, MarkdownClipboardFormatter.ToPlainText(copied));
        });
    }

    [Theory]
    // A list of formulas has no other text to take its direction from.
    [InlineData("1. $x = 5$\n2. $y = 3$", FlowDirection.RightToLeft, FlowDirection.LeftToRight)]
    // Delimiters in two list items don't make a formula of the text between them.
    [InlineData("- `x` \\[ שלום\n- \\]", FlowDirection.LeftToRight, FlowDirection.RightToLeft)]
    public async Task StrataMarkdown_TextStreamingInAfterFormulas_KeepsTheirDirection(
        string markdown, FlowDirection appDirection, FlowDirection expected)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown("", ThemeVariant.Light);
            try
            {
                md.StreamingRebuildThrottleMs = 0;
                md.FlowDirection = appDirection;
                foreach (var next in new[] { "", "\n\n---", "\n\n---\n\nEnd" })
                {
                    md.Markdown = markdown + next;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(expected, md.GetVisualDescendants().OfType<SelectableTextBlock>().First().FlowDirection);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("1. Start with the equation:\n\n$$a = b$$\n\n2. So both sides are equal")]
    [InlineData("$$a = b$$\n\n- So both sides are equal")]
    [InlineData("$$a = b$$\n\n## So both sides are equal")]
    public async Task StrataMarkdown_TextStreamingInAfterAFormula_KeepsItsMarkerAndSize(string markdown)
    {
        await fixture.Dispatch(() =>
        {
            var (expectedWindow, expected) = CreateHostedMarkdown(markdown, ThemeVariant.Light);
            var (window, md) = CreateHostedMarkdown("", ThemeVariant.Light);
            try
            {
                md.StreamingRebuildThrottleMs = 0;
                for (var length = 1; length <= markdown.Length; length++)
                {
                    md.Markdown = markdown[..length];
                    Dispatcher.UIThread.RunJobs();
                }

                Assert.Equal(TextsAndSizes(expected), TextsAndSizes(md));

                md.FlowDirection = FlowDirection.RightToLeft;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(TextsAndSizes(expected), TextsAndSizes(md));
            }
            finally
            {
                window.Close();
                expectedWindow.Close();
            }
        });

        static List<string> TextsAndSizes(StrataMarkdown md) =>
            md.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Select(block => block.Inlines is { Count: > 0 } inlines
                    ? $"{inlines.Text}, {inlines[^1].FontSize:0.##}"
                    : $"{block.Text}, {block.FontSize:0.##}")
                .ToList();
    }

    [Fact]
    public async Task StrataMarkdown_FormulaBeforeRightToLeftText_DoesNotSetItsDirection()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown("$x^2$ הוא הפתרון", ThemeVariant.Light);
            try
            {
                var block = Assert.Single(md.GetVisualDescendants().OfType<SelectableTextBlock>());
                Assert.Equal(FlowDirection.RightToLeft, block.FlowDirection);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task StrataMarkdown_ReportedSentence_CreatesInlineMathContainerAlignedToBaseline()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(ReportedBugSentence, ThemeVariant.Light);
            try
            {
                var tbs = md.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
                var container = tbs
                    .SelectMany(tb => tb.Inlines ?? Enumerable.Empty<Inline>())
                    .OfType<StrataMarkdown.InlineMathContainer>()
                    .Single();

                Assert.Equal(@"\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}", container.Latex);
                Assert.Equal(@"$\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}$", container.SourceMarkdown);
                Assert.Equal(BaselineAlignment.Baseline, container.BaselineAlignment);

                Assert.NotNull(container.Child);
                Assert.True(container.Child.DesiredSize.Width > 20, $"Expected non-zero width, got {container.Child.DesiredSize.Width}");
                Assert.True(container.Child.DesiredSize.Height > 10, $"Expected non-zero height, got {container.Child.DesiredSize.Height}");

                // Surrounding prose must still be present
                var fullText = StrataMarkdown.GetSelectedInlineText(tbs[0].Inlines!, 0, int.MaxValue);
                Assert.Contains("généralisation (", fullText);
                Assert.Contains(@"$\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}$", fullText);
                Assert.Contains("Le plancher de ±3,0 pts", fullText);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("SUM=0")]
    [InlineData(@"\color{red}{SUM}=0")]
    [InlineData(@"\left[ SUM \right]")]
    public async Task InlineMath_TooWideForItsText_BreaksAfterItsOperators(string latex)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown($"${latex.Replace("SUM", LongSum)}$", ThemeVariant.Light);
            try
            {
                md.Width = 1200;
                Dispatcher.UIThread.RunJobs();
                var formula = Assert.Single(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                var onOneLine = Drawn(formula);
                var sides = 1200 - formula.GetVisualParent()!.Bounds.Width;
                var roomItNeeds = formula.Bounds.Width + sides;
                Assert.Empty(LineEnds(onOneLine));

                md.Width = 310;
                Dispatcher.UIThread.RunJobs();

                var drawn = Drawn(formula);
                Assert.Equal(string.Concat(onOneLine.Select(part => part.Text)), string.Concat(drawn.Select(part => part.Text)));
                Assert.NotEmpty(LineEnds(drawn));
                Assert.All(LineEnds(drawn), end => Assert.Contains(end, "+="));
                Assert.All(drawn, part => Assert.InRange(part.Area.Right, 0, formula.Bounds.Width));
                Assert.InRange(formula.Bounds.Right, 0, 310);

                formula.SetForeground(Brushes.Red);
                Assert.Equal(drawn, Drawn(formula));

                md.Width = roomItNeeds;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(onOneLine, Drawn(formula));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task InlineMath_OverSeveralLines_KeepsOnlyItsPunctuationBesideIt()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown($"So ${LongSum}$, as is", ThemeVariant.Light);
            try
            {
                md.Width = 1200;
                Dispatcher.UIThread.RunJobs();
                var formula = Assert.Single(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                var block = Assert.IsAssignableFrom<SelectableTextBlock>(formula.GetVisualParent());
                var roomForAllButTheComma = 1200 - block.Bounds.Width + formula.Bounds.Width;

                foreach (var width in new[] { roomForAllButTheComma, 310 })
                {
                    md.Width = width;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(
                        [0, "So ".Length, "So \uFFFC, ".Length],
                        block.TextLayout.TextLines.Select(line => line.FirstTextSourceIndex));
                    // The comma follows the formula's last term, and not the room beside it
                    Assert.InRange(formula.Bounds.Width - Drawn(formula)[^1].Area.Right, 0, 3);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task InlineMath_RoundedUpToThePixel_KeepsItsPunctuationBesideIt()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown("$a+b+c=d$, as is", ThemeVariant.Light);
            try
            {
                window.SetRenderScaling(1.25);
                for (var width = 190; width < 215; width++)
                {
                    md.Width = width / 1.25;
                    Dispatcher.UIThread.RunJobs();
                    var formula = Assert.Single(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                    var block = Assert.IsAssignableFrom<SelectableTextBlock>(formula.GetVisualParent());
                    Assert.DoesNotContain(block.TextLayout.TextLines, line => line.FirstTextSourceIndex == 1);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task InlineMath_TooWideWithNowhereToBreak_ShowsItsLatex()
    {
        await fixture.Dispatch(() =>
        {
            var latex = $@"\sqrt{{{LongSum}}}";
            var (window, md) = CreateHostedMarkdown($"${latex}$", ThemeVariant.Light);
            try
            {
                md.Width = 310;
                Dispatcher.UIThread.RunJobs();

                var formula = Assert.Single(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                var drawn = Drawn(formula);
                Assert.Equal(latex, string.Concat(drawn.Select(part => part.Text)));
                Assert.All(drawn, part => Assert.InRange(part.Area.Right, 0, formula.Bounds.Width));
                Assert.InRange(formula.Bounds.Right, 0, 310);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(@"\qquad\qquad\qquad")]
    [InlineData(@"\hspace{4cm}")]
    public async Task InlineMath_BlankTooWideForItsLine_StaysBlank(string blank)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(
                $"The capital is ${blank}$.\n\n| Item | Price | Signature |\n|---|---|---|\n| Paper | 4.50 | ${blank}$ |",
                ThemeVariant.Light);
            try
            {
                for (var width = 400; width > 40; width -= 30)
                {
                    md.Width = width;
                    Dispatcher.UIThread.RunJobs();
                    var formulas = md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>().ToList();
                    Assert.Equal(2, formulas.Count);
                    Assert.All(formulas, formula => Assert.Empty(Drawn(formula)));
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task TableCell_InAColumnRoundedToThePixel_KeepsItsLastWordsAndFormula()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(
                "| a | b | c |\n|---|---|---|\n| x | So that works | y |\n| x | So now $a=bc$, | y |", ThemeVariant.Light);
            try
            {
                window.SetRenderScaling(1.1);
                for (var width = 665; width < 695; width++)
                {
                    md.Width = width / 1.1;
                    Dispatcher.UIThread.RunJobs();

                    var cells = md.GetVisualDescendants().OfType<SelectableTextBlock>()
                        .Where(block => block.Inlines is { Count: > 0 } || block.Text!.StartsWith("So"))
                        .ToList();
                    Assert.Equal(2, cells.Count);
                    Assert.All(cells, cell =>
                    {
                        var length = cell.Inlines is { Count: > 0 } inlines
                            ? inlines.Sum(inline => inline is Run run ? run.Text!.Length : 1)
                            : cell.Text!.Length;
                        var lastLine = cell.TextLayout.TextLines[^1];
                        Assert.InRange(lastLine.FirstTextSourceIndex + lastLine.Length, length, int.MaxValue);
                    });
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task TableCell_WithAMatrix_KeepsItsRowsOnScreenAndInCopies()
    {
        await fixture.Dispatch(() =>
        {
            const string matrix = @"$\begin{pmatrix} 1 \\ 2 \end{pmatrix}$";
            const string table = $"| A | B |\n| --- | --- |\n| {matrix} | x |";
            var (window, md) = CreateHostedMarkdown(table, ThemeVariant.Light);
            try
            {
                var formula = Assert.Single(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                var drawn = Drawn(formula).ToDictionary(part => part.Text, part => part.Area);
                Assert.True(drawn["2"].Top > drawn["1"].Bottom);

                Assert.Contains($">{matrix}</td>", MarkdownClipboardFormatter.ToHtmlFragment(table));
                Assert.Equal($"A\tB\n{matrix}\tx", MarkdownClipboardFormatter.ToPlainText(table));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task TableCell_WithNetworkPaths_KeepsThemOnScreenAndInCopies()
    {
        await fixture.Dispatch(() =>
        {
            const string command = @"robocopy \\srv1\c$\data \\srv2\c$\data /MIR";
            const string table = $"| A | B |\n| --- | --- |\n| {command} | x |";
            var (window, md) = CreateHostedMarkdown(table, ThemeVariant.Light);
            try
            {
                Assert.Contains(md.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    cell => (cell.Inlines?.Text ?? cell.Text) == command);
                Assert.Equal($"A\tB\n{command}\tx", MarkdownClipboardFormatter.ToPlainText(table));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("So $x$ is")]
    [InlineData("# So $x$ is")]
    [InlineData(@"So $x\frac{3}{4}$ is")]
    [InlineData(@"So $x\begin{pmatrix} 1 \\ 2 \\ 3 \end{pmatrix}$ is")]
    [InlineData(@"So $x_{y_{\begin{pmatrix} 1 \\ 2 \end{pmatrix}}}$ is")]
    public async Task InlineMath_SitsOnTheBaselineOfItsText(string markdown)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(markdown, ThemeVariant.Light);
            try
            {
                foreach (var scale in new[] { 1, 1.25, 1.5 })
                {
                    window.SetRenderScaling(scale);
                    Dispatcher.UIThread.RunJobs();

                    var formula = Assert.Single(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                    var text = Assert.IsAssignableFrom<SelectableTextBlock>(formula.GetVisualParent()).TextLayout;
                    // Text is drawn on the pixel nearest to its baseline
                    double baseline = (formula.Bounds.Top + Baselines(formula)[0]) * scale;
                    Assert.Equal(Assert.Single(text.TextLines).Baseline * scale, baseline, 0.501);
                    Assert.Equal(Math.Round(baseline), baseline, 3);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("- one $x^2$\n- two\n- three $y$", "- one x\n- two\n- three y")]
    [InlineData("## One $x^2$\ntwo\\\nthree $y$", "## One x\ntwo\\\nthree y")]
    [InlineData("| one $x^2$ | $y$ |\n| --- | --- |\n| two | three |", "| one x | y |\n| --- | --- |\n| two | three |")]
    public async Task InlineMath_AsTallAsItsText_LeavesTheLinesAsTheyWere(string withFormulas, string withWords)
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(withWords, ThemeVariant.Light);
            md.StreamingRebuildThrottleMs = 0;
            try
            {
                foreach (var scale in new[] { 1, 1.25 })
                {
                    window.SetRenderScaling(scale);
                    md.Markdown = withWords;
                    Dispatcher.UIThread.RunJobs();
                    var lines = Lines();

                    md.Markdown = withFormulas;
                    Dispatcher.UIThread.RunJobs();
                    Assert.NotEmpty(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                    Assert.Equal(lines, Lines());
                }
            }
            finally
            {
                window.Close();
            }

            List<(double Height, double Baseline)> Lines() => md.GetVisualDescendants().OfType<SelectableTextBlock>()
                .SelectMany(block => block.TextLayout.TextLines)
                .Select(line => (line.Height, line.Baseline))
                .ToList();
        });
    }

    [Fact]
    public async Task InlineMath_TallerThanItsText_MakesOnlyItsOwnLineTaller()
    {
        await fixture.Dispatch(() =>
        {
            const string matrix = @"\begin{pmatrix} 1 \\ 2 \\ 3 \end{pmatrix}";
            var (window, md) = CreateHostedMarkdown(
                $"- one $\\dfrac{{a}}{{b}}$\n- two ${matrix}$\n- three\n- four $x$", ThemeVariant.Light);
            try
            {
                var block = Assert.Single(md.GetVisualDescendants().OfType<SelectableTextBlock>());
                var formulas = block.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>().ToList();
                var lines = Lines();
                Assert.Equal(4, lines.Count);
                Assert.Equal(block.LineHeight, lines[2].Height, 3);
                Assert.Equal(block.LineHeight, lines[3].Height, 3);

                // Both tall formulas are drawn inside their line, clear of the words above and below
                for (var index = 0; index < 2; index++)
                {
                    var (top, height) = lines[index];
                    Assert.All(Baselines(formulas[index]), baseline => Assert.InRange(
                        formulas[index].Bounds.Top + baseline, top + block.FontSize * 0.7, top + height));
                }

                block.SelectAll();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(lines, Lines());

                List<(double Top, double Height)> Lines()
                {
                    var top = 0d;
                    var lines = new List<(double Top, double Height)>();
                    foreach (var line in block.TextLayout.TextLines)
                    {
                        lines.Add((top, line.Height));
                        top += line.Height;
                    }

                    return lines;
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("{0}")]
    [InlineData(@"\sqrt{{{0}}}")] // can't be broken, so its LaTeX is shown
    public async Task InlineMath_OverSeveralLines_SpacesThemLikeItsText(string latex)
    {
        await fixture.Dispatch(() =>
        {
            latex = string.Format(latex, string.Join('+', Enumerable.Repeat('a', 60)));
            var (window, md) = CreateHostedMarkdown($"${latex}$", ThemeVariant.Light);
            try
            {
                var formula = Assert.Single(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                var baselines = Baselines(formula).Distinct().ToList();
                Assert.True(baselines.Count > 2);
                Assert.All(baselines.Zip(baselines.Skip(1)), pair => Assert.Equal(
                    TextBlock.GetLineHeight(formula), pair.Second - pair.First, 3));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task InlineCode_BesideATallFormula_KeepsItsBackgroundAsTallAsItsText()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(
                "$x$ `code`\n\n> $\\begin{pmatrix} 1 \\\\ 2 \\\\ 3 \\end{pmatrix}$ `code`", ThemeVariant.Light);
            try
            {
                var backgrounds = md.GetVisualDescendants().OfType<StrataMarkdown.InlineCodeLayer>()
                    .Select(layer => DrawingsIn(layer.Render).Select(part => part.Drawing).OfType<GeometryDrawing>().First().GetBounds())
                    .ToList();
                Assert.Equal(2, backgrounds.Count);
                Assert.Equal(backgrounds[0].Height, backgrounds[1].Height, 3);
                Assert.True(backgrounds[1].Top > backgrounds[0].Top + 5);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task InlineMath_WordsInAFormula_UseTheFontOfItsText()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown(@"So $\text{if}$", ThemeVariant.Light);
            md.StreamingRebuildThrottleMs = 0;
            try
            {
                foreach (var font in new[] { "Georgia", "Verdana" })
                {
                    window.FontFamily = new FontFamily(font);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(font, FontOfTheWords());

                    md.Markdown = $@"So $\text{{if}}$ in {font}";
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(font, FontOfTheWords());
                }
            }
            finally
            {
                window.Close();
            }

            string FontOfTheWords()
            {
                var formula = Assert.Single(md.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                var words = Assert.Single(DrawingsIn(formula.Render));
                return Assert.IsType<GlyphRunDrawing>(words.Drawing).GlyphRun!.GlyphTypeface.PlatformTypeface.FamilyName;
            }
        });
    }

    [Fact]
    public async Task StrataMarkdown_CurrencyAndInlineCode_DoNotCreateInlineMathContainers()
    {
        await fixture.Dispatch(() =>
        {
            const string markdown =
                @"Amounts: between $10 and $20 (ou 50 $ par mois). Code inline : `$\sqrt{x}$`.";

            var (window, md) = CreateHostedMarkdown(markdown, ThemeVariant.Light);
            try
            {
                var inlines = md.GetVisualDescendants()
                    .OfType<SelectableTextBlock>()
                    .SelectMany(tb => tb.Inlines ?? Enumerable.Empty<Inline>())
                    .ToList();

                Assert.Empty(inlines.OfType<StrataMarkdown.InlineMathContainer>());
                Assert.Contains(inlines.OfType<StrataMarkdown.InlineCodeRun>(), r => r.Text!.Contains(@"\sqrt{x}"));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task StrataMarkdown_DisplayMathBlocks_RenderStrataMathWithAccessibility()
    {
        await fixture.Dispatch(() =>
        {
            const string markdown = """
                $$
                \text{IC}_{95\%} = \pm 1.96 \sqrt{\frac{\sigma_Q^2}{N} + \frac{\sigma_E^2}{N \cdot k}}
                $$

                \[
                \sum_{i=1}^{n} \frac{1}{i^2} = \frac{\pi^2}{6}
                \]

                ```math
                \int_{-\infty}^{+\infty} e^{-x^2}\,dx = \sqrt{\pi}
                ```
                """;

            var (window, md) = CreateHostedMarkdown(markdown, ThemeVariant.Dark);
            try
            {
                var mathBlocks = md.GetVisualDescendants().OfType<StrataMath>().ToList();
                Assert.Equal(3, mathBlocks.Count);
                Assert.All(mathBlocks, m =>
                {
                    Assert.True(m.DisplayMode);
                    Assert.True(m.DesiredSize.Width > 30);
                    Assert.True(m.DesiredSize.Height > 20);

                    // A name alone isn't enough: assistive technology skips what isn't content.
                    var peer = ControlAutomationPeer.CreatePeerForElement(m);
                    Assert.True(peer.IsControlElement());
                    Assert.True(peer.IsContentElement());
                    Assert.Equal(AutomationControlType.Text, peer.GetAutomationControlType());
                    Assert.Equal(m.Latex, peer.GetName());
                });
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task StrataMarkdown_InlineMath_IsReadOnceAsPartOfItsParagraph()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown("The area is $x^2$ here", ThemeVariant.Light);
            try
            {
                var paragraph = Assert.Single(md.GetVisualDescendants().OfType<SelectableTextBlock>());
                Assert.Equal("The area is $x^2$ here", ControlAutomationPeer.CreatePeerForElement(paragraph).GetName());

                var formula = Assert.Single(paragraph.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
                Assert.False(ControlAutomationPeer.CreatePeerForElement(formula).IsContentElement());
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task StrataMarkdown_StreamingMathBlock_UpdatesInPlaceWithoutReplacingControl()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown("$$\n\\sqrt{x", ThemeVariant.Light);
            try
            {
                md.StreamingRebuildThrottleMs = 0;
                var initial = Assert.Single(md.GetVisualDescendants().OfType<StrataMath>());
                Assert.Equal(@"\sqrt{x", initial.Latex);

                md.Markdown = "$$\n\\sqrt{x + y}\n$$";
                Dispatcher.UIThread.RunJobs();

                var updated = Assert.Single(md.GetVisualDescendants().OfType<StrataMath>());
                Assert.Same(initial, updated);
                Assert.Equal(@"\sqrt{x + y}", updated.Latex);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task StrataMarkdown_FormulaClosedAfterOtherBlocks_ReplacesAllOfThem()
    {
        await fixture.Dispatch(() =>
        {
            const string formula = "x =\n\n> a\n\n- b\n\n> c";
            var (window, md) = CreateHostedMarkdown($"# Example\n\n$$\n{formula}", ThemeVariant.Light);
            try
            {
                md.StreamingRebuildThrottleMs = 0;
                Assert.Empty(md.GetVisualDescendants().OfType<StrataMath>());

                md.Markdown += "\n$$";
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(formula, Assert.Single(md.GetVisualDescendants().OfType<StrataMath>()).Latex);
                var text = Assert.Single(md.GetVisualDescendants().OfType<SelectableTextBlock>());
                Assert.Equal("Example", StrataTextSelection.GetCopyableText(text));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task StrataMarkdown_BoldWithInlineMathAndLatexParens_CreatesBothInlineMathContainers()
    {
        await fixture.Dispatch(() =>
        {
            const string markdown =
                @"Du **gras avec $\alpha + \beta = \gamma$** et des parenthèses \(E = mc^2\).";

            var (window, md) = CreateHostedMarkdown(markdown, ThemeVariant.Light);
            try
            {
                var containers = md.GetVisualDescendants()
                    .OfType<SelectableTextBlock>()
                    .SelectMany(tb => tb.Inlines ?? Enumerable.Empty<Inline>())
                    .OfType<StrataMarkdown.InlineMathContainer>()
                    .ToList();

                Assert.Equal(2, containers.Count);
                Assert.Equal(@"\alpha + \beta = \gamma", containers[0].Latex);
                Assert.Equal("E = mc^2", containers[1].Latex);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task StrataMarkdown_BlockquoteWithInlineMath_CopyableTextPreservesLatex()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown("> Quoted $\\alpha + \\beta$ formula\n> Second line", ThemeVariant.Light);
            try
            {
                var selectable = md.GetVisualDescendants().OfType<SelectableTextBlock>().First();
                var copyable = StrataTextSelection.GetCopyableText(selectable);
                Assert.Contains("$\\alpha + \\beta$", copyable);
                Assert.DoesNotContain('\uFFFC', copyable);
                Assert.Contains("Quoted", copyable);
                Assert.Contains("Second line", copyable);
                Assert.DoesNotContain("\r\n", copyable);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task StrataMath_TryInvalidateMathVisual_InvalidatesBlockAndInlineMathVisuals()
    {
        await fixture.Dispatch(() =>
        {
            var (window, md) = CreateHostedMarkdown("Inline $x^2$ and:\n\n$$\n\\sum_{i=1}^n i\n$$", ThemeVariant.Light);
            try
            {
                var canvases = md.GetVisualDescendants().OfType<Control>()
                    .Where(visual => visual is StrataMath.InlineMathCanvas or StrataMath.MathCanvas)
                    .ToList();
                Assert.Equal(2, canvases.Count);
                foreach (var visual in md.GetVisualDescendants().ToList())
                {
                    var isMath = canvases.Contains(visual) || visual is StrataMath;
                    Assert.Equal(isMath, StrataMath.TryInvalidateMathVisual(visual));
                    if (isMath)
                        Assert.False(((Control)visual).IsMeasureValid);

                    Dispatcher.UIThread.RunJobs();
                    Assert.All(canvases, canvas => Assert.True(canvas.IsMeasureValid));
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(@"\[ x^2 \]", "$$x^2$$")]
    [InlineData("```math\na &= b \\\\[2pt]\n\nc &= d\n```", "$$\na &= b \\\\[2pt]\nc &= d\n$$")]
    [InlineData(@"\[ x\ \]", @"$$ x\ $$")]
    [InlineData(@"\[\text{if $x$$y$}\]", @"\[ \text{if $x$$y$} \]")]
    [InlineData(@"\[ 5\$ \]", @"\[ 5\$ \]")]
    [InlineData("```math\n$$\nx\n$$\n```", "\\[\n$$\nx\n$$\n\\]")]
    public async Task SourceMarkdown_ReadsBackAsTheSameFormula(string written, string source)
    {
        await fixture.Dispatch(() =>
        {
            var formula = new StrataMath { Latex = Assert.Single(MarkdownParser.Parse(written)).Content };
            Assert.Equal(source, formula.SourceMarkdown);

            var read = Assert.Single(MarkdownParser.Parse(source));
            Assert.Equal((MdBlockKind.Math, true), (read.Kind, read.IsClosed));
            Assert.Equal(formula.Latex.Replace("\n\n", "\n"), read.Content);
        });
    }

    [Fact]
    public async Task MathLayoutEngine_GroupStartingWithASign_KeepsTheSpaceAfterIt()
    {
        await fixture.Dispatch(() => Assert.Equal(Laid("-a + b = c").Width, Laid("{-a + b} = c").Width, 3));
    }

    [Fact]
    public async Task MathLayoutEngine_DigitThatHangsBelowTheLine_KeepsClearOfTheFractionBar()
    {
        await fixture.Dispatch(() => Assert.True(Laid(@"\frac{3}{2}").Ascent > Laid(@"\frac{1}{2}").Ascent));
    }

    [Theory]
    [InlineData("a:=b+c", "a:=|b+|c")]
    [InlineData(@"\left(-x+y\right)", "(\u2212x+|y)")]
    public async Task MathLayoutEngine_NarrowLines_EndOnlyAfterAnOperatorOrRelation(string latex, string lines)
    {
        await fixture.Dispatch(() => Assert.Equal(
            lines,
            string.Join('|', Laid(latex).BreakLines(1).Select(line => string.Concat(Drawn(line).Select(part => part.Text))))));
    }

    [Fact]
    public async Task MathLayoutEngine_LinesOfFractions_StayApart()
    {
        await fixture.Dispatch(() =>
        {
            var lines = Laid(@"\frac{1}{2}+\frac{3}{4}").BreakLines(1);
            var stacked = MathLayoutEngine.StackLines(
                lines, width: 100, textAscent: 12, textDescent: 4, alignRight: false, alignLastRight: false);
            Assert.True(stacked.Ascent > lines[0].Ascent + lines[0].Descent + lines[1].Ascent);
        });
    }

    [Fact]
    public async Task MathLayoutEngine_ComplexExpressions_MeasureAndRenderToBitmapWithoutErrors()
    {
        await fixture.Dispatch(() =>
        {
            const string markdown = """
                Inline $\sqrt{\sigma^2_Q/N + \sigma^2_E/(N\cdot k)}$ and $\frac{a+b}{c-d}$.

                $$
                A = \begin{pmatrix} \cos\theta & -\sin\theta \\ \sin\theta & \cos\theta \end{pmatrix},
                \quad \hat{y} = \arg\max_{c} P(y = c \mid \vec{x}),
                \quad \boxed{\mathbb{R}^n}, \quad \color{red}{x}
                $$
                """;

            foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                var (window, md) = CreateHostedMarkdown(markdown, variant);
                try
                {
                    using var bitmap = new RenderTargetBitmap(new PixelSize(640, 320), new Vector(96, 96));
                    bitmap.Render(md);
                    Assert.True(md.DesiredSize.Height > 40);
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }

    /// <summary>A sum too wide for a narrow column.</summary>
    private static readonly string LongSum = string.Join("+", Enumerable.Range(10, 15).Select(index => $"a_{{{index}}}"));

    private static MathLayoutEngine.MathBox Laid(string latex) => MathLayoutEngine.Layout(
        MathParser.Parse(latex), 14, displayMode: false, Brushes.Black, FontFamily.Default);

    /// <summary>The text each line of a formula ends with, but for the last.</summary>
    private static List<string> LineEnds(List<(string Text, Rect Area)> drawn) =>
        drawn.Zip(drawn.Skip(1))
            .Where(pair => pair.Second.Area.Left < pair.First.Area.Left)
            .Select(pair => pair.First.Text)
            .ToList();

    internal static List<(string Text, Rect Area)> Drawn(StrataMath.InlineMathCanvas formula) => Drawn(formula.Render);

    private static List<(string Text, Rect Area)> Drawn(MathLayoutEngine.MathBox box) =>
        Drawn(context => box.Draw(context, originX: 0, baselineY: 0));

    /// <summary>What a formula draws, in drawing order: each piece of text with the area it takes.</summary>
    private static List<(string Text, Rect Area)> Drawn(Action<DrawingContext> draw) =>
        GlyphsIn(draw)
            .Select(part => (part.Glyphs.Characters.ToString(), part.Glyphs.Bounds.TransformToAABB(part.Place)))
            .ToList();

    /// <summary>How far below the top of a formula each piece of its text has its baseline.</summary>
    private static List<double> Baselines(StrataMath.InlineMathCanvas formula) =>
        GlyphsIn(formula.Render).Select(part => part.Place.Transform(part.Glyphs.BaselineOrigin).Y).ToList();

    private static IEnumerable<(GlyphRun Glyphs, Matrix Place)> GlyphsIn(Action<DrawingContext> draw)
    {
        foreach (var (part, place) in DrawingsIn(draw))
        {
            if (part is GlyphRunDrawing { GlyphRun: { } glyphs })
                yield return (glyphs, place);
        }
    }

    private static List<(Drawing Drawing, Matrix Place)> DrawingsIn(Action<DrawingContext> draw)
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
            draw(context);

        var drawn = new List<(Drawing, Matrix)>();
        Collect(drawing, Matrix.Identity);
        return drawn;

        void Collect(Drawing part, Matrix transform)
        {
            if (part is not DrawingGroup group)
            {
                drawn.Add((part, transform));
                return;
            }

            foreach (var child in group.Children)
                Collect(child, (group.Transform?.Value ?? Matrix.Identity) * transform);
        }
    }

    private static (Window Window, StrataMarkdown Markdown) CreateHostedMarkdown(string markdown, ThemeVariant theme)
    {
        var app = Application.Current!;
        if (!app.Styles.OfType<StyleInclude>().Any(s => s.Source?.OriginalString.Contains("StrataTheme.axaml") == true))
            app.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
        app.RequestedThemeVariant = theme;

        var md = new StrataMarkdown { Markdown = markdown, Width = 600 };
        var window = new Window
        {
            Width = 640,
            Height = 600,
            RequestedThemeVariant = theme,
            Content = md
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, md);
    }
}
