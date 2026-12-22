using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

/// <summary>Lists typed in the composer. In the drafts below, <c>|</c> is the caret.</summary>
[Collection("Avalonia UI")]
public class StrataChatComposerListTests(AvaloniaFixture fixture)
{
    [Theory]
    [InlineData("- milk|", "- milk\n- |")]
    [InlineData("* milk|", "* milk\n* |")]
    [InlineData("1. first|", "1. first\n2. |")]
    [InlineData("9) ninth|", "9) ninth\n10) |")]
    [InlineData("Shopping:\n  - milk|\nThanks", "Shopping:\n  - milk\n  - |\nThanks")]
    [InlineData("- [x] pack|", "- [x] pack\n- [ ] |")]
    [InlineData("- milk| and eggs", "- milk\n- | and eggs")]
    public Task ANewLineAfterAnItem_StartsTheNextOne(string draft, string expected) => Check(draft, expected);

    [Theory]
    [InlineData("1. a|\n2. b\n   - detail\n\n3. c\nIn 4. nothing", "1. a\n2. |\n3. b\n   - detail\n\n4. c\nIn 4. nothing")]
    [InlineData("1. a|\n1. b", "1. a\n2. |\n1. b")]
    [InlineData("1. a|\n2) b", "1. a\n2. |\n2) b")]
    public Task ANewItem_MovesTheNumbersAfterItUp(string draft, string expected) => Check(draft, expected);

    [Theory]
    [InlineData("- milk\n- |", "- milk\n|")]
    [InlineData("1. a\n2. |\nThanks", "1. a\n|\nThanks")]
    public Task ANewLineOnAnEmptyItem_EndsTheList(string draft, string expected) => Check(draft, expected);

    [Theory]
    [InlineData("milk|", "milk\n|")]
    [InlineData("-milk|", "-milk\n|")]
    [InlineData("1.5 litres|", "1.5 litres\n|")]
    [InlineData("١. أولا|", "١. أولا\n|")]
    [InlineData("|- milk", "\n|- milk")]
    public Task ANewLineOutsideAList_IsJustANewLine(string draft, string expected) => Check(draft, expected);

    [Theory]
    [InlineData("- milk\n- |", false, "- milk\n")]
    [InlineData("- milk\n- |", true, "- milk\n- ")]
    [InlineData("- |", false, "- ")]
    public Task AMessage_IsSentWithoutALastItemLeftEmpty_UnlessItIsBeingDictated(string draft, bool dictating, string expected) =>
        fixture.Dispatch(() =>
        {
            var (window, composer, _) = Show(draft);
            string? sent = null;
            composer.SendRequested += (_, _) => sent = composer.PromptText;
            try
            {
                composer.IsRecording = dictating;
                Press(window, PhysicalKey.Enter);
                Assert.Equal(expected, sent);
            }
            finally { window.Close(); }
        });

    [Fact]
    public async Task OnlyTheNewLineKeyContinuesAList_AndUndoTakesItBack()
    {
        await fixture.Dispatch(() =>
        {
            var (window, composer, input) = Show("- milk|");
            var sent = 0;
            composer.SendRequested += (_, _) => sent++;
            try
            {
                Press(window, PhysicalKey.Enter);
                Assert.Equal(1, sent);
                Assert.Equal("- milk|", Draft(input));

                Press(window, PhysicalKey.Enter, RawInputModifiers.Shift);
                Assert.Equal("- milk\n- |", Draft(input));
                input.Undo();
                Assert.Equal("- milk|", Draft(input));

                // With Ctrl+Enter sending, Enter is the new line.
                composer.SendWithEnter = false;
                Press(window, PhysicalKey.Enter);
                Assert.Equal("- milk\n- |", Draft(input));
                Assert.Equal(1, sent);
            }
            finally { window.Close(); }
        });
    }

    private Task Check(string draft, string expected) => fixture.Dispatch(() =>
    {
        var (window, composer, input) = Show(draft);
        try
        {
            Press(window, PhysicalKey.Enter, RawInputModifiers.Shift);
            Assert.Equal(expected, Draft(input));
            Assert.Equal(input.Text, composer.PromptText);
        }
        finally { window.Close(); }
    });

    private static (Window Window, StrataChatComposer Composer, TextBox Input) Show(string draft)
    {
        var composer = new StrataChatComposer { SendWithEnter = true };
        var window = new Window { Width = 640, Height = 320 };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        window.Content = composer;
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var input = composer.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_Input");
        var caret = draft.IndexOf('|');
        composer.PromptText = draft.Remove(caret, 1);
        input.Focus();
        input.CaretIndex = caret;
        Dispatcher.UIThread.RunJobs();
        return (window, composer, input);
    }

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static string Draft(TextBox input) =>
        (input.Text ?? "").Insert(input.CaretIndex, "|").Replace("\r\n", "\n");
}
