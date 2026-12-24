using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataTextSelectionScopeTests(AvaloniaFixture fixture)
{
    [Fact]
    public async Task StandaloneScope_RespectsAnExplicitOptOut()
    {
        await fixture.Dispatch(async () =>
        {
            var markdown = new StrataMarkdown { Markdown = "**Native** selection", IsInline = true };
            StrataTextSelection.SetIsSelectionScope(markdown, false);
            var window = Show(markdown);
            try
            {
                await Task.Delay(80);
                Dispatcher.UIThread.RunJobs();
                var text = Assert.Single(markdown.GetVisualDescendants().OfType<SelectableTextBlock>());
                text.Focus();
                text.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = Key.A, KeyModifiers = CommandModifier
                });
                Assert.False(StrataTextSelection.GetIsSelectionScope(markdown));
                Assert.Null(ExistingScope(markdown));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ClickingButtonContent_DoesNotInitializeTranscriptSelection()
    {
        await fixture.Dispatch(() =>
        {
            var label = new SelectableTextBlock { Text = "An interactive card" };
            var root = new StackPanel { Children = { new Button { Content = label } } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                var pointer = NewPointer();
                label.RaiseEvent(new PointerPressedEventArgs(label, pointer, window, PointAt(window, label, 2), 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                    KeyModifiers.None));
                Assert.Null(ExistingScope(root));
                Release(window, pointer, label, PointAt(window, label, 2));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(Key.A)]
    [InlineData(Key.C)]
    public async Task EditableCommands_DoNotInitializeTranscriptSelection(Key key)
    {
        await fixture.Dispatch(async () =>
        {
            var input = new TextBox { Text = "draft" };
            var root = new StackPanel { Children = { input, new SelectableTextBlock { Text = "Transcript" } } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                input.Focus();
                input.SelectionStart = 0;
                input.SelectionEnd = 5;
                input.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = CommandModifier
                });
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Null(ExistingScope(root));
                Assert.Equal("draft", input.SelectedText);
                if (key == Key.C)
                    Assert.Equal("draft", await window.Clipboard!.TryGetTextAsync());
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScopeState_IsLazyAndSharedByTheOutermostOwner(bool transcript)
    {
        await fixture.Dispatch(async () =>
        {
            var markdown = new StrataMarkdown { Markdown = "**Lazy** selection", IsInline = true };
            var message = new StrataChatMessage { Content = markdown };
            Control host = message;
            if (transcript)
            {
                host = new StackPanel { Children = { message } };
                StrataTextSelection.SetIsSelectionScope(host, true);
            }
            var window = Show(host);
            try
            {
                await Task.Delay(80);
                Dispatcher.UIThread.RunJobs();
                Assert.Null(ExistingScope(host));
                Assert.Null(ExistingScope(message));
                Assert.Null(ExistingScope(markdown));
                Assert.False(StrataTextSelection.HasActiveSelection(host));
                Assert.False(StrataTextSelection.ContainsSelection(message));
                Assert.Null(StrataTextSelection.GetSelectedText(message));
                Assert.Null(ExistingScope(host));

                var text = Assert.Single(markdown.GetVisualDescendants().OfType<SelectableTextBlock>());
                text.Focus();
                text.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
                Assert.Null(ExistingScope(host));

                text.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = Key.A, KeyModifiers = CommandModifier
                });
                var scope = ExistingScope(host);
                Assert.NotNull(scope);
                Assert.Null(ExistingScope(markdown));
                if (transcript)
                    Assert.Null(ExistingScope(message));
                Assert.Equal("Lazy selection", StrataTextSelection.GetSelectedText(message));
                // A keyboard selection never requests a drag-scroll frame.
                Assert.False(Assert.IsType<bool>(scope.GetType().GetField("_frameQueued",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scope)));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(FlowDirection.LeftToRight, false)]
    [InlineData(FlowDirection.LeftToRight, true)]
    [InlineData(FlowDirection.RightToLeft, false)]
    [InlineData(FlowDirection.RightToLeft, true)]
    public async Task Drag_InRtlParagraph_TracksTheRenderedGlyphs(FlowDirection hostDirection, bool reverse)
    {
        await fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown
            {
                Markdown = "אחד שני שלישי רביעי", IsInline = true, StreamingRebuildThrottleMs = 0
            };
            var below = new SelectableTextBlock { Text = "The paragraph below must not be selected." };
            var root = new StackPanel { FlowDirection = hostDirection, Children = { markdown, below } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                var text = Assert.Single(markdown.GetVisualDescendants().OfType<SelectableTextBlock>());
                Assert.Equal(FlowDirection.RightToLeft, text.FlowDirection);
                var start = GlyphEdgeAt(window, text, 4, rtl: true);
                var end = GlyphEdgeAt(window, text, 6, rtl: true, trailing: true);
                DragPointer(window, text, reverse ? end : start, reverse ? start : end);

                Assert.Equal("שני", text.SelectedText);
                Assert.True(string.IsNullOrEmpty(below.SelectedText), below.SelectedText);
                Assert.Equal("שני", StrataTextSelection.GetSelectedText(root));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(FlowDirection.LeftToRight, false)]
    [InlineData(FlowDirection.LeftToRight, true)]
    [InlineData(FlowDirection.RightToLeft, false)]
    [InlineData(FlowDirection.RightToLeft, true)]
    public async Task Drag_AcrossOppositeDirectionParagraphs_TracksEachEndpoint(
        FlowDirection hostDirection, bool reverse)
    {
        await fixture.Dispatch(() =>
        {
            var first = new StrataMarkdown
            {
                Markdown = "אחד שני שלישי רביעי", IsInline = true, StreamingRebuildThrottleMs = 0
            };
            var last = new StrataMarkdown
            {
                Markdown = "Alpha bravo", IsInline = true, StreamingRebuildThrottleMs = 0
            };
            var root = new StackPanel { FlowDirection = hostDirection, Spacing = 12, Children = { first, last } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                var firstText = Assert.Single(first.GetVisualDescendants().OfType<SelectableTextBlock>());
                var lastText = Assert.Single(last.GetVisualDescendants().OfType<SelectableTextBlock>());
                var start = GlyphEdgeAt(window, firstText, 8, rtl: true);
                var end = GlyphEdgeAt(window, lastText, 4, rtl: false, trailing: true);
                DragPointer(window, reverse ? lastText : firstText, reverse ? end : start, reverse ? start : end);

                Assert.Equal("שלישי רביעי", firstText.SelectedText);
                Assert.Equal("Alpha", lastText.SelectedText);
                Assert.Equal("שלישי רביעי\n\nAlpha", StrataTextSelection.GetSelectedText(root));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Drag_SelectsAcrossTextCodeAndText_InEitherDirection(bool reverse)
    {
        await fixture.Dispatch(() =>
        {
            var first = new SelectableTextBlock { Text = "Alpha bravo" };
            var code = new StrataCodeBlock { Text = "Console.WriteLine(1);", Language = "csharp" };
            var last = new SelectableTextBlock { Text = "Charlie delta" };
            var message = new StrataChatMessage
            {
                Content = new StackPanel { Spacing = 12, Children = { first, code, last } }
            };
            var window = Show(message);
            try
            {
                if (reverse)
                    Drag(window, last, 7, first, 6);
                else
                    Drag(window, first, 6, last, 7);

                Assert.Equal("bravo", first.SelectedText);
                Assert.Equal("Console.WriteLine(1);",
                    Assert.Single(code.GetVisualDescendants().OfType<SelectableTextBlock>()).SelectedText);
                Assert.Equal("Charlie", last.SelectedText);
                Assert.Equal("bravo\n\nConsole.WriteLine(1);\n\nCharlie",
                    ChatContentExtractor.ExtractSelectedText(message.Content));
                Assert.Contains("```csharp\nConsole.WriteLine(1);\n```",
                    ChatClipboardData.SelectionMarkdown(StrataTextSelection.GetSelection(message)));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(FlowDirection.LeftToRight)]
    [InlineData(FlowDirection.RightToLeft)]
    public async Task Drag_PastClippedContent_EndsInTheVisibleParagraph(FlowDirection direction)
    {
        await fixture.Dispatch(() =>
        {
            var first = new SelectableTextBlock { Text = "Alpha bravo" };
            var hidden = new SelectableTextBlock { Text = "Clipped text overlaps the next paragraph", Height = 40 };
            var last = new SelectableTextBlock { Text = "Charlie delta", Height = 40 };
            var clipped = new Border
            {
                Height = 40,
                ClipToBounds = true,
                Child = new StackPanel
                {
                    Children = { new SelectableTextBlock { Text = "Visible inset", Height = 40 }, hidden }
                }
            };
            var root = new StackPanel { FlowDirection = direction, Children = { first, clipped, last } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                Assert.Equal(hidden.TranslatePoint(default, root)!.Value.Y, last.TranslatePoint(default, root)!.Value.Y);
                Drag(window, first, 6, last, 7);
                Assert.Equal("bravo", first.SelectedText);
                Assert.Equal("Charlie", last.SelectedText);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(FlowDirection.LeftToRight, 1)]
    [InlineData(FlowDirection.RightToLeft, 1)]
    [InlineData(FlowDirection.LeftToRight, 1.25)]
    [InlineData(FlowDirection.RightToLeft, 1.25)]
    public async Task Drag_InRtlTableCell_DoesNotSelectAdjacentCells(FlowDirection hostDirection, double scale)
    {
        await fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown
            {
                Markdown = "| שם | ערך |\n| --- | --- |\n| אחד שני שלישי | תוכן סמוך |",
                FlowDirection = hostDirection, IsInline = true, StreamingRebuildThrottleMs = 0,
                Width = 480, RenderTransform = new ScaleTransform(scale, scale),
                RenderTransformOrigin = RelativePoint.TopLeft
            };
            var root = new StackPanel { Children = { markdown } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                var blocks = markdown.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
                var text = Assert.Single(blocks, block => (block.Inlines?.Text ?? block.Text) == "אחד שני שלישי");
                var start = GlyphEdgeAt(window, text, 4, rtl: true);
                var end = GlyphEdgeAt(window, text, 6, rtl: true, trailing: true);
                DragPointer(window, text, start, end);

                Assert.Equal("שני", text.SelectedText);
                Assert.All(blocks.Where(block => !ReferenceEquals(block, text)),
                    block => Assert.True(string.IsNullOrEmpty(block.SelectedText), block.SelectedText));
                Assert.Equal("שני", StrataTextSelection.GetSelectedText(markdown));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("# Keep the hash")]
    [InlineData("~~Keep the tildes~~")]
    public async Task CopyingLiteralText_PreservesMarkdownCharacters(string text)
    {
        await fixture.Dispatch(() =>
        {
            var block = new SelectableTextBlock { Text = text };
            var markdown = ChatClipboardData.SelectionMarkdown([new(block, 0, text.Length)]);
            using var data = ChatClipboardData.CreateRichText(markdown);
            Assert.Equal(text, Assert.Single(data.Items).TryGetRaw(DataFormat.Text));
        });
    }

    [Fact]
    public async Task Drag_CrossesMessageBoundaries_AndSelectAllStaysWithinTheFocusedMessage()
    {
        await fixture.Dispatch(() =>
        {
            var first = new SelectableTextBlock { Text = "Alpha bravo" };
            var second = new SelectableTextBlock { Text = "Charlie delta" };
            var firstMessage = new StrataChatMessage { Content = first };
            var secondMessage = new StrataChatMessage { Content = second };
            var root = new StackPanel { Spacing = 12, Children = { firstMessage, secondMessage } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                Drag(window, first, 6, second, 7);
                Assert.NotNull(ExistingScope(root));
                Assert.Null(ExistingScope(firstMessage));
                Assert.Null(ExistingScope(secondMessage));
                Assert.Equal("bravo\n\nCharlie", StrataTextSelection.GetSelectedText(secondMessage));

                first.Focus();
                first.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = Key.A, KeyModifiers = CommandModifier
                });
                Assert.Equal(first.Text, first.SelectedText);
                Assert.True(string.IsNullOrEmpty(second.SelectedText));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task RightPress_AndFocusChange_PreserveAllHighlights()
    {
        await fixture.Dispatch(() =>
        {
            var first = new SelectableTextBlock { Text = "Alpha bravo" };
            var last = new SelectableTextBlock { Text = "Charlie delta" };
            var message = new StrataChatMessage
            {
                Content = new StackPanel { Spacing = 12, Children = { first, last } }
            };
            var window = Show(message);
            try
            {
                Drag(window, first, 6, last, 7);
                var pointer = NewPointer();
                var press = new PointerPressedEventArgs(last, pointer, window, PointAt(window, last, 3), 3,
                    new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed),
                    KeyModifiers.None);
                last.RaiseEvent(press);
                Assert.True(press.Handled);
                message.Focus();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("bravo", first.SelectedText);
                Assert.Equal("Charlie", last.SelectedText);
                Assert.Equal("bravo\n\nCharlie", StrataTextSelection.GetSelectedText(message));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task KeyboardCopy_CopiesTheWholeRange_WithHtmlAndReadableText()
    {
        await fixture.Dispatch(async () =>
        {
            var first = new SelectableTextBlock { Text = "Alpha bravo" };
            var last = new SelectableTextBlock { Text = "Charlie delta" };
            var root = new StackPanel { Spacing = 12, Children = { first, last } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                Drag(window, first, 6, last, 7);
                first.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, KeyModifiers = CommandModifier
                });
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Equal("bravo\n\nCharlie", await window.Clipboard!.TryGetTextAsync());
                using var data = await window.Clipboard.TryGetDataAsync();
                Assert.Contains(data!.Formats, format => format.Identifier == "text/html");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task StandaloneMarkdown_SelectionKeepsEmphasisLinksAndCode()
    {
        await fixture.Dispatch(async () =>
        {
            var markdown = new StrataMarkdown
            {
                Markdown = "Before **bold** [link](https://example.com).\n\n```csharp\nvar value = 1;\n```\n\nAfter",
                IsInline = true
            };
            var window = Show(markdown);
            try
            {
                await Task.Delay(80);
                Dispatcher.UIThread.RunJobs();
                Assert.Null(ExistingScope(markdown));
                StrataTextSelection.SelectAll(markdown);
                Assert.NotNull(ExistingScope(markdown));
                var selected = ChatClipboardData.SelectionMarkdown(StrataTextSelection.GetSelection(markdown));
                Assert.Contains("**bold**", selected);
                Assert.Contains("[link](https://example.com)", selected);
                Assert.Contains("```csharp\nvar value = 1;\n```", selected);
                Assert.DoesNotContain('\u2005', selected);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ShiftClick_ExtendsTheExistingRange_AndEscapeClearsIt()
    {
        await fixture.Dispatch(() =>
        {
            var first = new SelectableTextBlock { Text = "Alpha bravo" };
            var last = new SelectableTextBlock { Text = "Charlie delta" };
            var root = new StackPanel { Spacing = 12, Children = { first, last } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                Drag(window, first, 6, first, 8);
                var pointer = NewPointer();
                last.RaiseEvent(new PointerPressedEventArgs(last, pointer, window, PointAt(window, last, 7), 3,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                    KeyModifiers.Shift));
                Release(window, pointer, last, PointAt(window, last, 7));
                Assert.Equal("bravo\n\nCharlie", StrataTextSelection.GetSelectedText(root));

                first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Assert.Null(StrataTextSelection.GetSelectedText(root));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task SelectingAcrossWidgets_ExportsTheirContentInsteadOfOmittingIt()
    {
        await fixture.Dispatch(async () =>
        {
            var markdown = new StrataMarkdown
            {
                Markdown = """
                    Before.

                    ```chart
                    {"type":"bar","labels":["One","Two"],"series":[{"name":"Values","values":[12,20]}]}
                    ```

                    ```card
                    {"header":"Included card","summary":"Summary","detail":"Collapsed detail."}
                    ```

                    After.
                    """,
                IsInline = true
            };
            var window = Show(markdown);
            try
            {
                await Task.Delay(80);
                Dispatcher.UIThread.RunJobs();
                StrataTextSelection.SelectAll(markdown);
                var selected = ChatClipboardData.SelectionMarkdown(StrataTextSelection.GetSelection(markdown));
                Assert.StartsWith("Before.", selected);
                Assert.Contains("| One | 12 |", selected);
                Assert.Contains("| Two | 20 |", selected);
                Assert.Contains("### Included card", selected);
                Assert.Contains("Collapsed detail.", selected);
                Assert.DoesNotContain("```chart", selected);
                Assert.DoesNotContain("```card", selected);
                Assert.EndsWith("After.", selected);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("Result:\n\n$$x^2$$")]
    [InlineData("$$x^2$$\n\nis the result.")]
    [InlineData("$$a$$\n\n$$b$$\n\nand\n\n$$\nc &= d \\\\\ne &= f\n$$")]
    public async Task SelectAll_KeepsTheFormulasBeforeAndAfterTheText(string source)
    {
        await fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown { Markdown = source, IsInline = true, StreamingRebuildThrottleMs = 0 };
            var window = Show(markdown);
            try
            {
                StrataTextSelection.SelectAll(markdown);
                AssertSelected(markdown, source);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("Result:\n\n$$x^2$$", "\n\nNext:\n\n$$y$$")]
    [InlineData("Result:\n\n$$x^2$$", "\n\n$$y$$\n\nNext:")]
    // The last line turns into a rule, which has no text.
    [InlineData("Result:\n\n$$x^2$$\n\n--", "-\n\nNext:\n\n$$y$$")]
    public async Task SelectAll_HoldsWhatItTook_WhileTheReplyGrows(string source, string added)
    {
        await fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown { Markdown = source, IsInline = true, StreamingRebuildThrottleMs = 0 };
            var window = Show(markdown);
            try
            {
                StrataTextSelection.SelectAll(markdown);
                markdown.Markdown += added;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                AssertSelected(markdown, source);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Selection_HoldsWhatItTook_WhileMessagesComeAndGo()
    {
        await fixture.Dispatch(() =>
        {
            var root = new StackPanel { Children = { Message("First\n\n$$a$$\n\nlast words"), Message("Second") } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                var texts = root.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
                StrataTextSelection.SelectAll(root);
                root.Children.Insert(0, Message("Older\n\n$$old$$\n\nwords"));
                root.Children.Add(Message("$$new$$\n\nNewer"));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                AssertSelected(root, "First\n\n$$a$$\n\nlast words\n\nSecond");

                root.Children.RemoveAt(3);
                root.Children.RemoveAt(0);
                window.UpdateLayout();
                Drag(window, texts[2], 3, texts[0], 2);
                root.Children.RemoveAt(0);
                window.UpdateLayout();
                AssertSelected(root, "rst\n\n$$a$$\n\nlast words\n\nSec");
            }
            finally { window.Close(); }
        });

        static StrataChatMessage Message(string source) => new()
        {
            Content = new StrataMarkdown { Markdown = source, IsInline = true, StreamingRebuildThrottleMs = 0 }
        };
    }

    [Fact]
    public async Task Drag_KeepsAFormulaItCrosses_AndLeavesOutTheOnesAroundIt()
    {
        await fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown
            {
                Markdown = "$$a$$\n\nResult:\n\n$$x^2$$\n\nso it holds.\n\n$$b$$",
                IsInline = true,
                StreamingRebuildThrottleMs = 0
            };
            var window = Show(markdown);
            try
            {
                var texts = markdown.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
                Drag(window, texts[0], 3, texts[1], 5);
                AssertSelected(markdown, "ult:\n\n$$x^2$$\n\nso it");
                Drag(window, texts[1], 12, texts[0], 0);
                AssertSelected(markdown, "Result:\n\n$$x^2$$\n\nso it holds.");

                // All the words of a paragraph are still no more than that paragraph.
                Drag(window, texts[0], 0, texts[0], 7);
                AssertSelected(markdown, "Result:");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Drag_GoesOnIntoTextThatCameSince_AsInAReplyStillBeingWritten()
    {
        await fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown
            {
                Markdown = "Result:\n\n$$x^2$$\n\nso it holds",
                IsInline = true,
                StreamingRebuildThrottleMs = 0
            };
            var window = Show(markdown);
            try
            {
                var texts = markdown.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
                var pointer = Press(window, texts[0], 3);
                Move(window, pointer, texts[0], PointAt(window, texts[1], 5));

                markdown.Markdown += "\n\n$$b$$\n\nfor every one.";
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var added = markdown.GetVisualDescendants().OfType<SelectableTextBlock>().Last();
                Move(window, pointer, texts[0], PointAt(window, added, 9));
                Release(window, pointer, texts[0], PointAt(window, added, 9));
                AssertSelected(markdown, "ult:\n\n$$x^2$$\n\nso it holds\n\n$$b$$\n\nfor every");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Formulas_AreSelectedAcrossMessages_ButStayOutOfTheirNeighbours()
    {
        await fixture.Dispatch(() =>
        {
            var messages = new[] { "First\n\n$$a$$", "$$b$$", "$$c$$\n\nSecond" }.Select(source => new StrataChatMessage
            {
                Content = new StrataMarkdown { Markdown = source, IsInline = true, StreamingRebuildThrottleMs = 0 }
            }).ToArray();
            var root = new StackPanel { Spacing = 12 };
            root.Children.AddRange(messages);
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                var texts = root.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
                Drag(window, texts[0], 2, texts[1], 3);
                AssertSelected(root, "rst\n\n$$a$$\n\n$$b$$\n\n$$c$$\n\nSec");

                StrataTextSelection.SelectAll(messages[0]);
                AssertSelected(root, "First\n\n$$a$$");
                StrataTextSelection.SelectAll(messages[2]);
                AssertSelected(root, "$$c$$\n\nSecond");
                StrataTextSelection.SelectAll(root);
                AssertSelected(root, "First\n\n$$a$$\n\n$$b$$\n\n$$c$$\n\nSecond");
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    // One text block: the heading, the prose, a link, struck text and a citation chip each have their own look.
    [InlineData("# A reply\n\nSee **the** [plan](https://example.com/plan) and ~~the old one~~ [1](https://example.com/source).")]
    // A footnote's number is smaller than its text.
    [InlineData("A claim.[^1]\n\n[^1]: See [the report](https://example.com/report).")]
    public async Task SelectedText_KeepsItsSizeAndLookAndOnlyChangesColour(string source)
    {
        await fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown
            {
                Markdown = source,
                IsInline = true,
                StreamingRebuildThrottleMs = 0
            };
            var window = Show(markdown);
            try
            {
                var text = markdown.GetVisualDescendants().OfType<SelectableTextBlock>().Last();
                var length = text.Inlines!.Text!.Length;
                var before = Looks(text);
                Assert.True(before.Select(look => look.Size).Distinct().Count() >= 2);

                // Each drag step asks for the layout again before the next frame measures it.
                Drag(window, text, 2, text, length - 1);
                Assert.Equal(before, Looks(text));
                window.UpdateLayout();
                Assert.Equal(before, Looks(text));

                var selected = Assert.IsAssignableFrom<IBrush>(text.SelectionForegroundBrush);
                Assert.All(Runs(text), run => Assert.Equal(
                    run.Start >= 2 && run.Start < length - 1, ReferenceEquals(selected, run.Properties.ForegroundBrush)));
            }
            finally { window.Close(); }
        });

        static IEnumerable<(int Start, int Length, TextRunProperties Properties)> Runs(SelectableTextBlock text)
        {
            var start = 0;
            foreach (var run in text.TextLayout.TextLines.SelectMany(line => line.TextRuns))
            {
                if (run.Properties is { } properties)
                    yield return (start, run.Length, properties);
                start += run.Length;
            }
        }

        static (double Size, FontWeight Weight, TextDecorationCollection? Decorations)[] Looks(SelectableTextBlock text) =>
            Runs(text).SelectMany(run => Enumerable.Repeat((run.Properties.FontRenderingEmSize,
                run.Properties.Typeface.Weight, run.Properties.TextDecorations), run.Length)).ToArray();
    }

    [Fact]
    public async Task SelectingATable_PreservesRowsAndColumnsInFormattedCopy()
    {
        await fixture.Dispatch(async () =>
        {
            var markdown = new StrataMarkdown
            {
                Markdown = "Before.\n\n| Name | Value |\n| --- | --- |\n| Alpha | 12 |\n| Beta | 20 |\n\nAfter.",
                IsInline = true
            };
            var window = Show(markdown);
            try
            {
                await Task.Delay(80);
                Dispatcher.UIThread.RunJobs();
                StrataTextSelection.SelectAll(markdown);
                var selected = ChatClipboardData.SelectionMarkdown(StrataTextSelection.GetSelection(markdown));
                Assert.StartsWith("Before.", selected);
                Assert.Contains("| Alpha | 12 |", selected);
                Assert.Contains("| Beta | 20 |", selected);
                Assert.EndsWith("After.", selected);
                Assert.Contains("<table", MarkdownClipboardFormatter.ToHtmlFragment(selected));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task EditableInputs_KeepTheirOwnSelectionAndCopyShortcut()
    {
        await fixture.Dispatch(async () =>
        {
            var text = new SelectableTextBlock { Text = "Transcript text" };
            var input = new TextBox { Text = "A draft message" };
            var root = new StackPanel { Children = { text, input } };
            StrataTextSelection.SetIsSelectionScope(root, true);
            var window = Show(root);
            try
            {
                StrataTextSelection.SelectAll(root);
                input.Focus();
                input.SelectionStart = 2;
                input.SelectionEnd = 7;
                input.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, KeyModifiers = CommandModifier
                });
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.Equal("draft", await window.Clipboard!.TryGetTextAsync());
            }
            finally { window.Close(); }
        });
    }

    /// <summary>Checks the selection both as a quote's plain text and as the Markdown that is copied.</summary>
    private static void AssertSelected(Control owner, string expected)
    {
        Assert.Equal(expected, StrataTextSelection.GetSelectedText(owner));
        Assert.Equal(expected, ChatClipboardData.SelectionMarkdown(StrataTextSelection.GetSelection(owner)));
    }

    private static KeyModifiers CommandModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    private static IPointer NewPointer() => new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);

    private static object? ExistingScope(Control owner)
    {
        var table = typeof(StrataTextSelection).GetField("Scopes",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        object?[] arguments = [owner, null];
        return (bool)table.GetType().GetMethod("TryGetValue")!.Invoke(table, arguments)! ? arguments[1] : null;
    }

    private static Window Show(Control content)
    {
        var window = new Window { Width = 640, Height = 420 };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        window.Content = content;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    private static Point PointAt(Window window, SelectableTextBlock text, int index)
    {
        var caret = text.TextLayout.HitTestTextPosition(index);
        return text.TranslatePoint(new Point(caret.X + 0.1 + text.Padding.Left,
            caret.Center.Y + text.Padding.Top), window)!.Value;
    }

    private static Point GlyphEdgeAt(Window window, SelectableTextBlock text, int index, bool rtl, bool trailing = false)
    {
        var glyph = Assert.Single(text.TextLayout.HitTestTextRange(index, 1));
        var x = rtl != trailing ? glyph.Right - 0.1 : glyph.Left + 0.1;
        return text.TranslatePoint(new Point(x + text.Padding.Left, glyph.Center.Y + text.Padding.Top), window)!.Value;
    }

    private static void DragPointer(Window window, SelectableTextBlock source, Point start, Point end)
    {
        source.Focus();
        var pointer = NewPointer();
        source.RaiseEvent(new PointerPressedEventArgs(source, pointer, window, start, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None));
        source.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, source, pointer, window, end, 1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
            KeyModifiers.None));
        Release(window, pointer, source, end);
    }

    private static void Drag(Window window, SelectableTextBlock from, int start, SelectableTextBlock to, int end)
    {
        var pointer = Press(window, from, start);
        Move(window, pointer, from, PointAt(window, to, end));
        Release(window, pointer, from, PointAt(window, to, end));
    }

    private static IPointer Press(Window window, SelectableTextBlock text, int index)
    {
        text.Focus();
        var pointer = NewPointer();
        text.RaiseEvent(new PointerPressedEventArgs(text, pointer, window, PointAt(window, text, index), 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None));
        return pointer;
    }

    private static void Move(Window window, IPointer pointer, SelectableTextBlock source, Point position) =>
        source.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, source, pointer, window, position, 1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
            KeyModifiers.None));

    private static void Release(Window window, IPointer pointer, SelectableTextBlock source, Point position)
    {
        source.RaiseEvent(new PointerReleasedEventArgs(source, pointer, window, position, 2,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None, MouseButton.Left));
        Dispatcher.UIThread.RunJobs();
    }
}
