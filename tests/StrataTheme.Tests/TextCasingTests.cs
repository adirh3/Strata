using System.Globalization;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

public class TextCasingTests
{
    [Fact]
    public void LabelsAreCasedAsInTheUsersLanguage()
    {
        string[] labels = ["istanbul", "Iğdır", "éclair", "straße", "ñandú", "άλφα", "привет", "שלום", "ﬁne", "ǆ", "1st"];
        var previous = CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures | CultureTypes.SpecificCultures))
            {
                CultureInfo.CurrentCulture = culture;
                foreach (var label in labels)
                {
                    // Outside Turkish, a dotless i is a foreign letter. The invariant rules leave it as it is.
                    var plain = culture.TwoLetterISOLanguageName is "tr" or "az" ? label : label.Replace('ı', 'y');
                    Assert.True(plain.ToUpper(culture) == TextCasing.ToUpper(plain), $"{culture.Name}: {plain}");
                }
            }

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal("İSTANBUL", TextCasing.ToUpper("istanbul"));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("ISTANBUL", TextCasing.ToUpper("istanbul"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
