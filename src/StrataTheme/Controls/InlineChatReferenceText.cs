using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace StrataTheme.Controls;

internal static class InlineChatReferenceText
{
    internal static string Create(string title, string prompt)
    {
        var label = title.Replace('\r', ' ').Replace('\n', ' ').Replace('[', '\uFF3B').Replace(']', '\uFF3D');
        return Unique($"#[{label}]", prompt);
    }

    internal static string Label(string marker) => marker is ['#', '[', .., ']'] ? marker[2..^1] : marker;

    internal static string Remove(string prompt, string marker)
    {
        for (var start = 0; (start = prompt.IndexOf(marker, start, StringComparison.Ordinal)) >= 0;)
        {
            var end = start + marker.Length;
            if (end < prompt.Length && prompt[end] == ' ' && (start == 0 || char.IsWhiteSpace(prompt[start - 1])))
                end++;
            prompt = prompt.Remove(start, end - start);
        }
        return prompt;
    }

    // A queued message and the draft can independently name two different chats the same way.
    // Keep the labels already in the draft and only rewrite markers in the recovered text.
    internal static (string Text, T[] References) Merge<T>(
        string returned, IEnumerable<T> returnedReferences, string draft, IEnumerable<T> draftReferences,
        Func<T, Guid> id, Func<T, string?> markerOf, Func<T, string, T> relabel) where T : class
    {
        var merged = draftReferences.ToDictionary(id);
        var occupied = draft + "\n" + returned;
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var reference in returnedReferences)
        {
            var key = id(reference);
            if (markerOf(reference) is not { } marker)
            {
                merged.TryAdd(key, reference);
                continue;
            }
            if (!returned.Contains(marker, StringComparison.Ordinal))
                continue;

            var newMarker = merged.TryGetValue(key, out var existing) && markerOf(existing) is { } existingMarker
                ? existingMarker
                : draft.Contains(marker, StringComparison.Ordinal) ? Unique(marker, occupied) : marker;
            if (newMarker != marker)
                replacements[marker] = newMarker;
            occupied += "\n" + newMarker;
            merged[key] = relabel(reference, newMarker);
        }

        if (replacements.Count > 0)
            returned = Regex.Replace(returned, @"#\[[^\]\r\n]+\]",
                match => replacements.GetValueOrDefault(match.Value, match.Value));
        return (returned, merged.Values.ToArray());
    }

    private static string Unique(string marker, string prompt)
    {
        var reference = marker;
        for (var suffix = 2; prompt.Contains(reference, StringComparison.Ordinal); suffix++)
            reference = $"{marker[..^1]} ({suffix})]";
        return reference;
    }
}
