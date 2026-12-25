using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace StrataTheme.Controls;

/// <summary>
/// Renders LaTeX mathematical expressions natively using a pure C# TeX box-model layout engine
/// and Avalonia's <see cref="DrawingContext"/>. Supports both compact inline formulas
/// (<c>$...$</c>, <c>\(...\)</c>) and centered, scrollable display equations (<c>$$...$$</c>,
/// <c>\[...\]</c>, <c>```math</c>) with hover-revealed LaTeX copy.
/// </summary>
public class StrataMath : TemplatedControl
{
    private Panel? _canvasHost;
    private Button? _copyButton;
    private StrataLineIcon? _copyIcon;
    private MathCanvas? _canvas;
    private CancellationTokenSource? _copiedResetCts;

    /// <summary>Raw LaTeX source expression (without outer <c>$</c> / <c>$$</c> delimiters).</summary>
    public static readonly StyledProperty<string?> LatexProperty =
        AvaloniaProperty.Register<StrataMath, string?>(nameof(Latex));

    /// <summary>
    /// When <c>true</c> (default), renders as a display equation block with centered horizontal scrolling
    /// and a hover-revealed copy button. When <c>false</c>, renders as a lightweight borderless inline formula.
    /// </summary>
    public static readonly StyledProperty<bool> DisplayModeProperty =
        AvaloniaProperty.Register<StrataMath, bool>(nameof(DisplayMode), defaultValue: true);

    static StrataMath()
    {
        FlowDirectionProperty.OverrideDefaultValue<StrataMath>(FlowDirection.LeftToRight);
        LatexProperty.Changed.AddClassHandler<StrataMath>((c, _) => c.SyncCanvas());
        DisplayModeProperty.Changed.AddClassHandler<StrataMath>((c, _) => c.OnDisplayModeChanged());
        FontSizeProperty.Changed.AddClassHandler<StrataMath>((c, _) => c.SyncCanvas());
        ForegroundProperty.Changed.AddClassHandler<StrataMath>((c, _) => c.SyncCanvas());
        FontFamilyProperty.Changed.AddClassHandler<StrataMath>((c, _) => c.SyncCanvas());
    }

    public StrataMath()
    {
        UpdatePseudoClasses();
    }

    public string? Latex
    {
        get => GetValue(LatexProperty);
        set => SetValue(LatexProperty, value);
    }

    public bool DisplayMode
    {
        get => GetValue(DisplayModeProperty);
        set => SetValue(DisplayModeProperty, value);
    }

    /// <summary>
    /// The formula as a display equation in Markdown, or an empty text without one. Its blank lines, which mean nothing in
    /// LaTeX, are left out: a blank line is what separates one part of a selection from the next.
    /// </summary>
    internal string SourceMarkdown
    {
        get
        {
            var lines = (Latex ?? "").Split('\n').Where(static line => !string.IsNullOrWhiteSpace(line)).ToArray();
            if (lines.Length == 0)
                return "";
            var latex = lines.Length == 1 ? lines[0].Trim() : $"\n{string.Join('\n', lines)}\n";
            // Dollars of its own, as in \text{if $x$}, could end it early.
            var hasDollars = latex.Contains('$');
            // \[5\$\] would only be brackets, and a last backslash would escape the delimiter.
            if (lines.Length == 1 && (hasDollars || latex.EndsWith('\\')))
                latex = $" {latex} ";
            return hasDollars ? $@"\[{latex}\]" : $"$${latex}$$";
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FormulaPeer(this);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_copyButton is not null)
            _copyButton.Click -= OnCopyClick;

        _canvasHost = e.NameScope.Find<Panel>("PART_MathHost");
        _copyButton = e.NameScope.Find<Button>("PART_CopyLatex");
        _copyIcon = e.NameScope.Find<StrataLineIcon>("PART_CopyIcon");

        if (_copyButton is not null)
            _copyButton.Click += OnCopyClick;

        if (_canvasHost is not null)
        {
            _canvas ??= new MathCanvas();
            if (!ReferenceEquals(_canvas.Parent, _canvasHost))
            {
                if (_canvas.Parent is Panel oldParent)
                    oldParent.Children.Remove(_canvas);
                _canvasHost.Children.Clear();
                _canvasHost.Children.Add(_canvas);
            }
        }

        SyncCanvas();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeVariantChanged;
        SyncCanvas();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        CancelCopyReset();
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        PseudoClasses.Set(":engaged", true);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        PseudoClasses.Set(":engaged", false);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e)
    {
        _canvas?.InvalidateLayout();
    }

