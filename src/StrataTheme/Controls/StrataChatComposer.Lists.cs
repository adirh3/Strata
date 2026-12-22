using System;
using System.Text.RegularExpressions;
using Avalonia.Controls;

namespace StrataTheme.Controls;

/// <summary>
/// Lists in the prompt: a new line after an item starts the next one, with its bullet or the next number, and a new
/// line on an item left empty ends the list. The markers are markdown's, so a list typed here is sent as one.
/// </summary>
public partial class StrataChatComposer
{
    [GeneratedRegex(@"^(?<indent>[ \t]*)(?:(?<number>[0-9]{1,3})(?<stop>[.)]) |(?<bullet>[-*] )(?<task>\[[ xX]\] )?)")]
    private static partial Regex ListMarker();

    /// <summary>Continues or ends the list at the caret; false when the line isn't an item, for a plain new line.</summary>
    private bool TryContinueList()
    {
        if (_input is not { IsReadOnly: false } input)
            return false;

        var text = input.Text ?? "";
        var start = Math.Min(input.SelectionStart, input.SelectionEnd);
        var end = Math.Max(input.SelectionStart, input.SelectionEnd);
        var lineStart = text.AsSpan(0, start).LastIndexOf('\n') + 1;
        var line = ListMarker().Match(text, lineStart, text.Length - lineStart);
        var contentStart = lineStart + line.Length;
        if (!line.Success || start < contentStart)
            return false;

        var rest = text[end..];
        var lineEnd = rest.AsSpan().IndexOfAny('\r', '\n');
        lineEnd = lineEnd < 0 ? text.Length : end + lineEnd;
        if (string.IsNullOrWhiteSpace(text[contentStart..lineEnd]))
        {
            Replace(input, lineStart, lineEnd, "");
            return true;
        }

        var item = input.NewLine + line.Groups["indent"].Value;
        if (line.Groups["number"].Success)
        {
            var number = int.Parse(line.Groups["number"].ValueSpan) + 1;
            item += $"{number}{line.Groups["stop"].Value} ";
            var renumbered = MoveNumbersUp(rest, line, number);
            if (renumbered != rest)
            {
                // The new item and the numbers after it change together, so one undo takes both back.
                Replace(input, start, text.Length, item + renumbered);
                input.CaretIndex = start + item.Length;
                return true;
            }
        }
        else
        {
            item += line.Groups["bullet"].Value + (line.Groups["task"].Success ? "[ ] " : "");
        }

        Replace(input, start, end, item);
        return true;
    }

    /// <summary>
    /// Leaves a last item still empty out of the message being sent, which would end with a stray marker. While
    /// dictating it stays: the words still being heard may be its own.
    /// </summary>
    private void DropEmptyLastItem()
    {
        if (IsRecording || _input is not { Text: { } text } input)
            return;

        var lineStart = text.LastIndexOf('\n') + 1;
        var line = ListMarker().Match(text, lineStart, text.Length - lineStart);
        if (line.Success && text.AsSpan(lineStart + line.Length).IsWhiteSpace() && !text.AsSpan(0, lineStart).IsWhiteSpace())
            Replace(input, lineStart, text.Length, "");
    }

    /// <summary>
    /// The items after a new one numbered <paramref name="number"/>, each a number up for as long as they count on from
    /// it. Blank lines and what is indented under an item belong to the list; anything else ends it.
    /// </summary>
    private static string MoveNumbersUp(string rest, Match item, int number)
    {
        var indent = item.Groups["indent"].Value;
        var lines = rest.Split('\n');
        for (var index = 1; index < lines.Length; index++)
        {
            var line = lines[index];
            var next = ListMarker().Match(line);
            if (next.Groups["number"] is { Success: true } current && int.Parse(current.ValueSpan) == number
                && next.Groups["indent"].Value == indent && next.Groups["stop"].Value == item.Groups["stop"].Value)
                lines[index] = $"{indent}{++number}{line[(current.Index + current.Length)..]}";
            else if (!string.IsNullOrWhiteSpace(line)
                     && !(line.StartsWith(indent, StringComparison.Ordinal) && char.IsWhiteSpace(line[indent.Length])))
                break;
        }

        return string.Join('\n', lines);
    }

    /// <summary>Replaces text as typing over it would, which leaves the caret after it and can be undone.</summary>
    private static void Replace(TextBox input, int start, int end, string text)
    {
        input.SelectionStart = start;
        input.SelectionEnd = end;
        input.SelectedText = text;
    }
}
