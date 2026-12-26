using System.Reflection;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;
using Path = Avalonia.Controls.Shapes.Path;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public class StrataChatMessageTests
{
    private readonly AvaloniaFixture _fixture;

    public StrataChatMessageTests(AvaloniaFixture fixture)
    {
        _fixture = fixture;
    }

    private sealed class PlainPayload
    {
    }

    [Fact]
    public Task MessagePartsHonorHostStylesAndKeepTheHostDataContext() =>
        _fixture.Dispatch(() =>
        {
            var hostData = new PlainPayload();
            var edit = new StrataChatMessage { Role = StrataChatRole.Assistant, Content = "Original", IsEditable = true };
            var hostedEdit = new RecordingCommand();
            var other = new StrataChatMessage
            {
                Role = StrataChatRole.User, Content = "Other message", IsEditable = true,
                UseInlineEdit = false, EditCommand = hostedEdit
            };
            var window = new Window { Width = 480, Height = 420, DataContext = hostData };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Styles.Add(new Style(selector => selector.OfType<StrataChatMessage>().Class(":assistant")
                .Template().OfType<Button>().Name("PART_EditButton"))
            {
                Setters = { new Setter(Button.MinWidthProperty, 57d) }
            });
            window.Styles.Add(new Style(selector => selector.OfType<StrataChatMessage>()
                .Template().OfType<TextBox>().Name("PART_EditBox"))
            {
                Setters = { new Setter(Visual.OpacityProperty, 0.6d) }
            });
            try
            {
                INameScope? editScope = null;
                INameScope? otherScope = null;
                edit.TemplateApplied += (_, e) =>
                {
                    if (ReferenceEquals(e.Source, edit))
                        editScope = e.NameScope;
                };
                other.TemplateApplied += (_, e) =>
                {
                    if (ReferenceEquals(e.Source, other))
                        otherScope = e.NameScope;
                };
                window.Content = new StackPanel { Children = { edit, other } };
                window.Show();
                edit.ApplyTemplate();
                other.ApplyTemplate();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.NotNull(editScope);
                Assert.NotNull(otherScope);
                Assert.Equal(57, Assert.IsType<Button>(editScope.Find<Button>("PART_EditButton")).MinWidth);
                Assert.True(Assert.IsType<Button>(editScope.Find<Button>("PART_RegenerateButton")).IsVisible);
                var area = Assert.IsType<Border>(editScope.Find<Border>("PART_EditArea"));
                var otherArea = Assert.IsType<Border>(otherScope.Find<Border>("PART_EditArea"));
                Assert.Null(area.Child);
                Click(FindButton(other, "PART_EditButton"));
                Assert.Equal(1, hostedEdit.ExecuteCount);
                Assert.False(other.IsEditing);
                Assert.Null(otherArea.Child);

                Click(FindButton(edit, "PART_EditButton"));
                Dispatcher.UIThread.RunJobs();
                var editor = area.GetVisualDescendants().OfType<TextBox>().Single();
                Assert.Same(editor, editScope.Find<TextBox>("PART_EditBox"));
                Assert.Same(hostData, editor.DataContext);
                Assert.Equal(0.6, editor.Opacity);
                Assert.Equal("Original", editor.Text);
                Assert.True(editor.IsFocused);
                Assert.Null(otherArea.Child);

                editor.Text = "Updated";
                Click(FindButton(edit, "PART_SaveButton"));
                Assert.False(edit.IsEditing);
                Assert.Null(area.Child);
                Assert.Equal("Updated", ChatContentExtractor.ExtractText(edit.Content));

                Click(FindButton(edit, "PART_EditButton"));
                var reopened = area.GetVisualDescendants().OfType<TextBox>().Single();
                Assert.Same(editor, reopened);
                Assert.Equal("Updated", reopened.Text);
                Click(FindButton(edit, "PART_CancelButton"));
                Assert.Null(area.Child);
            }
            finally { window.Close(); }

        });

    [Fact]
    public Task PendingClipboardWrite_BelongsOnlyToTheBubbleThatStartedIt() =>
        _fixture.Dispatch(async () =>
        {
            var (window, message, _) = ShowSelectableMessage("Copy this", canReply: true);
            var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            message.CopyRequested += (_, args) => args.ClipboardWriteTask = writing.Task;
            Assert.True(message.CanRebindTranscriptMessage);
            Click(FindButton(message, "PART_CopyButton"));
            Assert.False(message.CanRebindTranscriptMessage);
            window.Close();
            writing.SetResult();
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            Assert.DoesNotContain(":copied", message.Classes);
        });

    [Fact]
    public Task CopyConfirmationKeepsItsSuccessColorUnderThePointer() =>
        _fixture.Dispatch(() =>
        {
            var (window, message, _) = ShowSelectableMessage("Answer", canReply: true);
            try
            {
                message.CopyRequested += (_, args) => args.Handled = true;
                var button = FindButton(message, "PART_CopyButton");
                var position = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseMove(position);
                Assert.True(button.IsPointerOver);
                Click(button);
                Dispatcher.UIThread.RunJobs();

                Assert.Contains(":copied", message.Classes);
                Assert.True(button.IsPointerOver);
                var checkmark = button.GetVisualDescendants().OfType<Path>()
                    .Single(path => path.Name == "PART_CopiedIcon");
                Assert.True(checkmark.IsVisible);
                Assert.True(button.TryFindResource("Brush.SuccessDefault", button.ActualThemeVariant, out var resource));
                var success = Assert.IsAssignableFrom<ISolidColorBrush>(resource);
                Assert.Equal(success.Color, Assert.IsAssignableFrom<ISolidColorBrush>(checkmark.Stroke).Color);
            }
            finally { window.Close(); }
        });

    [Fact]
    public async Task HostedThemeKeepsTheUserBubbleWithoutBuildingDesktopActionsOrEditor()
    {
        await _fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.User, Author = "You", Timestamp = "11:08",
                Content = new SelectableTextBlock { Text = "A message with the host's own actions." }
            };
            var window = new Window { Width = 400, Height = 300 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            try
            {
                window.Show();
                message.Theme = Assert.IsType<Avalonia.Styling.ControlTheme>(
                    window.FindResource("StrataChatMessage.Hosted"));
                window.Content = message;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var controls = message.GetVisualDescendants().OfType<Control>().ToArray();
                Assert.DoesNotContain(controls, control => control is Button or TextBox);
                Assert.Contains(controls, control => control is Border { Name: "PART_Bubble", IsVisible: true });
                Assert.Contains(controls, control => control is TextBlock { Name: "PART_Author", Text: "You" });
                Assert.Contains(controls, control => control is TextBlock { Name: "PART_Timestamp", Text: "11:08" });
                Assert.Equal("A message with the host's own actions.", ChatContentExtractor.ExtractText(message.Content));
                Assert.InRange(controls.Length, 5, 15);
                Assert.NotNull(message.ContextMenu);
                Assert.False(message.IsEditable);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task AnAnswerBuildsOnlyTheActionsItsHostHas()
    {
        await _fixture.Dispatch(() =>
        {
            var window = new Window { Width = 400, Height = 300 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            try
            {
                window.Show();
                var theme = Assert.IsType<Avalonia.Styling.ControlTheme>(window.FindResource("StrataChatMessage.ReadOnlyAnswer"));
                StrataChatMessage Answer(bool hasMenu) => new()
                {
                    Theme = theme, HasContextMenu = hasMenu,
                    Content = new TextBlock { Text = "An answer." }
                };
                var desktop = Answer(hasMenu: true);
                var phone = Answer(hasMenu: false);
                var layers = new VisualLayerManager { EnableOverlayLayer = true, Child = new StackPanel { Children = { desktop, phone } } };
                SetEnablePopupOverlayLayer(layers, true);
                window.Content = layers;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                string[] Actions(StrataChatMessage message) =>
                    message.GetVisualDescendants().OfType<Button>().Select(button => button.Name!).ToArray();
                Assert.Equal(["PART_CopyButton", "PART_ReplyButton", "PART_ShareButton", "PART_MoreButton"], Actions(desktop));
                var more = FindButton(phone, "PART_MoreButton");
                Assert.False(more.IsEffectivelyVisible);
                Assert.Null(phone.ContextMenu);

                phone.HasContextMenu = true;
                window.UpdateLayout();
                Assert.True(more.IsEffectivelyVisible);
                Assert.Equal(phone.MoreActionsLabel, Avalonia.Automation.AutomationProperties.GetName(more));
                Click(more);
                Assert.True(phone.ContextMenu?.IsOpen);
                phone.ContextMenu!.Close();

                var edits = 0;
                var retries = 0;
                desktop.EditRequested += (_, _) => edits++;
                desktop.RegenerateRequested += (_, _) => retries++;
                desktop.Theme = Assert.IsType<Avalonia.Styling.ControlTheme>(window.FindResource("StrataChatMessage.Answer"));
                window.UpdateLayout();
                Click(FindButton(desktop, "PART_EditButton"));
                Click(FindButton(desktop, "PART_RegenerateButton"));
                Assert.Equal((1, 1), (edits, retries));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ItsDefaultStatesAreKnownBeforeItsPartsAreStyled()
    {
        await _fixture.Dispatch(() =>
            Assert.Superset(new HashSet<string> { ":assistant", ":editable" }, new StrataChatMessage().Classes.ToHashSet()));
    }

    [Theory]
    [InlineData("הרץ dotnet run --project SomeVeryLongProjectName", FlowDirection.RightToLeft)]
    [InlineData("Run שלום עולם בדיקה ארוכה בעברית", FlowDirection.LeftToRight)]
    public async Task MessageContent_DoesNotOverrideTheLeadingTextDirection(
        string text, FlowDirection expected)
    {
        await _fixture.Dispatch(() =>
        {
            var block = new SelectableTextBlock { Text = text };
            var message = new StrataChatMessage { Content = block };
            Assert.Equal(expected, block.FlowDirection);

            var markdown = new StrataMarkdown { Markdown = "**" + text + "**" };
            message.Content = markdown;
            Assert.Equal(expected, markdown.FlowDirection);

            markdown.Markdown = "**English** שלום עולם בדיקה ארוכה בעברית";
            Assert.Equal(FlowDirection.LeftToRight, markdown.FlowDirection);
        });
    }

    [Fact]
    public void ExtractText_SkipsUnrenderedDataObjects()
    {
        var panel = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Hello" },
                new ContentControl { Content = new[] { new PlainPayload() } }
            }
        };

        var text = ChatContentExtractor.ExtractText(panel);

        Assert.Equal("Hello", text);
    }

    [Fact]
    public async Task ExtractSelectedText_FindsNestedSelectableTextBlock()
    {
        await _fixture.Dispatch(() =>
        {
            var panel = new StackPanel();
            panel.Children.Add(new ContentControl
            {
                Content = new SelectableTextBlock
                {
                    Text = "copy only this part",
                    SelectionStart = 10,
                    SelectionEnd = 19
                }
            });

            Assert.Equal("this part", ChatContentExtractor.ExtractSelectedText(panel));
        });
    }

    [Fact]
    public void ExtractText_UsesAttachmentDisplayText()
    {
        var attachment = new StrataFileAttachment
        {
            FileName = "notes.txt",
            FileSize = "4 KB"
        };

        Assert.Equal("notes.txt (4 KB)", ChatContentExtractor.ExtractText(attachment));
    }

    [Fact]
    public void ConfirmEdit_ReplacesRegularTextBlockWithSelectableTextBlock()
    {
        var message = new StrataChatMessage
        {
            Content = new TextBlock
            {
                Text = "Before",
                TextWrapping = TextWrapping.NoWrap,
                FontSize = 17,
                FontStyle = FontStyle.Italic,
                LineHeight = 24
            },
            EditText = "After"
        };

        ConfirmEdit(message);

        var content = Assert.IsType<SelectableTextBlock>(message.Content);
        Assert.Equal("After", content.Text);
        Assert.Equal(TextWrapping.NoWrap, content.TextWrapping);
        Assert.Equal(17, content.FontSize);
        Assert.Equal(FontStyle.Italic, content.FontStyle);
        Assert.Equal(24, content.LineHeight);
    }

    [Fact]
    public void ConfirmEdit_CreatesSelectableTextBlockForPlainReplacementContent()
    {
        var message = new StrataChatMessage
        {
            Content = new Border(),
            EditText = "Plain edited message"
        };

        ConfirmEdit(message);

        var content = Assert.IsType<SelectableTextBlock>(message.Content);
        Assert.Equal("Plain edited message", content.Text);
        Assert.Equal(TextWrapping.Wrap, content.TextWrapping);
    }

    [Fact]
    public async Task EditButtons_StillWorkAfterDetachReattach()
    {
        var result = await _fixture.Dispatch(() =>
        {
            var command = new RecordingCommand();
            var message = new StrataChatMessage
            {
                Template = BuildChatMessageTemplate(),
                IsEditable = true,
                Content = new TextBlock { Text = "Before" },
                EditText = "Before",
                EditConfirmedCommand = command
            };

            var host = new Border();
            var window = new Window { Width = 420, Height = 260, Content = host };
            host.Child = message;
            window.Show();
            message.ApplyTemplate();
            Dispatcher.UIThread.RunJobs();

            host.Child = null;
            Dispatcher.UIThread.RunJobs();
            host.Child = message;
            Dispatcher.UIThread.RunJobs();

            Click(FindButton(message, "PART_EditButton"));
            var editOpened = message.IsEditing;

            message.EditText = "After";
            Click(FindButton(message, "PART_SaveButton"));
            var editClosed = !message.IsEditing;

            window.Close();
            return (editOpened, editClosed, command.ExecuteCount, command.LastParameter);
        });

        Assert.True(result.editOpened);
        Assert.True(result.editClosed);
        Assert.Equal(1, result.ExecuteCount);
        Assert.Equal("After", Assert.IsType<string>(result.LastParameter));
    }

    [Fact]
    public void BeginEdit_WhenInlineEditDisabled_InvokesHostEditCommandOnly()
    {
        var command = new RecordingCommand();
        var eventRaised = false;
        var message = new StrataChatMessage
        {
            UseInlineEdit = false,
            Content = new TextBlock { Text = "Original message" },
            EditCommand = command
        };
        message.EditRequested += (_, _) => eventRaised = true;

        InvokePrivate(message, "BeginEdit");

        Assert.Equal(1, command.ExecuteCount);
        Assert.True(eventRaised);
        Assert.False(message.IsEditing);
        Assert.Null(message.EditText);
        var content = Assert.IsType<TextBlock>(message.Content);
        Assert.Equal("Original message", content.Text);
    }

    [Fact]
    public async Task ExtractCopyText_PrefersCachedContextMenuSelection()
    {
        await _fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage
            {
                Content = new SelectableTextBlock { Text = "Whole message text" }
            };

            SetPrivateField(message, "_contextMenuSelectionText", "cached selected text");

            var copy = ExtractCopyText(message);

            Assert.Equal("cached selected text", copy.Text);
            Assert.True(copy.IsSelection);
        });
    }

    [Fact]
    public async Task ExtractCopyText_NoSelectionUsesWholeMessageText()
    {
        await _fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage
            {
                Content = new SelectableTextBlock { Text = "Whole message text" }
            };

            var copy = ExtractCopyText(message);

            Assert.Equal("Whole message text", copy.Text);
            Assert.False(copy.IsSelection);
        });
    }

    [Fact]
    public async Task RebuildContextMenuItems_NoSelectionShowsWholeMessageActions()
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                Content = new SelectableTextBlock { Text = "Whole message text" }
            };
            SetPrivateField(message, "_contextMenu", menu);

            InvokePrivate(message, "RebuildContextMenuItems");

            var headers = Assert
                .IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource)
                .OfType<MenuItem>()
                .Select(static item => item.Header?.ToString())
                .ToArray();
            Assert.DoesNotContain("Copy message", headers);
            Assert.Contains("Copy as", headers);
            Assert.DoesNotContain("Markdown", headers);
            Assert.DoesNotContain("Rich text", headers);
            Assert.DoesNotContain("Copy entire response", headers);
            Assert.DoesNotContain("Copy selected text", headers);
        });
    }

    [Fact]
    public async Task RebuildContextMenuItems_SelectionKeepsTheFormatSubmenu()
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                Content = new SelectableTextBlock { Text = "Whole message text" }
            };
            SetPrivateField(message, "_contextMenu", menu);
            SetPrivateField(message, "_contextMenuSelectionText", "selected text");

            InvokePrivate(message, "RebuildContextMenuItems");

            var headers = Assert
                .IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource)
                .OfType<MenuItem>()
                .Select(static item => item.Header?.ToString())
                .ToArray();
            Assert.DoesNotContain("Copy selected text", headers);
            Assert.DoesNotContain("Copy entire response", headers);
            Assert.DoesNotContain("Copy message", headers);
            Assert.Contains("Copy as", headers);
            var copyAs = Assert.IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource).OfType<MenuItem>()
                .Single(item => item.Header?.ToString() == "Copy as");
            Assert.Equal(new[] { "Plain text", "Markdown", "Rich text" },
                copyAs.Items.OfType<MenuItem>().Select(item => item.Header?.ToString()));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("first\n\nsecond")]
    public async Task HostCanExtendTheMessageMenuWithTheCapturedSelection(string? selected)
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage { Content = new SelectableTextBlock { Text = "Whole message" } };
            SetPrivateField(message, "_contextMenu", menu);
            SetPrivateField(message, "_contextMenuSelectionText", selected);
            var action = new MenuItem { Header = "Explain" };
            message.PreparingContextMenu += (_, e) =>
            {
                Assert.Equal(selected, e.SelectedText);
                e.Items.Insert(0, action);
            };

            InvokePrivate(message, "RebuildContextMenuItems");
            var items = Assert.IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource).OfType<MenuItem>().ToList();
            Assert.Same(action, items[0]);
            Assert.Contains(items, item => item.Name == "CopyAsMenuItem");
        });
    }

    [Fact]
    public void CopyRequestedEventArgs_ExposeTheChosenFormat()
    {
        var args = new StrataCopyRequestedEventArgs(
            StrataChatMessage.CopyRequestedEvent,
            "**Lumi**",
            isSelection: false,
            StrataCopyFormat.RichText);

        Assert.Equal(StrataCopyFormat.RichText, args.Format);
    }

    [Fact]
    public async Task ShareAction_IsOptInLocalizedAndRaisesAHostEvent()
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage { Content = "An excellent result" };
            SetPrivateField(message, "_contextMenu", menu);
            InvokePrivate(message, "RebuildContextMenuItems");
            Assert.DoesNotContain(Assert.IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource).OfType<MenuItem>(),
                item => item.Header?.ToString() == "Share");

            message.CanShare = true;
            message.ShareLabel = "Share prompt";
            var raised = 0;
            message.ShareRequested += (_, _) => raised++;
            InvokePrivate(message, "RebuildContextMenuItems");
            var share = Assert.IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource).OfType<MenuItem>()
                .Single(item => item.Header?.ToString() == "Share prompt");
            share.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1, raised);
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ShareAction_IsUnavailableDuringStreamingOrEditing(bool streaming, bool editing)
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage
            {
                CanShare = true, ShareLabel = "Share prompt", IsStreaming = streaming, IsEditing = editing
            };
            SetPrivateField(message, "_contextMenu", menu);
            InvokePrivate(message, "RebuildContextMenuItems");
            Assert.DoesNotContain(Assert.IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource).OfType<MenuItem>(),
                item => item.Header?.ToString() == "Share prompt");
        });
    }

    [Fact]
    public async Task RebuildContextMenuItems_CanReplyOffersReply_AfterTheCopyActions()
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                CanReply = true,
                Content = new SelectableTextBlock { Text = "Whole message text" }
            };
            StrataReplyRequestedEventArgs? request = null;
            message.ReplyRequested += (_, args) => request = args;
            SetPrivateField(message, "_contextMenu", menu);

            InvokePrivate(message, "RebuildContextMenuItems");

            var items = Assert.IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource).ToArray();
            Assert.Equal("Copy as", Assert.IsType<MenuItem>(items[0]).Header);
            var reply = items.OfType<MenuItem>().Single(item => item.Header?.ToString() == "Reply");
            Assert.Equal("Reply", reply.Header?.ToString());

            reply.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            Assert.NotNull(request);
            Assert.False(request!.IsSelection);
            Assert.Equal("Whole message text", request.Text);
            Assert.Same(message, request.Source);
        });
    }

    [Fact]
    public async Task RebuildContextMenuItems_CanReplyWithSelection_RepliesToTheSelection()
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                CanReply = true,
                ReplySelectionLabel = "Ask about this",
                Content = new SelectableTextBlock { Text = "Whole message text" }
            };
            StrataReplyRequestedEventArgs? request = null;
            message.ReplyRequested += (_, args) => request = args;
            SetPrivateField(message, "_contextMenu", menu);
            SetPrivateField(message, "_contextMenuSelectionText", "message");

            InvokePrivate(message, "RebuildContextMenuItems");

            var reply = Assert.IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource).OfType<MenuItem>()
                .Single(item => item.Header?.ToString() == "Ask about this");
            Assert.Equal("Ask about this", reply.Header?.ToString());

            reply.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            Assert.NotNull(request);
            Assert.True(request!.IsSelection);
            Assert.Equal("message", request.Text);
        });
    }

    [Theory]
    [InlineData(true, "message", true)]
    [InlineData(true, null, false)]
    [InlineData(false, "message", false)]
    public async Task RebuildContextMenuItems_OffersCommentOnlyOnASelectionThatCanBeCommentedOn(
        bool canComment, string? selection, bool offered)
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                CanReply = true,
                CanComment = canComment,
                CommentSelectionLabel = "Note on this",
                Content = new SelectableTextBlock { Text = "Whole message text" }
            };
            SetPrivateField(message, "_contextMenu", menu);
            SetPrivateField(message, "_contextMenuSelectionText", selection);

            InvokePrivate(message, "RebuildContextMenuItems");

            var headers = Assert.IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource).OfType<MenuItem>()
                .Select(static item => item.Header?.ToString()).ToArray();
            Assert.Equal(offered, headers.Contains("Note on this"));
        });
    }

    [Fact]
    public async Task ExcerptLocator_FindsAnExcerptWithinABlock_AndAcrossBlocks()
    {
        await _fixture.Dispatch(() =>
        {
            var first = new SelectableTextBlock { Text = "Keep each method small and focused." };
            // Inline code is padded with U+2005 on both sides in the rendered text.
            var second = new SelectableTextBlock { Text = "Name \u2005things\u2005 clearly so code reads." };
            var third = new SelectableTextBlock { Text = "Test the edges." };
            var blocks = new[] { first, second, third };

            var inside = Assert.Single(StrataExcerptLocator.Locate(blocks, "small and focused"));
            Assert.Same(first, inside.Block);
            Assert.Equal("small and focused", first.Text![inside.Start..inside.End]);

            // Rendering artifacts in the text don't stop a match; the span covers them in the text's own positions.
            var padded = Assert.Single(StrataExcerptLocator.Locate(blocks, "things clearly"));
            Assert.Equal("things\u2005 clearly", second.Text![padded.Start..padded.End]);

            // A selection across blocks joins its parts with a blank line; each is found in its own block.
            var across = StrataExcerptLocator.Locate(blocks, "focused.\n\nName things clearly so code reads.\n\nTest the");
            Assert.Equal([first, second, third], across.Select(static span => span.Block));
            Assert.Equal("focused.", first.Text![across[0].Start..across[0].End]);
            Assert.Equal("Test the", third.Text![across[2].Start..across[2].End]);

            // An empty block between two others, as a table cell can be, adds nothing to a selection across them.
            Assert.Equal([first, third], StrataExcerptLocator.Locate(
                [first, new SelectableTextBlock(), third], "focused.\n\nTest the").Select(static span => span.Block));

            // A quote cut short at the host's limit still finds its opening.
            Assert.Single(StrataExcerptLocator.Locate(blocks, "Keep each method\u2026"));
            Assert.Empty(StrataExcerptLocator.Locate(blocks, "not in this message"));
            Assert.Empty(StrataExcerptLocator.Locate(blocks, "  "));
        });
    }

    [Theory]
    [InlineData("$$\\text{Revenue} = \\text{Price}$$\n\nPrice is what one unit costs.", "Price", "Price")]
    [InlineData("The rate $r = growth$ matters.\n\nThe growth is slow.", "growth", "growth")]
    [InlineData("The cost $c_0$ goes in the cost $ column.", "cost $", "cost $")]
    [InlineData("Only $r = growth$ has it.", "growth", "\uFFFC")]
    public async Task ExcerptLocator_PrefersTheWordsOfTheTextToThoseOfAFormula(string source, string excerpt, string found)
    {
        await _fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown { Markdown = source, IsInline = true, StreamingRebuildThrottleMs = 0 };
            var window = ShowWithPopups(markdown);
            try
            {
                Dispatcher.UIThread.RunJobs();
                var span = Assert.Single(StrataExcerptLocator.Locate(StrataTextSelection.TextAndFormulasIn(markdown), excerpt));
                Assert.Equal(found, StrataTextSelection.GetSelectableText(span.Block)[span.Start..span.End]);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    // A quote holds a formula as LaTeX, where the text only has its drawing, and a long one may end inside it.
    [InlineData("The area $x^2$ grows fast.", "The area $x\u2026", "The area \uFFFC")]
    [InlineData("Result:\n\n$$x^2$$\n\nso it holds.", "Result:\n\n$$x\u2026", "Result:")]
    // Paragraphs in a row share one block of text, with a blank line inside it.
    [InlineData("First.\n\nSecond.\n\n$$x^2$$\n\nso it holds.", "First.\n\nSecond.\n\n$$x\u2026", "First.\n\nSecond.")]
    public async Task CommentHighlights_MarkTheWordsOfAQuoteWithAFormula(string source, string opening, string marked)
    {
        await _fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown { Markdown = source, IsInline = true, StreamingRebuildThrottleMs = 0 };
            var window = new Window { Width = 480, Height = 240, Content = markdown };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
            {
                Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
            });
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                StrataTextSelection.SelectAll(markdown);
                var quote = StrataTextSelection.GetSelectedText(markdown);
                Assert.Equal(source, quote);

                markdown.CommentHighlights = [new StrataCommentHighlight(quote!, "Why?")];
                window.UpdateLayout();

                var marks = markdown.CommentHighlightLayer!.Marks;
                Assert.All(markdown.GetVisualDescendants().OfType<SelectableTextBlock>(), text => Assert.Equal(
                    text.TextLayout.HitTestTextRange(0, StrataTextSelection.GetSelectableText(text).Length)
                        .Where(static line => line.Width > 0),
                    marks.Where(mark => ReferenceEquals(mark.Block, text)).Select(static mark => mark.BlockRect)));

                var span = Assert.Single(StrataExcerptLocator.Locate(
                    StrataTextSelection.TextAndFormulasIn(markdown), opening));
                Assert.Equal(marked,
                    StrataTextSelection.GetSelectableText(span.Block)[span.Start..span.End].Replace("\r", ""));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task CommentHighlights_MarkTheirWordsInTheText_UntilTheyAreCleared()
    {
        await _fixture.Dispatch(() =>
        {
            var (window, message, text) = ShowSelectableMessage("Hello brave new world", canReply: true);
            message.CanComment = true;

            message.CommentHighlights = [new StrataCommentHighlight("brave new", "Why brave?")];
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var layer = Assert.Single(message.GetVisualChildren().OfType<StrataCommentHighlightLayer>());
            Assert.False(message.CanRebindTranscriptMessage);
            var mark = Assert.Single(layer.Marks);
            Assert.Same(text, mark.Block);
            var words = text.TextLayout.HitTestTextRange(6, "brave new".Length).Single();
            Assert.Equal(words.Width, mark.BlockRect.Width, 1);
            Assert.False(layer.IsHitTestVisible);

            message.CommentHighlights = null;
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(message.GetVisualChildren().OfType<StrataCommentHighlightLayer>());
            Assert.True(message.CanRebindTranscriptMessage);
            window.Close();
        });
    }

    [Fact]
    public async Task ClickingALinkInCommentedWords_LeavesTheCommentClosed()
    {
        await _fixture.Dispatch(async () =>
        {
            var markdown = new StrataMarkdown { Markdown = "Read the [docs](https://example.com) first, then build." };
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                CanReply = true,
                CanComment = true,
                Content = markdown
            };
            var window = ShowWithPopups(message);
            try
            {
                SelectableTextBlock? text = null;
                for (var i = 0; i < 50 && text is null; i++)
                {
                    await Task.Delay(16);
                    Dispatcher.UIThread.RunJobs();
                    text = markdown.GetVisualDescendants().OfType<SelectableTextBlock>()
                        .FirstOrDefault(block => StrataTextSelection.GetSelectableText(block).Contains("docs", StringComparison.Ordinal));
                }

                Assert.NotNull(text);
                message.CommentHighlights = [new StrataCommentHighlight("Read the docs first", "Is this the right page?")];
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.NotEmpty(Assert.Single(message.GetVisualChildren().OfType<StrataCommentHighlightLayer>()).Marks);

                Point At(string word)
                {
                    var start = StrataTextSelection.GetSelectableText(text).IndexOf(word, StringComparison.Ordinal);
                    return text.TextLayout.HitTestTextRange(start, word.Length).First().Center
                           + new Vector(text.Padding.Left, text.Padding.Top);
                }

                // A click on the link opens the link alone; elsewhere in the marked words it opens the comment.
                Assert.NotNull(markdown.GetLinkAtPoint(text, At("docs")));
                message.ShowSelectionReply(text, At("docs"));
                Dispatcher.UIThread.RunJobs();
                Assert.False(message.IsCommentEditorOpen);

                message.ShowSelectionReply(text, At("Read"));
                Dispatcher.UIThread.RunJobs();
                Assert.True(message.IsCommentEditorOpen);
                Assert.Equal("Is this the right page?", message.CommentEditorBox!.Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("The rate $r_0$ matters here.", "rate", "matters", "rate $r_0$ matters")]
    [InlineData(@"- Set \(r_0\) with `rate = 1` first.", "Set", "first", @"Set \(r_0\) with rate = 1 first")]
    public async Task SelectionActions_QuoteAFormulaAmongItsWords(string source, string from, string to, string quote)
    {
        await _fixture.Dispatch(() =>
        {
            var markdown = new StrataMarkdown { Markdown = source, IsInline = true, StreamingRebuildThrottleMs = 0 };
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                CanReply = true,
                CanComment = true,
                CanAsk = true,
                Content = markdown
            };
            var quotes = new List<string>();
            message.ReplyRequested += (_, args) => quotes.Add(args.Text);
            message.AskRequested += (_, args) => quotes.Add(args.Text);
            message.CommentRequested += (_, args) => quotes.Add(args.Text);
            var window = ShowWithPopups(message);
            try
            {
                Dispatcher.UIThread.RunJobs();
                var text = Assert.Single(markdown.GetVisualDescendants().OfType<SelectableTextBlock>());
                var words = StrataTextSelection.GetSelectableText(text);
                var end = words.IndexOf(to, StringComparison.Ordinal) + to.Length;

                foreach (var action in new[] { "Reply", "Ask", "Comment" })
                {
                    DragSelect(window, text, words.IndexOf(from, StringComparison.Ordinal), end);
                    // Focus moving to the actions clears the selection and restores it.
                    text.SelectionEnd = end - 1;
                    text.SelectionEnd = end;
                    Dispatcher.UIThread.RunJobs();
                    Press($"PART_Selection{action}Button");
                }
                message.CommentEditorBox!.Text = "Why?";
                Press("PART_CommentSubmitButton");
                Assert.Equal([quote, quote, quote], quotes);

                message.CommentHighlights = [new StrataCommentHighlight(quotes[2], "Why?")];
                window.UpdateLayout();
                Assert.Equal(
                    text.TextLayout.HitTestTextRange(words.IndexOf(from, StringComparison.Ordinal), end - words.IndexOf(from, StringComparison.Ordinal)),
                    message.GetVisualChildren().OfType<StrataCommentHighlightLayer>().Single().Marks.Select(static mark => mark.BlockRect));
            }
            finally
            {
                window.Close();
            }

            void Press(string name)
            {
                window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }
        });
    }

    /// <summary>A window with an overlay layer for popups, which the headless platform has no windows for.</summary>
    private static Window ShowWithPopups(Control content)
    {
        var window = new Window
        {
            Width = 480,
            Height = 240,
            Template = new FuncControlTemplate<Window>((owner, scope) =>
            {
                var layers = new VisualLayerManager
                {
                    EnableOverlayLayer = true,
                    Child = new Avalonia.Controls.Presenters.ContentPresenter
                    {
                        Name = "PART_ContentPresenter",
                        [!Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] =
                            new Avalonia.Data.Binding(nameof(Window.Content)) { Source = owner },
                    }.RegisterInNameScope(scope),
                };
                SetEnablePopupOverlayLayer(layers, true);
                return layers;
            }),
        };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        window.Content = content;
        window.Show();
        return window;
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "set_EnablePopupOverlayLayer")]
    private static extern void SetEnablePopupOverlayLayer(VisualLayerManager layers, bool value);

    [Fact]
    public async Task RebuildContextMenuItems_WithoutCanReply_OffersNoReply()
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                Content = new SelectableTextBlock { Text = "Whole message text" }
            };
            SetPrivateField(message, "_contextMenu", menu);

            InvokePrivate(message, "RebuildContextMenuItems");

            var headers = Assert
                .IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource)
                .OfType<MenuItem>()
                .Select(static item => item.Header?.ToString())
                .ToArray();
            Assert.DoesNotContain("Reply", headers);
            Assert.DoesNotContain("Reply to selection", headers);
        });
    }

    [Fact]
    public async Task ReplyButton_RaisesAWholeMessageReply()
    {
        var request = await _fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage
            {
                Template = BuildChatMessageTemplate(),
                Role = StrataChatRole.Assistant,
                CanReply = true,
                Content = new TextBlock { Text = "Answer" }
            };
            StrataReplyRequestedEventArgs? raised = null;
            message.ReplyRequested += (_, args) => raised = args;
            var window = new Window { Width = 420, Height = 260, Content = message };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Click(FindButton(message, "PART_ReplyButton"));

            window.Close();
            return raised;
        });

        Assert.NotNull(request);
        Assert.False(request!.IsSelection);
        Assert.Equal("Answer", request.Text);
    }

    /// <summary>
    /// A message that cannot be replied to shows no Reply affordance and never floats the selection
    /// pill: selecting its text stays plain text selection. (Opening the pill needs a popup host this
    /// headless app lacks, so select, press and dismiss are covered through the real view by Lumi's
    /// headless ChatView tests.)
    /// </summary>
    [Fact]
    public async Task SelectingText_WithoutCanReply_OffersNoReplyAffordance()
    {
        await _fixture.Dispatch(() =>
        {
            var (window, message, text) = ShowSelectableMessage("Hello brave new world", canReply: false);
            Assert.False(FindButton(message, "PART_ReplyButton").IsVisible);

            DragSelect(window, text, from: 6, to: 11);

            Assert.Equal("brave", text.SelectedText);
            Assert.Null(SelectionReplyPopup(message));
            window.Close();
        });
    }

    /// <summary>A message wraps its words, and what is in it inherits that. A line cut there would end after a word or two.</summary>
    [Fact]
    public async Task InAMessage_ALineThatRunsOutOfRoomIsCutAtItsEnd()
    {
        await _fixture.Dispatch(() =>
        {
            var file = new StrataFileAttachment { FileName = "Budget for the trip in the last week of spring.xlsx" };
            var sources = new StrataThink { Label = "3 sources", Meta = "docs.example.com, everythingaboutsprings.example.com" };
            var window = new Window { Width = 340, Height = 400 };
            window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/")) { Source = new Uri("avares://StrataTheme/StrataTheme.axaml") });
            window.Show();
            window.Content = new StrataChatMessage { Role = StrataChatRole.Assistant, Content = new StackPanel { Children = { file, sources } } };
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            AssertCutAtItsEnd(file, "PART_FileName");
            AssertCutAtItsEnd(sources, "PART_MetaText");
            window.Close();

            static void AssertCutAtItsEnd(Control owner, string name)
            {
                var text = owner.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == name);
                var line = Assert.Single(text.TextLayout.TextLines);
                Assert.True(line.HasCollapsed);
                Assert.True(line.Length >= text.Text!.Length, $"The line is only {line.Length} of its {text.Text.Length} characters.");
            }
        });
    }

    [Fact]
    public async Task AHostThatAnswersMenusItself_TurnsTheMessagesOwnOff()
    {
        await _fixture.Dispatch(() =>
        {
            var (window, message, text) = ShowSelectableMessage("Hello", canReply: true);
            Assert.Same(message.ContextMenu, text.ContextMenu);
            Assert.True(FindButton(message, "PART_MoreButton").IsVisible);

            message.HasContextMenu = false;
            Assert.Null(message.ContextMenu);
            Assert.Null(text.ContextMenu);
            Assert.False(FindButton(message, "PART_MoreButton").IsVisible);

            message.HasContextMenu = true;
            Assert.NotNull(message.ContextMenu);
            Assert.Same(message.ContextMenu, text.ContextMenu);
            Assert.True(FindButton(message, "PART_MoreButton").IsVisible);
            window.Close();
        });
    }

    [Fact]
    public async Task CanReply_RevealsTheReplyActionInTheRealTemplate()
    {
        await _fixture.Dispatch(() =>
        {
            var (window, message, _) = ShowSelectableMessage("Hello", canReply: true);

            var reply = FindButton(message, "PART_ReplyButton");
            var glyph = reply.GetVisualDescendants().OfType<Path>().Single(path => path.IsVisible);
            Assert.True(reply.IsVisible);
            Assert.Contains(":can-reply", message.Classes);
            Assert.Same(reply.Foreground, glyph.Stroke);

            message.IsReplySource = true;
            Assert.Contains(":reply-source", message.Classes);
            Assert.True(message.TryFindResource("Brush.AccentDefault", message.ActualThemeVariant, out var accent));
            Assert.Same(accent, reply.Foreground);
            Assert.Same(accent, glyph.Stroke);
            window.Close();
        });
    }

    [Fact]
    public async Task AssistantActions_WrapBelowTheAnswerWithoutReducingItsWidth()
    {
        await _fixture.Dispatch(() =>
        {
            var (window, message, _) = ShowSelectableMessage("A full-width answer.", canReply: true);
            message.Author = "An intentionally long assistant model caption";
            message.Timestamp = "09:42";
            message.TimestampToolTip = "Sunday, October 11, 2026 09:42:00 (+03:00)";
            message.CanShare = true;
            message.ShareLabel = "Share prompt";
            // Mock headless glyphs are wider; Lumi's Skia-backed test covers the 300px footer.
            window.Width = 360;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var header = message.GetVisualDescendants().OfType<WrapPanel>()
                .Single(panel => panel.Name == "PART_HeaderRow");
            var actions = message.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_ActionLayer");
            var bubble = message.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_Bubble");
            var timestamp = message.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Name == "PART_Timestamp");
            Assert.Same(header, actions.Parent);
            Assert.Same(actions, header.Children[0]);
            Assert.True(actions.IsVisualAncestorOf(FindButton(message, "PART_ShareButton")));
            Assert.Equal(message.TimestampToolTip, ToolTip.GetTip(timestamp));
            Assert.Equal(message.Bounds.Width, bubble.Bounds.Width);
            var bubbleEnd = bubble.TranslatePoint(default, message)!.Value.Y + bubble.Bounds.Height;
            Assert.True(header.TranslatePoint(default, message)!.Value.Y >= bubbleEnd);
            var actionsEnd = actions.TranslatePoint(default, message)!.Value.Y + actions.Bounds.Height;
            Assert.True(timestamp.TranslatePoint(default, message)!.Value.Y >= actionsEnd);
            Assert.True(message.ClipToBounds);
            var initialHeight = message.Bounds.Height;

            message.AreActionsRevealed = true;
            window.UpdateLayout();
            Assert.True(actions.IsHitTestVisible);
            Assert.Equal(initialHeight, message.Bounds.Height);
            var messageArea = new Rect(message.Bounds.Size);
            foreach (var button in actions.GetVisualDescendants().OfType<Button>().Where(button => button.IsVisible))
            {
                Assert.Single(button.GetVisualDescendants().OfType<Path>(), path => path.IsVisible);
                // The message clips to its bounds, so each action's outermost chrome must fit inside it.
                var ring = button.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_FocusRing");
                var chrome = new Rect(ring.TranslatePoint(default, message)!.Value, ring.Bounds.Size);
                Assert.True(messageArea.Contains(chrome), $"{button.Name} chrome {chrome} is clipped to {messageArea}.");
            }

            message.Role = StrataChatRole.User;
            message.Author = "";
            message.Classes.Add("compact-user-meta");
            window.UpdateLayout();
            Assert.Equal("PART_BubbleRow", Assert.IsType<Grid>(actions.Parent).Name);
            Assert.False(header.IsVisible);
            var userTime = message.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Name == "PART_ActionTimestamp");
            Assert.True(userTime.IsVisible);
            Assert.Equal("09:42", userTime.Text);
            Assert.Equal(message.TimestampToolTip, ToolTip.GetTip(userTime));
            Assert.True(actions.IsVisualAncestorOf(userTime));
            message.Author = "Lumi Manager · Review";
            Assert.True(header.IsVisible);
            Assert.False(timestamp.IsVisible);
            message.Timestamp = "";
            Assert.False(userTime.IsVisible);
            Assert.False(FindButton(message, "PART_MoreButton").IsVisible);
            Assert.DoesNotContain(actions.GetVisualDescendants().OfType<Path>(), path => path.IsVisible);
            window.Close();
        });
    }

    [Fact]
    public async Task AssistantFooter_ArrivesWithTheFinishedAnswerAndStaysPutWhileScrolling()
    {
        await _fixture.Dispatch(() =>
        {
            var (window, message, _) = ShowSelectableMessage("Answer", canReply: true);
            var header = message.GetVisualDescendants().OfType<WrapPanel>()
                .Single(panel => panel.Name == "PART_HeaderRow");
            var actions = message.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_ActionLayer");

            message.IsStreaming = true;
            Assert.False(header.IsVisible);
            message.IsStreaming = false;
            Assert.True(header.IsVisible);

            message.IsHostScrolling = true;
            Assert.True(actions.IsHitTestVisible);
            message.Role = StrataChatRole.User;
            message.AreActionsRevealed = true;
            Assert.False(actions.IsHitTestVisible);
            message.IsHostScrolling = false;
            Assert.True(actions.IsHitTestVisible);
            window.Close();
        });
    }

    [Fact]
    public async Task ChangingRole_MovesTheHeaderWithoutAttachingItAgain()
    {
        await _fixture.Dispatch(() =>
        {
            var (window, message, _) = ShowSelectableMessage("Answer", canReply: true);
            var header = message.GetVisualDescendants().OfType<WrapPanel>()
                .Single(panel => panel.Name == "PART_HeaderRow");
            var bubble = message.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_Bubble");
            var detached = 0;
            header.DetachedFromLogicalTree += (_, _) => detached++;

            message.Role = StrataChatRole.User;
            window.UpdateLayout();
            Assert.True(header.TranslatePoint(default, message)!.Value.Y < bubble.TranslatePoint(default, message)!.Value.Y);
            message.Role = StrataChatRole.Assistant;
            window.UpdateLayout();

            // Reordered in place: a header attached again would style its whole subtree again.
            Assert.Equal(0, detached);
            var bubbleEnd = bubble.TranslatePoint(default, message)!.Value.Y + bubble.Bounds.Height;
            Assert.True(header.TranslatePoint(default, message)!.Value.Y >= bubbleEnd);
            window.Close();
        });
    }

    [Fact]
    public async Task Retry_IsHiddenWhenUnsupportedOrStreaming()
    {
        await _fixture.Dispatch(() =>
        {
            var (window, message, _) = ShowSelectableMessage("Answer", canReply: true);
            var retry = FindButton(message, "PART_RegenerateButton");
            Assert.True(retry.IsVisible);
            message.CanRegenerate = false;
            Assert.False(retry.IsVisible);
            message.CanRegenerate = true;
            Assert.True(retry.IsVisible);
            message.IsStreaming = true;
            Assert.False(retry.IsVisible);
            window.Close();
        });
    }

    private static (Window Window, StrataChatMessage Message, SelectableTextBlock Text) ShowSelectableMessage(
        string content,
        bool canReply)
    {
        var text = new SelectableTextBlock { Text = content, FontSize = 16 };
        var message = new StrataChatMessage
        {
            Role = StrataChatRole.Assistant,
            Author = "Strata",
            CanReply = canReply,
            Content = text
        };
        // The real theme, so the message gets its actual template. Styles go in before the content
        // so the control theme resolves when the message attaches.
        var window = new Window { Width = 480, Height = 240 };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        window.Content = message;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        message.ApplyTemplate();
        Dispatcher.UIThread.RunJobs();
        return (window, message, text);
    }

    private static void DragSelect(Window window, SelectableTextBlock text, int from, int to)
    {
        Point PointAt(int index)
        {
            var caret = text.TextLayout.HitTestTextPosition(index);
            return text.TranslatePoint(new Point(caret.X + 0.5, caret.Center.Y), window)!.Value;
        }

        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        text.RaiseEvent(new PointerPressedEventArgs(
            text,
            pointer,
            window,
            PointAt(from),
            0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None));
        text.RaiseEvent(new PointerEventArgs(
            InputElement.PointerMovedEvent,
            text,
            pointer,
            window,
            PointAt(to),
            1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other),
            KeyModifiers.None));
        text.RaiseEvent(new PointerReleasedEventArgs(
            text,
            pointer,
            window,
            PointAt(to),
            2,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None,
            MouseButton.Left));
        Dispatcher.UIThread.RunJobs();
    }

    private static Popup? SelectionReplyPopup(StrataChatMessage message) =>
        typeof(StrataChatMessage)
            .GetField("_selectionReplyPopup", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(message) as Popup;

    [Theory]
    [InlineData("Plain text", StrataCopyFormat.Text)]
    [InlineData("Markdown", StrataCopyFormat.Markdown)]
    [InlineData("Rich text", StrataCopyFormat.RichText)]
    public async Task CopyFormatMenuItem_RaisesTheChosenFormat(string header, StrataCopyFormat expectedFormat)
    {
        await _fixture.Dispatch(() =>
        {
            var menu = new ContextMenu();
            var message = new StrataChatMessage
            {
                Content = new StrataMarkdown { Markdown = "**Lumi**" }
            };
            StrataCopyFormat? observedFormat = null;
            message.CopyRequested += (_, args) => observedFormat = args.Format;
            SetPrivateField(message, "_contextMenu", menu);
            InvokePrivate(message, "RebuildContextMenuItems");

            var item = Assert
                .IsAssignableFrom<IEnumerable<object>>(menu.ItemsSource)
                .OfType<MenuItem>()
                .Single(menuItem => menuItem.Header?.ToString() == "Copy as")
                .Items.OfType<MenuItem>()
                .Single(menuItem => string.Equals(menuItem.Header?.ToString(), header, StringComparison.Ordinal));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            Assert.Equal(expectedFormat, observedFormat);
        });
    }

    /// <summary>
    /// A finger cannot hover, so before <c>:actions-revealed</c> existed the copy/edit/regenerate bar
    /// was permanently invisible and non-hit-testable on a touch device — every message action was
    /// unreachable from the Lumi mobile app.
    /// </summary>
    [Fact]
    public async Task TouchTap_TogglesTheActionBarBecauseTouchCannotHover()
    {
        await _fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.User,
                Content = new SelectableTextBlock { Text = "Tap me" }
            };

            Assert.False(message.AreActionsRevealed);

            Tap(message, PointerType.Touch);
            Assert.True(message.AreActionsRevealed);
            Assert.Contains(":actions-revealed", message.Classes);

            Tap(message, PointerType.Touch);
            Assert.False(message.AreActionsRevealed);
            Assert.DoesNotContain(":actions-revealed", message.Classes);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MouseClick_RevealsActionsOnlyWhenHostOptsIn(bool optIn)
    {
        await _fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.User,
                Content = new SelectableTextBlock { Text = "Click me" },
                RevealActionsOnClick = optIn
            };

            Release(message, PointerType.Mouse);
            Assert.False(message.AreActionsRevealed);
            Tap(message, PointerType.Mouse);
            Assert.Equal(optIn, message.AreActionsRevealed);
            Tap(message, PointerType.Mouse);
            Assert.False(message.AreActionsRevealed);
        });
    }

    [Fact]
    public async Task TouchReleaseWithoutOwnedPress_DoesNotRevealActions()
    {
        await _fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.User,
                Content = new SelectableTextBlock { Text = "Orphan release" }
            };

            Release(message, PointerType.Touch);

            Assert.False(message.AreActionsRevealed);
        });
    }

    [Fact]
    public async Task TouchTapFromNestedSelectableTextRevealsActions()
    {
        await _fixture.Dispatch(() =>
        {
            var text = new SelectableTextBlock { Text = "Nested text" };
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                Content = text,
                Template = new FuncControlTemplate<StrataChatMessage>((_, _) => new Border { Child = text })
            };
            var window = new Window { Content = message, Width = 320, Height = 180 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(message, text.GetVisualAncestors());
            Tap(text, PointerType.Touch);

            Assert.True(message.AreActionsRevealed);
            window.Close();
        });
    }

    [Fact]
    public async Task NewPrimaryTouchRecoversAfterScrollOwnedRelease()
    {
        await _fixture.Dispatch(() =>
        {
            var message = new StrataChatMessage
            {
                Role = StrataChatRole.Assistant,
                Content = new SelectableTextBlock { Text = "Scroll then tap" }
            };
            var stale = new Avalonia.Input.Pointer(
                Avalonia.Input.Pointer.GetNextFreeId(),
                PointerType.Touch,
                isPrimary: true);
            message.RaiseEvent(new PointerPressedEventArgs(
                message,
                stale,
                message,
                default,
                0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None));

            Tap(message, PointerType.Touch);

            Assert.True(message.AreActionsRevealed);
        });
    }

    private static void Release(StrataChatMessage message, PointerType pointerType)
    {
        var pointer = new Avalonia.Input.Pointer(
            Avalonia.Input.Pointer.GetNextFreeId(), pointerType, isPrimary: true);
        message.RaiseEvent(new PointerReleasedEventArgs(
            message,
            pointer,
            message,
            default,
            0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None,
            MouseButton.Left));
    }

    private static void Tap(StrataChatMessage message, PointerType pointerType)
    {
        var pointer = new Avalonia.Input.Pointer(
            Avalonia.Input.Pointer.GetNextFreeId(), pointerType, isPrimary: true);
        message.RaiseEvent(new PointerPressedEventArgs(
            message,
            pointer,
            message,
            default,
            0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None));
        message.RaiseEvent(new PointerReleasedEventArgs(
            message,
            pointer,
            message,
            default,
            1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None,
            MouseButton.Left));
    }

    private static void Tap(Control source, PointerType pointerType)
    {
        var pointer = new Avalonia.Input.Pointer(
            Avalonia.Input.Pointer.GetNextFreeId(), pointerType, isPrimary: true);
        var root = TopLevel.GetTopLevel(source) ?? source;
        source.RaiseEvent(new PointerPressedEventArgs(
            source,
            pointer,
            root,
            default,
            0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None));
        source.RaiseEvent(new PointerReleasedEventArgs(
            source,
            pointer,
            root,
            default,
            1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None,
            MouseButton.Left));
    }

    private static void ConfirmEdit(StrataChatMessage message)
    {
        var method = typeof(StrataChatMessage).GetMethod("ConfirmEdit", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(method);
        method!.Invoke(message, null);
    }

    private static FuncControlTemplate<StrataChatMessage> BuildChatMessageTemplate() =>
        new((_, scope) =>
        {
            var streamBar = new Border { Name = "PART_StreamBar" };
            var bubble = new Border { Name = "PART_Bubble" };
            var actionLayer = new Border { Name = "PART_ActionLayer" };
            var editArea = new Border { Name = "PART_EditArea" };
            var editBox = new TextBox { Name = "PART_EditBox" };
            var editHint = new TextBlock { Name = "PART_EditHint" };
            var copyButton = new Button { Name = "PART_CopyButton" };
            var editButton = new Button { Name = "PART_EditButton" };
            var regenerateButton = new Button { Name = "PART_RegenerateButton" };
            var saveButton = new Button { Name = "PART_SaveButton" };
            var cancelButton = new Button { Name = "PART_CancelButton" };
            var editSeparator = new Border { Name = "PART_EditSep" };
            var regenerateSeparator = new Border { Name = "PART_RegenerateSep" };
            var replyButton = new Button { Name = "PART_ReplyButton" };

            actionLayer.Child = new StackPanel
            {
                Children =
                {
                    copyButton,
                    editSeparator,
                    editButton,
                    regenerateSeparator,
                    regenerateButton
                }
            };
            editArea.Child = new StackPanel
            {
                Children =
                {
                    editBox,
                    editHint,
                    saveButton,
                    cancelButton
                }
            };

            scope.Register("PART_StreamBar", streamBar);
            scope.Register("PART_Bubble", bubble);
            scope.Register("PART_ActionLayer", actionLayer);
            scope.Register("PART_EditArea", editArea);
            scope.Register("PART_EditBox", editBox);
            scope.Register("PART_EditHint", editHint);
            scope.Register("PART_CopyButton", copyButton);
            scope.Register("PART_EditButton", editButton);
            scope.Register("PART_RegenerateButton", regenerateButton);
            scope.Register("PART_SaveButton", saveButton);
            scope.Register("PART_CancelButton", cancelButton);
            scope.Register("PART_EditSep", editSeparator);
            scope.Register("PART_RegenerateSep", regenerateSeparator);
            scope.Register("PART_ReplyButton", replyButton);

            return new StackPanel
            {
                Children =
                {
                    replyButton,
                    streamBar,
                    bubble,
                    actionLayer,
                    editArea
                }
            };
        });

    private static Button FindButton(StrataChatMessage message, string name) =>
        message.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static void Click(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static (string Text, bool IsSelection) ExtractCopyText(StrataChatMessage message)
    {
        var method = typeof(StrataChatMessage).GetMethod("ExtractCopyText", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(method);
        var result = method!.Invoke(message, null);

        Assert.NotNull(result);
        var resultType = result!.GetType();
        var text = Assert.IsType<string>(resultType.GetProperty("Text")?.GetValue(result));
        var isSelection = Assert.IsType<bool>(resultType.GetProperty("IsSelection")?.GetValue(result));

        return (text, isSelection);
    }

    private static void InvokePrivate(StrataChatMessage message, string name)
    {
        var method = typeof(StrataChatMessage).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(method);
        method!.Invoke(message, null);
    }

    private static void SetPrivateField<T>(StrataChatMessage message, string name, T value)
    {
        var field = typeof(StrataChatMessage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(field);
        field!.SetValue(message, value);
    }

    private sealed class RecordingCommand : ICommand
    {
        public int ExecuteCount { get; private set; }
        public object? LastParameter { get; private set; }

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            ExecuteCount++;
            LastParameter = parameter;
        }
    }
}
