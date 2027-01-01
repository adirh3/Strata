using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace StrataTheme.Controls;

// The looks of pieces whose parts a control theme can't reach: they are built in code, or a host gives them. Each piece
// carries its own: among the app's styles, every control on every page would be tested against these rules too, and each
// test looks through all of the control's ancestors.

internal static class PieceThemes
{
    /// <summary>
    /// The control theme called <paramref name="key"/>, for a piece this control builds. Given before the piece joins the
    /// tree, it is the only one the piece takes; a resource reference would come after the theme of the piece's type.
    /// A control that isn't shown yet finds the application's.
    /// </summary>
    public static ControlTheme? PieceTheme(this StyledElement owner, string key) =>
        owner.TryFindResource(key, out var theme) || Application.Current is { } app && app.TryFindResource(key, out theme)
            ? theme as ControlTheme
            : null;

    /// <summary>Gives a piece the theme's value called <paramref name="key"/>, which follows the theme as it changes.</summary>
    public static void Themed(this Control piece, AvaloniaProperty property, string key) =>
        piece.Bind(property, piece.GetResourceObservable(key));
}

internal sealed class ImageViewerStyles : Styles
{
    public ImageViewerStyles() => AvaloniaXamlLoader.Load(this);
}

internal sealed class ImageFrameStyles : Styles
{
    public ImageFrameStyles() => AvaloniaXamlLoader.Load(this);
}

internal sealed class CodeScrollStyles : Styles
{
    public CodeScrollStyles() => AvaloniaXamlLoader.Load(this);
}

internal sealed class LinkCardStyles : Styles
{
    public LinkCardStyles() => AvaloniaXamlLoader.Load(this);
}

internal sealed class SelectionActionStyles : Styles
{
    public SelectionActionStyles() => AvaloniaXamlLoader.Load(this);
}

internal sealed class CommentEditorStyles : Styles
{
    public CommentEditorStyles() => AvaloniaXamlLoader.Load(this);
}

internal sealed class TouchSelectionStyles : Styles
{
    public TouchSelectionStyles() => AvaloniaXamlLoader.Load(this);
}

internal sealed class ComposerChipStyles : Styles
{
    public ComposerChipStyles() => AvaloniaXamlLoader.Load(this);
}

internal sealed class ToolDetailStyles : Styles
{
    public ToolDetailStyles() => AvaloniaXamlLoader.Load(this);
}
