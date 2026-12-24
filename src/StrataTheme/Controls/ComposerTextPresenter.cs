using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using static StrataTheme.Controls.ComposerMarkdown;

namespace StrataTheme.Controls;

/// <summary>The editor draws, measures, selects and hit-tests the same text, down to the Markdown markers.</summary>
internal sealed class ComposerTextPresenter : TextPresenter
{
    private static readonly Lazy<Cursor> Hand = new(() => new Cursor(StandardCursorType.Hand));
    private Size _constraint;
    private IReadOnlyList<Part>? _parts;
    private TextRunCache? _runCache;
    private TextDecorationCollection? _underline;
    private TextDecorationCollection? _strike;
    private Uri? _hovered;

    public ComposerTextPresenter()
    {
        ResourcesChanged += (_, _) =>
        {
            if (_parts is { Count: > 0 })
                InvalidateTextLayout();
        };
    }

    protected override Type StyleKeyOverride => typeof(TextPresenter);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TextProperty)
            _parts = null;
        if (change.Property == TextProperty || change.Property == PreeditTextProperty)
            Hover(null);
        base.OnPropertyChanged(change);
    }

    // TextPresenter keeps its constraint private. Use the same width at measure and after reflow.
    protected override Size MeasureOverride(Size availableSize)
    {
        _constraint = availableSize;
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_constraint.Width != finalSize.Width)
            _constraint = new Size(Math.Ceiling(finalSize.Width), double.PositiveInfinity);
        return base.ArrangeOverride(finalSize);
    }

    protected override void InvalidateTextLayout()
    {
        _runCache?.Invalidate();
        base.InvalidateTextLayout();
    }

    protected override TextLayout CreateTextLayout()
    {
        if (!string.IsNullOrEmpty(PreeditText) || PasswordChar != default || Text is not { Length: > 0 } text
            || (_parts ??= Parse(text)).Count == 0)
            return base.CreateTextLayout();

        return new TextLayout(text, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch, FontVariations),
            FontSize, Foreground, TextAlignment, TextWrapping, flowDirection: FlowDirection,
            maxWidth: _constraint.Width > 0 ? _constraint.Width : double.PositiveInfinity,
            maxHeight: _constraint.Height > 0 ? _constraint.Height : double.PositiveInfinity,
            lineHeight: LineHeight, letterSpacing: LetterSpacing, fontFeatures: FontFeatures,
            textStyleOverrides: StylesFor(text.Length, _parts), textRunCache: _runCache ??= new TextRunCache());
    }

    private List<ValueSpan<TextRunProperties>> StylesFor(int length, IReadOnlyList<Part> parts)
    {
        var result = new List<ValueSpan<TextRunProperties>>(parts.Count + 2);
        var styles = new Dictionary<(Format, bool), TextRunProperties>();
        var start = Math.Min(SelectionStart, SelectionEnd);
        var end = Math.Max(SelectionStart, SelectionEnd);
        var selected = ShowSelectionHighlight && start < end;
        var position = 0;
        foreach (var part in parts)
        {
            if (selected)
                Add(Math.Max(position, start), Math.Min(part.Start, end), Format.Plain, true);
            if (selected && part.Start < end && part.End > start)
            {
                Add(part.Start, start, part.Style, false);
                Add(Math.Max(part.Start, start), Math.Min(part.End, end), part.Style, true);
                Add(end, part.End, part.Style, false);
            }
            else
                Add(part.Start, part.End, part.Style, false);
            position = part.End;
        }
        if (selected)
            Add(Math.Max(position, start), Math.Min(length, end), Format.Plain, true);
        return result;

        // Selection takes precedence over colours, never over metrics: selecting a word must not rewrap it.
        void Add(int from, int to, Format format, bool highlight)
        {
            if (from >= to)
                return;
            if (!styles.TryGetValue((format, highlight), out var properties))
            {
                var code = format.HasFlag(Format.Code);
                var link = format.HasFlag(Format.Link);
                var foreground = highlight ? SelectionForegroundBrush : link ? Resource<IBrush>("Brush.TextLink")
                    : format.HasFlag(Format.Marker) ? Resource<IBrush>("Brush.TextTertiary") : Foreground;
                var typeface = new Typeface(
                    code ? Resource<FontFamily>("Font.FamilyMono") ?? FontFamily : FontFamily,
                    format.HasFlag(Format.Italic) ? FontStyle.Italic : FontStyle,
                    format.HasFlag(Format.Bold) ? FontWeight.Bold : FontWeight, FontStretch, FontVariations);
                // Decorations are dispatcher-owned, like the presenter.
                var decorations = link ? _underline ??= [new TextDecoration { Location = TextDecorationLocation.Underline }]
                    : format.HasFlag(Format.Strike) ? _strike ??= [new TextDecoration { Location = TextDecorationLocation.Strikethrough }]
                    : null;
                properties = new GenericTextRunProperties(typeface, FontSize, decorations,
                    foreground ?? Foreground, code && !highlight ? Resource<IBrush>("Brush.ControlPressed") : null,
                    fontFeatures: FontFeatures);
                styles.Add((format, highlight), properties);
            }
            result.Add(new(from, to - from, properties));
        }
    }

    private T? Resource<T>(string key) where T : class =>
        this.TryFindResource(key, ActualThemeVariant, out var value) ? value as T : null;

    internal Uri? LinkAt(Point point)
    {
        if (_parts is not { Count: > 0 })
            return null;

        var hit = TextLayout.HitTestPoint(point);
        var index = hit.CharacterHit.FirstCharacterIndex;
        return hit.IsInside ? LinkCovering(index, index + 1) : null;
    }

    internal Uri? LinkCovering(int start, int end)
    {
        if (_parts is not null && string.IsNullOrEmpty(PreeditText) && PasswordChar == default)
            foreach (var part in _parts)
                if (part.Target is not null && part.Start <= start && end <= part.End)
                    return part.Target;
        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer.Type == PointerType.Mouse)
            Hover(e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? null : LinkAt(e.GetPosition(this)), e.KeyModifiers);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        Hover(null);
        base.OnPointerExited(e);
    }

    private void Hover(Uri? target, KeyModifiers modifiers = KeyModifiers.None)
    {
        if (_hovered is null && target is null)
            return;
        if (target is not null && modifiers == StrataChatComposer.CommandModifier)
            Cursor = Hand.Value;
        else
            ClearValue(CursorProperty);
        if (ReferenceEquals(target, _hovered))
            return;
        _hovered = target;
        ToolTip.SetTip(this, target is null ? null
            : InteractiveLabels.Current.Format("composerOpenLink", OperatingSystem.IsMacOS() ? "⌘" : "Ctrl", target.IdnHost));
    }

    protected override async void OnTapped(TappedEventArgs e)
    {
        if (e.KeyModifiers != StrataChatComposer.CommandModifier || LinkAt(e.GetPosition(this)) is not { } target)
        {
            base.OnTapped(e);
            return;
        }

        e.Handled = true;
        Hover(null);
        await OpenLinkAsync(target);
    }

    internal async Task OpenLinkAsync(Uri target)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } host || !await host.Launcher.LaunchUriAsync(target))
                Logger.TryGet(LogEventLevel.Warning, "Composer")?.Log(this, "Could not open draft link.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            Logger.TryGet(LogEventLevel.Warning, "Composer")?.Log(this, "Could not open draft link: {Error}", ex.GetType().Name);
        }
    }
}
