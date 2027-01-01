using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class DialogSurfaceTests(AvaloniaFixture fixture)
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task OnlyTheBorderThatAsksForItIsADialogSurface(string theme) => fixture.Dispatch(() =>
    {
        var window = new Window
        {
            Width = 400,
            Height = 300,
            RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme.Tests/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml"),
        });
        Assert.True(window.TryFindResource("StrataDialogSurface", window.ActualThemeVariant, out var surface));
        var dialog = new Border { Theme = Assert.IsType<ControlTheme>(surface) };
        var roomy = new Border { Theme = (ControlTheme)surface!, Padding = new Thickness(24, 20) };
        var plain = new Border();
        window.Content = new StackPanel { Children = { dialog, roomy, plain } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            AssertBrush("Brush.SurfaceOverlay", dialog.Background);
            AssertBrush("Brush.BorderDefault", dialog.BorderBrush);
            Assert.Equal(Resource<CornerRadius>("Radius.Overlay"), dialog.CornerRadius);
            Assert.Equal(Resource<Thickness>("Padding.Card"), dialog.Padding);
            Assert.Equal(2, dialog.BoxShadow.Count);
            Assert.Equal(2, dialog.Transitions!.OfType<BrushTransition>().Count());
            Assert.Equal(new Thickness(24, 20), roomy.Padding);

            Assert.Null(plain.Background);
            Assert.Null(plain.BorderBrush);
            Assert.Equal(default, plain.CornerRadius);
            Assert.Equal(0, plain.BoxShadow.Count);
            Assert.Null(plain.Transitions);
        }
        finally { window.Close(); }

        T Resource<T>(string key)
        {
            Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var value));
            return Assert.IsAssignableFrom<T>(value);
        }

        void AssertBrush(string key, IBrush? actual) => Assert.Equal(
            Resource<ISolidColorBrush>(key).Color, Assert.IsAssignableFrom<ISolidColorBrush>(actual).Color);
    });
}
