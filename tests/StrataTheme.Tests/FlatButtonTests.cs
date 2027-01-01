using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class FlatButtonTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task AClassThatAsksForTheFlatTemplateKeepsTheButtonsLookWithHalfItsParts() => fixture.Dispatch(() =>
    {
        var window = new Window { Width = 400, Height = 300 };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme.Tests/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml"),
        });
        Assert.True(window.TryFindResource("StrataFlatButton", out var template));
        window.Styles.Add(new Style(selector => selector.OfType<Button>().Class("quiet"))
        {
            Setters = { new Setter(TemplatedControl.TemplateProperty, template) },
        });
        var flat = new Button { Classes = { "quiet" }, Content = "Save", BorderThickness = new Thickness(1) };
        var standard = new Button { Content = "Save", BorderThickness = new Thickness(1) };
        window.Content = new StackPanel { Margin = new Thickness(20), Spacing = 20, Children = { flat, standard } };
        window.Show();
        try
        {
            Pump();
            Assert.Equal(["PART_FocusRing", "PART_Surface", "PART_ContentPresenter"], Parts(flat).Select(part => part.Name));
            Assert.Contains(Parts(standard), part => part.Name == "PART_Aurora");
            foreach (var state in new[] { "", ":pointerover", ":pressed", ":focus-visible" })
            {
                foreach (var button in new[] { flat, standard })
                    if (state.Length > 0) ((IPseudoClasses)button.Classes).Set(state, true);
                Pump();
                Assert.Equal(standard.Bounds.Size, flat.Bounds.Size);
                foreach (var name in new[] { "PART_FocusRing", "PART_Surface", "PART_ContentPresenter" })
                    Assert.Equal(Place(standard, name), Place(flat, name));
                var surface = Part<Border>(flat, "PART_Surface");
                var expected = Part<Border>(standard, "PART_Surface");
                Assert.Equal(Paint(expected.Background), Paint(surface.Background));
                Assert.Equal(Final(expected, Visual.RenderTransformProperty)?.ToString(), Final(surface, Visual.RenderTransformProperty)?.ToString());
                Assert.Equal(Final(expected, Border.BoxShadowProperty), Final(surface, Border.BoxShadowProperty));
                // The ring surrounds the surface, so a brush at rest would make the button larger to the pointer.
                var ring = Part<Border>(flat, "PART_FocusRing").BorderBrush;
                if (state == ":focus-visible") Assert.Same(Part<Border>(standard, "PART_FocusRing").BorderBrush, ring);
                else Assert.Null(ring);
                foreach (var button in new[] { flat, standard })
                    if (state.Length > 0) ((IPseudoClasses)button.Classes).Set(state, false);
            }

            Pump();
            foreach (var button in new[] { flat, standard })
            {
                Assert.True(Hits(button, new Point(3, button.Bounds.Height / 2)));
                Assert.False(Hits(button, new Point(-1, button.Bounds.Height / 2)));
                Assert.False(Hits(button, new Point(button.Bounds.Width / 2, button.Bounds.Height + 1)));
            }
        }
        finally { window.Close(); }

        void Pump()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        static Control[] Parts(Button button) => button.GetVisualDescendants().OfType<Control>().Where(part => part.TemplatedParent == button).ToArray();

        static T Part<T>(Button button, string name) where T : Control => (T)Parts(button).Single(part => part.Name == name);

        // Where a part sits before any press shrinks it.
        static Rect Place(Button button, string name)
        {
            var part = Part<Control>(button, name);
            var at = part.Bounds.Position;
            for (var parent = part.GetVisualParent(); parent != button; parent = parent!.GetVisualParent()) at += parent!.Bounds.Position;
            return new Rect(at, part.Bounds.Size);
        }

        // The value a transition is on its way to.
        static T Final<T>(Border part, StyledProperty<T> property) => part.GetBaseValue(property).GetValueOrDefault()!;

        static string? Paint(IBrush? brush) => brush is ISolidColorBrush solid ? $"{solid.Color} {solid.Opacity}" : brush?.ToString();

        bool Hits(Button button, Point at) =>
            window.InputHitTest(button.TranslatePoint(at, window)!.Value) is Visual hit && (hit == button || button.IsVisualAncestorOf(hit));
    });
}
