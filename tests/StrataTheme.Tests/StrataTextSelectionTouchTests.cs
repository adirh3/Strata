using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataTextSelectionTouchTests(AvaloniaFixture fixture)
{
    private const string First = "Keep each method small and focused on one thing.";
    private const string Second = "Name things clearly so the code reads well.";

    [Theory]
    [InlineData("Keep each method", 6, "each")]
    [InlineData("Keep each method", 4, "Keep")]
    [InlineData("don't stop", 2, "don't")]
    [InlineData("a, b", 1, "a")]
    [InlineData("שלום עולם", 6, "עולם")]
    [InlineData("这是一个中文句子。", 4, "中")]
    [InlineData("日本語を話す", 1, "本")]
    [InlineData("コンピューターを使う", 2, "コンピューター")]
    [InlineData("Lumi中文", 1, "Lumi")]
    [InlineData("中文abc", 3, "abc")]
    [InlineData("안녕 세상", 1, "안녕")]
    public void WordAt_FindsTheWordAroundAnIndex(string text, int index, string word)
    {
        var (start, end) = StrataTextSelection.WordAt(text, index);
        Assert.Equal(word, text[start..end]);
    }

    [Fact]
    public async Task LongPress_SelectsTheWordInPlace_WithHandlesAndTheBar()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, root, blocks) = await ShowAsync();
            try
            {
                var started = 0;
                root.AddHandler(StrataTextSelection.TouchSelectionStartedEvent, (_, _) => started++);
                var finger = NewTouch();
                Press(blocks[0], finger, At(blocks[0], "method"));
                await HoldAsync();

                Assert.Equal("method", StrataTextSelection.GetTouchSelectionText());
                Assert.Equal(1, started);
                Assert.Equal("method", blocks[0].SelectedText);
                var layer = Assert.IsType<StrataTouchSelectionLayer>(StrataTextSelection.GetTouchSelectionLayer());
                Assert.True(layer.FirstHandle.IsVisible);
                Assert.True(layer.SecondHandle.IsVisible);
                // While the finger is down the bar waits; once it lifts, the bar offers the actions.
                Assert.False(layer.IsBarShown);

                Release(window, finger, blocks[0], At(blocks[0], "method"));
                Dispatcher.UIThread.RunJobs();
                Assert.True(layer.IsBarShown);
                Assert.Equal(["Copy", "Select All"], layer.BarButtons.Select(Label));
                Assert.Equal("method", StrataTextSelection.GetTouchSelectionText());
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InAMessage_ATouchSelectionShowsItsBarAndNotTheMousesPill(bool doubleTap)
    {
        await fixture.Dispatch(async () =>
        {
            StrataTextSelection.LongPressDelayOverride = TimeSpan.FromMilliseconds(20);
            var block = new SelectableTextBlock { Text = First, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var message = new StrataChatMessage { Role = StrataChatRole.Assistant, Content = block, CanReply = true };
            StrataTextSelection.SetIsLongPressSelectionEnabled(message, true);
            var window = ShowWindow(new StackPanel { Margin = new Thickness(16, 80), Children = { message } });
            try
            {
                if (!doubleTap)
                    await SelectWordAsync(window, block, "method");
                var finger = NewTouch();
                for (var tap = 1; doubleTap && tap <= 2; tap++)
                {
                    Press(block, finger, At(block, "method"), tap);
                    Release(window, finger, block, At(block, "method"));
                }
                for (var i = 0; i < 5; i++)
                    Dispatcher.UIThread.RunJobs();

                Assert.Equal("method", StrataTextSelection.GetTouchSelectionText());
                Assert.True(StrataTextSelection.GetTouchSelectionLayer()!.IsBarShown);
                Assert.DoesNotContain(message.GetLogicalChildren(), static child => child is Popup);
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task LongPressMarkdown_TakesAFingerAnywhereOnItsText_WhereAMouseTakesOnlyTheGlyphs()
    {
        await fixture.Dispatch(async () =>
        {
            var markdown = new StrataMarkdown { Markdown = "Short", IsInline = true, StreamingRebuildThrottleMs = 0 };
            StrataTextSelection.SetIsLongPressSelectionEnabled(markdown, true);
            var window = ShowWindow(markdown);
            try
            {
                async Task RenderHitTestFrameAsync(SelectableTextBlock block)
                {
                    // Layout can finish before the headless compositor can hit-test the new block.
                    window.UpdateLayout();
                    var compositor = ElementComposition.GetElementVisual(block)!.Compositor;
                    await compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TimeSpan.FromSeconds(5));
                }

                // Past a short line's end there are no glyphs, yet a finger resting there means these words.
                var text = Assert.IsType<StrataMarkdown.TouchMarkdownTextBlock>(await WaitForBlockAsync(markdown));
                await RenderHitTestFrameAsync(text);
                Assert.True(text.Bounds.Width - 4 > text.TextLayout.WidthIncludingTrailingWhitespace + 8);
                Point PastTheEnd(SelectableTextBlock block) =>
                    block.TranslatePoint(new Point(block.Bounds.Width - 4, block.Bounds.Height / 2), window)!.Value;
                Assert.Same(text, window.InputHitTest(PastTheEnd(text)));

                // Without long-press selection the text is built again from blocks only the glyphs of which take a press.
                StrataTextSelection.SetIsLongPressSelectionEnabled(markdown, false);
                SelectableTextBlock? plain = null;
                for (var i = 0; i < 50 && (plain is null || ReferenceEquals(plain, text)); i++)
                {
                    await Task.Delay(16);
                    Dispatcher.UIThread.RunJobs();
                    plain = markdown.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault();
                }
                var mouseText = Assert.IsType<StrataMarkdown.MarkdownTextBlock>(plain);
                await RenderHitTestFrameAsync(mouseText);
                Assert.NotSame(mouseText, window.InputHitTest(PastTheEnd(mouseText)));
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task TheBar_FloatsAboveTheWords_OverWhatClipsThem()
    {
        await fixture.Dispatch(async () =>
        {
            StrataTextSelection.LongPressDelayOverride = TimeSpan.FromMilliseconds(20);
            var block = new SelectableTextBlock { Text = First, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var message = new Border { Child = block };
            StrataTextSelection.SetIsSelectionScope(message, true);
            StrataTextSelection.SetIsLongPressSelectionEnabled(message, true);
            // A transcript's turn clips to its bounds around its message, and the scroller has room above it.
            var turn = new Border { ClipToBounds = true, Child = message };
            var window = ShowWindow(new ScrollViewer
            {
                Content = new StackPanel { Margin = new Thickness(16), Children = { new Border { Height = 160 }, turn } }
            });
            try
            {
                await Task.Delay(30);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                await SelectWordAsync(window, block, "Keep");

                var layer = Assert.IsType<StrataTouchSelectionLayer>(StrataTextSelection.GetTouchSelectionLayer());
                Assert.True(layer.IsBarShown);
                var bar = new Rect(layer.Bar.Bounds.Size).TransformToAABB(layer.Bar.TransformToVisual(window)!.Value);
                var wordsTop = block.TranslatePoint(default, window)!.Value.Y;
                Assert.True(bar.Bottom <= wordsTop, $"The bar ({bar}) should float above the words at {wordsTop}.");
                // And it shows and takes a finger there, outside what clips the words.
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var copy = layer.BarButtons[0];
                var hit = window.InputHitTest(copy.TranslatePoint(new Point(copy.Bounds.Width / 2, copy.Bounds.Height / 2), window)!.Value);
                Assert.True(hit is Visual visual && (ReferenceEquals(visual, copy) || copy.IsVisualAncestorOf(visual)),
                    $"The bar's Copy is covered by {hit?.GetType().Name}.");
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task TheBar_DropsLabelsFromTheEnd_OnlyAsFarAsItMust()
    {
        await fixture.Dispatch(async () =>
        {
            var run = new RelayCommand(_ => { });
            var (window, _, blocks) = await ShowAsync(host => StrataTextSelection.SetTouchActions(host,
            [
                new StrataTextSelectionAction("Reply", StrataIcons.Reply, run),
                new StrataTextSelectionAction("Comment", StrataIcons.ChatMessage, run)
            ]));
            try
            {
                // A phone too narrow for every name.
                window.Width = 340;
                window.UpdateLayout();
                await SelectWordAsync(window, blocks[1], "clearly");

                var layer = StrataTextSelection.GetTouchSelectionLayer()!;
                bool[] named = [.. layer.BarButtons.Select(static button =>
                    ((StackPanel)button.Content!).Children.OfType<TextBlock>().Single().IsVisible)];
                Assert.True(named[0], "Copy keeps its name.");
                var firstUnnamed = Array.IndexOf(named, false);
                Assert.True(firstUnnamed > 0, "Something had to give up its name.");
                Assert.All(named[firstUnnamed..], Assert.False);
                Assert.True(layer.Bar.DesiredSize.Width <= window.Width, $"The bar ({layer.Bar.DesiredSize.Width}) fits.");
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task KeepingTheFingerDown_GrowsTheSelectionByWords_AcrossBlocks()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, _, blocks) = await ShowAsync();
            try
            {
                var finger = NewTouch();
                Press(blocks[0], finger, At(blocks[0], "small"));
                await HoldAsync();

                // Halfway into "focused" takes the whole word.
                Move(window, finger, blocks[0], At(blocks[0], "focused") + new Vector(2, 0));
                Assert.Equal("small and focused", StrataTextSelection.GetTouchSelectionText());

                Move(window, finger, blocks[1], At(blocks[1], "clearly"));
                Assert.Equal("small and focused on one thing.\n\nName things clearly",
                    StrataTextSelection.GetTouchSelectionText());

                // Back before the pressed word, the selection runs from there to the pressed word's end.
                Move(window, finger, blocks[0], At(blocks[0], "each"));
                Assert.Equal("each method small", StrataTextSelection.GetTouchSelectionText());
                Release(window, finger, blocks[0], At(blocks[0], "each"));
                Assert.Equal("each method small", StrataTextSelection.GetTouchSelectionText());
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task DraggingAHandle_MovesItsEnd_AndTheEndsSwapWhenTheyCross()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, _, blocks) = await ShowAsync();
            try
            {
                await SelectWordAsync(window, blocks[0], "method");
                var layer = StrataTextSelection.GetTouchSelectionLayer()!;

                // The end's drop hangs to the right of its point; drag it to the end of "focused".
                var handle = layer.SecondHandle;
                Assert.False(handle.HangsLeft);
                Assert.True(layer.FirstHandle.HangsLeft);
                var grabPoint = HandleCenter(handle);
                // A finger on the drop reaches it through hit testing, as a real touch does.
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Assert.Same(handle, window.InputHitTest(grabPoint));
                var grab = grabPoint - handle.End;
                var start = StrataTextSelection.GetSelectableText(blocks[0]).IndexOf("focused", StringComparison.Ordinal);
                var lineHeight = blocks[0].TextLayout.HitTestTextRange(start, 1).First().Height;
                var finger = NewTouch();
                PressOn(handle, window, finger, grabPoint);
                var target = WindowPoint(blocks[0], EndOf(blocks[0], "focused")) + grab + new Vector(0, lineHeight / 2);
                MoveTo(window, finger, handle, target);
                ReleaseAt(window, finger, handle, target);

                Assert.Equal("method small and focused", StrataTextSelection.GetTouchSelectionText());
                Assert.True(layer.IsBarShown);
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ATapOnTheWords_PutsTheBarAway_AndATapElsewhere_LetsGo()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, _, blocks) = await ShowAsync();
            try
            {
                await SelectWordAsync(window, blocks[0], "method");
                var layer = StrataTextSelection.GetTouchSelectionLayer()!;
                Assert.True(layer.IsBarShown);

                Tap(window, blocks[0], At(blocks[0], "method"));
                Assert.Equal("method", StrataTextSelection.GetTouchSelectionText());
                Assert.Equal("method", blocks[0].SelectedText);
                Assert.False(layer.IsBarShown);

                Tap(window, blocks[0], At(blocks[0], "method"));
                Assert.True(layer.IsBarShown);

                Tap(window, blocks[1], At(blocks[1], "clearly"));
                Assert.False(StrataTextSelection.HasTouchSelection());
                Assert.Equal("", blocks[0].SelectedText);
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task AScrollerThatTakesTheFinger_BringsTheBarBack_WhenItsScrollEnds()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, _, blocks) = await ShowAsync();
            try
            {
                await SelectWordAsync(window, blocks[0], "method");
                var layer = StrataTextSelection.GetTouchSelectionLayer()!;
                var finger = NewTouch();
                var start = At(blocks[1], "clearly");
                Press(blocks[1], finger, start);
                Move(window, finger, blocks[1], start - new Vector(0, 40));
                blocks[1].RaiseEvent(new ScrollChangedEventArgs(default, new Vector(0, 40), default));
                Assert.False(layer.IsBarShown);

                // Past its threshold a scroller owns the finger: Avalonia hands the lift to it, not to the page, which
                // hears only that the scroll ended.
                blocks[1].RaiseEvent(new ScrollGestureEndedEventArgs(1));
                for (var i = 0; i < 40 && !layer.IsBarShown; i++)
                {
                    await Task.Delay(20);
                    Dispatcher.UIThread.RunJobs();
                }

                Assert.True(layer.IsBarShown);
                Assert.True(layer.FirstHandle.IsVisible);
                Assert.Equal("method", StrataTextSelection.GetTouchSelectionText());
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task AHostAction_GetsTheWordsAndTheirMessage_AndTheSelectionEnds()
    {
        await fixture.Dispatch(async () =>
        {
            StrataTextSelectionRequest? received = null;
            var reply = new RelayCommand(parameter => received = parameter as StrataTextSelectionRequest);
            var hidden = new RelayCommand(_ => { }, _ => false);
            var (window, root, blocks) = await ShowAsync(host =>
            {
                host.DataContext = "message-7";
                StrataTextSelection.SetTouchActions(host,
                [
                    new StrataTextSelectionAction("Reply", StrataIcons.Reply, reply),
                    new StrataTextSelectionAction("Never", null, hidden)
                ]);
            });
            try
            {
                await SelectWordAsync(window, blocks[1], "clearly");
                var layer = StrataTextSelection.GetTouchSelectionLayer()!;
                Assert.Equal(["Copy", "Reply", "Select All"], layer.BarButtons.Select(Label));

                Click(layer.BarButtons.Single(button => Label(button) == "Reply"));
                Assert.NotNull(received);
                Assert.Equal("clearly", received!.Text);
                Assert.Same(root, received.Root);
                Assert.Equal("message-7", received.DataContext);
                Assert.False(StrataTextSelection.HasTouchSelection());
                Assert.Equal("", blocks[1].SelectedText);
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task SelectAll_TakesEveryWord_AndCopyPutsThemOnTheClipboard()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, _, blocks) = await ShowAsync();
            try
            {
                await SelectWordAsync(window, blocks[0], "method");
                var layer = StrataTextSelection.GetTouchSelectionLayer()!;
                Click(layer.BarButtons.Single(button => Label(button) == "Select All"));

                Assert.Equal(First + "\n\n" + Second, StrataTextSelection.GetTouchSelectionText());
                Assert.Equal(["Copy"], layer.BarButtons.Select(Label));

                await window.Clipboard!.SetTextAsync("stale");
                Click(layer.BarButtons.Single());
                for (var i = 0; i < 20 && await window.Clipboard!.TryGetTextAsync() == "stale"; i++)
                {
                    await Task.Delay(10);
                    Dispatcher.UIThread.RunJobs();
                }

                Assert.Equal(First + "\n\n" + Second, (await window.Clipboard!.TryGetTextAsync())?.Replace("\r\n", "\n"));
                Assert.Equal("", blocks[0].SelectedText);
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task SelectAll_TakesTheFormulasAroundTheWords_UntilAnEndMoves()
    {
        await fixture.Dispatch(async () =>
        {
            StrataTextSelection.LongPressDelayOverride = TimeSpan.FromMilliseconds(20);
            const string source = "$$a$$\n\nResult\n\n$$x^2$$";
            var markdown = new StrataMarkdown { Markdown = source, IsInline = true };
            var host = new Border { Margin = new Thickness(16), Child = markdown };
            StrataTextSelection.SetIsLongPressSelectionEnabled(host, true);
            var window = ShowWindow(host);
            try
            {
                var block = await WaitForBlockAsync(markdown);
                window.UpdateLayout();
                await SelectWordAsync(window, block, "Result");
                var layer = StrataTextSelection.GetTouchSelectionLayer()!;

                // Every word is selected already, and Select all still adds the formulas.
                Click(layer.BarButtons.Single(button => Label(button) == "Select All"));
                Assert.Equal(source, StrataTextSelection.GetTouchSelectionText());
                Assert.Equal(["Copy"], layer.BarButtons.Select(Label));

                var handle = layer.SecondHandle;
                var grabPoint = HandleCenter(handle);
                var finger = NewTouch();
                PressOn(handle, window, finger, grabPoint);
                var target = WindowPoint(block, EndOf(block, "Res")) + (grabPoint - handle.End);
                MoveTo(window, finger, handle, target);
                ReleaseAt(window, finger, handle, target);
                Assert.Equal("Res", StrataTextSelection.GetTouchSelectionText());

                // Copied for a plain paste target, a formula is only its LaTeX.
                Click(layer.BarButtons.Single(button => Label(button) == "Select All"));
                Assert.Equal("a\n\nResult\n\nx^2", await CopyAsync(window, layer));
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task Copy_GivesTextShownAsItIsWritten_ExactlyAsItIs()
    {
        await fixture.Dispatch(async () =>
        {
            StrataTextSelection.LongPressDelayOverride = TimeSpan.FromMilliseconds(20);
            // A tool's output or a text file: nothing here is Markdown, so nothing may change.
            const string output = "001. Verify the build\n    keep this indented\n\n\n# not a heading";
            var block = new SelectableTextBlock { Text = output, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var host = new Border { Margin = new Thickness(16), Child = block };
            StrataTextSelection.SetIsLongPressSelectionEnabled(host, true);
            var window = ShowWindow(host);
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            try
            {
                await SelectWordAsync(window, block, "Verify");
                var layer = StrataTextSelection.GetTouchSelectionLayer()!;
                Click(layer.BarButtons.Single(button => Label(button) == "Select All"));

                Assert.Equal(output, await CopyAsync(window, layer));
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ADocumentShownInParts_IsSelectedAsOneText_AndSelectAllCopiesAllOfIt()
    {
        await fixture.Dispatch(async () =>
        {
            StrataTextSelection.LongPressDelayOverride = TimeSpan.FromMilliseconds(20);
            // A long file in sections: two are built, and a third waits until it nears the screen.
            const string third = "A third part, not built yet, still belongs to the file.";
            var document = new ItemsControl
            {
                Margin = new Thickness(16),
                ItemsSource = new[] { First, Second },
                ItemTemplate = new FuncDataTemplate<string>((text, _) =>
                    new SelectableTextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }),
                Template = new FuncControlTemplate<ItemsControl>((_, scope) =>
                    new Avalonia.Controls.Presenters.ItemsPresenter { Name = "PART_ItemsPresenter" }.RegisterInNameScope(scope)),
            };
            StrataTextSelection.SetIsLongPressSelectionEnabled(document, true);
            StrataTextSelection.SetTouchDocumentText(document, First + "\n" + Second + "\n" + third);
            var window = ShowWindow(document);
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            try
            {
                var blocks = document.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
                Assert.Equal(2, blocks.Count);
                await SelectWordAsync(window, blocks[0], "focused");
                var layer = StrataTextSelection.GetTouchSelectionLayer()!;

                // The end's handle crosses into the next part as through one text.
                var handle = layer.SecondHandle;
                var grabPoint = HandleCenter(handle);
                var grab = grabPoint - handle.End;
                var start = StrataTextSelection.GetSelectableText(blocks[1]).IndexOf("clearly", StringComparison.Ordinal);
                var lineHeight = blocks[1].TextLayout.HitTestTextRange(start, 1).First().Height;
                var finger = NewTouch();
                PressOn(handle, window, finger, grabPoint);
                var target = WindowPoint(blocks[1], EndOf(blocks[1], "clearly")) + grab + new Vector(0, lineHeight / 2);
                MoveTo(window, finger, handle, target);
                ReleaseAt(window, finger, handle, target);
                Assert.Equal("focused on one thing.\n\nName things clearly", StrataTextSelection.GetTouchSelectionText());
                // The parts meet where the file's text was cut, at a line break.
                Assert.Equal("focused on one thing.\nName things clearly", await CopyAsync(window, layer));

                StrataTextSelection.ClearTouchSelection();
                await SelectWordAsync(window, blocks[1], "clearly");
                layer = StrataTextSelection.GetTouchSelectionLayer()!;
                Click(layer.BarButtons.Single(button => Label(button) == "Select All"));
                Assert.Equal(First + "\n" + Second + "\n" + third, await CopyAsync(window, layer));
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task Back_LetsGoOfTheSelection_BeforeTheHostNavigates()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, _, blocks) = await ShowAsync();
            try
            {
                var navigated = false;
                window.BackRequested += (_, e) => navigated = !e.Handled;
                await SelectWordAsync(window, blocks[0], "method");

                window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent));
                Assert.False(StrataTextSelection.HasTouchSelection());
                Assert.False(navigated);

                window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent));
                Assert.True(navigated);
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task AFingerThatMovesBeforeTheHold_SelectsNothing()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, _, blocks) = await ShowAsync();
            try
            {
                var finger = NewTouch();
                Press(blocks[0], finger, At(blocks[0], "method"));
                Move(window, finger, blocks[0], At(blocks[0], "method") + new Vector(0, 20));
                await HoldAsync();

                Assert.False(StrataTextSelection.HasTouchSelection());
                Assert.Equal("", blocks[0].SelectedText);
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ARightClick_SelectsTheWordUnderThePointer()
    {
        await fixture.Dispatch(async () =>
        {
            var (window, _, blocks) = await ShowAsync();
            try
            {
                RightClick(window, blocks[1], At(blocks[1], "clearly"));

                Assert.Equal("clearly", StrataTextSelection.GetTouchSelectionText());
                Assert.True(StrataTextSelection.GetTouchSelectionLayer()!.IsBarShown);
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ARightClick_KeepsTheFormulasSelectAllTook_NotTheOnesThatCameSince()
    {
        await fixture.Dispatch(async () =>
        {
            const string source = "$$a$$\n\nResult\n\n$$x^2$$";
            var question = new StrataMarkdown { Markdown = "$$z$$", IsInline = true };
            var markdown = new StrataMarkdown { Markdown = source, IsInline = true, StreamingRebuildThrottleMs = 0 };
            var host = new StackPanel { Margin = new Thickness(16), Children = { question, markdown } };
            StrataTextSelection.SetIsSelectionScope(host, true);
            StrataTextSelection.SetIsLongPressSelectionEnabled(host, true);
            var window = ShowWindow(host);
            try
            {
                var block = await WaitForBlockAsync(markdown);
                window.UpdateLayout();
                StrataTextSelection.SelectAll(host);
                markdown.Markdown += "\n\n$$y$$";
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                RightClick(window, block, At(block, "Result"));
                Assert.Equal(source, StrataTextSelection.GetTouchSelectionText());

                var layer = StrataTextSelection.GetTouchSelectionLayer()!;
                Click(layer.BarButtons.Single(button => Label(button) == "Select All"));
                Assert.Equal(source + "\n\n$$y$$", StrataTextSelection.GetTouchSelectionText());
            }
            finally
            {
                StrataTextSelection.ClearTouchSelection();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task MarkdownCommentHighlights_MarkTheirWords_AndATapOnOneRaisesIt()
    {
        await fixture.Dispatch(async () =>
        {
            var markdown = new StrataMarkdown { Markdown = "Hello brave new world", IsInline = true };
            var window = ShowWindow(markdown);
            try
            {
                var text = await WaitForBlockAsync(markdown);
                var note = new StrataCommentHighlight("brave new", "Why brave?");
                markdown.CommentHighlights = [note];
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                var layer = Assert.IsType<StrataCommentHighlightLayer>(markdown.CommentHighlightLayer);
                Assert.Contains(layer, markdown.GetVisualChildren());
                var mark = Assert.Single(layer.Marks);
                Assert.Same(text, mark.Block);

                StrataCommentHighlight? tapped = null;
                markdown.CommentHighlightTapped += (_, e) => tapped = e.Highlight;
                text.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, new PointerEventArgs(
                    InputElement.PointerReleasedEvent, text, NewTouch(), window, WindowPoint(text, mark.BlockRect.Center), 0,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None)));
                Assert.Same(note, tapped);

                markdown.CommentHighlights = null;
                Dispatcher.UIThread.RunJobs();
                Assert.Null(markdown.CommentHighlightLayer);
                Assert.DoesNotContain(markdown.GetVisualChildren(), child => child is StrataCommentHighlightLayer);
            }
            finally
            {
                window.Close();
            }
        });
    }

    // ── Helpers ──────────────────────────────────────────

    private async Task<(Window Window, Control Root, SelectableTextBlock[] Blocks)> ShowAsync(Action<StackPanel>? configure = null)
    {
        StrataTextSelection.LongPressDelayOverride = TimeSpan.FromMilliseconds(20);
        var blocks = new[]
        {
            new SelectableTextBlock { Text = First, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new SelectableTextBlock { Text = Second, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
        };
        var root = new StackPanel { Spacing = 12, Margin = new Thickness(16), Children = { blocks[0], blocks[1] } };
        StrataTextSelection.SetIsSelectionScope(root, true);
        StrataTextSelection.SetIsLongPressSelectionEnabled(root, true);
        configure?.Invoke(root);
        var window = ShowWindow(root);
        await Task.Delay(30);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (window, root, blocks);
    }

    private static Window ShowWindow(Control content)
    {
        var window = new Window
        {
            Width = 520,
            Height = 320,
            // The adorner layer the handles and bar float on, which a template-less headless window lacks.
            Template = new FuncControlTemplate<Window>((owner, scope) => new VisualLayerManager
            {
                Child = new Avalonia.Controls.Presenters.ContentPresenter
                {
                    Name = "PART_ContentPresenter",
                    [!Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] =
                        new Avalonia.Data.Binding(nameof(Window.Content)) { Source = owner },
                }.RegisterInNameScope(scope),
            }),
        };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        window.Content = content;
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static async Task<SelectableTextBlock> WaitForBlockAsync(StrataMarkdown markdown)
    {
        for (var i = 0; i < 50; i++)
        {
            await Task.Delay(16);
            Dispatcher.UIThread.RunJobs();
            if (markdown.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault() is { } block)
                return block;
        }

        throw new InvalidOperationException("The markdown never rendered its text.");
    }

    private static async Task SelectWordAsync(Window window, SelectableTextBlock block, string word)
    {
        var finger = NewTouch();
        Press(block, finger, At(block, word));
        await HoldAsync();
        Release(window, finger, block, At(block, word));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(word, StrataTextSelection.GetTouchSelectionText());
    }

    /// <summary>Taps the bar's Copy and reads back what it put on the clipboard.</summary>
    private static async Task<string?> CopyAsync(Window window, StrataTouchSelectionLayer layer)
    {
        await window.Clipboard!.SetTextAsync("stale");
        Click(layer.BarButtons.Single(button => Label(button) == "Copy"));
        for (var i = 0; i < 20 && await window.Clipboard!.TryGetTextAsync() == "stale"; i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }

        return (await window.Clipboard!.TryGetTextAsync())?.Replace("\r\n", "\n");
    }

    private static async Task HoldAsync()
    {
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(15);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Avalonia.Input.Pointer NewTouch() =>
        new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Touch, isPrimary: true);

    private static Avalonia.Input.Pointer NewMouse() =>
        new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);

    private static string Label(Button button) =>
        Avalonia.Automation.AutomationProperties.GetName(button) ?? "";

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>The middle of <paramref name="word"/>'s first letter, in the block.</summary>
    private static Point At(SelectableTextBlock block, string word)
    {
        var start = StrataTextSelection.GetSelectableText(block).IndexOf(word, StringComparison.Ordinal);
        return block.TextLayout.HitTestTextRange(start, 1).First().Center + new Vector(block.Padding.Left, block.Padding.Top);
    }

    /// <summary>Just past <paramref name="word"/>'s last letter, on its line, in the block.</summary>
    private static Point EndOf(SelectableTextBlock block, string word)
    {
        var start = StrataTextSelection.GetSelectableText(block).IndexOf(word, StringComparison.Ordinal);
        var last = block.TextLayout.HitTestTextRange(start + word.Length - 1, 1).First();
        return new Point(last.Right - 0.5, last.Center.Y) + new Vector(block.Padding.Left, block.Padding.Top);
    }

    private static Point WindowPoint(Visual visual, Point point) =>
        visual.TranslatePoint(point, (Visual)TopLevel.GetTopLevel(visual)!)!.Value;

    private static Point HandleCenter(StrataTouchSelectionHandle handle) =>
        handle.TranslatePoint(new Point(StrataTouchSelectionHandle.HitSize / 2, StrataTouchSelectionHandle.HitSize / 2),
            (Visual)TopLevel.GetTopLevel(handle)!)!.Value;

    private static PointerPointProperties Down => new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);

    private static PointerPointProperties Moving => new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);

    private static PointerPointProperties Up => new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);

    private static void Press(SelectableTextBlock block, IPointer pointer, Point point, int clickCount = 1)
    {
        var window = (Visual)TopLevel.GetTopLevel(block)!;
        block.RaiseEvent(new PointerPressedEventArgs(block, pointer, window, WindowPoint(block, point), 0, Down,
            KeyModifiers.None, clickCount));
    }

    /// <summary>Raises a move where the pointer is routed: on its capture, else the target.</summary>
    private static void Move(Window window, IPointer pointer, Interactive target, Point pointInTarget)
        => MoveTo(window, pointer, target, WindowPoint((Visual)target, pointInTarget));

    private static void MoveTo(Window window, IPointer pointer, Interactive target, Point windowPoint)
    {
        var source = pointer.Captured as Interactive ?? target;
        source.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, source, pointer, window, windowPoint, 0,
            Moving, KeyModifiers.None));
    }

    private static void Release(Window window, IPointer pointer, Interactive target, Point pointInTarget)
        => ReleaseAt(window, pointer, target, WindowPoint((Visual)target, pointInTarget));

    private static void ReleaseAt(Window window, IPointer pointer, Interactive target, Point windowPoint)
    {
        var source = pointer.Captured as Interactive ?? target;
        source.RaiseEvent(new PointerReleasedEventArgs(source, pointer, window, windowPoint, 0, Up, KeyModifiers.None,
            MouseButton.Left));
        pointer.Capture(null);
    }

    private static void PressOn(Interactive target, Window window, IPointer pointer, Point windowPoint) =>
        target.RaiseEvent(new PointerPressedEventArgs(target, pointer, window, windowPoint, 0, Down, KeyModifiers.None, 1));

    private static void RightClick(Window window, SelectableTextBlock block, Point point)
    {
        block.RaiseEvent(new ContextRequestedEventArgs(new PointerEventArgs(
            InputElement.PointerReleasedEvent, block, NewMouse(), window, WindowPoint(block, point), 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.RightButtonReleased), KeyModifiers.None)));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Tap(Window window, SelectableTextBlock block, Point point)
    {
        var finger = NewTouch();
        Press(block, finger, point);
        Release(window, finger, block, point);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;

        public void Execute(object? parameter) => execute(parameter);
    }
}
