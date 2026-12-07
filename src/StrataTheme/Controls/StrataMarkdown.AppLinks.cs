using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace StrataTheme.Controls;

/// <summary>
/// An app's own links, such as links to its conversations or documents (<c>[Trip plan](myapp://doc/42)</c>).
/// Markdown shows them as chips that start with the app's icon instead of as web links, the card that
/// rises when the pointer rests on one is the app's, and a click hands the link back to the app.
/// Install one with <see cref="StrataMarkdown.AppLinkHandler"/>.
/// </summary>
public abstract class StrataAppLinkHandler
{
    /// <summary>Whether <paramref name="target"/> is one of the app's links. Called while text is parsed, so keep it cheap.</summary>
    public abstract bool Handles(string target);

    /// <summary>The line icon, on <see cref="StrataLineIcon"/>'s 24-unit grid, that the link's chip starts with; null for none.</summary>
    public virtual Geometry? GetIcon(string target) => null;

    /// <summary>
    /// What the link's card shows, inside the card's surface, when the pointer rests on the link; null
    /// shows no card. A click on the card (outside its own buttons) opens the link.
    /// </summary>
    public virtual Control? CreateCard(string target, StrataMarkdown source) => null;

    /// <summary>Opens the link: a click or tap on it or on its card, or Open in a message's menu.</summary>
    public abstract void Open(string target, StrataMarkdown source);
}

public partial class StrataMarkdown
{
    private const int MaxAppLinkLabelLength = 120;

    /// <summary>The app's own links, shown as chips with the app's card and opened by the app. Set it once, at startup.</summary>
    public static StrataAppLinkHandler? AppLinkHandler { get; set; }

    internal static bool IsAppLink(string? target)
    {
        if (string.IsNullOrEmpty(target) || AppLinkHandler is not { } handler)
            return false;
        try
        {
            return handler.Handles(target);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// An app link's chip. Like <see cref="CitationRun"/> it stays a run, so it keeps the line's baseline,
    /// wrapping, selection and copy; <see cref="InlineCodeLayer"/> draws its pill and icon.
    /// </summary>
    internal sealed class AppLinkRun : Run
    {
        // Quarter-em spaces (copy drops them): the icon is drawn over IconSlot of them after one of
        // padding, and a word joiner keeps it on the line of the label's first word. The isolate lets a
        // label in another direction than the prose read as itself.
        internal const int IconStart = 2;
        internal const int IconSlot = 4;

        public AppLinkRun(string label) : base($"\u2068\u2005\u2005\u2005\u2005\u2005\u2005\u2060{label}\u2005\u2060\u2069")
        {
            Label = label;
        }

        public string Label { get; }

        public Geometry? Icon { get; init; }

        public IBrush? ChipBackground { get; init; }
    }

    private Run CreateAppLinkRun(string label, string target, FontWeight weight = default, FontStyle style = default)
    {
        label = label.Trim();
        if (label.Length > MaxAppLinkLabelLength)
            label = label[..MaxAppLinkLabelLength].TrimEnd() + "…";
        Geometry? icon = null;
        try
        {
            icon = AppLinkHandler?.GetIcon(target);
        }
        catch (Exception)
        {
        }

        var chip = new AppLinkRun(label.Length > 0 ? label : target)
        {
            FontWeight = weight >= FontWeight.SemiBold ? weight : FontWeight.Medium,
            FontStyle = style,
            Foreground = _linkBrush ??= ResolveLinkBrush(),
            ChipBackground = _citationBrush ??= ResolveCitationBrush(),
            Icon = icon,
        };
        _linkRuns[chip] = target;
        return chip;
    }

    /// <summary>The app's card for a link it handles, made to open the link when clicked; null when it has none.</summary>
    private Control? CreateAppLinkCardContent(string target)
    {
        _linkCardVersion++;
        Control? content;
        try
        {
            content = AppLinkHandler?.CreateCard(target, this);
        }
        catch (Exception)
        {
            content = null;
        }
        if (content is null)
            return null;

        content.Cursor = HandCursorLazy.Value;
        content.Tapped += (_, e) =>
        {
            if (e.Handled)
                return;
            e.Handled = true;
            HideLinkCard();
            OpenLink(target);
        };
        return content;
    }

    /// <summary>
    /// An app link chip's pill: around the run's text where it sits on the line's baseline, a little taller
    /// than the text and narrowed so neighbouring chips stay apart.
    /// </summary>
    internal static Rect AppLinkPill(Rect textBounds, double baseline, double fontSize)
    {
        var height = Math.Round(fontSize * 1.45);
        var center = baseline - fontSize * 0.33;
        return new Rect(textBounds.X + 0.5, center - height / 2, Math.Max(0, textBounds.Width - 1), height);
    }

    /// <summary>Draws an app link's icon centred in the box its slot of spaces takes on the line.</summary>
    internal static void DrawAppLinkIcon(DrawingContext context, Geometry icon, IBrush brush, Rect slot, double baseline, double fontSize)
    {
        var side = fontSize * 1.05;
        var center = new Point(slot.X + slot.Width / 2, baseline - fontSize * 0.33);
        var scale = side / StrataLineIcon.GridSize;
        var pen = new Pen(brush, 1.9, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale)
                                     * Matrix.CreateTranslation(center.X - side / 2, center.Y - side / 2)))
            context.DrawGeometry(null, pen, icon);
    }
}
