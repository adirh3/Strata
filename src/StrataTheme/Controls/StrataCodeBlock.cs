using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using TextMateSharp.Themes;
using Theme = TextMateSharp.Themes.Theme;

namespace StrataTheme.Controls;

/// <summary>
/// A lightweight, high-performance control for rendering syntax-highlighted source code.
/// Uses TextMateSharp for tokenization without depending on AvaloniaEdit.
/// </summary>
/// <remarks>
/// <para>The control renders code in a <see cref="SelectableTextBlock"/>, supporting text selection and
/// copy. Highlighted ranges are applied directly to its text layout, so tokens create no inline
/// elements.</para>
/// <para><b>Pseudo-classes:</b></para>
/// <list type="bullet">
/// <item><c>:empty</c> — Applied when <see cref="Text"/> is null or whitespace.</item>
/// </list>
/// </remarks>
public class StrataCodeBlock : Control
{
    /// <summary>Defines the <see cref="Text"/> property.</summary>
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<StrataCodeBlock, string?>(nameof(Text));

    /// <summary>Defines the <see cref="Language"/> property.</summary>
    public static readonly StyledProperty<string?> LanguageProperty =
        AvaloniaProperty.Register<StrataCodeBlock, string?>(nameof(Language));

    /// <summary>Defines the <see cref="TextWrapping"/> property.</summary>
    public static readonly StyledProperty<TextWrapping> TextWrappingProperty =
        AvaloniaProperty.Register<StrataCodeBlock, TextWrapping>(nameof(TextWrapping), TextWrapping.NoWrap);

    // A TextMate registry owns mutable grammars. Keep the serial worker independent
    // of synchronous callers so a long tokenization never holds up a UI request.
    private static readonly SemaphoreSlim HighlightGate = new(1, 1);

    private sealed class HighlightingState
    {
        internal static readonly HighlightingState Immediate = new();
        internal static readonly HighlightingState Worker = new();
        private Palette? _dark;
        private Palette? _light;

        internal Palette ForTheme(bool dark) => dark
            ? _dark ??= new Palette(isDark: true)
            : _light ??= new Palette(isDark: false);
    }

    private sealed class Palette
    {
        internal Registry Registry { get; }
        internal Dictionary<int, IBrush> Brushes { get; } = new();

        internal Palette(bool isDark) => Registry = new Registry(new CodeGrammars(isDark));
    }

    private static readonly TimeSpan s_tokenizeTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Whether the worker's time is taken from the UI, as on a web page without threads. Taps, typing and frames then
    /// get their turn between short steps of the highlighting.
    /// </summary>
    internal static bool SharesProcessor { get; set; } = Environment.ProcessorCount == 1;
    private static readonly TimeSpan s_sharedStep = TimeSpan.FromMilliseconds(8);

    // ── Visual child ─────────────────────────────────────────────────────────
    private readonly CodeTextBlock _presenter;

    // ── Caching to skip redundant work ───────────────────────────────────────
    private string? _cachedText;
    private string? _cachedLanguage;
    private bool _cachedIsDark;
    private CancellationTokenSource? _highlightRequest;
    private bool _highlightOnAttach;
    internal bool DeferHighlighting { get; init; }

    /// <summary>
    /// Line height used for the code presenter.
    /// Must match the value used in <see cref="StrataMarkdown"/> MinHeight calculations.
    /// </summary>
    public const double CodeLineHeight = 18;

    public StrataCodeBlock()
    {
        _presenter = new CodeTextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            LineHeight = CodeLineHeight,
            FlowDirection = FlowDirection.LeftToRight,
        };

