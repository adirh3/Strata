using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataMarkdownStyleScopeTests(AvaloniaFixture fixture)
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task GeneratedImageAndTableRespondToHoverAndKeyboardFocus(string theme)
    {
        var image = Path.Combine(Path.GetTempPath(), $"strata-style-image-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(image, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9ZQMcAAAAASUVORK5CYII="));
        try
        {
            await fixture.Dispatch(async () =>
            {
                var markdown = new StrataMarkdown
                {
                    StreamingRebuildThrottleMs = 0,
                    Markdown = $"![Fixture]({image})\n\n| Header |\n| --- |\n| Value |",
                };
                var window = CreateWindow(markdown, theme);
                try
                {
                    Pump(window);
                    var frame = FindBorder(markdown, "strata-md-image");
                    var actions = frame.GetVisualDescendants().OfType<StackPanel>()
                        .Single(control => control.Name == "MarkdownImageActions");
                    var table = FindBorder(markdown, "strata-md-table");
                    var copy = table.GetVisualDescendants().OfType<Button>()
                        .Single(control => control.Classes.Contains("strata-md-table-copy-button"));
                    var icon = copy.GetVisualDescendants().OfType<StrataLineIcon>().Single();
                    Assert.Equal(0, actions.Opacity);
                    // An opaque chip in the header's colour, so header text never shows through the icon.
                    Assert.Equal(1, copy.Opacity);
                    AssertBrush(window, "Brush.Surface2", copy.Background);
                    await SettleForeground(icon, "Brush.TextTertiary", window);

                    ((IPseudoClasses)frame.Classes).Set(":pointerover", true);
                    window.MouseMove(table.TranslatePoint(new Point(20, table.Bounds.Height - 8), window)!.Value);
                    await SettleOpacity(actions, 1, window);
                    await SettleForeground(icon, "Brush.TextPrimary", window);

                    ((IPseudoClasses)frame.Classes).Set(":pointerover", false);
                    window.MouseMove(new Point(window.Width - 2, window.Height - 2));
                    await SettleOpacity(actions, 0, window);
                    await SettleForeground(icon, "Brush.TextTertiary", window);
                    ((IPseudoClasses)frame.Classes).Set(":focus-within", true);
                    await SettleOpacity(actions, 1, window);
                }
                finally { window.Close(); }
            });
        }
        finally { File.Delete(image); }
    }

    private static async Task SettleForeground(StrataLineIcon icon, string key, Window window)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var resource));
        var expected = Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color;
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while ((icon.Foreground as ISolidColorBrush)?.Color != expected && DateTime.UtcNow < deadline)
        {
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Pump(window);
            await Task.Delay(16);
        }
        Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(icon.Foreground).Color);
    }

    private static async Task SettleOpacity(Control control, double expected, Window window)
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (Math.Abs(control.Opacity - expected) > 0.000001 && DateTime.UtcNow < deadline)
        {
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Pump(window);
            await Task.Delay(16);
        }
        Assert.Equal(expected, control.Opacity, 3);
    }

    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", false)]
    [InlineData("Light", true)]
    [InlineData("Dark", true)]
    public async Task MarkdownHelpersStyleTheirContentWithoutAttachingToUnrelatedControls(string theme, bool derived)
    {
        await fixture.Dispatch(() =>
        {
            var unrelated = new Border { Classes = { "strata-md-blockquote" } };
            var markdown = CreateMarkdown(derived);
            var window = CreateWindow(new StackPanel { Children = { unrelated, markdown } }, theme);
            try
            {
                Pump(window);
                var quote = FindBorder(markdown, "strata-md-blockquote");
                Assert.Equal(new Thickness(3, 0, 0, 0), quote.BorderThickness);
                AssertBrush(window, "Brush.AccentDefault", quote.BorderBrush);
                var table = FindBorder(markdown, "strata-md-table");
                Assert.Equal(new CornerRadius(8), table.CornerRadius);
                AssertBrush(window, "Brush.Surface1", table.Background);
                Assert.Equal(FlowDirection.LeftToRight, FindBorder(markdown, "strata-md-code-block").FlowDirection);

                Assert.Null(unrelated.Background);
                Assert.Null(unrelated.BorderBrush);
                Assert.Equal(default, unrelated.BorderThickness);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task ThePictureViewerBringsItsLookToTheOverlay(string theme)
    {
        await fixture.Dispatch(() =>
        {
            var unrelated = new TextBlock { Text = "Caption", Classes = { "strata-md-image-caption" } };
            var markdown = CreateMarkdown();
            var window = CreateWindow(new StackPanel { Children = { unrelated, markdown } }, theme);
            try
            {
                Pump(window);
                Assert.True(StrataMarkdown.TryOpenImageFileGallery(markdown, [Path.Combine(Path.GetTempPath(), "strata-missing.png")], 0, "en"));
                Pump(window);

                // The viewer is dark in either theme.
                var viewer = window.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "MarkdownImageViewer");
                var caption = viewer.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "MarkdownImageSubtitle");
                Assert.True(window.TryFindResource("Brush.TextSecondary", ThemeVariant.Dark, out var secondary));
                Assert.Equal(((ISolidColorBrush)secondary!).Color, Assert.IsAssignableFrom<ISolidColorBrush>(caption.Foreground).Color);
                var progress = viewer.GetLogicalDescendants().OfType<ProgressBar>().Single();
                Assert.Equal((88, 3), (progress.Width, progress.Height));

                AssertBrush(window, "Brush.TextPrimary", unrelated.Foreground);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>What a theme can't reach, as an icon or a label the markdown builds, still has its size and colour.</summary>
    [Fact]
    public async Task WhatTheMarkdownBuildsInsideItsPiecesIsStyledToo()
    {
        await fixture.Dispatch(() =>
        {
            var card = new StrataMarkdown { Title = "Title", ShowTitle = true, StreamingRebuildThrottleMs = 0, Markdown = "Claim[^1].\n\n[^1]: A note" };
            var code = new StrataMarkdown { IsInline = true, StreamingRebuildThrottleMs = 0, Markdown = $"```csharp\nvar value = \"{new string('x', 400)}\";\n```" };
            var touch = new StrataMarkdown
            {
                IsInline = true, InteractionTouchMode = true, StreamingRebuildThrottleMs = 0,
                Markdown = "| First | Second |\n| --- | --- |\n| One | Two |",
            };
            var window = CreateWindow(new StackPanel { Children = { card, code, touch } }, "Light");
            try
            {
                Pump(window);
                Assert.True(window.TryFindResource("Font.FamilyMono", window.ActualThemeVariant, out var mono));

                var title = card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "MarkdownTitle");
                AssertBrush(window, "Brush.TextTertiary", title.Foreground);
                Assert.Equal((FontWeight.SemiBold, new Thickness(2, 0, 0, 0)), (title.FontWeight, title.Margin));
                AssertBrush(window, "Brush.TextSecondary", Text(card, "strata-md-footnotes").Foreground);

                AssertBrush(window, "Brush.TextTertiary", Text(code, "strata-md-code-lang").Foreground);
                var words = code.GetVisualDescendants().OfType<StrataCodeBlock>().Single().GetVisualChildren().OfType<SelectableTextBlock>().Single();
                Assert.Equal((mono, 13d), (words.FontFamily, words.FontSize));
                AssertBrush(window, "Brush.TextPrimary", words.Foreground);
                var bar = code.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar is { Orientation: Avalonia.Layout.Orientation.Horizontal, IsVisible: true });
                Assert.Equal((7d, new Thickness(0, 8, 0, 0)), (bar.Height, bar.Margin));

                var tools = touch.GetVisualDescendants().OfType<Button>().ToArray();
                Assert.Equal(["PART_TableCopyTool", "PART_TableFullScreenTool"], tools.Select(tool => tool.Name));
                Assert.All(tools, tool =>
                {
                    Assert.Equal(new Size(28, 26), tool.Bounds.Size);
                    var icon = tool.GetVisualDescendants().OfType<StrataLineIcon>().Single();
                    Assert.Equal((14d, 14d, 1.8), (icon.Width, icon.Height, icon.StrokeThickness));
                });
                Assert.All(touch.GetVisualDescendants().OfType<Border>().Where(border => border.Name is "MarkdownTableCell" or "MarkdownTableHeaderCell"),
                    cell => Assert.Equal(new Thickness(8), cell.Padding));
            }
            finally
            {
                window.Close();
            }

            static TextBlock Text(Control root, string className) =>
                root.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains(className));
        });
    }

    /// <summary>The pill is dark in every theme, so its words can't take the theme's text colour.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task AWordOverAPictureCanBeReadInEveryTheme(string theme)
    {
        await fixture.Dispatch(() =>
        {
            var picture = new Panel();
            var window = CreateWindow(picture, theme);
            try
            {
                MarkdownImageFiles.ShowToast(picture, "Image copied", "Toast");
                Pump(window);
                var toast = Assert.IsType<Border>(Assert.Single(picture.Children));
                Assert.Equal((new Thickness(14, 7), Color.Parse("#E6202020")), (toast.Padding, ((ISolidColorBrush)toast.Background!).Color));
                Assert.Equal(Colors.WhiteSmoke, ((ISolidColorBrush)((TextBlock)toast.Child!).Foreground!).Color);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>Pieces that open now and then bring their own looks, which reach no control outside them.</summary>
    [Fact]
    public async Task APieceThatOpensNowAndThenCarriesItsOwnLook()
    {
        await fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage { Content = "Hello", CanReply = true, CanComment = true };
            var touch = new StrataTouchSelectionLayer();
            touch.BuildBar([new("Copy", null, () => { })]);
            Border[] own = [Part("EnsureSelectionActions"), Part("EnsureCommentEditor")];
            Border[] others =
            [
                .. new[] { "strata-selection-actions", "strata-comment-editor", "strata-touch-selection-bar", "strata-md-link-card" }
                    .Select(name => new Border { Classes = { name } }),
            ];
            var close = new Button { Classes = { "strata-md-image-viewer-close" } };
            var panel = new StackPanel { Children = { message, touch, close } };
            panel.Children.AddRange([.. own, .. others]);
            var window = CreateWindow(panel, "Dark");
            try
            {
                Pump(window);
                Assert.Equal(new Thickness(2), own[0].Padding);
                Assert.Equal(new CornerRadius(14), own[1].CornerRadius);
                Assert.Equal(new Thickness(4), touch.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Classes.Contains("strata-touch-selection-bar")).Padding);

                Assert.All(others, other => Assert.Equal((default, default, null), (other.CornerRadius, other.Padding, other.Background)));
                Assert.True(double.IsNaN(close.Height));
            }
            finally
            {
                window.Close();
            }

            Border Part(string create) => Assert.IsType<Border>(typeof(StrataChatMessage)
                .GetMethod(create, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(message, null));
        });
    }

    [Fact]
    public async Task RetainedMarkdownKeepsItsStylesAfterReparentingAndThemeChange()
    {
        await fixture.Dispatch(() =>
        {
            var markdown = CreateMarkdown();
            markdown.RetainContentOnDetach = true;
            var first = new Border { Child = markdown };
            var second = new Border();
            var window = CreateWindow(new StackPanel { Children = { first, second } }, "Light");
            try
            {
                Pump(window);
                AssertBrush(window, "Brush.Surface1", FindBorder(markdown, "strata-md-table").Background);

                first.Child = null;
                window.RequestedThemeVariant = ThemeVariant.Dark;
                second.Child = markdown;
                Pump(window);

                AssertBrush(window, "Brush.Surface1", FindBorder(markdown, "strata-md-table").Background);
                AssertBrush(window, "Brush.AccentDefault", FindBorder(markdown, "strata-md-blockquote").BorderBrush);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task AnAppsBorderStylesNeverReachTheMarkdownsOwnBorders()
    {
        await fixture.Dispatch(() =>
        {
            // An app styles its own borders by type; each such rule would otherwise attach to every cell, quote
            // and code shell of every markdown it shows, which made long documents slow to build.
            var unrelated = new Border { Classes = { "app-card" } };
            var markdown = CreateMarkdown();
            var window = CreateWindow(new StackPanel { Children = { unrelated, markdown } }, "Light");
            window.Styles.Add(new Style(selector => selector.OfType<Border>())
            {
                Setters = { new Setter(Control.TagProperty, "app") },
            });
            try
            {
                Pump(window);
                Assert.Equal("app", unrelated.Tag);
                var owned = markdown.GetVisualDescendants().OfType<Border>()
                    .Where(border => border.Classes.Any(name => name.StartsWith("strata-md-", StringComparison.Ordinal)))
                    .ToList();
                Assert.Contains(owned, border => border.Classes.Contains("strata-md-table-cell"));
                Assert.Contains(owned, border => border.Classes.Contains("strata-md-blockquote"));
                Assert.All(owned, border => Assert.Null(border.Tag));
                // Their own rules still apply.
                Assert.Equal(new Thickness(3, 0, 0, 0), FindBorder(markdown, "strata-md-blockquote").BorderThickness);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static StrataMarkdown CreateMarkdown(bool derived = false)
    {
        StrataMarkdown markdown = derived ? new DerivedMarkdown() : new StrataMarkdown();
        markdown.IsInline = true;
        markdown.StreamingRebuildThrottleMs = 0;
        markdown.Markdown = "> A styled quote\n\n| First | Second |\n| --- | --- |\n| One | Two |\n\n```csharp\nvar value = 1;\n```";
        return markdown;
    }

    private sealed class DerivedMarkdown : StrataMarkdown;

    private static Window CreateWindow(Control content, string theme)
    {
        var window = new Window
        {
            Width = 700,
            Height = 600,
            RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light,
            Template = new FuncControlTemplate<Window>((owner, scope) => new VisualLayerManager
            {
                EnableOverlayLayer = true,
                Child = new ContentPresenter
                {
                    Name = "PART_ContentPresenter",
                    [!ContentPresenter.ContentProperty] = new Binding(nameof(Window.Content)) { Source = owner },
                }.RegisterInNameScope(scope),
            }),
            Content = content,
        };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme.Tests/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml"),
        });
        window.Show();
        return window;
    }

    private static Border FindBorder(Control root, string className) =>
        root.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains(className));

    private static void AssertBrush(Window window, string key, IBrush? actual)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var expected));
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(expected).Color,
            Assert.IsAssignableFrom<ISolidColorBrush>(actual).Color);
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
