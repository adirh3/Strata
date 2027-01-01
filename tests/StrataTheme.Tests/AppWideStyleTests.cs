using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;

namespace StrataTheme.Tests;

/// <summary>
/// Avalonia tries every rule of an app's styles on every control the app creates, so Strata keeps those to what no
/// ControlTheme can do. "Where a style goes" in AGENTS.md says where the others belong.
/// </summary>
[Collection("Avalonia UI")]
public sealed class AppWideStyleTests(AvaloniaFixture fixture)
{
    private static readonly string[] Allowed =
    [
        // Text: no theme reaches the words inside a control's content.
        "TextBlock.caption", "TextBlock.body-strong", "Label", "Button.accent TextBlock", "Button.danger TextBlock",
        // What windows and popups open in keeps the base theme underneath.
        "Window", "PopupRoot", "PopupRoot, OverlayPopupHost",
        // The host's own rows in a sheet: its pages' rules have to win over these.
        "StrataBottomSheet Button.sheet-item", "StrataBottomSheet Button.sheet-item:pressed",
        "StrataBottomSheet Button.sheet-item.danger", "StrataBottomSheet PathIcon.sheet-check",
    ];

    [Fact]
    public Task OnlyTextWindowsAndSheetRowsAreStyledAppWide() => fixture.Dispatch(() =>
    {
        var rules = Rules(new StyleInclude(new Uri("avares://StrataTheme/")) { Source = new Uri("avares://StrataTheme/StrataTheme.axaml") }).ToArray();

        var added = rules.Except(Allowed).ToArray();
        Assert.True(added.Length == 0, $"Tried on every control of every app that uses Strata: {string.Join("; ", added)}. "
            + "Put a control's states and parts in its ControlTheme, and what no theme reaches in the Styles of the element around it.");
        Assert.Equal(Allowed.Order(), rules.Order());
    });

    private static IEnumerable<string> Rules(IStyle style) => style switch
    {
        StyleInclude include => Rules(include.Loaded),
        Style rule => [rule.Selector?.ToString() ?? "(every control)", .. rule.Children.SelectMany(Rules)],
        _ => style.Children.SelectMany(Rules),
    };
}
