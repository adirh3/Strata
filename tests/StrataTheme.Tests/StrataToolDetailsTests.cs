using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

/// <summary>
/// A tool step's opened details: parameters written as <c>**Key:** value</c> lines become an aligned
/// list of fields, anything else stays markdown, and a failed step's result reads as its error.
/// </summary>
[Collection("Avalonia UI")]
public sealed class StrataToolDetailsTests
{
    private readonly AvaloniaFixture _fixture;

    public StrataToolDetailsTests(AvaloniaFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void FieldLines_BecomeKeysAndValues_WithInlineCodeUnwrapped()
    {
        var fields = StrataToolDetails.ParseFields("**File:** `Program.cs`\n**Location:** `C:\\src`\n\n**Search query:** best OLED TV");

        Assert.NotNull(fields);
        Assert.Equal(
            new[] { ("File", "Program.cs"), ("Location", "C:\\src"), ("Search query", "best OLED TV") },
            fields!.Select(field => (field.Key, field.Value)));
    }

    [Theory]
    [InlineData("```powershell\ndotnet test\n```")]
    [InlineData("**Prompt:** inspect the fixture\nThen report back.")]
    [InlineData("Intent: Summarizing")]
    [InlineData("   ")]
    [InlineData(null)]
    public void AnythingButFieldLines_StaysMarkdown(string? text)
        => Assert.Null(StrataToolDetails.ParseFields(text));

    /// <summary>A step at work reports again and again. What a later update replaced is let go of, and none loses the size it had.</summary>
    [Fact]
    public async Task ReplacedProgressIsLetGoOf_AndTheTextFollowsItsSize()
    {
        await _fixture.Dispatch(async () =>
        {
            var details = new StrataToolDetails();
            var window = new Window { Width = 480, Height = 300, Content = details };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Show();
            var replaced = new List<WeakReference>();
            for (var update = 0; update < 5; update++)
                replaced.Add(ReportProgress(details, window, $"Indexing **{update}** of 400 files"));
            Assert.Equal(12.5, Progress(details).FontSize);

            // The renderer lets go a few frames later, and can still hold the one it drew last.
            bool AreAnyKept() => replaced.SkipLast(2).Any(static text => text.IsAlive);
            for (var frame = 0; frame < 50 && AreAnyKept(); frame++)
            {
                await Task.Delay(10);
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            Assert.False(AreAnyKept());

            window.Resources["Font.SizeWorkLabel"] = 16d;
            window.UpdateLayout();
            Assert.Equal(16, Progress(details).FontSize);
            window.Close();
        });

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference ReportProgress(StrataToolDetails details, Window window, string text)
        {
            details.Progress = text;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            return new WeakReference(Progress(details));
        }

        static StrataMarkdown Progress(StrataToolDetails details) => details.GetVisualDescendants().OfType<StrataMarkdown>().Single();
    }

    [Fact]
    public Task ToolDetailsHonorHostTemplateStylesAcrossExpansion() =>
        _fixture.Dispatch(() =>
        {
            var call = new StrataAiToolCall { ToolName = "Search" };
            var window = new Window { Width = 480, Height = 300 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Styles.Add(new Style(selector => selector.OfType<StrataAiToolCall>()
                .Template().OfType<StrataToolDetails>().Name("PART_Details"))
            {
                Setters = { new Setter(Visual.OpacityProperty, 0.6d) }
            });
            try
            {
                INameScope? scope = null;
                call.TemplateApplied += (_, args) =>
                {
                    if (ReferenceEquals(args.Source, call))
                        scope = args.NameScope;
                };
                window.Content = call;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var well = call.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Detail");
                call.InputParameters = "**Query:** First";

                call.IsExpanded = true;
                window.UpdateLayout();
                var scroll = Assert.IsType<ScrollViewer>(well.Child);
                var details = Assert.IsType<StrataToolDetails>(scroll.Content);
                Assert.Same(details, scope?.Find<StrataToolDetails>("PART_Details"));
                Assert.Equal(0.6, details.Opacity);
                Assert.Equal("**Query:** First", details.Parameters);
                Assert.True(well.IsVisible);

                call.IsExpanded = false;
                call.MoreInfo = "New result";
                Assert.False(well.IsVisible);
                call.IsExpanded = true;
                Assert.Same(scroll, well.Child);
                Assert.Equal("New result", details.Result);
            }
            finally { window.Close(); }
        });

    [Fact]
    public async Task OpenedDetails_ShowFieldsThenTheError_AndBuildOnlyWhileShown()
    {
        await _fixture.Dispatch(() =>
        {
            var details = new StrataToolDetails
            {
                Parameters = "**Search query:** Busy",
                Result = "The search service did not answer.",
                IsFailed = true,
            };
            Assert.Null(details.Child);
            // Folded away, like a closed step's well.
            var folded = new StrataToolDetails { Parameters = "**File:** a.txt" };
            var well = new Border { IsVisible = false, Child = folded };

            var window = new Window { Width = 480, Height = 300, Content = new StackPanel { Children = { details, well } } };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/Controls/StrataAiToolCall.axaml"),
            });
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var texts = details.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToList();
            Assert.Contains("Search query", texts);
            Assert.Contains("Busy", texts);
            Assert.Contains("The search service did not answer.", texts);
            Assert.Single(details.GetVisualDescendants().OfType<DockPanel>(), panel => panel.Classes.Contains("tool-detail-error"));
            Assert.Empty(details.GetVisualDescendants().OfType<StrataMarkdown>());
            Assert.Null(folded.Child);

            well.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("a.txt", folded.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));

            details.IsFailed = false;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(details.GetVisualDescendants().OfType<DockPanel>(), panel => panel.Classes.Contains("tool-detail-error"));

            details.Parameters = "```sql\nselect 1\n```";
            Dispatcher.UIThread.RunJobs();
            Assert.Single(details.GetVisualDescendants().OfType<StrataMarkdown>());

            window.Close();
            Dispatcher.UIThread.RunJobs();
        });
    }

