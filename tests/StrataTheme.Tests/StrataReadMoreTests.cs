using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataReadMoreTests(AvaloniaFixture fixture)
{
    [Theory]
    [InlineData(80)]
    [InlineData(150)]
    public Task ContentThatWouldHideOnlyALineOrTwo_ShowsWholeWithoutAButton(double height) => fixture.Dispatch(() =>
    {
        var fold = new StrataReadMore { CollapsedHeight = 100, Child = new Border { Height = height } };
        var window = Show(fold);
        try
        {
            Assert.Equal(height, fold.Bounds.Height);
            Assert.False(fold.IsFoldable);
            Assert.Null(Toggle(fold));
            Assert.Null(fold.Child!.OpacityMask);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task LongContent_FoldsInItsFirstLayout_AndOpensInPlace() => fixture.Dispatch(() =>
    {
        var body = new Border { Height = 600, Background = Avalonia.Media.Brushes.Gray };
        var fold = new StrataReadMore { CollapsedHeight = 100, Classes = { "motion-disabled" }, Child = body };
        var measured = new List<double>();
        fold.SizeChanged += (_, e) => measured.Add(e.NewSize.Height);
        var window = Show(fold);
        try
        {
            // A virtualized transcript reads a row's height once: the button must be part of the first one.
            var folded = Assert.Single(measured);
            Assert.InRange(folded, 110, 140);
            Assert.NotNull(body.OpacityMask);
            var toggle = Toggle(fold)!;
            Assert.Equal(InteractiveLabels.Current["cardReadMore"], ((TextBlock)toggle.Content!).Text);

            // Beside the button lies the hidden content, which must not take the pointer.
            var beside = toggle.TranslatePoint(new Point(toggle.Bounds.Width + 40, 6), window)!.Value;
            Assert.NotSame(body, window.InputHitTest(beside));
            Assert.Same(body, window.InputHitTest(fold.TranslatePoint(new Point(40, 40), window)!.Value));

            Click(window, toggle);
            Assert.True(fold.IsExpanded);
            Assert.InRange(fold.Bounds.Height, 610, 640);
            Assert.Null(body.OpacityMask);
            Assert.Null(body.Clip);
            Assert.Equal(InteractiveLabels.Current["cardShowLess"], ((TextBlock)toggle.Content!).Text);

            Click(window, toggle);
            Assert.Equal(folded, fold.Bounds.Height);

            // Content that becomes short enough lets go of its button.
            body.Height = 90;
            Pump(window);
            Assert.Null(Toggle(fold));
            Assert.Equal(90, fold.Bounds.Height);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task TabbingIntoTheHiddenPart_OpensIt() => fixture.Dispatch(() =>
    {
        var visible = new Button { Height = 30 };
        var hidden = new Button { Height = 30, Margin = new Thickness(0, 400, 0, 0) };
        var fold = new StrataReadMore
        {
            CollapsedHeight = 100, Classes = { "motion-disabled" }, Child = new StackPanel { Children = { visible, hidden } }
        };
        var window = Show(fold);
        try
        {
            visible.Focus(NavigationMethod.Tab);
            Assert.False(fold.IsExpanded);
            hidden.Focus(NavigationMethod.Tab);
            Assert.True(fold.IsExpanded);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task FoldingAMessageReadToItsEnd_BringsItsBeginningBackToTheReadingLine() => fixture.Dispatch(() =>
    {
        var fold = new StrataReadMore
        {
            CollapsedHeight = 100, IsExpanded = true, Child = new Border { Height = 1500 }
        };
        var message = new StrataChatMessage { Role = StrataChatRole.User, Content = fold };
        var shell = new StrataChatShell
        {
            Header = new Border { Height = 50 },
            Composer = new Border { Height = 80 },
            Transcript = new StackPanel { Children = { new Border { Height = 300 }, message, new Border { Height = 1200 } } }
        };
        var window = Show(shell);
        try
        {
            shell.PreserveViewport();
            shell.ScrollToVerticalOffset(1500);
            Pump(window);
            var viewer = shell.TranscriptScrollViewer!;
            Assert.True(message.TranslatePoint(default, viewer)!.Value.Y < 0);

            Toggle(fold)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(window);

            Assert.False(fold.IsExpanded);
            Assert.Equal(shell.ReadingLineInset, message.TranslatePoint(default, viewer)!.Value.Y, 1.0);
        }
        finally { window.Close(); }
    });

    private static Button? Toggle(StrataReadMore fold) =>
        fold.GetVisualChildren().OfType<Button>().SingleOrDefault(button => button.Name == "PART_Toggle");

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(10, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Pump(window);
    }

    private static Window Show(Control content)
    {
        var window = new Window { Width = 700, Height = 700 };
        if (content is StrataReadMore) content.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        // Strata expects the application theme to supply the viewer's native presenter.
        window.Styles.Add(new Style(selector => selector.OfType<ScrollViewer>())
        {
            Setters =
            {
                new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ScrollViewer>((_, scope) =>
                    new ScrollContentPresenter { Name = "PART_ContentPresenter" }.RegisterInNameScope(scope)))
            }
        });
        window.Content = content;
        window.Show();
        Pump(window);
        return window;
    }

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        // Hit testing reads the last composed frame.
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
}
