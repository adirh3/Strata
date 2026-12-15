using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataMarkdownLinkCardTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task RestingOnALink_LightsItUpAndShowsWhereItLeads_ThenLeavingPutsTheCardAway() => fixture.Dispatch(async () =>
    {
        var picture = Path.Combine(Path.GetTempPath(), $"strata-link-card-{Guid.NewGuid():N}.png");
        SavePicture(picture);
        var showedPreviews = StrataInteractiveBlock.ShowsLinkPreviews;
        StrataInteractiveBlock.ShowsLinkPreviews = true;
        StrataMarkdown.LinkPreviewPageReader = page => Task.FromResult<LinkPreview?>(new LinkPreview(
            "Avalonia UI documentation",
            "Build cross-platform apps with .NET: controls, styling, data binding and everything else in one place.",
            "Avalonia Docs", picture, null));

        var markdown = new StrataMarkdown { Markdown = "Start with the [Avalonia docs](https://docs.avaloniaui.net/) and read on." };
        var window = new Window { Width = 620, Height = 460, RequestedThemeVariant = ThemeVariant.Dark, Padding = new Thickness(24) };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        window.Content = markdown;
        try
        {
            window.Show();
            await SettleAsync(200);

            var text = markdown.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(block => block.Inlines?.OfType<Run>().Any(run => markdown.GetLinkTarget(run) is not null) == true);
            var link = text.Inlines!.OfType<Run>().Single(run => markdown.GetLinkTarget(run) is not null);
            var hit = markdown.HitTestLink(text, new Point(text.Padding.Left + 1, text.Bounds.Height / 2));
            Assert.Null(hit);
            var linkPoint = text.TranslatePoint(LinkCenter(text, "Start with the ".Length, "Avalonia docs".Length), window)!.Value;
            Assert.Same(link, markdown.HitTestLink(text, window.TranslatePoint(linkPoint, text)!.Value)?.Run);
            var under = window.InputHitTest(linkPoint) as Visual;
            Assert.Same(text, under);

            window.MouseMove(linkPoint);
            await SettleAsync(80);
            var layer = Assert.IsType<StrataMarkdown.InlineCodeLayer>(text.GetVisualParent());
            Assert.Same(link, layer.HoveredLink);
            Assert.DoesNotContain(markdown.GetLogicalChildren().OfType<Popup>(), popup => popup.IsOpen);

            await SettleAsync(700);
            var card = markdown.GetLogicalChildren().OfType<Popup>().Single();
            Assert.True(card.IsOpen);
            Assert.Equal(new CornerRadius(12), Assert.IsType<Border>(card.Child).CornerRadius);
            var shown = card.Child!.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text).ToList();
            Assert.Contains("Avalonia UI documentation", shown);
            Assert.Contains("Avalonia Docs", shown);
            Assert.Contains("https://docs.avaloniaui.net/", shown);

            window.MouseMove(new Point(4, window.Bounds.Height - 4));
            await SettleAsync(600);
            Assert.False(card.IsOpen);
            Assert.Null(layer.HoveredLink);
        }
        finally
        {
            window.Close();
            StrataMarkdown.LinkPreviewPageReader = null;
            StrataInteractiveBlock.ShowsLinkPreviews = showedPreviews;
            File.Delete(picture);
        }
    });

    [Fact]
    public Task AnAppsOwnLink_IsAChipWithTheAppsCard_AndOpensInTheApp() => fixture.Dispatch(async () =>
    {
        var handler = new TestAppLinks();
        StrataMarkdown.AppLinkHandler = handler;
        var markdown = new StrataMarkdown
        {
            Markdown = "We settled it in [Trip plan](test-app://chat/1) and [1](test-app://chat/2), see [docs](https://docs.avaloniaui.net/).",
        };
        var window = new Window { Width = 620, Height = 460, RequestedThemeVariant = ThemeVariant.Dark, Padding = new Thickness(24) };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        window.Content = markdown;
        try
        {
            window.Show();
            await SettleAsync(200);

            var text = markdown.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(block => block.Inlines?.OfType<StrataMarkdown.AppLinkRun>().Any() == true);
            var chips = text.Inlines!.OfType<StrataMarkdown.AppLinkRun>().ToList();
            Assert.Equal(["Trip plan", "1"], chips.Select(chip => chip.Label));
            Assert.All(chips, chip => Assert.NotNull(chip.Icon));
            Assert.Equal("test-app://chat/1", markdown.GetLinkTarget(chips[0]));
            Assert.True(markdown.CanOpenLink("test-app://chat/1"));
            Assert.DoesNotContain(text.Inlines!, inline => inline is StrataMarkdown.CitationRun);
            Assert.Contains(text.Inlines!.OfType<Run>(), run => markdown.GetLinkTarget(run) == "https://docs.avaloniaui.net/"
                                                               && run is not StrataMarkdown.AppLinkRun);
            Assert.Equal("Trip plan", StrataTextSelection.CleanSelectionText(chips[0].Text!));

            var start = text.Inlines!.TakeWhile(inline => !ReferenceEquals(inline, chips[0])).Sum(inline => (inline as Run)?.Text?.Length ?? 0);
            var chipPoint = text.TranslatePoint(LinkCenter(text, start + 8, 4), window)!.Value;
            window.MouseMove(chipPoint);
            await SettleAsync(700);
            var card = markdown.GetLogicalChildren().OfType<Popup>().Single();
            Assert.True(card.IsOpen);
            var shown = card.Child!.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text).ToList();
            Assert.Contains("Card for test-app://chat/1", shown);

            // A click on the card opens the link in the app and puts the card away.
            var cardText = card.Child!.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "Card for test-app://chat/1");
            var pointer = new PointerEventArgs(InputElement.PointerMovedEvent, cardText, new Pointer(0, PointerType.Mouse, true),
                window, default, 0, new PointerPointProperties(), KeyModifiers.None);
            cardText.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, pointer));
            await SettleAsync(80);
            Assert.Equal(["test-app://chat/1"], handler.Opened);
            Assert.False(card.IsOpen);

            // So does a click on the chip itself.
            window.MouseDown(chipPoint, MouseButton.Left);
            window.MouseUp(chipPoint, MouseButton.Left);
            await SettleAsync(80);
            Assert.Equal(["test-app://chat/1", "test-app://chat/1"], handler.Opened);
        }
        finally
        {
            window.Close();
            StrataMarkdown.AppLinkHandler = null;
        }
    });

    private sealed class TestAppLinks : StrataAppLinkHandler
    {
        public List<string> Opened { get; } = [];

        public override bool Handles(string target) => target.StartsWith("test-app://", StringComparison.Ordinal);

        public override Geometry? GetIcon(string target) => StrataIcons.Chat;

        public override Control? CreateCard(string target, StrataMarkdown source) =>
            new Border { Padding = new Thickness(14), Child = new TextBlock { Text = "Card for " + target } };

        public override void Open(string target, StrataMarkdown source) => Opened.Add(target);
    }

    private static Point LinkCenter(SelectableTextBlock text, int start, int length)
    {
        var rect = text.TextLayout.HitTestTextRange(start, length).First();
        return rect.Center + new Vector(text.Padding.Left, text.Padding.Top);
    }

    private static void SavePicture(string path)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(680, 340));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#7C5CFF"), 0), new GradientStop(Color.Parse("#1FB6FF"), 1) },
            }, new Rect(0, 0, 680, 340));
        }
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
    }

    private static async Task SettleAsync(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(16);
        }
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
}
