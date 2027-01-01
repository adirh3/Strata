using System.Text.Json;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Themes.Reader;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace StrataTheme.Controls;

/// <summary>The grammars and one of the colour themes that come with TextMateSharp, each read when it is needed.</summary>
/// <remarks>
/// TextMateSharp's own <see cref="RegistryOptions"/> also reads the editing rules and snippets of all its languages,
/// again for every theme, before the first word gets a colour.
/// </remarks>
internal sealed class CodeGrammars(bool isDark) : IRegistryOptions
{
    private const string Resources = "TextMateSharp.Grammars.Resources.";
    private const string LanguagePackage = ".package.json";

    private static readonly Lazy<Languages> Bundled = new(ReadLanguages);

    /// <summary>The scope that colours files with this ending, or null when no bundled language has it.</summary>
    internal static string? ScopeFor(string extension) =>
        Bundled.Value.IdByExtension.TryGetValue(extension, out var id) ? Bundled.Value.ScopeById.GetValueOrDefault(id) : null;

    public IRawGrammar? GetGrammar(string scopeName)
    {
        using var reader = Bundled.Value.GrammarByScope.TryGetValue(scopeName, out var file) ? Open(file) : null;
        return reader is null ? null : GrammarReader.ReadGrammarSync(reader);
    }

    public IRawTheme GetDefaultTheme() => GetTheme(isDark ? "dark_plus.json" : "light_plus.json")!;

    /// <summary>A theme by its file, which is also how one theme names the one it builds on.</summary>
    public IRawTheme? GetTheme(string scopeName)
    {
        using var reader = Open(Resources + "Themes." + scopeName.Replace("./", ""));
        return reader is null ? null : ThemeReader.ReadThemeSync(reader);
    }

    public ICollection<string>? GetInjections(string scopeName) => null;

    private static StreamReader? Open(string resource) =>
        typeof(RegistryOptions).Assembly.GetManifestResourceStream(resource) is { } stream ? new StreamReader(stream) : null;

    private static Languages ReadLanguages()
    {
        var languages = new Languages(new(StringComparer.OrdinalIgnoreCase), [], []);
        var assembly = typeof(RegistryOptions).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.EndsWith(LanguagePackage, StringComparison.Ordinal))
                continue;

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var package = JsonDocument.Parse(stream);
            var contributes = package.RootElement.GetProperty("contributes");

            // Two packages may describe the same language or file ending. The first one counts.
            foreach (var language in ItemsOf(contributes, "languages"))
                foreach (var extension in ItemsOf(language, "extensions"))
                    languages.IdByExtension.TryAdd(extension.GetString()!, language.GetProperty("id").GetString()!);

            var folder = resource[..^LanguagePackage.Length];
            foreach (var grammar in ItemsOf(contributes, "grammars"))
            {
                var scope = grammar.GetProperty("scopeName").GetString()!;
                var path = grammar.GetProperty("path").GetString()!;
                languages.GrammarByScope.TryAdd(scope, folder + "." + path.TrimStart('.', '/').Replace('/', '.'));
                if (grammar.TryGetProperty("language", out var id))
                    languages.ScopeById.TryAdd(id.GetString()!, scope);
            }
        }
        return languages;
    }

    private static IEnumerable<JsonElement> ItemsOf(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var items) ? items.EnumerateArray() : [];

    private sealed record Languages(
        Dictionary<string, string> IdByExtension,
        Dictionary<string, string> ScopeById,
        Dictionary<string, string> GrammarByScope);
}
