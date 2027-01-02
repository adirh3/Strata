using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Animation;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataComposerStyleScopeTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task MarkdownUsesTheEditableLayoutAndSelectionKeepsItsMetrics() => fixture.Dispatch(() =>
    {
        var composer = new StrataChatComposer { SendWithEnter = true };
        var window = Host(composer, true);
        try
        {
            var input = composer.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_Input");
            Assert.Null(input.FindDescendantOfType<ComposerTextPresenter>());
            composer.HighlightsMarkdown = true;
            Pump(window);
            var presenter = Assert.IsType<ComposerTextPresenter>(input.FindDescendantOfType<ComposerTextPresenter>());
            input.Focus();
            const string draft = "Please **review** the _new_ `index.ts` and ~~old~~ [docs](https://example.org).";
            window.KeyTextInput(draft);
            Pump(window);

            TextRunProperties Look(string word) => presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                .First(run => run.Text.Span.Contains(word, StringComparison.Ordinal)).Properties!;
            Assert.Equal(FontWeight.Bold, Look("review").Typeface.Weight);
            Assert.Equal(FontStyle.Italic, Look("new").Typeface.Style);
            Assert.Equal(TextDecorationLocation.Strikethrough, Assert.Single(Look("old").TextDecorations!).Location);
            Assert.Equal(TextDecorationLocation.Underline, Assert.Single(Look("docs").TextDecorations!).Location);
            AssertBrush(window, "Brush.TextLink", Look("docs").ForegroundBrush);
            Assert.NotEqual(presenter.FontFamily, Look("index").Typeface.FontFamily);
            Assert.NotNull(Look("index").BackgroundBrush);

            var before = presenter.TextLayout.HitTestTextPosition(draft.Length);
            input.SelectionStart = draft.IndexOf(']');
            input.SelectionEnd = draft.IndexOf("review", StringComparison.Ordinal);
            Pump(window);
            Assert.Equal("review** the _new_ `index.ts` and ~~old~~ [docs", input.SelectedText);
            Assert.Equal(before, presenter.TextLayout.HitTestTextPosition(draft.Length));
            Assert.Equal(FontWeight.Bold, Look("review").Typeface.Weight);
            Assert.Null(Look("index").BackgroundBrush);
            Assert.Same(input.SelectionForegroundBrush, Look("docs").ForegroundBrush);
            input.ClearSelection();
            window.RequestedThemeVariant = ThemeVariant.Light;
            Pump(window);
            AssertBrush(window, "Brush.TextLink", Look("docs").ForegroundBrush);

            string? sent = null;
            composer.SendRequested += (_, _) => sent = composer.PromptText;
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal(draft, sent);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("en", "Read ", "click")]
    [InlineData("he", "ראו ", "לחיצה")]
    public Task DraftLinksAreEditableAndRequireTheCommandModifier(string language, string prefix, string hint) =>
        fixture.Dispatch(async () =>
        {
            const string url = "https://example.org/wiki/A_(B)";
            var draft = $"{prefix}({url}).";
            var composer = new StrataChatComposer { HighlightsMarkdown = true };
            var window = Host(composer, false);
            var original = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                var input = composer.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_Input");
                var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                input.Focus();
                await window.Clipboard!.SetTextAsync(draft);
                window.KeyPressQwerty(PhysicalKey.V, command);
                window.KeyReleaseQwerty(PhysicalKey.V, command);
                Pump(window);
                Assert.Equal(draft, composer.PromptText);
                var presenter = input.FindDescendantOfType<ComposerTextPresenter>()!;
                Assert.Equal(language == "he" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, presenter.FlowDirection);
                var bounds = Assert.Single(presenter.TextLayout.HitTestTextRange(prefix.Length + 1, url.Length));
                Assert.Equal(url, presenter.LinkAt(bounds.Center)?.OriginalString);
                var punctuation = presenter.TextLayout.HitTestTextRange(draft.Length - 1, 1).Single().Center;
                Assert.Null(presenter.LinkAt(punctuation));

                var point = presenter.TranslatePoint(bounds.Center, window)!.Value;
                Assert.Same(presenter, window.InputHitTest(point));
                window.MouseMove(point);
                Pump(window);
                var tip = Assert.IsType<string>(ToolTip.GetTip(presenter));
                Assert.Contains(hint, tip);
                Assert.Contains("example.org", tip);
                var handled = false;
                presenter.AddHandler(InputElement.TappedEvent, (_, e) => handled = e.Handled,
                    RoutingStrategies.Bubble, handledEventsToo: true);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Assert.False(handled);
                Assert.InRange(input.CaretIndex, prefix.Length + 1, draft.Length - 2);
                var other = presenter.TranslatePoint(new Point(bounds.Left + 4, bounds.Center.Y), window)!.Value;
                window.MouseMove(other, command);
                window.MouseDown(other, MouseButton.Left, command);
                window.MouseUp(other, MouseButton.Left, command);
                Assert.True(handled);
                Assert.Equal(draft, composer.PromptText);
            }
            finally
            {
                CultureInfo.CurrentUICulture = original;
                window.Close();
            }
        });

    [Fact]
    public void UnderscorePrefixedFieldsDoNotConsumeLaterEmphasis()
    {
        const string text = """{"_index":"docs","_id":1,"_score":1,"_source":"_file_name_"}""";
        var italic = Assert.Single(ComposerMarkdown.Parse(text), part => part.Style == ComposerMarkdown.Format.Italic);
        Assert.Equal("file_name", text[italic.Start..italic.End]);
    }

    [Fact]
    public void CodeIsLiteralAndOnlyCompleteWebLinksAreActive()
    {
        const string text = "snake_case_here \\*plain\\* **unfinished\r\n" +
                            "`https://code.test` [no](file:///tmp/local) ![image](https://image.test)\r\n" +
                            "```cs\r\n**raw** https://fenced.test\r\n```\r\n" +
                            "**[docs](https://example.org/a_(b))** <https://other.test>.";
        var parts = ComposerMarkdown.Parse(text);
        var links = parts.Where(part => part.Style.HasFlag(ComposerMarkdown.Format.Link)).ToArray();
        Assert.Equal(["docs", "https://other.test"], links.Select(part => text[part.Start..part.End]));
        Assert.Equal("https://example.org/a_(b)", links[0].Target?.OriginalString);
        Assert.True(links[0].Style.HasFlag(ComposerMarkdown.Format.Bold));
        Assert.All(parts.Where(part => part.Start < text.IndexOf("[docs]", StringComparison.Ordinal) - 2),
            part => Assert.True(part.Target is null && part.Style is ComposerMarkdown.Format.Code or ComposerMarkdown.Format.Marker));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ComposerHelpersDoNotAttachToUnrelatedControls(bool dark) => fixture.Dispatch(() =>
    {
        var unrelated = new Border { Classes = { "add-menu-key", "autocomplete-item", "composer-chip" } };
        var label = new TextBlock { Classes = { "autocomplete-header" }, Text = "Outside" };
        unrelated.Child = label;
        var composer = new StrataChatComposer { ProjectName = "Project" };
        var window = Host(composer, dark, unrelated);
        try
        {
            Pump(window);
            Assert.Null(unrelated.Background);
            Assert.Null(unrelated.BorderBrush);
            Assert.Equal(default, unrelated.Padding);
            var project = composer.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "PART_ProjectChip");
            Assert.Equal(new Thickness(3, 3, 4, 3), project.Padding);
            AssertBrush(window, "Brush.ComposerChipFill", project.Background);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task LateChipsKeepTheirStylesAcrossThemeAndMobileChanges() => fixture.Dispatch(() =>
    {
        var skills = new ObservableCollection<StrataComposerChip>();
        var composer = new StrataChatComposer { ProjectName = "Project", SkillItems = skills };
        var window = Host(composer, false);
        try
        {
            Pump(window);
            skills.Add(new StrataComposerChip("Writer"));
            Pump(window);
            var skill = composer.GetVisualDescendants().OfType<Border>().Single(control => control.Classes.Contains("composer-skill-chip"));
            Assert.Equal(new Thickness(3, 3, 4, 3), skill.Padding);
            AssertBrush(window, "Brush.ComposerChipFill", skill.Background);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Pump(window);
            AssertBrush(window, "Brush.ComposerChipFill", skill.Background);
            composer.Classes.Add("mobile");
            Pump(window);
            var project = composer.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "PART_ProjectChip");
            Assert.Equal(new CornerRadius(16), project.CornerRadius);
            AssertBrush(window, "Brush.ComposerChipFill", skill.Background);
            composer.Classes.Remove("mobile");
            Pump(window);
            Assert.Equal(new CornerRadius(10), project.CornerRadius);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StopRingStaysVisibleWithoutPulsing(bool mobile) => fixture.Dispatch(() =>
    {
        var composer = new StrataChatComposer();
        if (mobile)
            composer.Classes.Add("mobile");
        var window = Host(composer, dark: true);
        try
        {
            var ring = composer.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_SendHalo");
            composer.IsBusy = true;
            Pump(window);
            Assert.True(ring.IsEffectivelyVisible);
            Assert.False(LifecycleOpacityPulse.GetIsActive(ring));

            composer.IsBusy = false;
            Pump(window);
            Assert.False(ring.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    });

    /// <summary>But for Stop, whose quiet disc a touch composer's own fill would swallow (ATouchComposersStopDiscStandsOut).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ATouchComposersSendButtonHasTheDesktopsLook(bool dark) => fixture.Dispatch(() =>
    {
        var composer = new StrataChatComposer();
        var window = Host(composer, dark);
        try
        {
            var send = composer.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_SendButton");
            var disc = send.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Surface");
            var ring = composer.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_SendHalo");
            Same("nothing to send");
            composer.PromptText = "Fix the parser";
            Same("something to send");
            composer.IsBusy = true;
            Same("stop, then send");
            composer.SteerWhileBusy = true;
            Same("steer");
            composer.PromptText = "";
            composer.IsBusy = false;
            composer.IsEditing = true;
            Same("update");

            void Same(string state)
            {
                composer.Classes.Remove("mobile");
                var desktop = Look();
                composer.Classes.Add("mobile");
                Assert.Equal((state, desktop), (state, Look()));
            }

            string Look()
            {
                Pump(window);
                var glyphs = send.GetVisualDescendants().OfType<Control>()
                    .Where(control => control.Name is { } name && name.StartsWith("PART_Orb", StringComparison.Ordinal) && control.IsEffectivelyVisible)
                    .Select(control => control.Name);
                return $"{string.Join(", ", glyphs)}; disc {Key(disc.Background)}, ink {Key(send.Foreground)}, ring {ring.IsVisible}, opacity {send.Opacity}, visible {send.IsVisible}";
            }

            string Key(IBrush? brush) => brush is ISolidColorBrush solid ? solid.Color.ToString()
                : string.Join(",", Assert.IsAssignableFrom<IGradientBrush>(brush).GradientStops.Select(stop => stop.Color));
        }
        finally { window.Close(); }
    });

    private static Window Host(StrataChatComposer composer, bool dark, Control? unrelated = null)
    {
        var window = new Window
        {
            Width = 760, Height = 460,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml"),
        });
        window.Content = unrelated is null ? composer : new StackPanel { Children = { unrelated, composer } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        composer.ApplyTemplate();
        Pump(window);
        return window;
    }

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
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
