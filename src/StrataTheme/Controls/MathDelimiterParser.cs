using System;

namespace StrataTheme.Controls;

/// <summary>
/// Finds LaTeX math in markdown: <c>$...$</c>, <c>\(...\)</c>, <c>$$...$$</c>, <c>\[...\]</c> and
/// fenced <c>```math</c> blocks. Prices, paths, code and prose stay literal, and so does anything
/// doubtful: a formula left as source can still be read, while prose set as a formula is garbled.
/// </summary>
/// <remarks>
/// Every search stops at the first delimiter that could close the formula, whether or not it does,
/// so reading a whole document takes linear time however many openers are never closed.
/// </remarks>
public static class MathDelimiterParser
{
    private enum Opener { None, Dollar, DoubleDollar, Parenthesis, Bracket }

    /// <summary>What a formula's content is made of, commands and braced groups aside.</summary>
    [Flags]
    private enum Traits
    {
        None = 0,
        /// <summary>A character that prose hardly uses: <c>\ ^ _ = { }</c>.</summary>
        Syntax = 1,
        Operator = 2,
        Letter = 4,
        Digit = 8,
        /// <summary>Two letters or more in a row.</summary>
        Word = 16,
        /// <summary>Three letters or more in a row.</summary>
        LongWord = 32,
        /// <summary>Two words next to each other, at least one of them long.</summary>
        Phrase = 64,
        OpenParenthesis = 128,
        /// <summary>The last quotation mark opens a quote: the delimiter is what's quoted.</summary>
        OpenQuote = 256,
        /// <summary>What only regular expressions have: <c>\.</c>, or <c>^[a-z]</c> and <c>^\d</c> without a base.</summary>
        Pattern = 512,
        /// <summary>
        /// A Chinese, Japanese or Korean word outside parentheses. One that ends a name isn't: <c>x轴</c>.
        /// </summary>
        EastAsianWord = 1024,
        /// <summary>
        /// What LaTeX can't read: a brace without its other half, or a <c>^</c> or <c>_</c> at the end.
        /// </summary>
        Broken = 2048,
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="text"/> contains at least one valid inline or
    /// display math expression outside of inline code spans and fenced code blocks.
    /// Designed to avoid false positives on currency amounts such as <c>$5 to $10</c> or
    /// Windows paths such as <c>C:\Users\name</c>.
    /// </summary>
    public static bool ContainsMath(string? text) => ContainsMath(text.AsSpan());

