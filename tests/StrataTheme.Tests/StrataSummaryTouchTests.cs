using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataSummaryTouchTests(AvaloniaFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SummaryWaitsForATapAndDoesNotExpandDuringAScrollGesture(bool turnSummary) =>
        fixture.Dispatch(() =>
        {
            Control summary = turnSummary
                ? new StrataTurnSummary { Label = "Finished work", Content = "Details" }
                : new StrataCard { Header = "Summary", Summary = "A short summary", Detail = "Details" };
            var window = new Window { Width = 360, Height = 700 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Content = new StackPanel { Margin = new Thickness(16, 100), Children = { summary } };
            try
            {
                window.Show();
                summary.ApplyTemplate();
                Dispatcher.UIThread.RunJobs();
                var target = turnSummary
                    ? summary.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Header")
                    : summary;
                var point = target.TranslatePoint(new Point(25, 12), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                Assert.False(IsExpanded());
                window.MouseMove(point + new Point(0, 50), RawInputModifiers.LeftMouseButton);
                window.MouseUp(point + new Point(0, 50), MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.False(IsExpanded());

                window.MouseDown(point, MouseButton.Left);
                Assert.False(IsExpanded());
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.True(IsExpanded());

                summary.Focus();
                window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                Assert.False(IsExpanded());
            }
            finally { window.Close(); }

            bool IsExpanded() => summary is StrataCard card ? card.IsExpanded : ((StrataTurnSummary)summary).IsExpanded;
        });

    /// <summary>
    /// A step's chip, its row and a command's row open as soon as the mouse presses them, but a finger may be
    /// starting a scroll there, so they wait for it to lift.
    /// </summary>
    [Theory]
    [InlineData("chip")]
    [InlineData("row")]
    [InlineData("command")]
    public Task AFingerOpensAStepOnceItLiftsAndAScrollLeavesItClosed(string kind) =>
        fixture.Dispatch(() =>
        {
            Control step = kind switch
            {
                "chip" => new StrataThink { Label = "Reading file", Content = "Details" },
                "row" => new StrataAiToolCall { ToolName = "Reading file", InputParameters = "**File:** notes.md" },
                _ => new StrataTerminalPreview { ToolName = "Run the tests", Command = "dotnet test", IsExpanded = false },
            };
            var window = new Window { Width = 360, Height = 700 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Content = new StackPanel { Margin = new Thickness(16, 100), Children = { step } };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var header = step.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Header");
                var point = header.TranslatePoint(new Point(25, 12), window)!.Value;

                var scroll = window.TouchBegin(point);
                window.TouchMove(scroll, point + new Point(0, 50));
                window.TouchEnd(scroll, point + new Point(0, 50));
                Dispatcher.UIThread.RunJobs();
                Assert.False(IsExpanded());

                var tap = window.TouchBegin(point);
                Assert.False(IsExpanded());
                window.TouchEnd(tap, point);
                Dispatcher.UIThread.RunJobs();
                Assert.True(IsExpanded());

                window.MouseDown(point, MouseButton.Left);
                Assert.False(IsExpanded());
                window.MouseUp(point, MouseButton.Left);
                Assert.False(IsExpanded());
            }
            finally { window.Close(); }

            bool IsExpanded() => step switch
            {
                StrataThink chip => chip.IsExpanded,
                StrataAiToolCall row => row.IsExpanded,
                _ => ((StrataTerminalPreview)step).IsExpanded,
            };
        });

    /// <summary>
    /// The detail of a step's chip gives way first and then its name, so neither runs off a narrow screen or takes the
    /// chevron along. Where the name fits it isn't trimmed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AChipWithALongNameStaysWithinANarrowScreen(bool isExpanded) =>
        fixture.Dispatch(() =>
        {
            var chip = new StrataThink
            {
                Label = "Generate a random number", Meta = "Get-Random -Minimum 1000 -Maximum 9999 · 358 ms",
                Icon = StrataIcons.Terminal, Content = "Details", MaxWidth = 760, IsExpanded = isExpanded
            };
            var window = new Window { Width = 300, Height = 700 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Content = new StackPanel { Margin = new Thickness(16, 100), Children = { chip } };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(IsLabelTrimmed());
                var pill = Part<Border>("PART_Pill");
                var chevron = Part<StrataLineIcon>("PART_ExpandIcon");
                Assert.InRange(Right(chevron), 0, pill.Bounds.Width);
                Assert.InRange(Right(Part<TextBlock>("PART_LabelText")), 0, Right(chevron) - chevron.Bounds.Width);

                window.Width = 900;
                Dispatcher.UIThread.RunJobs();
                Assert.False(IsLabelTrimmed());
            }
            finally { window.Close(); }

            T Part<T>(string name) where T : Control => chip.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);
            bool IsLabelTrimmed() => Part<TextBlock>("PART_LabelText").TextLayout.TextLines[0].HasCollapsed;
            double Right(Control part) => part.TranslatePoint(new Point(part.Bounds.Width, 0), Part<Border>("PART_Pill"))!.Value.X;
        });

    /// <summary>A page put away keeps its chips, and one whose name grew meanwhile has room for it once the page is back.</summary>
    [Fact]
    public Task AChipThatChangedWhileItsPageWasAwayShowsItsWholeName() =>
        fixture.Dispatch(() =>
        {
            var chip = new StrataThink { Label = "Search", Icon = StrataIcons.Search, Content = "Details", MaxWidth = 760 };
            var page = new StackPanel { Margin = new Thickness(16, 100), Children = { chip } };
            var window = new Window { Width = 900, Height = 700 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Content = page;
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var pill = Part<Border>("PART_Pill");
                // Its width would otherwise still be on its way.
                pill.Transitions = null;
                window.Content = null;
                Dispatcher.UIThread.RunJobs();
                chip.Label = "Searched the repository";

                window.Content = page;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.False(Part<TextBlock>("PART_LabelText").TextLayout.TextLines[0].HasCollapsed);
                var chevron = Part<StrataLineIcon>("PART_ExpandIcon");
                Assert.InRange(chevron.TranslatePoint(new Point(chevron.Bounds.Width, 0), pill)!.Value.X, 1, pill.Bounds.Width);
            }
            finally { window.Close(); }

            T Part<T>(string name) where T : Control => chip.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);
        });

    /// <summary>A card at work or opened from it has room for a longer name than a chip, and shows all of it.</summary>
    [Fact]
    public Task ACardAtWorkShowsItsWholeName() =>
        fixture.Dispatch(() =>
        {
            var card = new StrataThink
            {
                Label = "Checking every one of the forty-two files", Meta = "1/2 done", Icon = StrataIcons.Terminal,
                PreviewContent = "Now", Content = "Details", MaxWidth = 760, ActivityRevealDelay = TimeSpan.Zero
            };
            var window = new Window { Width = 900, Height = 700 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Content = new StackPanel { Margin = new Thickness(16, 100), Children = { card } };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                card.IsActive = true;
                // Its width would otherwise still be on its way.
                card.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_Pill").Transitions = null;
                var label = card.GetVisualDescendants().OfType<TextBlock>().Single(part => part.Name == "PART_LabelText");
                foreach (var isExpanded in new[] { false, true })
                {
                    card.IsExpanded = isExpanded;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Assert.False(label.TextLayout.TextLines[0].HasCollapsed);
                    Assert.True(label.Bounds.Width > 360, $"The name has {label.Bounds.Width:0} px.");
                }
            }
            finally { window.Close(); }
        });
}