    [Fact]
    public async Task Progress_RendersAndUpdatesMarkdown_WithoutReformattingResults()
    {
        await _fixture.Dispatch(() =>
        {
            const string progress = "## Searching **Microsoft 365**\n\n- Reading `mail`";
            const string result = "**Literal result** with `code`";
            var details = new StrataToolDetails
            {
                Parameters = "**Query:** project update",
                Progress = progress,
                Result = result,
                IsFailed = true,
            };
            Assert.Null(details.Child);
            var window = new Window { Width = 480, Height = 400, Content = details };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(progress, Assert.Single(details.GetVisualDescendants().OfType<StrataMarkdown>()).Markdown);
                Assert.Contains(details.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    text => text.Text == result);

                details.Progress += "\n- Finding documents";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(details.Progress, Assert.Single(details.GetVisualDescendants().OfType<StrataMarkdown>()).Markdown);

                details.Progress = null;
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(details.GetVisualDescendants().OfType<StrataMarkdown>());
                Assert.Contains(details.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    text => text.Text == result);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });
    }

    [Theory]
    [InlineData(FlowDirection.RightToLeft, "C:\\Projects\\Lumi (preview)", FlowDirection.LeftToRight)]
    [InlineData(FlowDirection.LeftToRight, "שלום System.Collections.Generic.Dictionary", FlowDirection.RightToLeft)]
    [InlineData(FlowDirection.LeftToRight, "مرحبا System.Collections.Generic.Dictionary", FlowDirection.RightToLeft)]
    public async Task FieldValuesAndResults_KeepTheirOwnWritingDirection(
        FlowDirection hostDirection, string value, FlowDirection expected)
    {
        await _fixture.Dispatch(() =>
        {
            var details = new StrataToolDetails
            {
                FlowDirection = hostDirection,
                Parameters = $"**Location:** {value}",
                Result = value,
                IsFailed = true,
            };
            var window = new Window { Width = 500, Height = 240, Content = details };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var blocks = details.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();

                Assert.Equal(2, blocks.Length);
                Assert.All(blocks, block =>
                {
                    Assert.Equal(value, block.Text);
                    Assert.Equal(expected, block.FlowDirection);
                    Assert.Equal(expected == FlowDirection.RightToLeft ? TextAlignment.Right : TextAlignment.Left,
                        block.TextAlignment);
                });
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ElapsedText_CountsFromItsStart_AndStaysEmptyForTheFirstSecond()
    {
        await _fixture.Dispatch(() =>
        {
            var elapsed = new StrataElapsedText();
            var window = new Window { Width = 200, Height = 100, Content = elapsed };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // Set once attached, so the readout is computed at once.
            elapsed.Since = DateTimeOffset.UtcNow.AddSeconds(-75);
            Assert.Equal("1m 15s", elapsed.Text);

            elapsed.Since = DateTimeOffset.UtcNow;
            Assert.Null(elapsed.Text);

            elapsed.Since = null;
            Assert.Null(elapsed.Text);

            window.Close();
            Dispatcher.UIThread.RunJobs();
        });
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(42, "42 ms")]
    [InlineData(999.4, "999 ms")]
    [InlineData(999.6, "1.0s")]
    [InlineData(1234, "1.2s")]
    [InlineData(59_960, "1m 00s")]
    [InlineData(64_000, "1m 04s")]
    public void Duration_ReadsInTheUnitItRoundsTo(double milliseconds, string expected)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, RunningElapsedClock.FormatDuration(milliseconds));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }
}