    /// <summary>
    /// Span overload of <see cref="ContainsMath(string?)"/>.
    /// </summary>
    public static bool ContainsMath(ReadOnlySpan<char> text)
    {
        // Fast exit: any valid math expression contains '$', '\', or a ```math fence.
        if (text.IndexOfAny('$', '\\') < 0 &&
            text.IndexOf("math", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        var codeFence = default(ReadOnlySpan<char>);
        var position = 0;
        for (var lineStart = 0; lineStart < text.Length;)
        {
            var nextLineStart = MarkdownParser.NextLineStart(text, lineStart);
            var line = text[lineStart..nextLineStart];
            var fence = MarkdownParser.CodeFenceAt(line);
            if (!codeFence.IsEmpty)
            {
                if (fence.StartsWith(codeFence))
                    codeFence = default;
            }
            else if (!fence.IsEmpty)
            {
                if (line.TrimStart()[fence.Length..].Trim().Equals("math", StringComparison.OrdinalIgnoreCase))
                    return true;
                codeFence = fence;
            }
            else
            {
                if (TryReadBlockMath(text, lineStart, out _, out _, out _, out _))
                    return true;

                position = Math.Max(position, lineStart);
                while (position < nextLineStart)
                {
                    if (MarkdownParser.TryMatchCodeSpan(text, position, out var codeEnd, out _))
                        position = codeEnd;
                    else if (TryFindInlineMath(text, position, out _, out _, out _))
                        return true;
                    else
                        position++;
                }
            }

            lineStart = nextLineStart;
        }

        return false;
    }

    /// <summary>
    /// Reads the display math block that opens on the line at <paramref name="lineStart"/>:
    /// <c>$$...$$</c> or <c>\[...\]</c>, on one line or over several, with no other text on the
    /// lines of its delimiters. A formula whose end is still missing, as while an answer streams
    /// in, only counts when its opener stands alone on its line.
    /// </summary>
    /// <param name="document">The markdown text.</param>
    /// <param name="lineStart">Where the line starts in the document.</param>
    /// <param name="content">The LaTeX between the delimiters, with the document's own line breaks.</param>
    /// <param name="isBracket">Whether the delimiters are <c>\[...\]</c>.</param>
    /// <param name="isClosed">Whether the closing delimiter is there.</param>
    /// <param name="end">Where the line after the block starts, or the document's length.</param>
    public static bool TryReadBlockMath(
        ReadOnlySpan<char> document,
        int lineStart,
        out ReadOnlySpan<char> content,
        out bool isBracket,
        out bool isClosed,
        out int end)
    {
        content = default;
        isBracket = false;
        isClosed = false;
        end = lineStart;

        var position = lineStart;
        while (position < document.Length && document[position] is ' ' or '\t')
            position++;
        var opener = OpenerAt(document, position);
        if (opener is not (Opener.DoubleDollar or Opener.Bracket))
            return false;

        var start = position + 2;
        var close = FindDelimiter(document, start, opener, inline: false, out var closes);
        var blockEnd = close < 0 ? document.Length : MarkdownParser.NextLineStart(document, close);
        if (close >= 0 && (!closes || !document[(close + 2)..blockEnd].IsWhiteSpace()))
            return false;

        var inner = close < 0 ? document[start..] : document[start..close];
        var lineBreak = inner.IndexOf('\n');
        var firstLine = lineBreak < 0 ? inner : inner[..lineBreak];

        // Markdown escapes brackets the same way: "\[1] Reference", "\[link](url)".
        if (opener == Opener.Bracket && (close < 0 || lineBreak >= 0) && HasUnmatchedClosingBracket(firstLine))
            return false;

        var opensAlone = lineBreak >= 0 && firstLine.IsWhiteSpace();
        var hasBlankLine = false;
        for (var rest = inner[firstLine.Length..]; !rest.IsEmpty;)
        {
            rest = rest[1..];
            var length = rest.IndexOf('\n');
            var line = length < 0 ? rest : rest[..length];
            if (line.TrimStart().StartsWith("#") || !MarkdownParser.CodeFenceAt(line).IsEmpty)
                return false;
            hasBlankLine |= line.IsWhiteSpace() && length >= 0;
            rest = length < 0 ? default : rest[length..];
        }

        // A stray opener must not swallow the paragraphs after it.
        if (inner.IsWhiteSpace() || !opensAlone && (hasBlankLine || close < 0) || hasBlankLine && close < 0)
            return false;
        if (opener == Opener.Bracket && IsBracketedText(inner) ||
            IsProse(inner.Trim(), opener == Opener.Bracket, isStandalone: close >= 0 && !hasBlankLine))
        {
            return false;
        }

        content = inner.Trim();
        isBracket = opener == Opener.Bracket;
        isClosed = close >= 0;
        end = blockEnd;
        return true;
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
        var found = TryFindInlineMath(span, pos, out end, out var content, out isDisplayStyle);
        latex = content.ToString();
        sourceMarkdown = found ? span[pos..end].ToString() : string.Empty;
        return found;
    }

    /// <summary>
    /// Same as <see cref="TryMatchInlineMath"/>, for callers that only need to know where the
    /// formula ends. The search stays within the paragraph and never enters a code span.
    /// </summary>
    internal static bool TryFindInlineMath(
        ReadOnlySpan<char> text,
        int position,
        out int end,
        out ReadOnlySpan<char> content,
        out bool isDisplayStyle)
    {
        end = position;
        content = default;
        isDisplayStyle = false;

        var opener = OpenerAt(text, position);
        if (opener == Opener.None)
            return false;

        var delimiterLength = opener == Opener.Dollar ? 1 : 2;
        var start = position + delimiterLength;
        var close = FindDelimiter(text, start, opener, inline: true, out var closes);
        if (close < 0 || !closes)
            return false;

        var inner = text[start..close];
        if (inner.IsWhiteSpace())
            return false;

        // An escaped backtick is code shown as text, except for an accent: "\text{o\`u}".
        var backtick = inner.IndexOf('`');
        if (backtick >= 0 && !inner[..backtick].Contains('{'))
            return false;

        var isMath = opener is Opener.Dollar or Opener.DoubleDollar
            ? IsDollarMath(inner, text[(close + delimiterLength)..], opener == Opener.Dollar,
                followsText: position > 0 && char.IsAsciiLetterOrDigit(text[position - 1]))
            : !(opener == Opener.Bracket && IsBracketedText(inner)) && !IsProse(inner.Trim(), isBracket: true, isStandalone: true);
        if (!isMath)
            return false;

        end = close + delimiterLength;
        content = inner.Trim();
        isDisplayStyle = opener is Opener.DoubleDollar or Opener.Bracket;
        return true;
    }

    /// <summary>
    /// Where the first formula opens that starts before a line and ends after that line's start, or -1.
    /// </summary>
    internal static int FindFormulaRunningInto(ReadOnlySpan<char> document, int lineStart)
    {
        var formulaStart = -1;
        ReadOnlySpan<string> openers = ["$$", @"\[", @"\("];
        foreach (var opener in openers)
        {
            // Only the last one can still be open: it settled those before it.
            var position = lineStart;
            do
                position = document[..position].LastIndexOf(opener);
            while (position > 0 && IsEscaped(document, position));
            if (position < 0)
                continue;

            var openerLineStart = document[..position].LastIndexOf('\n') + 1;
            var runsInto = TryReadBlockMath(document, openerLineStart, out _, out _, out _, out var end) && end > lineStart ||
                           TryFindInlineMath(document, position, out end, out _, out _) && end > lineStart;
            if (runsInto && (formulaStart < 0 || position < formulaStart))
                formulaStart = position;
        }

        return formulaStart;
    }

    /// <summary>
    /// The code span or formula at a position. What it holds is literal: a <c>*</c> in there
    /// doesn't end the emphasis around it.
    /// </summary>
    internal static bool TryFindCodeOrMath(
        ReadOnlySpan<char> text, int position, out int end, out ReadOnlySpan<char> content) =>
        MarkdownParser.TryMatchCodeSpan(text, position, out end, out content) ||
        TryFindInlineMath(text, position, out end, out content, out _);

    /// <summary>
    /// Tells a formula between dollar signs from prices (<c>$5/$10</c>), variables
    /// (<c>$HOME/$USER</c>, <c>${a}${b}</c>, <c>$(A)$(B)</c>), regular expressions (<c>^a$|^b$</c>), signs that
    /// are only quoted (<c>'$' or 'C$'</c>) and prose that happens to sit between two of them.
    /// </summary>
    private static bool IsDollarMath(
        ReadOnlySpan<char> content, ReadOnlySpan<char> after, bool isSingle, bool followsText)
    {
        if (isSingle && (char.IsWhiteSpace(content[0]) || char.IsWhiteSpace(content[^1])))
            return false;

        var next = after.IsEmpty ? '\0' : after[0];
        if (char.IsAsciiDigit(next) || next is '{' or '@' or '#' ||
            next == '(' && content[0] == '(' && !content.Contains('^') ||
            next == '.' && after.Length > 1 && char.IsAsciiDigit(after[1]))
        {
            return false;
        }

        var traits = Describe(content);
        var hasSyntax = traits.HasFlag(Traits.Syntax);
        var hasWord = traits.HasFlag(Traits.Word);
        if (content.Length > 1 &&
            (ContinuesText(content) || traits.HasFlag(Traits.OpenQuote) || traits.HasFlag(Traits.Pattern) ||
             traits.HasFlag(Traits.OpenParenthesis) && !hasSyntax))
        {
            return false;
        }

        // Code cut in half, unless LaTeX shows that only a brace is missing: "$\boxed{C)$". What ends with an opening
        // brace is around another formula, "$\fbox{$\pi$}$", and an empty script would be left out.
        if (traits.HasFlag(Traits.Broken) && (content[^1] is '{' or '^' or '_' || !HasLatex(content)))
            return false;

        // Chinese, Japanese and Korean leave no space between their words or punctuation and the signs around them.
        if (content[0] is '，' or '。' or '、' or '；' or '：' or '？' or '！' or '）' or '】' or '》' or '」' ||
            traits.HasFlag(Traits.EastAsianWord) && !hasSyntax && !traits.HasFlag(Traits.Operator) ||
            IsEastAsian(content[0]) && IsEastAsian(content[^1]) && content.IndexOfAny("，。、；：") > 0)
        {
            return false;
        }

        // The second price or variable is still to come: "$5-$10", "$HOME/$USER", "$7 each so 5*7=$35".
        if (!hasSyntax && (hasWord || char.IsAsciiDigit(content[0])) && content[^1] is '-' or '–' or '—' or '/' ||
            isSingle && char.IsAsciiDigit(content[0]) && content[^1] == '=' && traits.HasFlag(Traits.LongWord) &&
            content.IndexOfAny("\\^_{}") < 0)
        {
            return false;
        }

        // A bar on its own opens a ket, except where a regular expression offers another choice.
        if (content[0] == '|' && (content.StartsWith("|^") || followsText && content.Count('|') % 2 == 1))
            return false;

        // Names keep their underscores, so one doesn't make a formula of "$MY_VAR$OTHER". Nor does an equals sign
        // between two of them: "df$total = df$price", "$n = [int]$env:N", or a space after a name: "plot(d$x, d$y)".
        if ((char.IsAsciiLetter(next) || next is '_' or '(') &&
            (!CanEndTerm(content.TrimEnd()) || EndsWithCast(content) ||
             hasWord && content.IndexOfAny("\\^{}") < 0 && (!content.Contains('=') || followsText) ||
             isSingle && followsText && char.IsAsciiLetter(content[0]) && content.IndexOfAny(" ,") > 0))
        {
            return false;
        }

        if (next is '?' or '!' && EndsWithAssignment(content))
            return false;

        // Over several lines a list is likelier: "Budget $$", "- a", "- b$$".
        if (!hasSyntax && content.Contains('\n'))
            return false;

        if (IsProse(content.TrimEnd(), isBracket: false, isStandalone: !char.IsWhiteSpace(content[0])))
            return false;

        // "US$5, CA$7": a single sign stuck to the text before it needs a closer look.
        return !isSingle || !followsText || hasSyntax || content.Length == 1 ||
               !hasWord && (char.IsLetter(content[0]) || content[0] == '(');
    }

    /// <summary>
    /// Whether what follows a dollar sign belongs to the text before it: it ends a quote, bold text, a tag or
    /// a pair, or separates words.
    /// </summary>
    private static bool ContinuesText(ReadOnlySpan<char> content) => content[0] switch
    {
        ')' or ',' or ';' or '/' or '\'' or '"' or '’' or '”' or '“' or '»' => true,
        '.' => !char.IsAsciiDigit(content[1]),
        ':' or '?' or '!' => char.IsWhiteSpace(content[1]),
        '*' => content[1] == '*',
        '<' => content.StartsWith("</") || content.StartsWith("<br"),
        _ => false,
    };

    /// <summary>
    /// Whether text may directly follow a formula that ends this way, as in <c>$n$th</c> or <c>$v$(m/s)</c>.
    /// What sits between two variables ends with an operator, a quote or the second half of a pair.
    /// </summary>
    private static bool CanEndTerm(ReadOnlySpan<char> content) => content[^1] switch
    {
        ')' => content.Count('(') == content.Count(')'),
        ']' => content.Count('[') == content.Count(']'),
        '}' => content.Count('{') == content.Count('}'),
        '|' => content[0] == '|' && content.Count('|') % 2 == 0,
        '*' => content.EndsWith("^*"),
        '°' => true,
        var last => char.IsLetterOrDigit(last) && (content.Length == 1 || content[^2] != '\\'),
    };

    /// <summary>
    /// Whether it ends with a type that converts the variable after it: <c>(int)</c>, <c>[string]</c>, <c>[string[]]</c>.
    /// </summary>
    private static bool EndsWithCast(ReadOnlySpan<char> content)
    {
        content = content.EndsWith("[]]") ? content[..^3] : content[..^1];
        var start = content.LastIndexOfAny("([");
        return start > 0 && !char.IsLetterOrDigit(content[start - 1]) &&
               content.Length - start > "(ab".Length && IsName(content[(start + 1)..]);
    }

    /// <summary>
    /// Whether it ends with the start of a statement that keeps <c>$?</c> or <c>$!</c> in a variable, as scripts do:
    /// <c>"$cmd"; status=$?</c>.
    /// </summary>
    private static bool EndsWithAssignment(ReadOnlySpan<char> content)
    {
        var separator = content.LastIndexOfAny(";&|\n");
        if (separator < 0 || content.IndexOf('=') != content.Length - 1 || IsEscaped(content, separator) ||
            content[separator] == '|' && !char.IsWhiteSpace(content[separator + 1]))
        {
            return false;
        }

        // The name may come after "local" or "export".
        return IsName(content[(separator + 1)..^1].Trim());
    }

    private static bool IsName(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '.' or ' '))
                return false;
        }

