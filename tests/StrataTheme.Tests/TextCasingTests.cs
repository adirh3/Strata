using System.Globalization;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

public class TextCasingTests
{
    [Fact]
    public void LabelsAreCasedAsInTheUsersLanguage()
    {
        var small = string.Concat(Enumerable.Range(0, char.MaxValue).Select(value => (char)value).Where(char.IsLower));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // The invariant culture is nobody's language. It alone leaves a dotless i as it is.
            foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures | CultureTypes.SpecificCultures)
                         .Where(culture => culture.Name.Length > 0))
            {
                CultureInfo.CurrentCulture = culture;
                var (expected, actual) = (small.ToUpper(culture), TextCasing.ToUpper(small));
                if (expected != actual)
                    Assert.Fail($"{culture.Name}: {string.Concat(small.Where((_, i) => expected[i] != actual[i]))}");
            }

            foreach (var (language, istanbul) in new[] { ("en-US", "ISTANBUL"), ("he-IL", "ISTANBUL"), ("tr-TR", "İSTANBUL"), ("az", "İSTANBUL") })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(language);
                Assert.Equal(istanbul, TextCasing.ToUpper("istanbul"));
                Assert.Equal("IŞIK", TextCasing.ToUpper("ışık"));
                Assert.Equal("שלום", TextCasing.ToUpper("שלום"));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
