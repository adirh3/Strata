using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataTerminalPreviewOutputTests
{
    private readonly AvaloniaFixture _fixture;

    public StrataTerminalPreviewOutputTests(AvaloniaFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>Unbounded, a console can't scroll to what a running command prints, so its latest lines are what shows.</summary>
    [Fact]
    public async Task AnUnboundedConsoleShowsARunningCommandsLatestLinesAndAllOfThemOnceItEnds()
    {
        await _fixture.Dispatch(() =>
        {
            var card = new StrataTerminalPreview
            {
                Command = "dotnet test",
                Output = "one\ntwo\n",
                IsExpanded = true,
                MaxOutputHeight = double.PositiveInfinity,
            };
            var window = new Window { Width = 400, Height = 800 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml"),
            });
            window.Content = new ScrollViewer { Content = card };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                card.ApplyTemplate();
                Dispatcher.UIThread.RunJobs();
                var shown = card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_OutputText");
                Assert.Equal("one\ntwo\n", shown.Text);

                card.Output = string.Concat(Enumerable.Range(1, 60).Select(line => $"line {line}\n"));
                Assert.Equal(
                    "[Earlier output omitted]\n" + string.Join('\n', Enumerable.Range(49, 12).Select(line => $"line {line}")),
                    shown.Text);

                card.Status = StrataAiToolCallStatus.Completed;
                Assert.Equal(card.Output, shown.Text);
                card.IsExpanded = true;
                var body = card.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_TerminalBody");
                body.Transitions = null;
                window.UpdateLayout();
                Assert.True(shown.Bounds.Height > 680);
                Assert.True(shown.TranslatePoint(new Point(0, shown.Bounds.Height), body)!.Value.Y <= body.Bounds.Height);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task AppliedTemplate_LargeOutput_RendersBoundedTailWithoutChangingOutput()
    {
        await _fixture.Dispatch(() =>
        {
            var output = string.Join(
                '\n',
                Enumerable.Range(0, 3_000).Select(i => $"{i:D4}: {new string('x', 100)}"));
            var card = new StrataTerminalPreview
            {
                Command = "long-running-command",
                Output = output,
                IsExpanded = true,
            };
            var window = new Window
            {
                Width = 640,
                Height = 400,
            };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/Controls/StrataTerminalPreview.axaml"),
            });
            window.Content = card;

            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                card.ApplyTemplate();
                Dispatcher.UIThread.RunJobs();

                var renderedOutput = card.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Single(control => control.Name == "PART_OutputText")
                    .Text;

                Assert.NotNull(renderedOutput);
                Assert.True(renderedOutput.Length <= 8_192);
                Assert.StartsWith("[Earlier output omitted]\n", renderedOutput);
                Assert.EndsWith(output[^2_048..], renderedOutput);
                Assert.Equal(output, card.Output);

                var updatedOutput = output + "\nfinal live update";
                card.Output = updatedOutput;
                Dispatcher.UIThread.RunJobs();

                Assert.NotNull(renderedOutput = card.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Single(control => control.Name == "PART_OutputText")
                    .Text);
                Assert.True(renderedOutput.Length <= 8_192);
                Assert.EndsWith("final live update", renderedOutput);
                Assert.Equal(updatedOutput, card.Output);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task RtlTerminal_KeepsItsCommandAndOutputLeftToRight()
    {
        await _fixture.Dispatch(() =>
        {
            var card = new StrataTerminalPreview
            {
                FlowDirection = FlowDirection.RightToLeft,
                Command = "dotnet run --project Lumi.csproj",
                Output = "C:\\Projects\\Lumi (preview)\nConsole.WriteLine(\"שלום\");",
                IsExpanded = true,
            };
            var window = new Window { Width = 600, Height = 300 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/Controls/StrataTerminalPreview.axaml"),
            });
            window.Content = card;
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                card.ApplyTemplate();
                Dispatcher.UIThread.RunJobs();
                var body = card.GetVisualDescendants().OfType<Border>()
                    .Single(control => control.Name == "PART_TerminalBody");
                Assert.Equal(FlowDirection.RightToLeft, card.FlowDirection);
                Assert.All(body.GetVisualDescendants().OfType<TextBlock>(),
                    block => Assert.Equal(FlowDirection.LeftToRight, block.FlowDirection));
                Assert.Equal(FlowDirection.LeftToRight, card.GetVisualDescendants().OfType<TextBlock>()
                    .Single(control => control.Name == "PART_CommandText").FlowDirection);
                Assert.Equal(card.Output, card.GetVisualDescendants().OfType<TextBlock>()
                    .Single(control => control.Name == "PART_OutputText").Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void BuildOutputPreview_SmallOutput_IsUnchanged()
    {
        const string output = "line one\nline two";

        Assert.Same(output, StrataTerminalPreview.BuildOutputPreview(output));
    }

    [Fact]
    public void BuildOutputPreview_TruncationBoundary_DoesNotSplitSurrogatePair()
    {
        var tailLength =
            StrataTerminalPreview.MaxRenderedOutputLength -
            StrataTerminalPreview.TruncatedOutputPrefix.Length;
        var output = new string('x', tailLength + 100).ToCharArray();
        output[99] = '\uD83D';
        output[100] = '\uDE80';

        var preview = StrataTerminalPreview.BuildOutputPreview(new string(output));

        Assert.True(preview.Length <= StrataTerminalPreview.MaxRenderedOutputLength);
        Assert.StartsWith(StrataTerminalPreview.TruncatedOutputPrefix, preview);
        Assert.False(char.IsSurrogate(preview[StrataTerminalPreview.TruncatedOutputPrefix.Length]));
    }
}