        LogicalChildren.Add(_presenter);
        VisualChildren.Add(_presenter);
    }

    /// <summary>Gets or sets the source code text to display.</summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Gets or sets the programming language for syntax highlighting (e.g. "csharp", "json").</summary>
    public string? Language
    {
        get => GetValue(LanguageProperty);
        set => SetValue(LanguageProperty, value);
    }

    /// <summary>Gets or sets whether long source lines wrap to the available width.</summary>
    public TextWrapping TextWrapping
    {
        get => GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty || change.Property == LanguageProperty)
            InvalidateHighlighting();
        else if (change.Property == TextWrappingProperty)
            _presenter.TextWrapping = TextWrapping;
    }

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : availableSize.Width;
        _presenter.Measure(new Size(width, availableSize.Height));
        return _presenter.DesiredSize;
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var arrangeWidth = TextWrapping == TextWrapping.NoWrap
            ? Math.Max(finalSize.Width, _presenter.DesiredSize.Width)
            : finalSize.Width;
        var arrangeSize = new Size(arrangeWidth, finalSize.Height);
        _presenter.Arrange(new Rect(arrangeSize));
        return arrangeSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!DeferHighlighting) return;
        ActualThemeVariantChanged += OnThemeChanged;
        InvalidateHighlighting();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (DeferHighlighting)
        {
            ActualThemeVariantChanged -= OnThemeChanged;
            if (_highlightRequest is not null)
            {
                CancelHighlighting();
                _highlightOnAttach = true;
            }
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateHighlighting();

    private void CancelHighlighting()
    {
        _highlightRequest?.Cancel();
        _highlightRequest?.Dispose();
        _highlightRequest = null;
    }

    internal void InvalidateHighlighting()
    {
        var text = Text;
        var language = Language;
        var isDark = (DeferHighlighting ? ActualThemeVariant : Application.Current?.ActualThemeVariant) == ThemeVariant.Dark;

        if (!_highlightOnAttach && string.Equals(text, _cachedText, StringComparison.Ordinal)
            && language == _cachedLanguage && isDark == _cachedIsDark)
            return;

        CancelHighlighting();
        _highlightOnAttach = false;
        _cachedText = text;
        _cachedLanguage = language;
        _cachedIsDark = isDark;

        PseudoClasses.Set(":empty", string.IsNullOrWhiteSpace(text));

        if (string.IsNullOrWhiteSpace(text))
        {
            _presenter.SetCode("", null);
            return;
        }

        var code = NormalizeLineEndings(text);
        if (!DeferHighlighting)
        {
            _presenter.SetCode(code, TryHighlight(code, language, isDark));
            return;
        }

        // Copy, selection, search and line geometry are available on the first layout.
        if (_presenter.Text != code || _presenter.Spans is not null)
            _presenter.SetCode(code, null);
        if (string.IsNullOrWhiteSpace(language)) return;
        if (!this.IsAttachedToVisualTree())
        {
            _highlightOnAttach = true;
            return;
        }

        _highlightRequest = new CancellationTokenSource();
        _ = HighlightLaterAsync(new(this), code, language, isDark, _highlightRequest.Token);
    }

    private static async Task HighlightLaterAsync(WeakReference<StrataCodeBlock> owner,
        string code, string language, bool isDark, CancellationToken token)
    {
        try
        {
            await HighlightGate.WaitAsync(token).ConfigureAwait(false);
            List<CodeSpan>? spans;
            try
            {
                spans = await Task.Run(() => TryHighlightAsync(code, language, isDark, token), token)
                    .ConfigureAwait(false);
            }
            finally { HighlightGate.Release(); }

            if (token.IsCancellationRequested) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested || !owner.TryGetTarget(out var block)) return;
                block._highlightRequest?.Dispose();
                block._highlightRequest = null;
                if (spans is { Count: > 0 }) block._presenter.SetCode(code, spans);
            }, DispatcherPriority.Loaded);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static List<CodeSpan>? TryHighlight(string code, string? language, bool isDark)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        try
        {
            var highlighting = new Highlighting(code, language, isDark, HighlightingState.Immediate);
            while (highlighting.Step()) { }
            return highlighting.Spans;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return PlainText(error);
        }
    }

    private static async Task<List<CodeSpan>?> TryHighlightAsync(string code, string language, bool isDark,
        CancellationToken token)
    {
        try
        {
            var highlighting = new Highlighting(code, language, isDark, HighlightingState.Worker);
            var turn = Stopwatch.StartNew();
            while (highlighting.Step())
            {
                token.ThrowIfCancellationRequested();
                if (!SharesProcessor || turn.Elapsed < s_sharedStep) continue;
                await Task.Delay(1, token).ConfigureAwait(false);
                turn.Restart();
            }
            return highlighting.Spans;
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            return PlainText(error);
        }
    }

    private static List<CodeSpan>? PlainText(Exception error)
    {
        Trace.TraceWarning($"[StrataCodeBlock] Syntax highlighting failed; rendering plain text: {error}");
        return null;
    }

    /// <summary>The code as presented: line breaks are '\n' only, as the highlighter tokenizes it.</summary>
    internal string PresentedText => _presenter.Text ?? "";

    /// <summary>The styled ranges of <see cref="PresentedText"/>; unstyled text uses the default foreground.</summary>
    internal IReadOnlyList<CodeSpan> PresentedSpans => _presenter.Spans ?? [];

    // ── Core highlighting ────────────────────────────────────────────────────

    private static IBrush GetOrCreateBrush(Dictionary<int, IBrush> brushMap, Theme theme, int colorId)
    {
        if (brushMap.TryGetValue(colorId, out var brush))
            return brush;

        var hex = theme.GetColor(colorId);
        var color = ParseColor(hex);
        brush = color.HasValue
            ? new ImmutableSolidColorBrush(color.Value)
            : Brushes.Transparent;
        brushMap[colorId] = brush;
        return brush;
    }

    /// <summary>
    /// Tokenizes code a step at a time, so whoever runs it can give others a turn in between, and collects its
    /// styled ranges, merging neighbours that share a style.
    /// </summary>
    /// <remarks>
    /// This can't be an iterator. A <c>yield return</c> at the top of a loop, in a method that also has a try region or a
    /// <c>foreach</c>, is compiled wrongly for WebAssembly, and the next garbage collection in it hangs the page.
    /// </remarks>
    private sealed class Highlighting(string code, string language, bool isDark, HighlightingState state)
    {
        private Palette? _palette;
        private IGrammar? _grammar;
        private IStateStack? _ruleStack;
        private int _lineStart;

        /// <summary>The styled ranges so far. A language without a grammar has none, so its code renders as plain text.</summary>
        internal List<CodeSpan> Spans { get; } = [];

        /// <summary>Reads the theme, then the grammar, then tokenizes a line each time. False once the code is done.</summary>
        // JIT dependency resolution must happen inside the caller's exception guard.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool Step()
        {
            if (_palette is null)
            {
                _palette = state.ForTheme(isDark);
                return true;
            }

            if (_grammar is null)
                return (_grammar = ResolveGrammar(_palette.Registry, language)) is not null;

            int lineStart = _lineStart;
            if (lineStart > code.Length)
                return false;

            var grammar = _grammar;
            var theme = _palette.Registry.GetTheme();
            int lineEnd = code.IndexOf('\n', lineStart);
            if (lineEnd < 0) lineEnd = code.Length;
            int lineLen = lineEnd - lineStart;
            _lineStart = lineEnd + 1;

            if (lineLen == 0)
            {
                // Tokenize empty lines to maintain state across multi-line constructs.
                var emptyResult = TokenizeLineWithState(grammar, string.Empty, _ruleStack);
                _ruleStack = emptyResult?.RuleStack ?? _ruleStack;
                return true;
            }

            // Extract line substring (unavoidable — TextMateSharp API requires string).
            var line = code.Substring(lineStart, lineLen);
            var result = TokenizeLineWithState(grammar, line, _ruleStack);

            if (result?.Tokens is null || result.Tokens.Length == 0)
            {
                _ruleStack = result?.RuleStack ?? _ruleStack;
                return true;
            }

            _ruleStack = result.RuleStack;
            var tokens = result.Tokens;

            for (int j = 0; j < tokens.Length; j++)
            {
                var token = tokens[j];
                int start = token.StartIndex;
                int end = (j + 1 < tokens.Length) ? tokens[j + 1].StartIndex : lineLen;

                if (start >= lineLen) break;
                if (end > lineLen) end = lineLen;
                if (start >= end) continue;

                // Resolve foreground and font style from theme trie.
                int fgColorId = 0;
                int fontStyleBits = -1;

                var rules = theme.Match(token.Scopes);
                if (rules is not null)
                {
                    foreach (var rule in rules)
                    {
                        if (rule.foreground > 0)
                            fgColorId = rule.foreground;
                        if ((int)rule.fontStyle >= 0)
                            fontStyleBits = (int)rule.fontStyle;
                    }
                }

                IBrush? foreground = null;
                if (fgColorId > 0)
                {
                    var brush = GetOrCreateBrush(_palette.Brushes, theme, fgColorId);
                    if (brush != Brushes.Transparent)
                        foreground = brush;
                }

                var italic = fontStyleBits > 0 && (fontStyleBits & (int)TextMateSharp.Themes.FontStyle.Italic) != 0;
                var bold = fontStyleBits > 0 && (fontStyleBits & (int)TextMateSharp.Themes.FontStyle.Bold) != 0;
                var underline = fontStyleBits > 0 && (fontStyleBits & (int)TextMateSharp.Themes.FontStyle.Underline) != 0;
                if (foreground is null && !italic && !bold && !underline)
                    continue;

                AddSpan(Spans, code, new CodeSpan(lineStart + start, end - start, foreground, italic, bold, underline));
            }

            return true;
        }
    }

    /// <summary>Appends a styled range, extending the previous one when only a line break separates them.</summary>
    private static void AddSpan(List<CodeSpan> spans, string code, CodeSpan span)
    {
        if (spans.Count > 0)
        {
            var last = spans[^1];
            var gap = span.Start - last.End;
            if (last.HasSameStyle(span) && (gap == 0 || (gap == 1 && code[last.End] == '\n')))
            {
                spans[^1] = last with { Length = span.End - last.Start };
                return;
            }
        }

        spans.Add(span);
    }

    /// <summary>Removes carriage returns that precede a line break or end the text.</summary>
    private static string NormalizeLineEndings(string text)
    {
        if (!text.Contains('\r'))
            return text;

        var normalized = text.Replace("\r\n", "\n");
        return normalized.EndsWith('\r') ? normalized[..^1] : normalized;
    }

    // ── Registry / grammar helpers ───────────────────────────────────────────

    public static IGrammar? ResolveGrammar(Registry registry, string language)
    {
        var scope = CodeGrammars.ScopeFor("." + language);
        if (scope is null && MapLanguageAlias(language) is { } extension)
            scope = CodeGrammars.ScopeFor(extension);
        if (scope is null)
            return null;

        // Registry already caches by scope. A language-only cache would share mutable
        // grammars across different themes, the diff renderer and the worker.
        return registry.LoadGrammar(scope);
    }

    public static string? MapLanguageAlias(string language) =>
        language.ToLowerInvariant() switch
        {
            "csharp" or "c#" => ".cs",
            "javascript" or "js" or "jsx" => ".js",
            "typescript" or "ts" or "tsx" => ".ts",
            "python" or "py" => ".py",
            "ruby" or "rb" => ".rb",
            "rust" or "rs" => ".rs",
            "kotlin" or "kt" => ".kt",
            "swift" => ".swift",
            "golang" or "go" => ".go",
            "cpp" or "c++" => ".cpp",
            "bash" or "shell" or "sh" or "zsh" => ".sh",
            "powershell" or "pwsh" or "ps1" => ".ps1",
            "dockerfile" => ".dockerfile",
            "fsharp" or "f#" => ".fs",
            "scala" => ".scala",
            "haskell" or "hs" => ".hs",
            "lua" => ".lua",
            "perl" or "pl" => ".pl",
            "r" => ".r",
            "objc" or "objective-c" => ".m",
            "clojure" or "clj" => ".clj",
            "elixir" or "ex" => ".ex",
            "erlang" or "erl" => ".erl",
            "groovy" => ".groovy",
            "diff" or "patch" => ".diff",
            "cmake" => ".cmake",
            "makefile" or "make" => ".makefile",
            "graphql" or "gql" => ".graphql",
            "vue" => ".vue",
            "svelte" => ".svelte",
            "proto" or "protobuf" => ".proto",
            "toml" => ".toml",
            "ini" or "properties" => ".ini",
            _ => null,
        };

    // ── Tokenization helpers ──────────────────────────────────────────────────

    private static ITokenizeLineResult? TokenizeLineWithState(
        IGrammar grammar, string line, IStateStack? ruleStack)
    {
        // Always use the timeout overload to guard against catastrophic regex.
        // Passing null ruleStack is fine — TextMateSharp initializes the state
        // the same way the 1-arg overload does.
        return grammar.TokenizeLine(line, ruleStack, s_tokenizeTimeout);
    }

    private static Color? ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return null;
        return Color.TryParse(hex, out var color) ? color : null;
    }

    // ── Presentation ─────────────────────────────────────────────────────────

    /// <summary>A range of code drawn with its own colour or font style.</summary>
    internal readonly record struct CodeSpan(
        int Start,
        int Length,
        IBrush? Foreground,
        bool Italic,
        bool Bold,
        bool Underline)
    {
        public int End => Start + Length;

        public bool HasSameStyle(CodeSpan other) =>
            ReferenceEquals(Foreground, other.Foreground)
            && Italic == other.Italic && Bold == other.Bold && Underline == other.Underline;
    }

    /// <summary>
    /// Lays the whole code out as one string and applies the highlighted styles directly to its text
    /// layout. Highlighting therefore creates no inline elements, which would each be styled and would
    /// each invalidate the layout as they were added.
    /// </summary>
    private sealed class CodeTextBlock : SelectableTextBlock
    {
        private IReadOnlyList<CodeSpan>? _spans;
        private Rect? _renderViewport;
        private bool _hasNaturalLayout;

        // TextBlock rebuilds its layout on every arrange; like its own cache, this keeps the shaped runs
        // so only line layout is redone when the width alone changes.
        private readonly TextRunCache _runCache = new();
        private ShapingKey _shapingKey;
        private GenericTextRunProperties? _defaults;

        // One properties object per style rather than per token: each resolves its font once.
        private readonly Dictionary<RunStyle, TextRunProperties> _runProperties = new();

        public CodeTextBlock()
        {
            EffectiveViewportChanged += (_, e) =>
            {
                var viewport = e.EffectiveViewport;
                if (viewport.Height <= 0 || !double.IsFinite(viewport.Height))
                {
                    _renderViewport = null;
                    return;
                }

                // Keep a screen of prepared lines on each side so small scrolls only move
                // retained drawing commands, rather than rebuilding them every frame.
                if (_renderViewport is { } current
                    && current.Top < viewport.Top - CodeLineHeight
                    && current.Bottom > viewport.Bottom + CodeLineHeight)
                    return;

                _renderViewport = viewport.Inflate(new Thickness(0, viewport.Height));
                InvalidateVisual();
            };
        }

        protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

        internal IReadOnlyList<CodeSpan>? Spans => _spans;

        private bool CanUseNaturalLayout =>
            TextWrapping == TextWrapping.NoWrap && TextAlignment is TextAlignment.Left or TextAlignment.Start
            && TextTrimming == TextTrimming.None && FlowDirection == FlowDirection.LeftToRight
            && Inlines is not { Count: > 0 };

        protected override Size MeasureOverride(Size availableSize)
        {
            _hasNaturalLayout = CanUseNaturalLayout
                && double.IsPositiveInfinity(availableSize.Width)
                && double.IsPositiveInfinity(availableSize.Height);
            return base.MeasureOverride(availableSize);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            // Unwrapped, left-aligned code has the same lines at every arranged size.
            // TextBlock otherwise disposes and lays all of them out again after measuring.
            return _hasNaturalLayout && CanUseNaturalLayout
                ? finalSize
                : base.ArrangeOverride(finalSize);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _renderViewport = null;
            base.OnDetachedFromVisualTree(e);
        }

        protected override void RenderTextLayout(DrawingContext context, Point origin)
        {
            // Keep the framework's selection rendering and the unrooted bitmap/export path.
            if (_renderViewport is not { } viewport || SelectionStart != SelectionEnd)
            {
                base.RenderTextLayout(context, origin);
                return;
            }

            var layout = TextLayout;
            var lines = layout.TextLines;
            var first = LineHeight == CodeLineHeight && Math.Abs(layout.Height - lines.Count * CodeLineHeight) < 0.001
                ? Math.Clamp((int)((viewport.Top - origin.Y) / CodeLineHeight) - 1, 0, lines.Count)
                : 0;
            var y = origin.Y + first * CodeLineHeight;
            for (var i = first; i < lines.Count; i++)
            {
                if (y > viewport.Bottom)
                    break;
                var line = lines[i];
                if (y + line.Height >= viewport.Top)
                    line.Draw(context, new Point(origin.X, y));
                y += line.Height;
            }
        }

        internal void SetCode(string text, IReadOnlyList<CodeSpan>? spans)
        {
            _spans = spans is { Count: > 0 } ? spans : null;
            if (_spans is null && _shapingKey.Spans is not null)
            {
                _runCache.Invalidate();
                _shapingKey = default;
            }
            if (string.Equals(Text, text, StringComparison.Ordinal))
                InvalidateTextLayout();
            else
                Text = text;
        }

        protected override TextLayout CreateTextLayout(string? text)
        {
            if (_spans is null || Inlines is { Count: > 0 })
                return base.CreateTextLayout(text);

            text ??= "";
            var defaults = GetDefaults();
            var paragraph = new GenericTextParagraphProperties(
                FlowDirection, TextAlignment, firstLineInParagraph: true, alwaysCollapsible: false,
                defaults, TextWrapping, LineHeight, 0, LetterSpacing);

            var selectionStart = Math.Min(SelectionStart, SelectionEnd);
            var selectionEnd = Math.Max(SelectionStart, SelectionEnd);
            var selectionForeground = selectionEnd > selectionStart ? SelectionForegroundBrush : null;

            var shapingKey = new ShapingKey(
                text, _spans, defaults, selectionStart, selectionEnd, selectionForeground, FlowDirection, LetterSpacing);
            if (shapingKey != _shapingKey)
            {
                _runCache.Invalidate();
                _shapingKey = shapingKey;
            }

            var source = new CodeTextSource(
                text, defaults, _spans, selectionStart, selectionEnd, selectionForeground, GetRunProperties);
            var max = GetMaxSizeFromConstraint();
            return new TextLayout(source, paragraph, TextTrimming, max.Width, max.Height, MaxLines, _runCache);
        }

        private GenericTextRunProperties GetDefaults()
        {
            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
            if (_defaults is { } defaults
                && defaults.Typeface.Equals(typeface)
                && defaults.FontRenderingEmSize.Equals(FontSize)
                && ReferenceEquals(defaults.TextDecorations, TextDecorations)
                && ReferenceEquals(defaults.ForegroundBrush, Foreground)
                && ReferenceEquals(defaults.FontFeatures, FontFeatures))
            {
                return defaults;
            }

            _runProperties.Clear();
            return _defaults = new GenericTextRunProperties(
                typeface, FontSize, TextDecorations, Foreground, null, BaselineAlignment.Baseline, null, FontFeatures);
        }

        private TextRunProperties GetRunProperties(IBrush? foreground, CodeSpan style)
        {
            var defaults = _defaults!;
            var key = new RunStyle(foreground ?? defaults.ForegroundBrush, style.Italic, style.Bold, style.Underline);
            if (_runProperties.TryGetValue(key, out var properties))
                return properties;

            var typeface = defaults.Typeface;
            if (style.Italic || style.Bold)
            {
                typeface = new Typeface(
                    typeface.FontFamily,
                    style.Italic ? Avalonia.Media.FontStyle.Italic : typeface.Style,
                    style.Bold ? FontWeight.Bold : typeface.Weight,
                    typeface.Stretch);
            }

            properties = new GenericTextRunProperties(
                typeface,
                defaults.FontRenderingEmSize,
                style.Underline ? Avalonia.Media.TextDecorations.Underline : defaults.TextDecorations,
                key.Foreground,
                null,
                BaselineAlignment.Baseline,
                null,
                defaults.FontFeatures);
            _runProperties[key] = properties;
            return properties;
        }

        private readonly record struct RunStyle(IBrush? Foreground, bool Italic, bool Bold, bool Underline);

        /// <summary>Everything a shaped run depends on; the layout width is deliberately absent.</summary>
        private readonly record struct ShapingKey(
            string? Text,
            IReadOnlyList<CodeSpan>? Spans,
            TextRunProperties? Defaults,
            int SelectionStart,
            int SelectionEnd,
            IBrush? SelectionForeground,
            FlowDirection FlowDirection,
            double LetterSpacing);
    }

    private sealed class CodeTextSource(
        string text,
        TextRunProperties defaults,
        IReadOnlyList<CodeSpan> spans,
        int selectionStart,
        int selectionEnd,
        IBrush? selectionForeground,
        Func<IBrush?, CodeSpan, TextRunProperties> getProperties) : ITextSource
    {
        public TextRun? GetTextRun(int textSourceIndex)
        {
            if (textSourceIndex >= text.Length)
                return new TextEndOfParagraph();

            var index = FindSpan(textSourceIndex);
            var inSpan = index >= 0 && textSourceIndex < spans[index].End;
            int end;
            TextRunProperties properties;
            if (inSpan)
            {
                end = spans[index].End;
                properties = getProperties(spans[index].Foreground, spans[index]);
            }
            else
            {
                end = index + 1 < spans.Count ? spans[index + 1].Start : text.Length;
                properties = defaults;
            }

            if (selectionForeground is not null)
            {
                if (textSourceIndex < selectionStart)
                {
                    end = Math.Min(end, selectionStart);
                }
                else if (textSourceIndex < selectionEnd)
                {
                    end = Math.Min(end, selectionEnd);
                    properties = getProperties(selectionForeground, inSpan ? spans[index] : default);
                }
            }

            return new TextCharacters(text.AsMemory(textSourceIndex, Math.Min(end, text.Length) - textSourceIndex), properties);
        }

        /// <summary>Index of the last span starting at or before <paramref name="position"/>, or -1.</summary>
        private int FindSpan(int position)
        {
            int low = 0, high = spans.Count - 1, found = -1;
            while (low <= high)
            {
                var middle = (low + high) / 2;
                if (spans[middle].Start <= position)
                {
                    found = middle;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return found;
        }
    }
}