    private void OnDisplayModeChanged()
    {
        UpdatePseudoClasses();
        SyncCanvas();
    }

    private void UpdatePseudoClasses()
    {
        PseudoClasses.Set(":display", DisplayMode);
        PseudoClasses.Set(":inline", !DisplayMode);
    }

    private void SyncCanvas()
    {
        var latex = Latex ?? string.Empty;
        AutomationProperties.SetName(this, string.IsNullOrWhiteSpace(latex) ? "Math formula" : latex);

        if (_canvas is null)
            return;

        _canvas.Update(
            latex,
            DisplayMode,
            GetEffectiveFontSize(),
            ResolveForeground(),
            FontFamily);
    }

    private double GetEffectiveFontSize()
    {
        var fs = FontSize;
        if (fs > 0 && !double.IsNaN(fs))
            return DisplayMode ? fs * 1.14 : fs;
        return DisplayMode ? 16.0 : 14.0;
    }

    private IBrush ResolveForeground()
    {
        if (Foreground is not null)
            return Foreground;

        if (this.TryFindResource("Brush.TextPrimary", ActualThemeVariant, out var res) && res is IBrush brush)
            return brush;

        return Brushes.Black;
    }

    /// <summary>
    /// Invalidates cached TeX layouts on <see cref="StrataMath"/> and inline math canvases so
    /// formulas re-shape and re-measure when lazy-loaded fallback fonts become available.
    /// </summary>
    public static bool TryInvalidateMathVisual(Visual visual)
    {
        if (visual is StrataMath math)
        {
            math._canvas?.InvalidateLayout();
            math.InvalidateMeasure();
            math.InvalidateVisual();
            return true;
        }

        if (visual is MathCanvas canvas)
        {
            canvas.InvalidateLayout();
            return true;
        }

        if (visual is InlineMathCanvas inlineCanvas)
        {
            inlineCanvas.InvalidateLayout();
            return true;
        }

        return false;
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        var latex = Latex;
        if (string.IsNullOrEmpty(latex))
            return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
            return;

        try
        {
            await clipboard.SetTextAsync(latex);
        }
        catch
        {
            return;
        }

        if (_copyButton is null || _copyIcon is null || !this.IsAttachedToVisualTree())
            return;

        CancelCopyReset();
        _copyIcon.Data = StrataIcons.Check;
        _copyButton.Classes.Add("copied");

        using var cts = new CancellationTokenSource();
        _copiedResetCts = cts;
        try
        {
            await Task.Delay(1500, cts.Token);
            if (ReferenceEquals(_copiedResetCts, cts))
            {
                _copiedResetCts = null;
                if (_copyIcon is not null)
                    _copyIcon.Data = StrataIcons.Copy;
                _copyButton?.Classes.Remove("copied");
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_copiedResetCts, cts))
                _copiedResetCts = null;
        }
    }

    private void CancelCopyReset()
    {
        var cts = _copiedResetCts;
        _copiedResetCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>
    /// Lets assistive technology read the formula, as text named by its LaTeX. A control is otherwise skipped, and
    /// nothing inside this one is text.
    /// </summary>
    private sealed class FormulaPeer(StrataMath owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
    }

    /// <summary>
    /// Lightweight direct-drawing inline math control used inside <see cref="StrataMarkdown"/>
    /// <see cref="Avalonia.Controls.Documents.InlineUIContainer"/> spans with zero template overhead,
    /// drawn on the baseline of the text around it.
    /// </summary>
    internal sealed class InlineMathCanvas : Control
    {
        private string _latex = string.Empty;
        private bool _displayStyle;
        private double _fontSize = 14.0;
        private IBrush? _foreground;
        private double _lineWidth = double.PositiveInfinity;
        private TextWrapping _textWrapping;
        private FlowDirection _textDirection;
        private string _punctuation = string.Empty;
        private MathNode? _parsedNode;
        private MathLayoutEngine.MathBox? _box;
        private MathLayoutEngine.MathBox? _fitted;
        private double _width;
        private double _baselineY;

        public InlineMathCanvas(string latex, bool displayStyle, double fontSize, IBrush? foreground)
        {
            FlowDirection = FlowDirection.LeftToRight;
            IsHitTestVisible = false;
            _latex = latex;
            _displayStyle = displayStyle;
            _fontSize = fontSize;
            _foreground = foreground;
            AutomationProperties.SetName(this, latex);
        }

        public string Latex => _latex;

        /// <summary>Whether the formula needs a taller line than the text around it.</summary>
        public bool IsTallerThanText { get; private set; }

        public void SetFontSize(double fontSize)
        {
            if (Math.Abs(_fontSize - fontSize) < 0.1)
                return;
            _fontSize = fontSize;
            _box = null;
            InvalidateMeasure();
            InvalidateVisual();
        }

        public void SetForeground(IBrush? foreground)
        {
            _foreground = foreground;
            _box = null;
            InvalidateVisual();
        }

        /// <summary>
        /// Tells the formula about the text it's in: how wide a line can be, and the punctuation right after it, which
        /// stays next to it.
        /// </summary>
        public void SetTextAround(double lineWidth, TextWrapping textWrapping, FlowDirection textDirection, string punctuation)
        {
            if (_lineWidth.Equals(lineWidth) && _textWrapping == textWrapping && _textDirection == textDirection
                && _punctuation == punctuation)
                return;
            _lineWidth = lineWidth;
            _textWrapping = textWrapping;
            _textDirection = textDirection;
            _punctuation = punctuation;
            InvalidateMeasure();
        }

        internal void InvalidateLayout()
        {
            _box = null;
            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == TextElement.ForegroundProperty)
            {
                _box = null;
                InvalidateVisual();
            }
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ActualThemeVariantChanged += OnThemeChanged;
            _box = null;
            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            ActualThemeVariantChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(object? sender, EventArgs e)
        {
            _box = null;
            InvalidateVisual();
        }

        private IBrush ResolveBrush()
        {
            if (_foreground is not null)
                return _foreground;

            if (TextElement.GetForeground(this) is { } inherited)
                return inherited;

            if (this.TryFindResource("Brush.TextPrimary", ActualThemeVariant, out var res) && res is IBrush b)
                return b;

            return Brushes.Black;
        }

        private double HorizontalPadding => Math.Max(1.5, _fontSize * 0.10);

        /// <summary>The metrics of the font around the formula, at the formula's size.</summary>
        private TextMetrics TextAround
        {
            get
            {
                var typeface = new Typeface(
                    TextElement.GetFontFamily(this), TextElement.GetFontStyle(this), TextElement.GetFontWeight(this));
                return new TextMetrics(typeface.GlyphTypeface, _fontSize);
            }
        }

        private MathLayoutEngine.MathBox EnsureLayout()
        {
            if (_box is null)
            {
                _parsedNode ??= MathParser.Parse(_latex);
                _box = MathLayoutEngine.Layout(
                    _parsedNode,
                    _fontSize,
                    displayMode: _displayStyle,
                    ResolveBrush(),
                    TextElement.GetFontFamily(this));
                _fitted = null;
            }

            return _fitted ??= FitToLine(_box);
        }

        /// <summary>
        /// Keeps the formula on one line where it fits, otherwise ends lines after its operators, and shows its LaTeX
        /// when it's still too wide.
        /// </summary>
        private MathLayoutEngine.MathBox FitToLine(MathLayoutEngine.MathBox box)
        {
            double padding = HorizontalPadding * 2;
            double scale = LayoutHelper.GetLayoutScale(this);
            _width = LayoutHelper.RoundLayoutValueUp(box.Width + padding, scale);
            using var punctuation = new TextLayout(
                _punctuation, new Typeface(TextElement.GetFontFamily(this)), _fontSize, foreground: null);
            if (_textWrapping == TextWrapping.NoWrap || _width + punctuation.Width <= _lineWidth)
                return box;

            // The lines take the whole width but for the punctuation, so the other words stay above and below them
            double room = punctuation.Width * 1.15; // it can be bold
            double fullWidth = Math.Floor((_lineWidth - room) * scale) / scale;
            double lineWidth = fullWidth - padding;
            var lines = box.BreakLines(lineWidth);
            double widest = lines.Max(line => line.Width);
            double lineHeight = TextBlock.GetLineHeight(this);
            if (widest <= lineWidth)
            {
                _width = fullWidth;
            }
            else if (_width <= _lineWidth)
            {
                return box;
            }
            else if (_textWrapping == TextWrapping.Wrap)
            {
                _width = Math.Max(0, fullWidth);
                return MathLayoutEngine.LayoutSource(_latex, _fontSize, ResolveBrush(), Math.Max(1, lineWidth), lineHeight);
            }
            else
            {
                _width = Math.Ceiling(widest + padding + room);
                lineWidth = widest;
            }

            var text = TextAround;
            double stretch = lineHeight > text.LineHeight ? lineHeight / text.LineHeight : 1;
            bool isRightToLeft = _textDirection == FlowDirection.RightToLeft;
            return MathLayoutEngine.StackLines(
                lines,
                lineWidth,
                text.Baseline * stretch,
                (text.LineHeight - text.Baseline) * stretch,
                alignRight: isRightToLeft,
                alignLastRight: isRightToLeft == (_punctuation.Length == 0));
        }

        /// <summary>
        /// Takes no notice of the width on offer: <see cref="SetTextAround"/> gave it already. A text block measures its
        /// controls again for the width it ends up with, and a formula cut to that would have it laid out endlessly.
        /// </summary>
        protected override Size MeasureCore(Size availableSize) =>
            base.MeasureCore(availableSize.WithWidth(double.PositiveInfinity));

        protected override Size MeasureOverride(Size availableSize)
        {
            _fitted = null;
            var box = EnsureLayout();
            double scale = LayoutHelper.GetLayoutScale(this);
            var text = TextAround;
            var (above, below) = StrataMarkdown.TextLineAround(text, TextBlock.GetLineHeight(this));

            // A formula that fits in a line of text takes no more room than the text itself, which leaves the line as
            // it is, and is drawn past its own bounds where it needs to. A taller one takes the room it needs. Its
            // baseline is on a whole pixel, like the text's.
            IsTallerThanText = box.Ascent > above || box.Descent > below;
            double descent;
            if (IsTallerThanText)
            {
                _baselineY = LayoutHelper.RoundLayoutValueUp(box.Ascent + _fontSize * 0.1, scale);
                descent = box.Descent;
            }
            else
            {
                _baselineY = Math.Floor(-text.Ascent * scale) / scale;
                descent = Math.Floor(text.Descent * scale) / scale;
            }

            TextBlock.SetBaselineOffset(this, _baselineY);
            return new Size(_width, _baselineY + descent);
        }

        public override void Render(DrawingContext context) =>
            EnsureLayout().Draw(context, HorizontalPadding, _baselineY);
    }

    /// <summary>Direct-drawing canvas hosted inside <see cref="StrataMath"/>'s template.</summary>
    internal sealed class MathCanvas : Control
    {
        private string _latex = string.Empty;
        private bool _displayMode = true;
        private double _fontSize = 16.0;
        private IBrush _foreground = Brushes.Black;
        private FontFamily _textFontFamily = FontFamily.Default;
        private MathNode? _parsedNode;
        private MathLayoutEngine.MathBox? _box;

        public MathCanvas()
        {
            FlowDirection = FlowDirection.LeftToRight;
        }

        public void Update(string latex, bool displayMode, double fontSize, IBrush foreground, FontFamily textFontFamily)
        {
            bool textChanged = !string.Equals(_latex, latex, StringComparison.Ordinal);
            bool layoutChanged = textChanged
                || _displayMode != displayMode
                || Math.Abs(_fontSize - fontSize) > 0.05
                || !ReferenceEquals(_foreground, foreground)
                || !Equals(_textFontFamily, textFontFamily);

            if (!layoutChanged)
                return;

            _latex = latex;
            _displayMode = displayMode;
            _fontSize = fontSize;
            _foreground = foreground;
            _textFontFamily = textFontFamily;

            if (textChanged)
                _parsedNode = null;

            _box = null;
            InvalidateMeasure();
            InvalidateVisual();
        }

        public void InvalidateLayout()
        {
            _box = null;
            InvalidateMeasure();
            InvalidateVisual();
        }

        private MathLayoutEngine.MathBox EnsureLayout()
        {
            if (_box is not null)
                return _box;

            _parsedNode ??= MathParser.Parse(_latex);
            _box = MathLayoutEngine.Layout(
                _parsedNode,
                _fontSize,
                _displayMode,
                _foreground,
                _textFontFamily);
            return _box;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var box = EnsureLayout();
            double padX = _displayMode ? 8.0 : 2.0;
            double padY = _displayMode ? 6.0 : 2.0;
            return new Size(
                Math.Ceiling(box.Width + padX * 2),
                Math.Ceiling(Math.Max(_fontSize, box.Height) + padY * 2));
        }

        public override void Render(DrawingContext context)
        {
            var box = EnsureLayout();
            double padY = _displayMode ? 6.0 : 2.0;
            double originX = Math.Max(0, (Bounds.Width - box.Width) * 0.5);
            double verticalExtra = Math.Max(0, Bounds.Height - padY * 2 - box.Height);
            double baselineY = padY + verticalExtra * 0.5 + box.Ascent;
            box.Draw(context, originX, baselineY);
        }
    }
}
