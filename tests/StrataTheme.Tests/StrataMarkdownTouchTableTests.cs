using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataMarkdownTouchTableTests(AvaloniaFixture fixture)
{
    private const double FontSize = 16;

    [Fact]
    public void ColumnsThatFitOnOneLineKeepTheirWidthAndShareWhatIsLeft()
    {
        double[] cells = [60, 140, 80];
        var layout = MarkdownTableColumns.Arrange(cells, [44, 124, 64], null, 400, FontSize);

        Assert.False(layout.Scrolls);
        Assert.Equal(400, layout.Widths.Sum(), 3);
        // Short columns stay short: each grows by the same share of the room, never in proportion to its size.
        Assert.All(layout.Widths.Zip(cells), pair => Assert.Equal(pair.Second + 40, pair.First, 3));
    }

    [Fact]
    public void WordyColumnsGiveWayBeforeTheTableScrolls_ButNeverBelowAWord()
    {
        // Run | Device | Passed | Failed | Duration, where only "Galaxy Z Fold 7" can wrap.
        double[] cells = [56, 140, 80, 70, 88];
        double[] texts = [40, 124, 64, 54, 72];

        var squeezed = MarkdownTableColumns.Arrange(cells, texts, [56, 70, 80, 70, 88], 378, FontSize);
        Assert.False(squeezed.Scrolls);
        Assert.Equal(378, squeezed.Widths.Sum(), 3);
        Assert.True(squeezed.Widths[1] < cells[1], "The device names wrap to make room.");
        Assert.Equal(cells[4], squeezed.Widths[4], 3);

        // A word that would have to break makes the table scroll instead.
        var scrolling = MarkdownTableColumns.Arrange(cells, texts, [56, 130, 80, 70, 88], 378, FontSize);
        Assert.True(scrolling.Scrolls);
        Assert.Equal(cells, scrolling.Widths);
    }

    [Fact]
    public void AScrollingTableKeepsShortColumnsNarrow_AndWrapsLongTextAtAComfortableLine()
    {
        var table = MarkdownTableColumns.Arrange([90, 900, 900], [74, 884, 884], [80, 80, 80], 378, FontSize);
        Assert.True(table.Scrolls);
        Assert.Equal(90, table.Widths[0], 3);
        Assert.All(table.Widths.Skip(1), width => Assert.InRange(width, 120, 378 * 0.75));
    }

    [Fact]
    public void AWordLongerThanAComfortableLineBreaksThere_RatherThanMakeTheTableScroll()
    {
        // A package name or a hash longer than a scrolling column would wrap at anyway.
        var layout = MarkdownTableColumns.Arrange([440, 60], [424, 44], [440, 60], 378, 14);

        Assert.False(layout.Scrolls);
        Assert.Equal(378, layout.Widths.Sum(), 3);
    }

    [Fact]
    public Task AFormulasColumnKeepsRoomForItsWidestPart() => fixture.Dispatch(() =>
    {
        var (window, markdown) = Show(
            "| Score | Meaning |\n| --- | --- |\n"
            + @"| $\frac{\text{right answers}}{\text{all questions}} + b$ | "
            + "How often a model answers right, over every question the benchmark asks it, skipped ones included |\n",
            width: 380);
        try
        {
            // Any narrower and the formula would have to show its LaTeX
            var formula = Assert.Single(markdown.GetVisualDescendants().OfType<StrataMath.InlineMathCanvas>());
            Assert.DoesNotContain(StrataMathUiTests.Drawn(formula), part => part.Text.Contains('\\'));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task TouchTableIsAsTallAsItsRows_AndScrollsSidewaysAsOne() => fixture.Dispatch(() =>
    {
        var (window, markdown) = Show(WideTable(rows: 24), width: 380);
        try
        {
            var frame = Single<Border>(markdown, "strata-md-table");
            var scroll = Single<ScrollViewer>(markdown, "strata-md-table-scroll");

            // A swipe down over the table scrolls the conversation: the table never scrolls down itself.
            Assert.Equal(ScrollBarVisibility.Disabled, scroll.VerticalScrollBarVisibility);
            Assert.True(frame.Bounds.Height > 600, $"The table is {frame.Bounds.Height:0} tall, cut short of its rows.");
            Assert.True(scroll.Extent.Width > scroll.Viewport.Width + 1, "The wide table scrolls sideways.");
            Assert.DoesNotContain("shown", Edge(markdown, leading: true).Classes);
            Assert.Contains("shown", Edge(markdown, leading: false).Classes);

            var row = Cells(markdown).Single(cell => Grid.GetRow(cell) == 3 && Grid.GetColumn(cell) == 0);
            var underFinger = row.TranslatePoint(new Point(6, row.Bounds.Height / 2), window)!.Value;
            Assert.Same(row, HitCell(window, underFinger));
            scroll.Offset = new Vector(140, 0);
            Pump(window);

            // Every column moves together: the row's first cell scrolls away with the rest of it.
            var scrolledIn = HitCell(window, underFinger);
            Assert.NotNull(scrolledIn);
            Assert.Equal(3, Grid.GetRow(scrolledIn));
            Assert.NotEqual(0, Grid.GetColumn(scrolledIn));
            Assert.Contains("shown", Edge(markdown, leading: true).Classes);

            scroll.Offset = new Vector(scroll.Extent.Width - scroll.Viewport.Width, 0);
            Pump(window);
            Assert.DoesNotContain("shown", Edge(markdown, leading: false).Classes);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task FullScreenTableHoldsItsHeaderWhileItScrolls_AndClosesFromItsTool() => fixture.Dispatch(() =>
    {
        var (window, markdown) = Show(WideTable(rows: 40), width: 380);
        try
        {
            Click(markdown, "PART_TableFullScreenTool");
            Pump(window);
            var layer = Assert.IsType<OverlayLayer>(OverlayLayer.GetOverlayLayer(markdown));
            var viewer = window.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "MarkdownTableViewer");
            var scroll = Single<ScrollViewer>(viewer, "strata-md-table-scroll");
            var frame = Single<Border>(viewer, "strata-md-table");
            // The table is laid out as it is in the message, with the room the screen gives it.
            Assert.Equal(Cells(markdown).Count, Cells(viewer).Count);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 1, "The long table scrolls down within its screen.");
            AssertBrushIs(window, "Brush.Surface1", frame.Background);

            var header = Cells(viewer).Single(cell => Grid.GetRow(cell) == 0 && Grid.GetColumn(cell) == 1);
            var headerAt = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
            var corner = Cells(viewer).Single(cell => Grid.GetRow(cell) == 0 && Grid.GetColumn(cell) == 0);
            var cornerAt = corner.TranslatePoint(new Point(6, corner.Bounds.Height / 2), window)!.Value;
            scroll.Offset = new Vector(0, 300);
            Pump(window);
            Assert.Same(header, HitCell(window, headerAt));

            // Sideways the header moves with its columns, the first one included.
            scroll.Offset = new Vector(140, 300);
            Pump(window);
            var scrolledIn = HitCell(window, cornerAt);
            Assert.NotNull(scrolledIn);
            Assert.Equal(0, Grid.GetRow(scrolledIn));
            Assert.NotEqual(0, Grid.GetColumn(scrolledIn));

            Click(viewer, "PART_TableCloseTool");
            Pump(window);
            Assert.Empty(layer.Children);
            Assert.DoesNotContain(window.GetVisualDescendants(), visual => visual is Control { Name: "MarkdownTableViewer" });
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task FullScreenTableLinksStayLiveWhileTheMessageRendersAgainBehindIt() => fixture.Dispatch(() =>
    {
        const string notes = "https://example.com/release-notes";
        var (window, markdown) = Show($"| Build | Notes |\n|---|---|\n| 1.1.0 | [Release notes]({notes}) |", width: 380);
        try
        {
            Click(markdown, "PART_TableFullScreenTool");
            Pump(window);
            var viewer = window.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "MarkdownTableViewer");
            var link = viewer.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(text => text.Inlines?.Text?.Contains("Release notes") == true);
            var onLink = new Point(4, link.Bounds.Height / 2);
            Assert.Equal(notes, markdown.GetLinkAtPoint(link, onLink));

            // Larger text renders the message again from scratch while the table stays open over it.
            markdown.FontSize = FontSize + 2;
            Pump(window);
            Assert.Single(window.GetVisualDescendants().OfType<Grid>(), grid => grid.Name == "MarkdownTableViewer");
            Assert.Equal(notes, markdown.GetLinkAtPoint(link, onLink));
        }
        finally { window.Close(); }
    });

    private static string WideTable(int rows)
    {
        var lines = new List<string>
        {
            "| Run | Device | Build | Passed | Failed | Duration | Notes |",
            "|---|---|---|---:|---:|---:|---|",
        };
        for (var row = 1; row <= rows; row++)
        {
            lines.Add($"| {row} | Galaxy Z Fold 7 | 1.1.0-beta.{row} | 684 | 15 | 6m 12s | "
                      + "The cover screen kept a stale keyboard gap after the app came back from the background. |");
        }

        return "Every run this month:\n\n" + string.Join('\n', lines);
    }

    private static (Window Window, StrataMarkdown Markdown) Show(string source, double width)
    {
        var markdown = new StrataMarkdown
        {
            Markdown = source,
            IsInline = true,
            InteractionTouchMode = true,
            StreamingRebuildThrottleMs = 0,
            FontSize = FontSize,
        };
        var window = new Window
        {
            Width = width,
            Height = 700,
            // The full-screen viewer opens in the window's overlay layer.
            Template = new FuncControlTemplate<Window>((owner, scope) => new VisualLayerManager
            {
                EnableOverlayLayer = true,
                Child = new ContentPresenter
                {
                    Name = "PART_ContentPresenter",
                    [!ContentPresenter.ContentProperty] = new Binding(nameof(Window.Content)) { Source = owner },
                }.RegisterInNameScope(scope),
            }),
            Content = new ScrollViewer { Content = markdown },
        };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme.Tests/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml"),
        });
        // The tests load Strata alone, which styles the host theme's scroll viewer rather than templating one.
        window.Styles.Add(new Style(selector => selector.OfType<ScrollViewer>())
        {
            Setters =
            {
                new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ScrollViewer>((_, scope) =>
                    new ScrollContentPresenter { Name = "PART_ContentPresenter" }.RegisterInNameScope(scope))),
            },
        });
        window.Show();
        Pump(window);
        return (window, markdown);
    }

    private static T Single<T>(Visual root, string className) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Classes.Contains(className));

    private static List<Border> Cells(Visual root) =>
        root.GetVisualDescendants().OfType<Border>()
            .Where(border => border.Classes.Contains("strata-md-table-cell")
                             || border.Classes.Contains("strata-md-table-header-cell"))
            .ToList();

    // The leading edge's shadow is the one at the table's start: it moves beside a held first column.
    private static Border Edge(StrataMarkdown markdown, bool leading) =>
        markdown.GetVisualDescendants().OfType<Border>()
            .Where(border => border.Classes.Contains("strata-md-table-edge"))
            .ElementAt(leading ? 0 : 1);

    private static Border? HitCell(Window window, Point point)
    {
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return (window.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors().OfType<Border>()
            .FirstOrDefault(border => border.Classes.Contains("strata-md-table-cell")
                                      || border.Classes.Contains("strata-md-table-header-cell"));
    }

    private static void Click(Visual root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void AssertBrushIs(Window window, string key, Avalonia.Media.IBrush? actual)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var expected));
        Assert.Equal(Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(expected).Color,
            Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(actual).Color);
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
