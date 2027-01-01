using System.Globalization;

namespace StrataTheme.Controls;

internal static class TextCasing
{
    /// <summary>Upper-cases a short label the way the user's language does.</summary>
    /// <remarks>
    /// <see cref="string.ToUpper(CultureInfo)"/> first builds the language's whole sorting table, to learn whether it
    /// cases ASCII letters in its own way. In a browser that takes longer than a frame. Only Turkish and Azeri do,
    /// with their dotted and dotless i. Everywhere else the invariant rules give the same, except that they leave a
    /// dotless i as it is.
    /// </remarks>
    internal static string ToUpper(string text)
    {
        var culture = CultureInfo.CurrentCulture;
        return culture.TwoLetterISOLanguageName is "tr" or "az"
            ? text.ToUpper(culture)
            : text.ToUpperInvariant().Replace('ı', 'I');
    }
}
