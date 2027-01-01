using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class PathIconTests(AvaloniaFixture fixture)
{
    /// <summary>A shape can change while the icon goes on showing it. Avalonia's own icon puts it in the middle again.</summary>
    [Fact]
    public Task AShapeThatChangesInPlaceIsPlacedAgain() => fixture.Dispatch(() =>
    {
        var shape = new RectangleGeometry(new Rect(0, 0, 24, 24));
        var icon = Icon(shape);
        var window = Show(icon);
        try
        {
            Assert.Equal(new Rect(0, 0, 24, 24), Drawn());

            shape.Rect = new Rect(0, 0, 24, 8);
            Assert.Equal(new Rect(0, 8, 24, 8), Drawn());

            shape.Transform = new RotateTransform(90);
            Assert.Equal(new Rect(8, 0, 8, 24), Drawn());

            // Nothing tells an icon that is off the page, so it looks again when it comes back.
            window.Content = null;
            shape.Transform = null;
            window.Content = icon;
            Assert.Equal(new Rect(0, 8, 24, 8), Drawn());
        }
        finally { window.Close(); }

        Rect Drawn()
        {
            window.UpdateLayout();
            var drawing = new DrawingGroup();
            using (var context = drawing.Open())
                icon.GetVisualChildren().Single().Render(context);
            var bounds = drawing.GetBounds();
            return new Rect(Math.Round(bounds.X, 3), Math.Round(bounds.Y, 3), Math.Round(bounds.Width, 3), Math.Round(bounds.Height, 3));
        }
    });

    /// <summary>Most shapes live as long as the app, so one that kept listening would keep its page alive as well.</summary>
    [Fact]
    public Task AnIconListensOnlyToTheShapeItShows() => fixture.Dispatch(() =>
    {
        var (first, second) = (new RectangleGeometry(new Rect(0, 0, 24, 24)), new RectangleGeometry(new Rect(0, 0, 24, 8)));
        var icon = Icon(first);
        var window = Show(icon);
        try
        {
            Assert.Equal((1, 0), Listeners());
            icon.Data = second;
            Assert.Equal((0, 1), Listeners());

            window.Content = null;
            Assert.Equal((0, 0), Listeners());
            icon.Data = first;
            Assert.Equal((0, 0), Listeners());

            window.Content = icon;
            window.UpdateLayout();
            Assert.Equal((1, 0), Listeners());
            icon.Data = null;
            Assert.Equal((0, 0), Listeners());
        }
        finally { window.Close(); }

        (int First, int Second) Listeners() => (Count(first), Count(second));
        static int Count(Geometry shape) => ChangedOf(shape)?.GetInvocationList().Length ?? 0;
    });

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Changed")]
    private static extern ref EventHandler? ChangedOf(Geometry shape);

    private static PathIcon Icon(Geometry shape) =>
        new() { Width = 24, Height = 24, Background = null, Foreground = Brushes.Black, Data = shape };

    private static Window Show(Control content)
    {
        var window = new Window { Width = 100, Height = 100 };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/")) { Source = new Uri("avares://StrataTheme/StrataTheme.axaml") });
        window.Content = content;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }
}