        return !text.IsEmpty;
    }

    private static bool IsEastAsian(char letter) =>
        letter is >= '\u3040' and <= '\u9fff' or >= '\uac00' and <= '\ud7a3';

    /// <summary>
    /// Whether <c>\[...\]</c> only shows brackets, as in <c>\[1\]</c> or <c>\[YOUR\_NAME\]</c>: markdown made
    /// from web pages escapes them all. A formula has a space inside its delimiters or some syntax.
    /// </summary>
    private static bool IsBracketedText(ReadOnlySpan<char> content)
    {
        if (char.IsWhiteSpace(content[0]) || char.IsWhiteSpace(content[^1]))
            return false;
        for (var index = 0; index < content.Length; index++)
        {
            if (content[index] == '\\' && index + 1 < content.Length && MarkdownParser.IsEscapable(content[index + 1]))
                index++;
            else if (content[index] is '\\' or '^' or '_' or '=' or '{' or '}')
                return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the text between two delimiters reads as prose, as a link always does, or an ellipsis that
    /// stands for any formula. Brackets are mostly written for math, so they need a phrase without any syntax;
    /// dollar signs also mean money.
    /// </summary>
    /// <param name="content">The text, without the space before its closing delimiter.</param>
    /// <param name="isBracket">Whether the delimiters are <c>\(...\)</c> or <c>\[...\]</c>.</param>
    /// <param name="isStandalone">Whether the delimiters are clearly a pair, so that words can be names.</param>
    private static bool IsProse(ReadOnlySpan<char> content, bool isBracket, bool isStandalone)
    {
        // The syntax in a link is its address's.
        if (content.Trim() is "..." or "…" || content.Contains("://", StringComparison.Ordinal) ||
            content.Contains("](/", StringComparison.Ordinal) || content.Contains("](#", StringComparison.Ordinal))
        {
            return true;
        }

        // Spaces that only come after commas separate names or numbers: "dp(i, j)", "[left, right]", "1, 2, 3".
        if (IsList(content))
            return false;

        var traits = Describe(content);
        var hasSyntax = traits.HasFlag(Traits.Syntax);
        var hasOperator = traits.HasFlag(Traits.Operator);
        if (traits.HasFlag(Traits.Phrase))
            return !hasSyntax || !isBracket && !isStandalone;
        if (isBracket || hasSyntax)
            return false;
        if (!traits.HasFlag(Traits.Letter))
            return !traits.HasFlag(Traits.Digit) || !hasOperator && char.IsAsciiDigit(content.TrimStart()[0]);
        return traits.HasFlag(Traits.Word) && !hasOperator || traits.HasFlag(Traits.LongWord) && !isStandalone;
    }

    /// <summary>Whether it has a command of two letters or more, such as <c>\frac</c>, or a script in braces.</summary>
    private static bool HasLatex(ReadOnlySpan<char> content)
    {
        for (; content.Length > 2; content = content[1..])
        {
            if (content[0] == '\\' && char.IsAsciiLetter(content[1]) && char.IsAsciiLetter(content[2]) ||
                content[0] is '^' or '_' && content[1] == '{')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsList(ReadOnlySpan<char> content)
    {
        var last = ' ';
        foreach (var character in content)
        {
            if (!char.IsWhiteSpace(character))
                last = character;
            else if (last is not (',' or ';'))
                return false;
        }

        return true;
    }

    private static Traits Describe(ReadOnlySpan<char> content)
    {
        var traits = Traits.None;
        var parentheses = 0;
        var previousWord = 0;
        var isSpaced = false;
        var hasMatchOperator = false;
        for (var index = 0; index < content.Length; index++)
        {
            var character = content[index];
            if (char.IsWhiteSpace(character))
            {
                isSpaced = true;
                continue;
            }

            if (char.IsLetter(character))
            {
                var length = 1;
                while (index + 1 < content.Length && char.IsLetter(content[index + 1]))
                {
                    length++;
                    index++;
                }

                traits |= Traits.Letter;
                if (parentheses == 0 && IsEastAsian(character))
                    traits |= Traits.EastAsianWord;
                if (length > 1)
                    traits |= Traits.Word;
                if (length > 2)
                    traits |= Traits.LongWord;
                if (isSpaced && Math.Min(length, previousWord) > 1 && Math.Max(length, previousWord) > 2)
                    traits |= Traits.Phrase;
                previousWord = length;
                isSpaced = false;
                continue;
            }

            switch (character)
            {
                case '\\' when index + 1 < content.Length && MarkdownParser.IsEscapable(content[index + 1]):
                    continue;
                case '\\':
                    traits |= Traits.Syntax;
                    if (content[(index + 1)..].StartsWith("."))
                        traits |= Traits.Pattern;
                    index++;
                    while (index + 1 < content.Length && char.IsAsciiLetter(content[index]) && char.IsAsciiLetter(content[index + 1]))
                        index++;
                    break;
                case '{':
                    traits |= Traits.Syntax;
                    index = FindGroupEnd(content, index);
                    if (index == content.Length)
                        traits |= Traits.Broken;
                    break;
                case '}':
                    traits |= Traits.Syntax | Traits.Broken;
                    break;
                case '^' or '_':
                    traits |= Traits.Syntax;
                    // Unlike a blank to fill in: "$x = \_\_$", "$x = ____$".
                    if (index == content.Length - 1 && !IsEscaped(content, index) && !content.EndsWith("___"))
                        traits |= Traits.Broken;
                    if (character == '^' && StartsPattern(content, index, hasMatchOperator))
                        traits |= Traits.Pattern;
                    break;
                case '=':
                    traits |= Traits.Syntax;
                    break;
                case '~' when index > 0 && content[index - 1] is '=' or '!':
                    hasMatchOperator = true;
                    break;
                case '+' or '-' or '−' or '*' or '/' or '<' or '>' or '×' or '÷' or '±' or '≤' or '≥' or '≠' or '≈':
                    traits |= Traits.Operator;
                    break;
                case '(' or '（':
                    parentheses++;
                    continue;
                case ')' or '）' or ']':
                    parentheses = Math.Max(0, parentheses - 1);
                    continue;
                case '"' or '\'' or '“' or '”':
                    traits = OpensQuote(content, index) ? traits | Traits.OpenQuote : traits & ~Traits.OpenQuote;
                    continue;
                default:
                    // Mathematical letters such as 𝑥 take two chars.
                    if (char.IsSurrogate(character))
                        traits |= Traits.Letter;
                    else if (char.IsDigit(character))
                        traits |= Traits.Digit;
                    else if (char.IsPunctuation(character))
                        continue;
                    break;
            }

            previousWord = 0;
        }

        return parentheses > 0 ? traits | Traits.OpenParenthesis : traits;
    }

    /// <summary>Whether a quotation mark comes before what it quotes. A prime comes after its letter: <c>f'(x)</c>.</summary>
    private static bool OpensQuote(ReadOnlySpan<char> content, int index) =>
        content[index] == '“' ||
        index > 0 && !IsEscaped(content, index - 1) &&
        (char.IsWhiteSpace(content[index - 1]) || content[index - 1] is '(' or '[' or '=' or ',' or ':' or '+' or '.' or '>');

    /// <summary>
    /// Whether a <c>^</c> starts a regular expression: it has no base, and either a set of characters after it, as in
    /// <c>^[a-z]</c> or <c>^\d</c>, or a match operator or a word before it, as in <c>$x =~ ^(a|b)$</c>.
    /// </summary>
    private static bool StartsPattern(ReadOnlySpan<char> content, int caret, bool followsMatchOperator)
    {
        if (caret == 0 || !char.IsWhiteSpace(content[caret - 1]) &&
            content[caret - 1] is not ('\'' or '"' or '(' or '/' or '|' or ':' or '=' or '*'))
        {
            return false;
        }

        var next = content[(caret + 1)..];
        if (followsMatchOperator || next.StartsWith("[") ||
            next.Length > 1 && next[0] == '\\' && next[1] is 'd' or 'w' or 's' &&
            (next.Length == 2 || !char.IsAsciiLetter(next[2])))
        {
            return true;
        }

        var before = content[..caret].TrimEnd();
        var wordStart = before.Length;
        while (wordStart > 0 && char.IsLetter(before[wordStart - 1]))
            wordStart--;
        return before.Length - wordStart > 2 && !IsEscaped(content, wordStart) &&
               !next.IsEmpty && (next[0] == '(' || char.IsLetter(next[0]));
    }

    /// <summary>The closing brace of the group that opens at <paramref name="start"/>, or the end of the text.</summary>
    private static int FindGroupEnd(ReadOnlySpan<char> content, int start)
    {
        var depth = 0;
        for (var index = start; index < content.Length; index++)
        {
            switch (content[index])
            {
                case '\\':
                    index++;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    if (--depth == 0)
                        return index;
                    break;
            }
        }

        return content.Length;
    }

    /// <summary>The delimiter that starts at a position. A run of three dollar signs or more isn't one.</summary>
    private static Opener OpenerAt(ReadOnlySpan<char> text, int position)
    {
        if (position + 1 >= text.Length)
            return Opener.None;

        var opener = Opener.None;
        if (text[position] == '\\')
        {
            opener = text[position + 1] switch
            {
                '(' => Opener.Parenthesis,
                // After other backslashes it's an escaped bracket: "\\\[a-z\]", or "\\\[6pt\]" for a line break.
                '[' when position == 0 || text[position - 1] != '\\' => Opener.Bracket,
                _ => Opener.None,
            };
        }
        else if (text[position] == '$' &&
                 (position == 0 || text[position - 1] != '$' || IsEscaped(text, position - 1)))
        {
            opener = DollarRun(text, position) switch
            {
                1 when IsPartOfText(text, position) => Opener.None,
                1 => Opener.Dollar,
                2 => Opener.DoubleDollar,
                _ => Opener.None,
            };
        }

        return opener == Opener.None || IsEscaped(text, position) ? Opener.None : opener;
    }

    /// <summary>
    /// Finds the first delimiter after an opener that decides its fate: <paramref name="closes"/> tells
    /// whether it closes the formula or makes the opener literal. Returns -1 when there is none.
    /// </summary>
    private static int FindDelimiter(ReadOnlySpan<char> text, int start, Opener opener, bool inline, out bool closes)
    {
        closes = false;
        var isDollar = opener is Opener.Dollar or Opener.DoubleDollar;
        for (var index = start; index < text.Length; index++)
        {
            switch (text[index])
            {
                case '\\' when index + 1 < text.Length && text[index + 1] != '\n':
                    index++;
                    if (opener == Opener.Parenthesis && text[index] is '(' or ')' ||
                        opener == Opener.Bracket && text[index] is '[' or ']')
                    {
                        closes = text[index] is ')' or ']';
                        return index - 1;
                    }
                    break;
                case '$' when isDollar:
                    var run = DollarRun(text, index);
                    if (opener == Opener.Dollar || run > 1)
                    {
                        closes = opener == Opener.Dollar ? run == 1 && !IsPartOfText(text, index) : run == 2;
                        return index;
                    }
                    break;
                case '`' when inline:
                    return -1;
                case '\n' when inline && EndsParagraph(text[(index + 1)..]):
                    return -1;
            }
        }

        return -1;
    }

    /// <summary>
    /// Whether a paragraph stops before this text: its first line is blank, a heading, a rule or a code fence.
    /// </summary>
    private static bool EndsParagraph(ReadOnlySpan<char> text)
    {
        var line = text[..MarkdownParser.NextLineStart(text, 0)];
        var trimmedLine = line.Trim();
        return trimmedLine.IsEmpty || trimmedLine[0] == '#' || MarkdownParser.IsHorizontalRule(trimmedLine) ||
               !MarkdownParser.CodeFenceAt(line).IsEmpty;
    }

    private static int DollarRun(ReadOnlySpan<char> text, int start)
    {
        var length = text[start..].IndexOfAnyExcept('$');
        return length < 0 ? text.Length - start : length;
    }

    private static bool IsPartOfText(ReadOnlySpan<char> text, int dollar) =>
        EndsNetworkName(text, dollar) || NumbersArgument(text, dollar);

    /// <summary>
    /// Whether the dollar sign numbers an argument of a format string: <c>%1$s</c>, <c>%2$,.1f</c>. In
    /// <c>$n%2$</c>, no letter after it says how to write one.
    /// </summary>
    private static bool NumbersArgument(ReadOnlySpan<char> text, int dollar)
    {
        var percent = text[..dollar].LastIndexOfAnyExceptInRange('0', '9');
        if (percent < 0 || percent == dollar - 1 || text[percent] != '%' || IsEscaped(text, percent))
            return false;

        var conversion = text[(dollar + 1)..].TrimStart("+-,.0123456789");
        return !conversion.IsEmpty && char.IsAsciiLetter(conversion[0]);
    }

    /// <summary>
    /// Whether the dollar sign at <paramref name="end"/> belongs to a name in a Windows network path:
    /// <c>\\server\c$\logs</c>, <c>\\\\server\\c$\\logs</c> with its backslashes escaped, or
    /// <c>\\$env:SERVER\$drive$\logs</c> in a script.
    /// </summary>
    internal static bool EndsNetworkName(ReadOnlySpan<char> text, int end)
    {
        var separator = 0;
        while (true)
        {
            var start = end;
            while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '-' or '_' or '.' or ':' or '?'))
                start--;
            if (start > 0 && text[start - 1] == '$')
                start--;

            var backslashes = start - text[..start].LastIndexOfAnyExcept('\\') - 1;
            if (start == end || backslashes == 0)
                return false;

            // The path starts at its longest run. Three backslashes are a line break before a command: "a \\\alpha\beta$".
            if (separator > 0 && backslashes > separator && backslashes % 2 == 0)
                return true;

            separator = backslashes;
            end = start - backslashes;
        }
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

    private static bool IsEscaped(ReadOnlySpan<char> span, int index)
    {
        int backslashes = 0;
        for (int i = index - 1; i >= 0 && span[i] == '\\'; i--)
            backslashes++;
        return (backslashes & 1) == 1;
    }
}
