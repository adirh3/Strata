using System.Collections;
using StrataTheme.Controls;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace StrataTheme.Tests;

/// <summary>
/// <see cref="CodeGrammars"/> finds its files by the names TextMateSharp gives them. These tests tell when a newer
/// package names, orders or describes them in another way.
/// </summary>
public class CodeGrammarsTests
{
    private readonly RegistryOptions _package = new(ThemeName.DarkPlus);
    private readonly CodeGrammars _grammars = new(isDark: true);

    [Fact]
    public void EveryFileEndingFindsTheSameLanguage()
    {
        var extensions = _package.GetAvailableGrammarDefinitions()
            .SelectMany(definition => definition.Contributes.Languages)
            .SelectMany(language => language.Extensions ?? [])
            .Distinct()
            .ToArray();
        Assert.True(extensions.Length > 200);

        Assert.All(extensions, extension =>
        {
            var expected = _package.GetScopeByLanguageId(_package.GetLanguageByExtension(extension).Id);
            Assert.Equal(expected, CodeGrammars.ScopeFor(extension));
            Assert.Equal(expected, CodeGrammars.ScopeFor(extension.ToUpperInvariant()));
        });
        Assert.Null(CodeGrammars.ScopeFor(".made_up"));
    }

    [Fact]
    public void EveryGrammarIsTheSame()
    {
        var scopes = _package.GetAvailableGrammarDefinitions()
            .SelectMany(definition => definition.Contributes.Grammars)
            .Select(grammar => grammar.ScopeName)
            .Distinct()
            .ToArray();
        Assert.True(scopes.Length > 50);

        Assert.All(scopes, scope => AssertSameContent(_package.GetGrammar(scope), _grammars.GetGrammar(scope)));
        Assert.Null(_grammars.GetGrammar("source.made-up"));
    }

    [Theory]
    [InlineData(true, ThemeName.DarkPlus)]
    [InlineData(false, ThemeName.LightPlus)]
    public void EachThemeIsTheSame(bool isDark, ThemeName name)
    {
        var expected = new Registry(new RegistryOptions(name));
        var actual = new Registry(new CodeGrammars(isDark));

        Assert.Equal(expected.GetColorMap(), actual.GetColorMap());
        // This colour comes from the theme that both of them build on.
        Assert.Equal(ColorsOf(expected, "string.quoted.double.cs"), ColorsOf(actual, "string.quoted.double.cs"));
        Assert.NotEmpty(ColorsOf(actual, "string.quoted.double.cs"));

        static string[] ColorsOf(Registry registry, string scope)
        {
            var theme = registry.GetTheme();
            return [.. theme.Match([scope]).Select(rule => theme.GetColor(rule.foreground))];
        }
    }

    private static void AssertSameContent(object? expected, object? actual)
    {
        switch (expected)
        {
            case Dictionary<string, object> group:
                var other = Assert.IsAssignableFrom<Dictionary<string, object>>(actual);
                Assert.Equal(group.Keys, other.Keys);
                foreach (var (key, value) in group)
                    AssertSameContent(value, other[key]);
                break;
            case IEnumerable items and not string:
                var others = Assert.IsAssignableFrom<IEnumerable>(actual).Cast<object>().ToArray();
                var index = 0;
                foreach (var item in items)
                    AssertSameContent(item, others[index++]);
                Assert.Equal(others.Length, index);
                break;
            default:
                Assert.Equal(expected, actual);
                break;
        }
    }
}
