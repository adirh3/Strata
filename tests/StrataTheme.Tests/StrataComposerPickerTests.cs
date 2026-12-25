using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

/// <summary>
/// The composer's + menu, its Skills, Chats and Agents lists, the chips they add, the # list that offers
/// chats ahead of files, and the microphone beside send: the paths a user takes to bring skills,
/// agents and other chats into a message.
/// </summary>
[Collection("Avalonia UI")]
public class StrataComposerPickerTests
{
    private readonly AvaloniaFixture _fixture;

    public StrataComposerPickerTests(AvaloniaFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public Task ComposerPopupsUseTheStandardOpeningDuration() => _fixture.Dispatch(() =>
    {
        var host = Host.Create();
        try
        {
            host.Composer.Models = new[] { "Test model" };
            OfferEverything(host.Composer);
            host.Window.UpdateLayout();
            var modelPicker = host.Composer.GetVisualDescendants().OfType<StrataModelPicker>().Single();
            TemplatedControl[] pickers = [modelPicker, host.ChatPicker, host.AgentPicker, host.SkillPicker, host.ConnectorPicker];
            foreach (var picker in pickers)
                picker.ApplyTemplate();

            Popup[] popups =
            [
                Part<Popup>(host.Composer, "_autoCompletePopup"),
                AddPopup(host),
                Part<Popup>(modelPicker, "_modelPickerPopup"),
                PopupOf(host.ChatPicker), PopupOf(host.AgentPicker), PopupOf(host.SkillPicker),
                Part<Popup>(host.ConnectorPicker, "_popup")
            ];
            Assert.All(popups, popup =>
            {
                Assert.True(PopupAnimationHelper.GetEnableOverlayAnimation(popup));
                Assert.Equal(TimeSpan.FromMilliseconds(220), PopupAnimationHelper.GetOpenAnimationDuration(popup));
            });
        }
        finally { host.Window.Close(); }
    });

    [Fact]
    public async Task ManageFooterKeepsItsLabelAndIconInSyncAndExecutesItsCommand()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            try
            {
                var command = new RecordingCommand();
                var picker = host.SkillPicker;
                picker.ManageCommand = command;
                Open(picker);
                var manage = Part<Button>(picker, "_manageButton");
                manage.Foreground = Brushes.Magenta;
                manage.FontSize = 17;
                host.Window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                var label = manage.GetVisualDescendants().OfType<TextBlock>().Single();
                var icon = manage.GetVisualDescendants().OfType<PathIcon>().Single();
                Assert.Same(manage.Foreground, label.Foreground);
                Assert.Same(manage.Foreground, icon.Foreground);
                Assert.Equal(manage.FontSize, label.FontSize);
                Click(manage);
                Assert.Equal(1, command.ExecuteCount);
                Assert.False(PopupOf(picker).IsOpen);
            }
            finally { host.Window.Close(); }
        });
    }

    [Fact]
    public async Task SkillPicker_ChoosesASkill_StaysOpen_AndRemovesItThroughTheHostCommand()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            var picker = host.SkillPicker;
            Open(picker);

            Assert.Equal(["Code Helper", "Code Reviewer", "Deck Builder"], RowNames(picker));
            Assert.DoesNotContain(":has-selection", picker.Classes);

            PressRow(picker, "Code Reviewer");

            var added = Assert.IsType<StrataComposerChip>(Assert.Single(host.Skills));
            Assert.Equal("Code Reviewer", added.Name);
            Assert.True(PopupOf(picker).IsOpen);
            Assert.Contains(":has-selection", picker.Classes);
            Assert.Equal("1", Part<TextBlock>(picker, "_countText").Text);
            Assert.Single(host.Composer.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("composer-skill-chip"));

            // Removing goes through the same command as the chip's remove button, so the host stays the
            // single owner of which skills are on.
            PressRow(picker, "Code Reviewer");
            Assert.Equal(1, host.SkillRemoved.ExecuteCount);
            Assert.Equal("Code Reviewer", host.SkillRemoved.LastParameter);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task SkillPicker_Search_RanksMatches_AndEnterChoosesTheBest()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            var picker = host.SkillPicker;
            Open(picker);

            picker.SearchText = "deck";
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Deck Builder", RowNames(picker).First());
            Key(Part<TextBox>(picker, "_searchBox"), Avalonia.Input.Key.Enter);

            Assert.Equal("Deck Builder", Assert.IsType<StrataComposerChip>(Assert.Single(host.Skills)).Name);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task ChatPicker_RefreshesItsChats_AddsTheChosenOne_AndCloses()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            var picker = host.ChatPicker;
            Open(picker);

            Assert.Equal(1, host.ChatsRequested.ExecuteCount);
            Assert.Equal(["Trip to Japan", "Q4 budget"], RowNames(picker));

            PressRow(picker, "Q4 budget");

            var chat = Assert.IsType<StrataComposerChip>(Assert.Single(host.Chats));
            Assert.Equal(BudgetId, chat.Value);
            Assert.False(PopupOf(picker).IsOpen);
            var chip = Assert.Single(host.Composer.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("composer-chat-chip"));
            Assert.Contains(chip.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Q4 budget");

            // Reopened, the chat it already carries leads the list, checked.
            Open(picker);
            Assert.Equal(["Q4 budget", "Trip to Japan"], RowNames(picker));
            Assert.Contains("selected", Rows(picker)[0].Classes);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task ChatChip_RemoveButton_TakesTheChatOut_AndRaisesChatRemoved()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            host.Chats.Add(Budget);
            Dispatcher.UIThread.RunJobs();
            object? removed = null;
            host.Composer.ChatRemoved += (_, args) => removed = args.Item;

            var chip = host.Composer.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Classes.Contains("composer-chat-chip"));
            var remove = chip.GetVisualDescendants().OfType<Button>().Single();
            Assert.Equal("Remove Q4 budget", Avalonia.Automation.AutomationProperties.GetName(remove));
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(host.Chats);
            Assert.Same(Budget, removed);
            Assert.DoesNotContain(host.Composer.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("composer-chat-chip"));
            host.Window.Close();
        });
    }

    [Fact]
    public async Task ChatPicker_CanReaddAChatAfterDeletingItsInlineReference()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            host.Composer.PromptText = "Compare #[Q4 budget] with this";
            host.Chats.Add(Budget with { InlineText = "#[Q4 budget]" });
            host.Composer.PromptText = "Compare with this";

            var picker = host.ChatPicker;
            Open(picker);
            Assert.DoesNotContain(Rows(picker), row => row.Classes.Contains("selected"));
            PressRow(picker, "Q4 budget");

            var added = Assert.IsType<StrataComposerChip>(Assert.Single(host.Chats));
            Assert.Equal(BudgetId, added.Value);
            Assert.Null(added.InlineText);
            Assert.Equal("Compare with this", host.Composer.PromptText);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task HashReference_ListsChatsBeforeFiles_AsksForChatsOnce_AndChoosingAChatAddsItsChip()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            host.Composer.AvailableFiles = new[] { new StrataComposerChip("budget.xlsx", "📄", Value: @"C:\docs\budget.xlsx") };
            var input = host.Composer.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_Input");
            input.Focus();

            host.Window.KeyTextInput("#");
            Dispatcher.UIThread.RunJobs();
            host.Window.KeyTextInput("b");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, host.ChatsRequested.ExecuteCount);
            Assert.True(Part<Popup>(host.Composer, "_autoCompletePopup").IsOpen);
            var kinds = AutoCompleteKinds(host.Composer);
            Assert.Equal(ChipKind.Chat, kinds.First());
            Assert.Contains(ChipKind.File, kinds);
            Assert.True(kinds.IndexOf(ChipKind.File) > kinds.LastIndexOf(ChipKind.Chat));

            Key(input, Avalonia.Input.Key.Enter);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(BudgetId, Assert.IsType<StrataComposerChip>(Assert.Single(host.Chats)).Value);
            Assert.Equal(string.Empty, host.Composer.PromptText);
            Assert.False(Part<Popup>(host.Composer, "_autoCompletePopup").IsOpen);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task HashReference_WithoutChats_StillWaitsForTheHostsFiles()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create(withChats: false);
            var input = host.Composer.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_Input");
            input.Focus();

            host.Window.KeyTextInput("#");
            Dispatcher.UIThread.RunJobs();
            Assert.False(Part<Popup>(host.Composer, "_autoCompletePopup").IsOpen);
            Assert.Equal(0, host.ChatsRequested.ExecuteCount);

            host.Composer.AvailableFiles = new[] { new StrataComposerChip("notes.md", "📄", Value: @"C:\notes.md") };
            Dispatcher.UIThread.RunJobs();

            Assert.True(Part<Popup>(host.Composer, "_autoCompletePopup").IsOpen);
            Assert.Equal([ChipKind.File], AutoCompleteKinds(host.Composer));
            host.Window.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HashReference_InsertsAtTheCaretAndShowsAnAttachmentChip_WhenChatResultsArriveAsynchronously(bool mobile)
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            if (mobile)
                host.Composer.Classes.Add("mobile");
            var results = new ObservableCollection<StrataComposerChip>();
            host.Composer.AvailableChats = results;
            host.Composer.InlinesChatReferences = true;
            host.Composer.PromptText = "Compare with this one";
            host.Input.Focus();
            host.Input.CaretIndex = "Compare ".Length;
            host.Window.KeyTextInput("#b");
            Dispatcher.UIThread.RunJobs();

            var popup = Part<Popup>(host.Composer, "_autoCompletePopup");
            Assert.False(popup.IsOpen);
            results.Add(Budget);
            Dispatcher.UIThread.RunJobs();
            Assert.True(popup.IsOpen);
            Key(host.Input, Avalonia.Input.Key.Enter);
            Dispatcher.UIThread.RunJobs();

            var chip = Assert.IsType<StrataComposerChip>(Assert.Single(host.Chats));
            Assert.Equal(BudgetId, chip.Value);
            Assert.Equal("#[Q4 budget]", chip.InlineText);
            Assert.Equal("Compare #[Q4 budget] with this one", host.Composer.PromptText);
            Assert.Equal("Compare #[Q4 budget] ".Length, host.Input.CaretIndex);
            var attachments = Part<WrapPanel>(host.Composer, "_inlineChatChips");
            Assert.True(attachments.IsVisible);
            Assert.Contains("composer-chat-chip", Assert.Single(attachments.Children).Classes);
            Assert.DoesNotContain(Part<Panel>(host.Composer, "_chipsRow").Children,
                border => border.Classes.Contains("composer-chat-chip"));
            Assert.False(popup.IsOpen);

            host.Composer.PromptText = "Compare with this one";
            Assert.False(attachments.IsVisible);
            host.Composer.PromptText = "Compare #[Q4 budget] with this one";
            Assert.True(attachments.IsVisible);

            var remove = Assert.Single(attachments.GetVisualDescendants().OfType<Button>());
            if (mobile)
                Assert.True(remove is { Width: >= 48, Height: >= 48 });
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Compare with this one", host.Composer.PromptText);
            Assert.Empty(host.Chats);
            Assert.False(attachments.IsVisible);
            host.Window.Close();
        });
    }

    [Theory]
    [InlineData("/", false)]
    [InlineData("/", true)]
    [InlineData("#", false)]
    [InlineData("#", true)]
    public async Task AutoComplete_KeepsRoundedGlassInsideItsElevatedSurface(string trigger, bool dark)
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            try
            {
                host.Window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                host.Composer.AvailableFiles =
                    new[] { new StrataComposerChip("notes.md", Value: @"C:\notes.md") };
                Assert.True(host.Input.Focus());
                host.Window.KeyTextInput(trigger);
                Dispatcher.UIThread.RunJobs();
                host.Window.UpdateLayout();

                var popup = Part<Popup>(host.Composer, "_autoCompletePopup");
                Assert.True(popup.IsOpen);
                Assert.True(popup.IsUsingOverlayLayer);
                var surface = Assert.IsType<Border>(popup.Child);
                Assert.Equal(new Avalonia.Thickness(10), surface.Margin);
                Assert.Equal(new Avalonia.CornerRadius(14), surface.CornerRadius);
                Assert.False(surface.ClipToBounds);
                Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color);
                Assert.Equal(BoxShadows.Parse("0 18 48 -10 #48000000, 0 4 14 0 #22000000"), surface.BoxShadow);

                var glass = Assert.IsType<Border>(surface.Child);
                Assert.True(glass.ClipToBounds);
                Assert.Equal(new Avalonia.CornerRadius(13), glass.CornerRadius);
                var frost = Assert.Single(glass.GetVisualDescendants().OfType<StrataBackdropBlur>());
                Assert.Equal(glass.CornerRadius, frost.CornerRadius);
                Assert.Equal(surface.Bounds.Width - 2, glass.Bounds.Width);
                Assert.Equal(surface.Bounds.Height - 2, glass.Bounds.Height);
                Assert.NotEmpty(AutoCompleteKinds(host.Composer));

                Key(host.Input, Avalonia.Input.Key.Escape);
                Dispatcher.UIThread.RunJobs();
                Assert.False(popup.IsOpen);
                Assert.Equal(trigger, host.Composer.PromptText);
            }
            finally
            {
                host.Window.Close();
            }
        });
    }

    [Fact]
    public async Task HashReference_KeepsWaitingForFiles_WhenItsEmptyListFinishesClosingLater()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            Assert.True(host.Input.Focus());
            host.Window.KeyTextInput("#");
            Dispatcher.UIThread.RunJobs();
            host.Window.KeyTextInput("z");
            Dispatcher.UIThread.RunJobs();
            var popup = Part<Popup>(host.Composer, "_autoCompletePopup");
            Assert.False(popup.IsOpen);

            // A popup reports Closed after its closing fade, once the list has already moved on.
            typeof(StrataChatComposer)
                .GetMethod("OnAutoCompletePopupClosed", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(host.Composer, [popup, EventArgs.Empty]);

            host.Composer.AvailableFiles = new[] { new StrataComposerChip("zones.md", "📄", Value: @"C:\zones.md") };
            Dispatcher.UIThread.RunJobs();

            Assert.True(popup.IsOpen);
            Assert.Equal([ChipKind.File], AutoCompleteKinds(host.Composer));
            host.Window.Close();
        });
    }

    [Fact]
    public async Task EmptyList_DrawsItsLineIcon()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            host.Composer.AvailableSkills = Array.Empty<StrataComposerChip>();
            Dispatcher.UIThread.RunJobs();

            host.SkillPicker.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();

            var empty = PopupOf(host.SkillPicker).GetLogicalDescendants().OfType<StackPanel>()
                .Single(panel => panel.Name == "PART_Empty");
            Assert.True(empty.IsVisible);
            var icon = Assert.Single(empty.GetLogicalDescendants().OfType<StrataLineIcon>());
            Assert.NotNull(icon.Data);
            Assert.Empty(empty.GetLogicalDescendants().OfType<PathIcon>());
            host.Window.Close();
        });
    }

    [Fact]
    public async Task NarrowComposer_ShrinksThePickersToTheirIcons()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create(width: 900);
            Assert.True(host.SkillPicker.ShowLabel);
            Assert.DoesNotContain(":icon-only", host.SkillPicker.Classes);

            host.Window.Width = 460;
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(":narrow", host.Composer.Classes);
            Assert.False(host.SkillPicker.ShowLabel);
            Assert.Contains(":icon-only", host.ChatPicker.Classes);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task Pickers_HideWhenTheHostOffersNothingToPick_AndOnTouch()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create(withChats: false);
            Assert.True(host.SkillPicker.IsVisible);
            Assert.False(host.ChatPicker.IsVisible);

            host.Composer.Classes.Add("mobile");
            Dispatcher.UIThread.RunJobs();
            Assert.False(host.SkillPicker.IsVisible);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task AddMenu_ListsEverythingAMessageCanBringIn_RecentChatsFirst()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            host.Chats.Add(Budget);
            OfferEverything(host.Composer);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(":has-add-options", host.Composer.Classes);

            OpenAddMenu(host);

            Assert.True(AddPopup(host).IsOpen);
            Assert.Contains(":add-open", host.Composer.Classes);
            Assert.Equal(1, host.ChatsRequested.ExecuteCount);
            // The chat already in the message is not offered again.
            Assert.Equal(
                ["Files & photos", "Trip to Japan, 5m ago", "All chats", "Skills", "Agents", "Connectors, 2 on", "Project"],
                AddMenuRowNames(host));

            Key(AddMenuRows(host)[0], Avalonia.Input.Key.Escape);
            Dispatcher.UIThread.RunJobs();
            Assert.False(AddPopup(host).IsOpen);
            Assert.DoesNotContain(":add-open", host.Composer.Classes);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task AddMenu_RowsAddARecentChat_OrOpenTheListTheyName()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            OfferEverything(host.Composer);
            var attach = new RecordingCommand();
            var attachRequested = 0;
            host.Composer.AttachCommand = attach;
            host.Composer.AttachRequested += (_, _) => attachRequested++;
            Dispatcher.UIThread.RunJobs();

            OpenAddMenu(host);
            PressAddMenuRow(host, "Trip to Japan, 5m ago");
            Assert.Equal(TripId, Assert.IsType<StrataComposerChip>(Assert.Single(host.Chats)).Value);
            Assert.False(AddPopup(host).IsOpen);

            OpenAddMenu(host);
            Assert.Contains("Q4 budget, 2h ago", AddMenuRowNames(host));
            Assert.DoesNotContain("Trip to Japan, 5m ago", AddMenuRowNames(host));
            PressAddMenuRow(host, "All chats");
            Assert.True(PopupOf(host.ChatPicker).IsOpen);
            host.ChatPicker.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();

            OpenAddMenu(host);
            PressAddMenuRow(host, "Skills");
            Assert.True(PopupOf(host.SkillPicker).IsOpen);
            host.SkillPicker.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();

            OpenAddMenu(host);
            PressAddMenuRow(host, "Connectors, 2 on");
            Assert.True(host.ConnectorPicker.IsDropDownOpen);
            host.ConnectorPicker.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();

            OpenAddMenu(host);
            PressAddMenuRow(host, "Agents");
            Assert.True(PopupOf(host.AgentPicker).IsOpen);
            host.AgentPicker.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();

            OpenAddMenu(host);
            PressAddMenuRow(host, "Project");
            Assert.Equal("$", host.Composer.PromptText);
            Assert.True(Part<Popup>(host.Composer, "_autoCompletePopup").IsOpen);
            Assert.Equal([ChipKind.Project], AutoCompleteKinds(host.Composer));
            Key(host.Input, Avalonia.Input.Key.Escape);
            Dispatcher.UIThread.RunJobs();

            OpenAddMenu(host);
            PressAddMenuRow(host, "Files & photos");
            Assert.Equal(1, attach.ExecuteCount);
            Assert.Equal(1, attachRequested);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task AddMenu_ArrowKeysWalkTheRows_AndEscapeReturnsToWriting()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            OfferEverything(host.Composer);
            Dispatcher.UIThread.RunJobs();

            OpenAddMenu(host);
            var rows = AddMenuRows(host);
            Assert.True(rows[0].IsFocused);

            Key(rows[0], Avalonia.Input.Key.Down);
            Assert.True(rows[1].IsFocused);
            Key(rows[1], Avalonia.Input.Key.End);
            Assert.True(rows[^1].IsFocused);
            Key(rows[^1], Avalonia.Input.Key.Down);
            Assert.True(rows[0].IsFocused);
            Key(rows[0], Avalonia.Input.Key.Up);
            Assert.True(rows[^1].IsFocused);

            Key(rows[^1], Avalonia.Input.Key.Escape);
            Dispatcher.UIThread.RunJobs();
            Assert.False(AddPopup(host).IsOpen);
            Assert.True(host.Input.IsFocused);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task AddMenu_KeepsTheComposerEngaged_WhileItsOpen_AndAfterAChoice()
    {
        await _fixture.Dispatch(() =>
        {
            var outside = new Button { Content = "Outside" };
            var host = Host.Create(beside: outside);
            var composer = host.Composer;
            var disengaged = 0;
            composer.Classes.CollectionChanged += (_, e) =>
            {
                if (e.OldItems?.Contains(":engaged") == true)
                    disengaged++;
            };
            Assert.True(host.Input.Focus());
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(":engaged", composer.Classes);

            // The menu opens in the overlay layer and takes the keyboard, outside the composer's visual tree.
            OpenAddMenu(host);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(":focus-within", composer.Classes);
            Assert.Contains(":engaged", composer.Classes);

            // A choice closes the menu and hands the keyboard back without a disengaged moment in between.
            PressAddMenuRow(host, "Trip to Japan, 5m ago");
            Dispatcher.UIThread.RunJobs();
            Assert.True(host.Input.IsFocused);
            Assert.Contains(":engaged", composer.Classes);
            Assert.Equal(0, disengaged);

            // Leaving for elsewhere while the menu is open disengages once the menu has closed.
            OpenAddMenu(host);
            Dispatcher.UIThread.RunJobs();
            Assert.True(outside.Focus());
            Assert.Contains(":engaged", composer.Classes);
            AddPopup(host).IsOpen = false;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(":engaged", composer.Classes);
            host.Window.Close();
        });
    }

    [Theory]
    [InlineData(false, "Review [the guide](https://example.org/guide \"Read more\") today")]
    [InlineData(true, "Review https://example.org/guide or https://other.example/docs")]
    public Task LinkMenuCopiesTheAddressAtThePointerOrKeyboardCaret(bool pointer, string draft) => _fixture.Dispatch(async () =>
    {
        var host = Host.Create();
        try
        {
            host.Composer.HighlightsMarkdown = true;
            host.Composer.PromptText = draft;
            host.Window.UpdateLayout();
            var input = host.Input;
            var menu = input.ContextMenu!;
            input.Focus();
            void RequestMenu(int index)
            {
                if (pointer)
                {
                    var presenter = input.FindDescendantOfType<ComposerTextPresenter>()!;
                    var glyph = presenter.TextLayout.HitTestTextRange(index, 1).Single();
                    var point = presenter.TranslatePoint(glyph.Center, host.Window)!.Value;
                    host.Window.MouseMove(point);
                    host.Window.MouseDown(point, MouseButton.Right);
                    host.Window.MouseUp(point, MouseButton.Right);
                }
                else
                {
                    input.CaretIndex = index;
                    input.RaiseEvent(new ContextRequestedEventArgs());
                }
                Dispatcher.UIThread.RunJobs();
                Assert.True(menu.IsOpen);
            }

            input.CaretIndex = draft.Length;
            RequestMenu(draft.IndexOf("guide", StringComparison.Ordinal));
            var copy = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, InteractiveLabels.Current["linkCopy"]));
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            menu.Closed += (_, _) => closed.TrySetResult();
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("https://example.org/guide", await host.Window.Clipboard!.TryGetTextAsync());
            Assert.Equal(draft, host.Composer.PromptText);

            input.Focus();
            RequestMenu(2);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, InteractiveLabels.Current["linkCopy"]));
        }
        finally { host.Window.Close(); }
    });

    [Fact]
    public async Task InputContextMenu_KeepsTheComposerEngaged_WhileItsOpen()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            Assert.True(host.Input.Focus());
            Dispatcher.UIThread.RunJobs();

            // The menu belongs to the input, not to the composer's template. Walking it with the keyboard
            // takes the keyboard out of the composer.
            var menu = host.Input.ContextMenu!;
            menu.Open(host.Input);
            Dispatcher.UIThread.RunJobs();
            Assert.True(menu.IsOpen);
            Assert.True(menu.Items.OfType<MenuItem>().First().Focus());
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(":focus-within", host.Composer.Classes);
            Assert.Contains(":engaged", host.Composer.Classes);

            menu.Close();
            Assert.True(host.Input.Focus());
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(":engaged", host.Composer.Classes);
            host.Window.Close();
        });
    }

    [Fact]
    public Task PlainComposer_ReplaysItsSweep_WhenTheKeyboardComesBackFromItsMenu() =>
        _fixture.Dispatch(async () =>
        {
            // The plain composer's line follows keyboard focus, so it draws again, sweep and all, on return.
            var host = Host.Create();
            var sweep = host.Composer.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_FocusSweep");
            Assert.True(host.Input.Focus());
            await Task.Delay(500);
            Dispatcher.UIThread.RunJobs();
            Assert.True(StrataTheme.Animation.LifecycleOffsetSweep.IsRunning(sweep));

            OpenAddMenu(host);
            Dispatcher.UIThread.RunJobs();
            Assert.False(StrataTheme.Animation.LifecycleOffsetSweep.IsRunning(sweep));

            AddPopup(host).IsOpen = false;
            Assert.True(host.Input.Focus());
            await Task.Delay(500);
            Dispatcher.UIThread.RunJobs();
            Assert.True(StrataTheme.Animation.LifecycleOffsetSweep.IsRunning(sweep));
            host.Window.Close();
        });

    [Fact]
    public async Task AddButton_HidesWithNothingToAdd_AndOnTouch()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create(withChats: false);
            var wrap = host.Composer.GetVisualDescendants().OfType<Panel>().Single(panel => panel.Name == "PART_AddWrap");
            Assert.True(wrap.IsVisible);

            host.Composer.AvailableSkills = null;
            host.Composer.CanAttach = false;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(":has-add-options", host.Composer.Classes);
            Assert.False(wrap.IsVisible);

            host.Composer.CanAttach = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(wrap.IsVisible);

            host.Composer.Classes.Add("mobile");
            Dispatcher.UIThread.RunJobs();
            Assert.False(wrap.IsVisible);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task MicrophoneDictatesBesideSend_AndSendStepsAsideWhileListening()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            var composer = host.Composer;
            var voice = 0;
            var send = 0;
            composer.VoiceRequested += (_, _) => voice++;
            composer.SendRequested += (_, _) => send++;
            var buttons = composer.GetVisualDescendants().OfType<Button>().ToList();
            var microphone = buttons.Single(candidate => candidate.Name == "PART_VoiceButton");
            var sendButton = buttons.Single(candidate => candidate.Name == "PART_SendButton");
            Dispatcher.UIThread.RunJobs();

            Assert.True(microphone.IsEffectivelyVisible);
            Assert.True(sendButton.IsEffectivelyVisible);
            Assert.Equal("Dictate", Avalonia.Automation.AutomationProperties.GetName(microphone));
            Assert.Equal("Send", Avalonia.Automation.AutomationProperties.GetName(sendButton));
            Click(microphone);
            Assert.Equal((1, 0), (voice, send));

            // An empty send never dictates: it has nothing to send.
            Click(sendButton);
            Assert.Equal((1, 0), (voice, send));

            composer.IsRecording = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Stop dictating", Avalonia.Automation.AutomationProperties.GetName(microphone));
            Assert.False(sendButton.IsEffectivelyVisible);
            Click(microphone);
            Assert.Equal((2, 0), (voice, send));

            composer.IsRecording = false;
            composer.PromptText = "Plan my week";
            Dispatcher.UIThread.RunJobs();
            Assert.True(sendButton.IsEffectivelyVisible);
            Assert.True(microphone.IsEffectivelyVisible);
            Click(sendButton);
            Assert.Equal((2, 1), (voice, send));

            // Dictating while Lumi works is fine: the microphone stays beside the stop button.
            composer.IsBusy = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(microphone.IsEffectivelyVisible);
            composer.IsBusy = false;

            // Without a recognizer, or while editing an earlier message, there is no microphone; touch keeps it.
            composer.CanVoice = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(microphone.IsEffectivelyVisible);
            composer.CanVoice = true;
            composer.IsEditing = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(microphone.IsEffectivelyVisible);
            composer.IsEditing = false;
            composer.Classes.Add("mobile");
            Dispatcher.UIThread.RunJobs();
            Assert.True(microphone.IsEffectivelyVisible);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task Microphone_IsAQuietToolAtRest_AndTheWarmCheckWhileListening()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            var composer = host.Composer;
            var microphone = composer.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_VoiceButton");
            var surface = microphone.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Surface");
            object? Resource(string key) => microphone.TryFindResource(key, microphone.ActualThemeVariant, out var value) ? value : null;
            Dispatcher.UIThread.RunJobs();

            // Like + and the other tools: no disc, secondary text.
            Assert.Contains("composer-tool", microphone.Classes);
            Assert.Same(Resource("Brush.TextSecondary"), microphone.Foreground);
            Assert.True(surface.Background is null || surface.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 });

            // Listening, it is the warm disc with a check, also while pointed at.
            composer.IsRecording = true;
            ((IPseudoClasses)microphone.Classes).Set(":pointerover", true);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(Resource("Brush.ComposerOrbListening"), surface.GetBaseValue(Border.BackgroundProperty).Value);
            Assert.Same(Resource("Brush.TextOnAccent"), microphone.Foreground);
            host.Window.Close();
        });
    }

    /// <summary>A touch composer is filled itself, so its disc to stop has to stand out from that in every theme, and what is on it too.</summary>
    [Theory]
    [InlineData("Light", 1.2, 4.5)]
    [InlineData("Dark", 1.2, 4.5)]
    [InlineData("HighContrast", 3, 4.5)]
    public async Task ATouchComposersStopDiscStandsOut(string theme, double disc, double glyph)
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            host.Window.RequestedThemeVariant = theme switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => StrataThemeVariants.HighContrast
            };
            host.Composer.Classes.Add("mobile");
            host.Composer.PromptText = "Go on";
            Dispatcher.UIThread.RunJobs();
            var send = host.Composer.GetVisualDescendants().OfType<Button>().Single(static button => button.Name == "PART_SendButton");
            var surface = send.GetVisualDescendants().OfType<Border>().Single(static border => border.Name == "PART_Surface");
            var fill = Solid(host.Composer.GetVisualDescendants().OfType<Border>().First(static border => border.Name == "PART_Root").Background);
            if (theme == "HighContrast")
                Assert.True(Contrast(Solid(send.Foreground), Solid(surface.Background)) >= glyph);

            host.Composer.PromptText = "";
            host.Composer.IsBusy = true;
            Dispatcher.UIThread.RunJobs();
            var stop = Over(Solid(surface.Background), fill);
            Assert.True(Contrast(stop, fill) >= disc, $"{stop} on {fill}");
            Assert.True(Contrast(Solid(send.Foreground), stop) >= glyph, $"{send.Foreground} on {stop}");
            host.Window.Close();
        });

        static Color Solid(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

        static Color Over(Color top, Color below)
        {
            byte Mix(byte upper, byte lower) => (byte)Math.Round((upper * top.A + lower * (255 - top.A)) / 255d);
            return Color.FromRgb(Mix(top.R, below.R), Mix(top.G, below.G), Mix(top.B, below.B));
        }

        static double Contrast(Color one, Color other)
        {
            var (a, b) = (Luminance(one), Luminance(other));
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        static double Luminance(Color color)
        {
            static double Linear(byte channel) =>
                channel / 255d is var value && value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }
    }

    [Fact]
    public async Task VoiceBarLanguage_ShowsTheChosenOne_AndItsMenuChoosesAnother()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            var composer = host.Composer;
            composer.CanVoice = true;
            composer.IsRecording = true;
            Dispatcher.UIThread.RunJobs();
            var language = composer.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_VoiceLanguageButton");
            var shown = language.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_VoiceLanguageText");
            Assert.False(language.IsEffectivelyVisible);

            composer.VoiceLanguages = new[] { "Auto-detect", "English", "עברית" };
            composer.MoreVoiceLanguages = new[] { "Deutsch", "Français" };
            composer.SelectedVoiceLanguage = "Auto-detect";
            Dispatcher.UIThread.RunJobs();
            Assert.True(language.IsEffectivelyVisible);
            Assert.Equal("Auto-detect", shown.Text);
            Assert.Equal("Dictation language", Avalonia.Automation.AutomationProperties.GetName(language));

            // The languages offered first, the chosen one checked, and the rest under "More languages".
            Click(language);
            var items = host.Window.GetVisualDescendants().OfType<MenuFlyoutPresenter>().Single()
                .Items.OfType<MenuItem>().ToList();
            Assert.Equal(["Auto-detect", "English", "עברית", "More languages"], items.Select(item => item.Header));
            Assert.IsType<StrataLineIcon>(items[0].Icon);
            Assert.IsNotType<StrataLineIcon>(items[1].Icon);
            var more = items[3].Items.OfType<MenuItem>().ToList();
            Assert.Equal(["Deutsch", "Français"], more.Select(item => item.Header));

            more[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Français", composer.SelectedVoiceLanguage);
            Assert.Equal("Français", shown.Text);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task AgentsList_ChoosesTheAgentAsAChip_LeadsWithIt_AndChoosingItAgainRemovesIt()
    {
        await _fixture.Dispatch(() =>
        {
            var host = Host.Create();
            var composer = host.Composer;
            var agentRemoved = new RecordingCommand();
            composer.AgentRemovedCommand = agentRemoved;
            composer.AvailableAgents = Agents;
            Dispatcher.UIThread.RunJobs();

            OpenAddMenu(host);
            PressAddMenuRow(host, "Agents");
            var list = host.AgentPicker;
            Assert.True(PopupOf(list).IsOpen);
            Assert.Equal(["Coding Lumi", "Daily Lumi"], RowNames(list));
            PressRow(list, "Daily Lumi");

            // Chosen like an @ mention: the agent answers, shows as a chip, and the list closes.
            Assert.Equal("Daily Lumi", composer.AgentName);
            Assert.Equal("daily", composer.AgentValue);
            Assert.Equal("☀", composer.AgentGlyph);
            Assert.False(PopupOf(list).IsOpen);
            Assert.True(composer.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_AgentChip").IsEffectivelyVisible);

            // The + menu names it, and the list leads with it, checked.
            OpenAddMenu(host);
            PressAddMenuRow(host, "Agents, Daily Lumi");
            Assert.Equal(["Daily Lumi", "Coding Lumi"], RowNames(list));
            Assert.Contains("selected", Rows(list)[0].Classes);

            // Choosing it again removes it, the same way as the chip's remove button.
            PressRow(list, "Daily Lumi");
            Assert.Equal(1, agentRemoved.ExecuteCount);
            Assert.False(PopupOf(list).IsOpen);

            // The host clears the agent by name; the @ list then offers every agent again.
            composer.AgentName = null;
            Dispatcher.UIThread.RunJobs();
            Assert.Null(composer.AgentValue);
            Assert.DoesNotContain(":has-agent", composer.Classes);
            host.Window.Close();
        });
    }

    [Fact]
    public async Task ScopedControlStyles_StayWithTheirOwningControls()
    {
        await _fixture.Dispatch(() =>
        {
            var attachment = new StrataFileAttachment { FileName = "report.pdf", CanPreview = true };
            var foreignPreview = new Button { Content = "Other preview", Classes = { "file-preview-action" } };
            var receipt = new StrataActionReceipt { Title = "Submitted", Summary = "Ready", CanOpenSource = true };
            var foreignReceipt = new Button { Content = "Other receipt", Classes = { "receipt-link" } };
            var scrollTemplate = new Avalonia.Controls.Templates.FuncControlTemplate<ScrollViewer>((owner, scope) =>
                new Grid
                {
                    Children =
                    {
                        new Avalonia.Controls.Presenters.ScrollContentPresenter
                        {
                            Name = "PART_ContentPresenter",
                            [!Avalonia.Controls.Presenters.ScrollContentPresenter.ContentProperty] =
                                new Avalonia.Data.Binding(nameof(ScrollViewer.Content)) { Source = owner }
                        }.RegisterInNameScope(scope)
                    }
                });
            var foreignScroll = new ScrollViewer
            {
                Classes = { "model-picker-scroll" },
                Template = scrollTemplate,
                Content = new TextBlock { Text = "Other" }
            };
            var picker = new StrataModelPicker { Models = new[] { "gpt-6-luna" }, SelectedModel = "gpt-6-luna" };

            var host = Host.Create();
            try
            {
                host.Window.Styles.Insert(0, new Style(s => s.OfType<ScrollViewer>())
                {
                    Setters = { new Setter(TemplatedControl.TemplateProperty, scrollTemplate) }
                });
                var panel = new StackPanel { Children = { attachment, foreignPreview, receipt, foreignReceipt, foreignScroll, picker } };
                host.Window.Content = panel;
                Dispatcher.UIThread.RunJobs();
                host.Window.UpdateLayout();

                // StrataFileAttachment preview button keeps file-preview-action; unrelated button keeps default Button aurora.
                var previewBtn = attachment.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_PreviewButton");
                Assert.Equal(11.5, previewBtn.FontSize);
                Assert.False(previewBtn.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Aurora").IsVisible);
                Assert.NotEqual(11.5, foreignPreview.FontSize);
                Assert.True(foreignPreview.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Aurora").IsVisible);

                // StrataActionReceipt keeps its template-scoped button styling; unrelated button keeps default padding/height.
                var disclosure = receipt.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_Disclosure");
                Assert.Equal(26, disclosure.MinHeight);
                Assert.NotEqual(26, foreignReceipt.MinHeight);

                // Unrelated ScrollViewer.model-picker-scroll does not get ColumnSpan=2.
                var foreignPresenter = foreignScroll.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>()
                    .Single(p => p.Name == "PART_ContentPresenter");
                Assert.Equal(1, Grid.GetColumnSpan(foreignPresenter));

                // Model picker list's own ScrollViewer keeps ColumnSpan=2 when opened.
                var pickerButton = picker.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_ModelPickerButton");
                Click(pickerButton);
                Dispatcher.UIThread.RunJobs();
                host.Window.UpdateLayout();
                var popup = picker.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_ModelPickerPopup");
                Assert.True(popup.IsOpen);
                var list = popup.Child!.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "PART_ModelPickerList");
                var listPresenter = list.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>()
                    .Single(p => p.Name == "PART_ContentPresenter");
                Assert.Equal(2, Grid.GetColumnSpan(listPresenter));
            }
            finally
            {
                host.Window.Close();
            }
        });
    }

    // ── Fixtures ──────────────────────────────────────────────────────

    private const string TripId = "1f0d0c1e-0000-4000-8000-000000000001";
    private const string BudgetId = "1f0d0c1e-0000-4000-8000-000000000002";
    private static readonly StrataComposerChip Budget = new("Q4 budget", "💬", SecondaryText: "Home", Value: BudgetId, SourceLabel: "2h ago");

    private static readonly StrataComposerChip[] Agents =
    [
        new("Coding Lumi", "◉", Value: "coding"),
        new("Daily Lumi", "☀", Value: "daily"),
    ];

    private static void OfferEverything(StrataChatComposer composer)
    {
        composer.AvailableAgents = Agents;
        composer.AvailableProjects = new[] { new StrataComposerChip("Lumi", "📁", Value: "lumi") };
        composer.AvailableMcps = new[]
        {
            new StrataComposerChip("GitHub", "🔌"),
            new StrataComposerChip("Slack", "🔌"),
            new StrataComposerChip("Jira", "🔌"),
        };
        composer.McpItems = new ObservableCollection<object>
        {
            new StrataComposerChip("GitHub", "🔌"),
            new StrataComposerChip("Slack", "🔌"),
        };
    }

    private static Popup AddPopup(Host host) => Part<Popup>(host.Composer, "_addPopup");

    private static void OpenAddMenu(Host host)
    {
        Click(host.Composer.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_AddButton"));
        Assert.True(AddPopup(host).IsOpen);
    }

    private static List<Button> AddMenuRows(Host host)
        => Part<StackPanel>(host.Composer, "_addMenuList").Children.OfType<Button>().ToList();

    private static List<string?> AddMenuRowNames(Host host)
        => AddMenuRows(host).Select(Avalonia.Automation.AutomationProperties.GetName).ToList();

    private static void PressAddMenuRow(Host host, string name)
        => Click(AddMenuRows(host).Single(row => Avalonia.Automation.AutomationProperties.GetName(row) == name));

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Open(StrataComposerPicker picker)
    {
        picker.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
    }

    private static List<Border> Rows(StrataComposerPicker picker)
        => Part<StackPanel>(picker, "_list").Children.OfType<Border>()
            .Where(border => border.Classes.Contains("picker-row"))
            .ToList();

    private static List<string?> RowNames(StrataComposerPicker picker)
        => Rows(picker)
            .Select(row => row.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "PickerItemName").Text)
            .ToList();

    private static void PressRow(StrataComposerPicker picker, string name)
    {
        var row = Rows(picker).Single(candidate =>
            candidate.GetLogicalDescendants().OfType<TextBlock>().Any(text => text.Name == "PickerItemName" && text.Text == name));
        row.RaiseEvent(Press(row));
        Dispatcher.UIThread.RunJobs();
    }

    private static Popup PopupOf(StrataComposerPicker picker) => Part<Popup>(picker, "_popup");

    private static List<ChipKind> AutoCompleteKinds(StrataChatComposer composer)
    {
        var entries = (System.Collections.IEnumerable)typeof(StrataChatComposer)
            .GetField("_autoCompleteEntries", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(composer)!;
        return entries.Cast<(Border Control, StrataComposerChip Chip, ChipKind Kind)>().Select(entry => entry.Kind).ToList();
    }

    private static T Part<T>(object owner, string fieldName)
        => (T)owner.GetType()
            .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(owner)!;

    private static void Key(Control target, Key key)
        => target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = target });

    private static PointerPressedEventArgs Press(Control target)
    {
        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        return new PointerPressedEventArgs(
            target,
            pointer,
            TopLevel.GetTopLevel(target)!,
            default,
            0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EnablePopupOverlayLayer")]
    private static extern void SetEnablePopupOverlayLayer(VisualLayerManager layers, bool value);

    private sealed class Host
    {
        public required StrataChatComposer Composer { get; init; }
        public required Window Window { get; init; }
        public required ObservableCollection<object> Skills { get; init; }
        public required ObservableCollection<object> Chats { get; init; }
        public required RecordingCommand SkillRemoved { get; init; }
        public required RecordingCommand ChatsRequested { get; init; }

        public StrataComposerPicker SkillPicker => Picker("PART_SkillPicker");
        public StrataComposerPicker ChatPicker => Picker("PART_ChatPicker");
        public StrataConnectorPicker ConnectorPicker => Composer.GetVisualDescendants().OfType<StrataConnectorPicker>().Single();
        public StrataComposerPicker AgentPicker => Picker("PART_AgentPicker");
        public TextBox Input => Composer.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_Input");

        private StrataComposerPicker Picker(string name)
            => Composer.GetVisualDescendants().OfType<StrataComposerPicker>().Single(picker => picker.Name == name);

        public static Host Create(bool withChats = true, double width = 760, Control? beside = null)
        {
            var skills = new ObservableCollection<object>();
            var chats = new ObservableCollection<object>();
            var skillRemoved = new RecordingCommand();
            var chatsRequested = new RecordingCommand();
            var composer = new StrataChatComposer
            {
                AvailableSkills = new[]
                {
                    new StrataComposerChip("Code Helper", "💻", SecondaryText: "Writes and explains code", SourceLabel: "Lumi"),
                    new StrataComposerChip("Code Reviewer", "🔍", SecondaryText: "Reviews changes", SourceLabel: "Lumi"),
                    new StrataComposerChip("Deck Builder", "📊", SecondaryText: "Builds presentations", SourceLabel: "Plugin"),
                },
                SkillItems = skills,
                SkillRemovedCommand = skillRemoved,
                ChatItems = chats,
                ChatsRequestedCommand = chatsRequested,
            };
            if (withChats)
            {
                composer.AvailableChats = new[]
                {
                    new StrataComposerChip("Trip to Japan", "💬", SecondaryText: "Travel", Value: TripId, SourceLabel: "5m ago"),
                    Budget,
                };
            }

            var window = new Window
            {
                Width = width,
                Height = 640,
                Template = new FuncControlTemplate<Window>((owner, scope) =>
                {
                    var layers = new VisualLayerManager
                    {
                        EnableOverlayLayer = true,
                        Child = new ContentPresenter
                        {
                            Name = "PART_ContentPresenter",
                            [!ContentPresenter.ContentProperty] = new Binding(nameof(Window.Content)) { Source = owner },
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
            window.Content = beside is null ? composer : new StackPanel { Children = { composer, beside } };
            window.Show();
            window.ApplyTemplate();
            Dispatcher.UIThread.RunJobs();
            composer.ApplyTemplate();
            Dispatcher.UIThread.RunJobs();

            return new Host
            {
                Composer = composer,
                Window = window,
                Skills = skills,
                Chats = chats,
                SkillRemoved = skillRemoved,
                ChatsRequested = chatsRequested,
            };
        }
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
