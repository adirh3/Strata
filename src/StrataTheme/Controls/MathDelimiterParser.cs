using System;
using System.Buffers;

namespace StrataTheme.Controls;

/// <summary>
/// Currency-safe, code-aware scanner for inline and display LaTeX math delimiters
/// (<c>$...$</c>, <c>\(...\)</c>, <c>$$...$$</c>, <c>\[...\]</c>, and fenced <c>```math</c> blocks).
/// </summary>
public static class MathDelimiterParser
{
    private static readonly SearchValues<char> MathOperatorChars =
        SearchValues.Create("\\^_=+*/<>{}");
    /// <summary>
    /// Returns <c>true</c> when <paramref name="text"/> contains at least one valid inline or
    /// display math expression outside of inline code spans and fenced code blocks.
    /// Designed to avoid false positives on currency amounts such as <c>$5 to $10</c> or
    /// Windows paths such as <c>C:\Users\name</c>.
    /// </summary>
    public static bool ContainsMath(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return ContainsMath(text.AsSpan());
    }

    /// <summary>
    /// Span overload of <see cref="ContainsMath(string?)"/>.
    /// </summary>
    public static bool ContainsMath(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
            return false;

        // Fast exit: any valid math expression contains '$', '\', or a ```math / ~~~math fence.
        if (text.IndexOfAny('$', '\\') < 0 &&
            text.IndexOf("math", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        bool inFence = false;
        char fenceChar = '\0';
        int fenceLen = 0;
        var mathLookahead = default(BlockMathLookaheadState);

        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int nl = text[lineStart..].IndexOf('\n');
            int lineEnd = nl >= 0 ? lineStart + nl : text.Length;
            int nextLineStart = nl >= 0 ? lineEnd + 1 : text.Length;
            var line = text[lineStart..lineEnd];
            if (line.Length > 0 && line[^1] == '\r')
                line = line[..^1];

            var trimmed = line.Trim();

            if (inFence)
            {
                if (IsClosingFence(trimmed, fenceChar, fenceLen))
                {
                    inFence = false;
                    fenceChar = '\0';
                    fenceLen = 0;
                }
            }
            else if (TryParseOpeningFence(trimmed, out var fc, out var fl, out var lang))
            {
                if (lang.Equals("math", StringComparison.OrdinalIgnoreCase))
                    return true;

                inFence = true;
                fenceChar = fc;
                fenceLen = fl;
            }
            else
            {
                // Block math delimiters at line start: $$... or \[...
                if (TryStartBlockMath(text, trimmed, lineStart, nextLineStart, ref mathLookahead, out _, out _, out _))
                    return true;

                // Inline math within this line (skipping inline `code` spans)
                if (LineContainsInlineMath(line))
                    return true;
            }

            if (nl < 0)
                break;
            lineStart = nextLineStart;
        }

        return false;
    }

    /// <summary>
    /// Fast check for inline math within a single markdown text span (which may contain
    /// multiple lines joined inside a paragraph).
    /// </summary>
    internal static bool ContainsInlineMath(ReadOnlySpan<char> span)
    {
        if (span.IndexOfAny('$', '\\') < 0)
            return false;

        return LineContainsInlineMath(span);
    }

    /// <summary>
    /// Attempts to match an inline math span starting at <paramref name="pos"/>:
    /// <list type="bullet">
    ///   <item><c>\(...\)</c> (standard LaTeX inline math)</item>
    ///   <item><c>\[...\]</c> (when embedded mid-paragraph)</item>
    ///   <item><c>$$...$$</c> (when embedded mid-paragraph)</item>
    ///   <item><c>$...$</c> (Pandoc/GFM currency-safe inline math)</item>
    /// </list>
    /// </summary>
    internal static bool TryMatchInlineMath(
        ReadOnlySpan<char> span,
        int pos,
        out int end,
        out string latex,
        out string sourceMarkdown,
        out bool isDisplayStyle)
    {
        end = pos;
        latex = string.Empty;
        sourceMarkdown = string.Empty;
        isDisplayStyle = false;

        if ((uint)pos >= (uint)span.Length)
            return false;

        var c = span[pos];

        // 1. LaTeX \( ... \) or \[ ... \]
        if (c == '\\' && pos + 1 < span.Length && !IsEscaped(span, pos))
        {
            char next = span[pos + 1];
            if (next is '(' or '[')
            {
                char closeChar = next == '(' ? ')' : ']';
                int scan = pos + 2;
                while (scan + 1 < span.Length)
                {
                    if (span[scan] == '\\' && span[scan + 1] == closeChar && !IsEscaped(span, scan))
                    {
                        var inner = span[(pos + 2)..scan].Trim();
                        if (!inner.IsEmpty)
                        {
                            end = scan + 2;
                            latex = inner.ToString();
                            sourceMarkdown = span[pos..end].ToString();
                            isDisplayStyle = next == '[';
                            return true;
                        }
                        return false;
                    }

                    // Do not cross blank lines
                    if (span[scan] == '\n' && scan + 1 < span.Length && span[scan + 1] == '\n')
                        return false;

                    scan++;
                }

                return false;
            }

            return false;
        }

        // 2. Dollar delimiters: $$...$$ (inline) or $...$ (currency-safe)
        if (c != '$' || IsEscaped(span, pos))
            return false;

        // 2a. Inline $$...$$ (e.g., "Result: $$x^2$$ here")
        if (pos + 1 < span.Length && span[pos + 1] == '$')
        {
            // Ignore triple+ dollar signs like $$$
            if (pos + 2 < span.Length && span[pos + 2] == '$')
                return false;

            int scan = pos + 2;
            while (scan + 1 < span.Length)
            {
                if (span[scan] == '$' && span[scan + 1] == '$' && !IsEscaped(span, scan))
                {
                    var inner = span[(pos + 2)..scan].Trim();
                    if (!inner.IsEmpty)
                    {
                        end = scan + 2;
                        latex = inner.ToString();
                        sourceMarkdown = span[pos..end].ToString();
                        isDisplayStyle = true;
                        return true;
                    }
                    return false;
                }

                if (span[scan] == '\n' && scan + 1 < span.Length && span[scan + 1] == '\n')
                    return false;

                scan++;
            }

            return false;
        }

        // 2b. Single-dollar inline math: $...$ (Pandoc / GitHub Flavored Markdown rules)
        // Rule 1: Must have a non-whitespace, non-'$' character immediately after the opening '$'.
        if (pos + 1 >= span.Length)
            return false;

        char afterOpen = span[pos + 1];
        if (char.IsWhiteSpace(afterOpen) || afterOpen == '$')
            return false;

        // Rule 2: Scan for the first closing unescaped '$' on the same paragraph without
        // crossing blank lines or inline code backticks. In LaTeX, a literal '$' inside math
        // must be escaped as '\$', so if the first unescaped '$' fails closing validation,
        // this '$' is currency/prose and must not keep scanning to later '$' tokens.
        int i = pos + 1;
        while (i < span.Length)
        {
            char ch = span[i];

            if (ch == '\n')
            {
                // Single-dollar inline math never spans across a blank line
                if (i + 1 < span.Length && span[i + 1] == '\n')
                    return false;
                i++;
                continue;
            }

            if (ch == '`' && !IsEscaped(span, i))
                return false;

            if (ch == '$' && !IsEscaped(span, i))
            {
                // Do not treat '$$' as a single-dollar close
                if (i + 1 < span.Length && span[i + 1] == '$')
                    return false;

                // Rule 3: Character immediately before closing '$' must not be whitespace.
                if (char.IsWhiteSpace(span[i - 1]))
                    return false;

                // Rule 4: Character immediately after closing '$' must not be an ASCII digit
                // (prevents currency spans such as "$5 to $10", "($50-$60)", "$5/$10").
                if (i + 1 < span.Length && char.IsAsciiDigit(span[i + 1]))
                    return false;

                var inner = span[(pos + 1)..i];
                if (inner.IsEmpty || inner.IsWhiteSpace())
                    return false;

                // Reject a literal currency-like span that starts with digits and contains
                // prose words before another '$', e.g. "$5 million and $10" (already blocked
                // by Rules 3 & 4, and additionally guard "$5 and $x" where opening is pure currency).
                if (LooksLikeUnintendedCurrencyPair(span, pos, i))
                    return false;

                end = i + 1;
                latex = inner.ToString();
                sourceMarkdown = span[pos..end].ToString();
                isDisplayStyle = false;
                return true;
            }

            i++;
        }

        return false;
    }

    /// <summary>
    /// Tracks monotonic lookahead watermarks across lines of a document so multi-line display math
    /// validation stays O(N) even on adversarial documents with thousands of unclosed openers.
    /// </summary>
    public struct BlockMathLookaheadState
    {
        internal int NoDollarCloseFrom; // 1-based offset (0 = unknown)
        internal int LastDollarBlankOrFencePos; // 1-based offset (0 = none seen)
        internal int NoBracketCloseFrom; // 1-based offset (0 = unknown)
        internal int LastBracketBlankOrFencePos; // 1-based offset (0 = none seen)
        internal int NonPureDollarFailedUntil;
        internal int NonPureBracketFailedUntil;
    }

    /// <summary>
    /// Checks whether <paramref name="line"/> (starting at <paramref name="lineStart"/> in
    /// <paramref name="document"/>, with the next line starting at <paramref name="nextLineStart"/>)
    /// opens a valid display math block (<c>$$...$$</c> or <c>\[...\]</c>).
    /// Multi-line openers are validated via O(N) lookahead using <paramref name="lookaheadState"/> so
    /// unclosed currency (<c>$$100 budget</c>) or escaped Markdown brackets (<c>\[1] Reference</c>)
    /// never swallow the remainder of the document.
    /// </summary>
    public static bool TryStartBlockMath(
        ReadOnlySpan<char> document,
        ReadOnlySpan<char> line,
        int lineStart,
        int nextLineStart,
        ref BlockMathLookaheadState lookaheadState,
        out bool isBracket,
        out ReadOnlySpan<char> content,
        out bool closedOnSameLine,
        bool allowUnclosedAtEof = true)
    {
        if (StartsBlockDollarMath(line, out content, out closedOnSameLine))
        {
            isBracket = false;
            if (closedOnSameLine)
                return true;

            if (HasValidBlockMathContinuation(
                    document,
                    lineStart,
                    nextLineStart,
                    isBracket: false,
                    isPureOpener: content.IsEmpty,
                    allowUnclosedAtEof,
                    ref lookaheadState))
            {
                return true;
            }
        }
        else if (StartsBlockBracketMath(line, out content, out closedOnSameLine))
        {
            isBracket = true;
            if (closedOnSameLine)
                return true;

            if (HasValidBlockMathContinuation(
                    document,
                    lineStart,
                    nextLineStart,
                    isBracket: true,
                    isPureOpener: content.IsEmpty,
                    allowUnclosedAtEof,
                    ref lookaheadState))
            {
                return true;
            }
        }

        isBracket = false;
        content = default;
        closedOnSameLine = false;
        return false;
    }

    /// <summary>
    /// Checks whether <paramref name="line"/> closes an open multi-line display math block.
    /// </summary>
    public static bool EndsBlockMath(ReadOnlySpan<char> line, bool isBracket, out ReadOnlySpan<char> trailingContent) =>
        isBracket
            ? EndsBlockBracketMath(line, out trailingContent)
            : EndsBlockDollarMath(line, out trailingContent);

    private static bool HasValidBlockMathContinuation(
        ReadOnlySpan<char> document,
        int lineStart,
        int nextLineStart,
        bool isBracket,
        bool isPureOpener,
        bool allowUnclosedAtEof,
        ref BlockMathLookaheadState state)
    {
        ref int noCloseFrom = ref (isBracket ? ref state.NoBracketCloseFrom : ref state.NoDollarCloseFrom);
        ref int lastBlankOrFencePos = ref (isBracket ? ref state.LastBracketBlankOrFencePos : ref state.LastDollarBlankOrFencePos);
        ref int nonPureFailedUntil = ref (isBracket ? ref state.NonPureBracketFailedUntil : ref state.NonPureDollarFailedUntil);

        if (!isPureOpener && lineStart < nonPureFailedUntil)
            return false;

        if (noCloseFrom > 0 && lineStart + 1 >= noCloseFrom)
        {
            if (!isPureOpener || !allowUnclosedAtEof)
                return false;

            // Accept an unclosed pure opener at EOF (streaming display math) only when there are
            // no blank lines or code fences after it and at least one non-empty line follows.
            bool hasBlankOrFenceAfter = lastBlankOrFencePos > 0 && lastBlankOrFencePos - 1 >= nextLineStart;
            return !hasBlankOrFenceAfter
                && nextLineStart < document.Length
                && !document[nextLineStart..].IsWhiteSpace();
        }

        bool sawBlankOrFence = false;
        int latestBlankOrFence = 0; // 1-based offset
        bool hasNonEmptyContent = false;

        int scan = nextLineStart;
        while (scan < document.Length)
        {
            int nl = document[scan..].IndexOf('\n');
            int scanEnd = nl >= 0 ? scan + nl : document.Length;
            var scanLine = document[scan..scanEnd];
            if (scanLine.Length > 0 && scanLine[^1] == '\r')
                scanLine = scanLine[..^1];

            var trimmed = scanLine.Trim();
            if (trimmed.IsEmpty)
            {
                sawBlankOrFence = true;
                latestBlankOrFence = scan + 1;
                if (!isPureOpener)
                {
                    if (scan > nonPureFailedUntil)
                        nonPureFailedUntil = scan;
                    return false;
                }
            }
            else if (EndsBlockMath(trimmed, isBracket, out _))
            {
                return true;
            }
            else if (IsCodeFenceStart(trimmed))
            {
                sawBlankOrFence = true;
                latestBlankOrFence = scan + 1;
                if (!isPureOpener)
                {
                    if (scan > nonPureFailedUntil)
                        nonPureFailedUntil = scan;
                    return false;
                }
            }
            else
            {
                hasNonEmptyContent = true;
            }

            if (nl < 0)
                break;
            scan = scanEnd + 1;
        }

        // Reached EOF without finding any closing delimiter.
        if (noCloseFrom == 0)
        {
            noCloseFrom = lineStart + 1;
            lastBlankOrFencePos = latestBlankOrFence;
        }

        return isPureOpener && allowUnclosedAtEof && !sawBlankOrFence && hasNonEmptyContent;
    }

    private static bool IsCodeFenceStart(ReadOnlySpan<char> trimmed) =>
        trimmed.Length >= 3 &&
        ((trimmed[0] == '`' && trimmed[1] == '`' && trimmed[2] == '`') ||
         (trimmed[0] == '~' && trimmed[1] == '~' && trimmed[2] == '~'));

    /// <summary>
    /// Checks whether a line opens a block <c>$$...$$</c> or multi-line <c>$$</c> math block.
    /// Returns <c>true</c> for:
    /// <list type="bullet">
    ///   <item>Exact <c>$$</c> (multi-line opening; <paramref name="closedOnSameLine"/> is <c>false</c>)</item>
    ///   <item>Single-line <c>$$expr$$</c> with no inner unescaped <c>$$</c> (<paramref name="closedOnSameLine"/> is <c>true</c>)</item>
    ///   <item><c>$$expr</c> with no closing <c>$$</c> on the same line (multi-line opening with initial content)</item>
    /// </list>
    /// Returns <c>false</c> for lines like <c>$$a$$ and $$b$$</c> (which belong to inline math).
    /// </summary>
    internal static bool StartsBlockDollarMath(
        ReadOnlySpan<char> line,
        out ReadOnlySpan<char> content,
        out bool closedOnSameLine)
    {
        content = default;
        closedOnSameLine = false;
        var trimmedLine = line.Trim();
        if (trimmedLine.Length < 2 || trimmedLine[0] != '$' || trimmedLine[1] != '$')
            return false;

        // Reject $$$...
        if (trimmedLine.Length >= 3 && trimmedLine[2] == '$')
            return false;

        if (trimmedLine.Length == 2)
            return true;

        var afterOpen = trimmedLine[2..];
        int nextDoubleDollar = FindUnescapedDoubleDollar(afterOpen);
        if (nextDoubleDollar < 0)
        {
            // Multi-line block that begins with content on the opening $$ line
            content = afterOpen.Trim();
            return true;
        }

        // Only treat as a single-line display block if the closing $$ is at the very end of the line
        if (nextDoubleDollar + 2 == afterOpen.Length)
        {
            var inner = afterOpen[..nextDoubleDollar].Trim();
            if (!inner.IsEmpty)
            {
                content = inner;
                closedOnSameLine = true;
                return true;
            }
        }

        // Multiple $$ pairs on one line (e.g. "$$a$$ and $$b$$") -> let inline parser handle it
        return false;
    }

    private static int FindUnescapedDoubleDollar(ReadOnlySpan<char> span)
    {
        for (int i = 0; i + 1 < span.Length; i++)
        {
            if (span[i] == '$' && span[i + 1] == '$' && !IsEscaped(span, i))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Checks whether a line opens a block <c>\[...\]</c> or multi-line <c>\[</c> math block.
    /// </summary>
    internal static bool StartsBlockBracketMath(
        ReadOnlySpan<char> line,
        out ReadOnlySpan<char> content,
        out bool closedOnSameLine)
    {
        content = default;
        closedOnSameLine = false;
        var trimmedLine = line.Trim();
        if (trimmedLine.Length < 2 || trimmedLine[0] != '\\' || trimmedLine[1] != '[')
            return false;

        if (trimmedLine.Length == 2)
            return true;

        var afterOpen = trimmedLine[2..];
        int closeIdx = FindUnescapedCloseBracket(afterOpen);
        if (closeIdx < 0)
        {
            // Reject Markdown escaped brackets such as "\[1] Reference", "\[Note]", or "\[link](url)"
            // where an unmatched unescaped ']' appears without a closing "\]".
            if (HasUnmatchedClosingBracket(afterOpen))
                return false;

            content = afterOpen.Trim();
            return true;
        }

        if (closeIdx + 2 == afterOpen.Length)
        {
            var inner = afterOpen[..closeIdx].Trim();
            if (!inner.IsEmpty)
            {
                content = inner;
                closedOnSameLine = true;
                return true;
            }
        }

        return false;
    }

    private static bool HasUnmatchedClosingBracket(ReadOnlySpan<char> span)
    {
        int depth = 0;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c == '\\' && i + 1 < span.Length)
            {
                i++;
                continue;
            }

            if (c == '[')
                depth++;
            else if (c == ']')
            {
                if (depth == 0)
                    return true;
                depth--;
            }
        }
        return false;
    }

    /// <summary>
    /// Checks whether a line closes a multi-line <c>$$</c> math block.
    /// </summary>
    internal static bool EndsBlockDollarMath(ReadOnlySpan<char> line, out ReadOnlySpan<char> trailingContent)
    {
        trailingContent = default;
        var trimmedLine = line.Trim();
        if (trimmedLine.Length < 2)
            return false;

        if (trimmedLine[^1] == '$' && trimmedLine[^2] == '$' && !IsEscaped(trimmedLine, trimmedLine.Length - 2))
        {
            // Reject $$$
            if (trimmedLine.Length >= 3 && trimmedLine[^3] == '$')
                return false;

            trailingContent = trimmedLine[..^2].TrimEnd();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Checks whether a line closes a multi-line <c>\[</c> math block.
    /// </summary>
    internal static bool EndsBlockBracketMath(ReadOnlySpan<char> line, out ReadOnlySpan<char> trailingContent)
    {
        trailingContent = default;
        var trimmedLine = line.Trim();
        if (trimmedLine.Length < 2)
            return false;

        if (trimmedLine[^2] == '\\' && trimmedLine[^1] == ']' && !IsEscaped(trimmedLine, trimmedLine.Length - 2))
        {
            trailingContent = trimmedLine[..^2].TrimEnd();
            return true;
        }

        return false;
    }

    private static bool LineContainsInlineMath(ReadOnlySpan<char> line)
    {
        int pos = 0;
        while (pos < line.Length)
        {
            char c = line[pos];

            // Skip inline code spans (`...` or ``...``)
            if (c == '`')
            {
                int tickCount = 1;
                while (pos + tickCount < line.Length && line[pos + tickCount] == '`')
                    tickCount++;

                int scan = pos + tickCount;
                bool closed = false;
                while (scan < line.Length)
                {
                    if (line[scan] == '`')
                    {
                        int closeCount = 1;
                        while (scan + closeCount < line.Length && line[scan + closeCount] == '`')
                            closeCount++;

                        if (closeCount == tickCount)
                        {
                            pos = scan + closeCount;
                            closed = true;
                            break;
                        }
                        scan += closeCount;
                    }
                    else
                    {
                        scan++;
                    }
                }

                if (!closed)
                    pos += tickCount;
                continue;
            }

            if (c is '$' or '\\' &&
                TryMatchInlineMath(line, pos, out _, out _, out _, out _))
            {
                return true;
            }

            pos++;
        }

        return false;
    }

    /// <summary>
    /// Additional conservative heuristic: if a single-dollar span begins with an ASCII digit
    /// followed by a space and ASCII words (like "$5 million at $x") AND contains no LaTeX
    /// commands/math operators, reject it as prose between two dollar signs.
    /// Valid math like "$2x + 1$", "$3.14$", "$100\%$", "$2 \times 3$" are unaffected.
    /// </summary>
    private static bool LooksLikeUnintendedCurrencyPair(ReadOnlySpan<char> span, int openPos, int closePos)
    {
        // Only inspect when the span starts with a digit and has whitespace inside
        var inner = span[(openPos + 1)..closePos];
        if (!char.IsAsciiDigit(inner[0]))
            return false;

        int firstSpace = inner.IndexOf(' ');
        if (firstSpace < 0)
            return false;

        // If it contains LaTeX syntax or math operators, it's math (e.g. "$2 + 3$", "$10 \times 5$", "$2^n$")
        if (inner.IndexOfAny(MathOperatorChars) >= 0)
            return false;

        // Digits + space + prose words without any math operators (e.g. "$5 to $x") -> not math
        return true;
    }

    private static bool IsEscaped(ReadOnlySpan<char> span, int index)
    {
        int backslashes = 0;
        for (int i = index - 1; i >= 0 && span[i] == '\\'; i--)
            backslashes++;
        return (backslashes & 1) == 1;
    }

    private static int FindUnescapedCloseBracket(ReadOnlySpan<char> span)
    {
        for (int i = 0; i + 1 < span.Length; i++)
        {
            if (span[i] == '\\' && span[i + 1] == ']' && !IsEscaped(span, i))
                return i;
        }
        return -1;
    }

    private static bool TryParseOpeningFence(
        ReadOnlySpan<char> trimmed,
        out char fenceChar,
        out int fenceLength,
        out ReadOnlySpan<char> language)
    {
        fenceChar = '\0';
        fenceLength = 0;
        language = default;

        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
            return false;

        char ch = trimmed[0];
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == ch)
            count++;

        if (count < 3)
            return false;

        var info = trimmed[count..].Trim();
        // Backtick info string cannot contain backticks
        if (ch == '`' && info.IndexOf('`') >= 0)
            return false;

        int spaceIdx = info.IndexOfAny(' ', '\t');
        language = spaceIdx >= 0 ? info[..spaceIdx] : info;
        fenceChar = ch;
        fenceLength = count;
        return true;
    }

    private static bool IsClosingFence(ReadOnlySpan<char> trimmed, char fenceChar, int minFenceLen)
    {
        if (trimmed.Length < minFenceLen || trimmed[0] != fenceChar)
            return false;

        int count = 0;
        while (count < trimmed.Length && trimmed[count] == fenceChar)
            count++;

        return count >= minFenceLen && trimmed[count..].Trim().IsEmpty;
    }
}
