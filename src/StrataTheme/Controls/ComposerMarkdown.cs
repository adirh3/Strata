using System.Buffers;

namespace StrataTheme.Controls;

/// <summary>Non-overlapping runs in the original draft, including the punctuation the reader normally drops.</summary>
internal static class ComposerMarkdown
{
    [Flags]
    internal enum Format { Plain = 0, Marker = 1, Bold = 2, Italic = 4, Strike = 8, Code = 16, Link = 32 }

    internal readonly record struct Part(int Start, int End, Format Style, Uri? Target = null);

    private static readonly SearchValues<char> Markers = SearchValues.Create("`*_~#[:");

    // Avalonia's formatted text source scans the overrides for each run. Keep large source pastes
    // on the plain editor path rather than paying a quadratic layout cost on every keystroke.
    private const int MaxParts = 512;

    internal static IReadOnlyList<Part> Parse(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.AsSpan().ContainsAny(Markers))
            return [];

        var parts = new List<Part>();
        var offset = 0;
        var fence = ReadOnlySpan<char>.Empty;
        while (offset < text.Length)
        {
            var rest = text.AsSpan(offset);
            var newline = rest.IndexOf('\n');
            var line = (newline < 0 ? rest : rest[..newline]).TrimEnd('\r');
            var content = line.TrimStart();
            var prefix = line.Length - content.Length;
            var marker = content.IsEmpty ? default : content[0];
            var count = marker is '`' or '~' or '#' ? RunLength(content) : 0;

            if (!fence.IsEmpty || (marker is '`' or '~' && count >= 3))
            {
                if (fence.IsEmpty)
                    fence = content[..count];
                else if (content.StartsWith(fence) && content[count..].IsWhiteSpace())
                    fence = default;
                if (!line.IsEmpty)
                    parts.Add(new(offset, offset + line.Length, Format.Code));
            }
            else if (marker == '#' && count <= 6 && count < content.Length && char.IsWhiteSpace(content[count]))
            {
                parts.Add(new(offset + prefix, offset + prefix + count, Format.Marker));
                Inline(parts, content[count..], offset + prefix + count, Format.Bold);
            }
            else
                Inline(parts, line, offset, Format.Plain);

            if (parts.Count > MaxParts)
                return [];
            offset += newline < 0 ? rest.Length : newline + 1;
        }
        return parts;
    }

    private static void Inline(List<Part> parts, ReadOnlySpan<char> text, int offset, Format style)
    {
        void Add(int start, int end, Format format, Uri? target = null)
        {
            if (start < end && format != Format.Plain)
                parts.Add(new(offset + start, offset + end, format, target));
        }

        var lastParen = text.LastIndexOf(')');
        var plain = 0;
        for (var pos = 0; pos < text.Length && parts.Count <= MaxParts;)
        {
            var ch = text[pos];
            if (ch == '\\')
            {
                pos += 2;
                continue;
            }

            if (ch == '[' && pos < lastParen && StrataMarkdown.FindClosingBracket(text, pos + 1) is >= 0 and var bracket
                && bracket + 2 < lastParen && text[bracket + 1] == '('
                && StrataMarkdown.FindClosingParen(text, bracket + 2) is >= 0 and var close)
            {
                // Rich paste can produce [label](url "title"). The title stays editable, not part of the address.
                var address = text[(bracket + 2)..close].TrimStart();
                var start = close - address.Length;
                var space = address.IndexOfAny(' ', '\t');
                if (space >= 0 && address[space..].Trim() is ['"', .., '"'] or ['\'', .., '\''] or ['(', .., ')'])
                    address = address[..space];
                if ((pos == 0 || text[pos - 1] != '!') && bracket > pos + 1
                    && WebLink(address.ToString()) is { } target)
                {
                    Add(plain, pos, style);
                    Add(pos, pos + 1, Format.Marker);
                    Add(pos + 1, bracket, style | Format.Link, target);
                    Add(bracket, start, Format.Marker);
                    Add(start, start + address.Length, Format.Marker, target);
                    Add(start + address.Length, close + 1, Format.Marker);
                    plain = close + 1;
                }
                pos = close + 1;
                continue;
            }

            if (ch is '<' or 'h' or 'H' && StrataMarkdown.TryMatchAutolink(text, pos, out var end, out var url))
            {
                if (WebLink(url) is { } link)
                {
                    var angle = ch == '<' ? 1 : 0;
                    Add(plain, pos, style);
                    Add(pos, pos + angle, Format.Marker);
                    Add(pos + angle, end - angle, style | Format.Link, link);
                    Add(end - angle, end, Format.Marker);
                    plain = end;
                }
                pos = end;
                continue;
            }

            if (ch is not ('*' or '_' or '~' or '`'))
            {
                pos++;
                continue;
            }

            var count = RunLength(text[pos..]);
            var format = (ch, count) switch
            {
                ('`', _) => Format.Code,
                ('~', 2) => Format.Strike,
                ('*' or '_', 1) => Format.Italic,
                ('*' or '_', 2) => Format.Bold,
                ('*' or '_', 3) => Format.Bold | Format.Italic,
                _ => Format.Plain,
            };
            var inside = pos + count;
            if (format == Format.Plain || (style & format) != 0 || inside == text.Length
                || ch != '`' && char.IsWhiteSpace(text[inside])
                || ch == '_' && pos > 0 && char.IsLetterOrDigit(text[pos - 1])
                || ClosingMarker(text, inside, ch, count) is not (>= 0 and var closing))
            {
                pos = inside;
                continue;
            }

            Add(plain, pos, style);
            Add(pos, inside, Format.Marker);
            if (format == Format.Code)
                Add(inside, closing, style | Format.Code);
            else
                Inline(parts, text[inside..closing], offset + inside, style | format);
            Add(closing, closing + count, Format.Marker);
            plain = pos = closing + count;
        }
        Add(plain, text.Length, style);
    }

    private static Uri? WebLink(string text) =>
        Uri.TryCreate(StrataMarkdown.NormalizeLinkTarget(text), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" ? uri : null;

    private static int RunLength(ReadOnlySpan<char> text) =>
        text.IndexOfAnyExcept(text[0]) is >= 0 and var length ? length : text.Length;

    private static int ClosingMarker(ReadOnlySpan<char> text, int start, char marker, int count)
    {
        while (text[start..].IndexOf(marker) is >= 0 and var next)
        {
            start += next;
            var length = RunLength(text[start..]);
            if (length == count)
            {
                if (marker == '`')
                    return start;
                var before = text[start - 1];
                if (char.IsWhiteSpace(before))
                    return -1;
                if (before != '\\')
                {
                    if (marker != '_' || start + length == text.Length || !char.IsLetterOrDigit(text[start + length]))
                        return start;
                    // Skip the inner underscore in _file_name_, but stop at a new opener like "_id"
                    // so each field of a JSON paste doesn't rescan the rest of the line.
                    if (!char.IsLetterOrDigit(before))
                        return -1;
                }
            }
            start += length;
        }
        return -1;
    }
}
