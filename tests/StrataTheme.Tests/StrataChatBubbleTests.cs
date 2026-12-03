using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataChatBubbleTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task Pointer_RaisesQuickReactionsOverTheTopCorner_AndShowsTheActionsAndTimeBesideTheBubble() => fixture.Dispatch(async () =>
    {
        var reactions = new List<string>();
        var bubble = new StrataChatBubble
        {
            Content = new TextBlock { Text = "Sunny, 24°" },
            Timestamp = "11:56",
            ReactCommand = new Command(parameter => reactions.Add((string)parameter!)),
            CopyCommand = new Command(_ => { }),
        };
        var window = Host(bubble);
        try
        {
            var surface = Part<Border>(bubble, "PART_Bubble");
            var actions = Part<StackPanel>(bubble, "PART_Actions");
            var copy = Part<Button>(bubble, "PART_Copy");
            var time = Part<TextBlock>(bubble, "PART_Time");
            var bar = Part<Border>(bubble, "PART_ReactionBar");

            // At rest the actions wait beside the bubble and the reactions over it, unseen and out of reach.
            Assert.Equal(0, actions.Opacity);
            Assert.Equal(0, bar.Opacity);
            Assert.False(Hits(window, copy));
            Assert.True(actions.TranslatePoint(default, bubble)!.Value.X >= surface.Bounds.Right);
            Assert.False(Part<TextBlock>(bubble, "PART_Receipt").IsVisible);

            window.MouseMove(Center(surface, window));
            await SettleAsync();
            Assert.Equal(1, actions.Opacity);
            Assert.Equal(1, time.Opacity);
            Assert.Equal(1, bar.Opacity);
            Assert.True(Hits(window, copy));

            // The pill rises over the bubble's top corner: its foot dips onto the bubble's edge, never its words, and
            // a bubble shorter than the pill lets it run on into the free room beside it rather than past its start.
            var corner = bar.TranslatePoint(default, surface)!.Value;
            var foot = corner.Y + bar.Bounds.Height;
            Assert.InRange(foot, 1, surface.Padding.Top);
            Assert.Equal(8, corner.X, 1);
            Assert.True(bar.Bounds.Width > surface.Bounds.Width);

            var heart = ChoiceOf(bubble, "❤️");
            Assert.True(Assert.IsType<TextBlock>(heart.Content).FontSize >= 18);

            // On the way up to it, it stays, and the emoji are within reach.
            window.MouseMove(Center(heart, window));
            await SettleAsync();
            Assert.Equal(1, bar.Opacity);
            Assert.Equal(1, actions.Opacity);
            Assert.True(Hits(window, heart));

            heart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(["❤️"], reactions);

            // The reaction the bubble wears is lit in its pill.
            bubble.Reaction = "❤️";
            Assert.Contains("current", heart.Classes);
            Assert.DoesNotContain("current", ChoiceOf(bubble, "👍").Classes);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task ALongBubblesReactionsHangFromItsLeadingCorner_WithinIt() => fixture.Dispatch(async () =>
    {
        var bubble = new StrataChatBubble
        {
            Content = new TextBlock
            {
                Text = "A longer message that fills the bubble out to its widest, wider than the pill of reactions.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            },
            ReactCommand = new Command(_ => { }),
        };
        var window = Host(bubble);
        try
        {
            var surface = Part<Border>(bubble, "PART_Bubble");
            var bar = Part<Border>(bubble, "PART_ReactionBar");

            window.MouseMove(Center(surface, window));
            await SettleAsync();

            // Where its reaction lands too, clear of the other side's messages across the chat.
            var corner = bar.TranslatePoint(default, surface)!.Value;
            Assert.True(surface.Bounds.Width > bar.Bounds.Width + 16);
            Assert.Equal(8, corner.X, 1);
            Assert.True(corner.X + bar.Bounds.Width < surface.Bounds.Width);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task TheKeyboardRaisesTheActionsAndReactions_AClickedEmojiNeverHoldsFocus() => fixture.Dispatch(async () =>
    {
        var reactions = new List<string>();
        var bubble = new StrataChatBubble
        {
            Content = new TextBlock { Text = "Sunny, 24°" },
            ReactCommand = new Command(parameter => reactions.Add((string)parameter!)),
            CopyCommand = new Command(_ => { }),
        };
        var composer = new TextBox();
        var window = Host(bubble, composer);
        try
        {
            var actions = Part<StackPanel>(bubble, "PART_Actions");
            var bar = Part<Border>(bubble, "PART_ReactionBar");

            // Tabbing in raises them, and the emoji become stops for the next Tab.
            Assert.True(Part<Button>(bubble, "PART_Copy").Focus(NavigationMethod.Tab));
            await SettleAsync();
            Assert.Equal(1, actions.Opacity);
            Assert.Equal(1, bar.Opacity);
            Assert.True(bar.IsHitTestVisible);
            Assert.True(ChoiceOf(bubble, "❤️").Focusable);

            Assert.True(composer.Focus(NavigationMethod.Tab));
            await SettleAsync();
            Assert.Equal(0, actions.Opacity);
            Assert.Equal(0, bar.Opacity);

            // A click reacts and leaves focus where it was: no emoji is left focused under a pill that has gone,
            // where Space or Enter would take the reaction back unseen.
            window.MouseMove(Center(Part<Border>(bubble, "PART_Bubble"), window));
            await SettleAsync();
            var heart = ChoiceOf(bubble, "❤️");
            window.MouseMove(Center(heart, window));
            window.MouseDown(Center(heart, window), MouseButton.Left);
            window.MouseUp(Center(heart, window), MouseButton.Left);
            Assert.Equal(["❤️"], reactions);
            Assert.False(heart.IsFocused);
            Assert.True(composer.IsFocused);

            window.MouseMove(Center(composer, window));
            await SettleAsync();
            Assert.Equal(0, bar.Opacity);
            foreach (var key in new[] { Key.Space, Key.Enter })
            {
                window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
                window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            }
            Assert.Equal(["❤️"], reactions);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task ABubbleThatCannotBeReactedTo_RaisesNoReactions() => fixture.Dispatch(async () =>
    {
        // The user's own words take no reaction; a touch host offers reactions in its own menu.
        var own = new StrataChatBubble
        {
            IsOutgoing = true,
            Content = new TextBlock { Text = "see you at 8" },
            CopyCommand = new Command(_ => { }),
        };
        var touch = new StrataChatBubble
        {
            ShowsActions = false,
            Content = new TextBlock { Text = "Great!" },
            ReactCommand = new Command(_ => { }),
        };
        var window = Host(own, touch);
        try
        {
            window.MouseMove(Center(Part<Border>(own, "PART_Bubble"), window));
            await SettleAsync();
            Assert.Equal(1, Part<StackPanel>(own, "PART_Actions").Opacity);
            Assert.False(Part<Canvas>(own, "PART_ReactionLayer").IsVisible);
            Assert.False(own.CanReact);

            window.MouseMove(Center(Part<Border>(touch, "PART_Bubble"), window));
            await SettleAsync();
            Assert.False(Part<Canvas>(touch, "PART_ReactionLayer").IsVisible);
            Assert.Empty(Part<StackPanel>(touch, "PART_ReactionChoices").Children);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task TheReceiptAndReactionSitUnderTheBubble_WithinItsBounds_AndTheBubbleHoldsOnlyItsWords() => fixture.Dispatch(async () =>
    {
        var bubble = new StrataChatBubble
        {
            IsOutgoing = true,
            ShowsActions = false,
            Content = new TextBlock { Text = "thanks!" },
            Receipt = "Seen",
            Reaction = "❤️",
        };
        var window = Host(bubble);
        try
        {
            await SettleAsync();
            var surface = Part<Border>(bubble, "PART_Bubble");
            var reaction = Part<Border>(bubble, "PART_Reaction");
            var receipt = Part<TextBlock>(bubble, "PART_Receipt");

            Assert.True(reaction.IsVisible);
            Assert.True(receipt.IsVisible);
            Assert.True(receipt.TranslatePoint(default, bubble)!.Value.Y >= surface.Bounds.Bottom - 0.5);
            Assert.True(reaction.TranslatePoint(new Point(0, reaction.Bounds.Height), bubble)!.Value.Y <= bubble.Bounds.Height + 0.5);
            // A line of words and its padding: no row kept inside it for a time or ticks.
            Assert.True(surface.Bounds.Height < 40, $"The bubble is {surface.Bounds.Height}px tall.");
        }
        finally
        {
            window.Close();
        }
    });

    private static Window Host(params Control[] bubbles)
    {
        var window = new Window
        {
            Width = 640,
            Height = 360,
            // An overlay layer for popups, which the headless platform has no windows for.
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
        // The theme goes in before the content, so the bubble finds its control theme when it attaches.
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        // Room above each bubble for the pill of reactions that rises over it.
        var column = new StackPanel { Margin = new Thickness(24, 72, 24, 24), Spacing = 72 };
        column.Children.AddRange(bubbles);
        window.Content = column;
        window.Show();
        window.ApplyTemplate();
        Dispatcher.UIThread.RunJobs();
        foreach (var bubble in bubbles)
            bubble.ApplyTemplate();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EnablePopupOverlayLayer")]
    private static extern void SetEnablePopupOverlayLayer(VisualLayerManager layers, bool value);

    private static Button ChoiceOf(StrataChatBubble bubble, string emoji)
        => Part<StackPanel>(bubble, "PART_ReactionChoices").Children.OfType<Button>()
            .Single(choice => (string?)choice.Tag == emoji);

    private static T Part<T>(Control root, string name) where T : Control
        => root.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name)
           ?? throw new InvalidOperationException(
               $"No {typeof(T).Name} {name} among: {string.Join(", ", root.GetVisualDescendants().OfType<Control>().Select(control => $"{control.GetType().Name}#{control.Name}"))}");

    private static Point Center(Control control, Window window)
        => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static bool Hits(Window window, Control control)
        => window.InputHitTest(Center(control, window)) is Visual hit
           && (hit == control || control.IsVisualAncestorOf(hit));

    private static async Task SettleAsync()
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 260)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(16);
        }
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class Command(Action<object?> execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute(parameter);
    }
}
