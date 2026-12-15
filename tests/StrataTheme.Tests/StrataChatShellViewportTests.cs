using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Controls;

namespace StrataTheme.Tests;

[Collection("Avalonia UI")]
public sealed class StrataChatShellViewportTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task LogicalPanelOwnsScrollingAndCompensatesForChromeOnce() => fixture.Dispatch(() =>
    {
        var viewport = new TranscriptPanel { Margin = new Thickness(16, 0) };
        var (shell, window) = Show(viewport);
        try
        {
            var viewer = shell.TranscriptScrollViewer!;
            Assert.Same(viewport, viewer.Content);
            Assert.Same(viewport, Assert.IsType<ScrollContentPresenter>(viewer.Presenter).Child);
            Assert.True(viewport.CanVerticallyScroll);
            Assert.True(StrataTextSelection.GetIsSelectionScope(viewport));
            Assert.Equal(viewport.Extent.Height, shell.ExtentHeight);
            Assert.Equal(window.Bounds.Height, shell.ViewportHeight);
            var header = Part(shell, "PART_HeaderChrome");
            var composer = Part(shell, "PART_ComposerHost");
            Assert.Equal(new Thickness(0, header.Bounds.Height, 0, composer.Bounds.Height), viewport.ChromeInsets);

            shell.PreserveViewport();
            shell.ScrollToVerticalOffset(200);
            Pump(window);
            Assert.Equal(200, viewport.Offset.Y);
            double? topAtResize = null;
            header.SizeChanged += (_, _) => topAtResize = viewport.ChromeInsets.Top;
            ((Border)shell.Header!).Height += 40;
            ((Border)shell.Composer!).Height += 20;
            Pump(window);
            Assert.Equal(header.Bounds.Height, topAtResize);
            Assert.Equal(new Thickness(0, header.Bounds.Height, 0, composer.Bounds.Height), viewport.ChromeInsets);
            Assert.Equal(240, shell.VerticalOffset);
            Assert.Equal(new Thickness(16, 0), viewport.Margin);

            // At 200% scaling a one-pixel change is only half a DIP.
            header.UseLayoutRounding = false;
            header.Height = header.Bounds.Height + 0.5;
            Pump(window);
            Assert.Equal(header.Bounds.Height, viewport.ChromeInsets.Top);

            shell.ExtendsTranscriptBehindHeader = true;
            shell.ExtendsTranscriptBehindChrome = false;
            Assert.Equal(new Thickness(0, header.Bounds.Height, 0, 0), viewport.ChromeInsets);
            shell.ExtendsTranscriptBehindHeader = false;
            Assert.Equal(default, viewport.ChromeInsets);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task SwappingHostsKeepsRealizationSeparateFromTranscriptChanges() => fixture.Dispatch(() =>
    {
        var ordinary = new StackPanel();
        var (shell, window) = Show(ordinary);
        try
        {
            var viewer = shell.TranscriptScrollViewer!;
            var wrapper = Part(shell, "PART_ScrollContent");
            var insets = wrapper.Margin;
            var message = new StrataChatMessage { Role = StrataChatRole.User, MaxWidth = 300 };
            var viewport = new TranscriptPanel { Children = { message } };
            shell.PreserveViewport();
            shell.Transcript = viewport;
            Assert.Equal(insets, viewport.ChromeInsets);
            Pump(window);
            Assert.Same(viewer.Presenter, viewport.GetVisualParent());
            Assert.Null(ordinary.GetVisualParent());
            Assert.Equal(300, message.MaxWidth);

            var realized = new StrataChatMessage { Role = StrataChatRole.User, HorizontalAlignment = HorizontalAlignment.Center };
            viewport.Children.Add(realized);
            Pump(window);
            Assert.False(shell.HasNewContent);
            Assert.Equal(HorizontalAlignment.Center, realized.HorizontalAlignment);

            shell.Transcript = ordinary;
            Pump(window);
            Assert.Null(viewport.GetVisualParent());
            Assert.False(StrataTextSelection.GetIsSelectionScope(viewport));
            Assert.Same(wrapper, viewer.Presenter!.Child);
            Assert.Same(ordinary, Assert.IsType<ContentPresenter>(wrapper.Child).Child);
            Assert.Equal(new Thickness(16, 12), wrapper.Padding);
            Assert.Equal(insets, wrapper.Margin);
            Assert.True(StrataTextSelection.GetIsSelectionScope(wrapper));
            var appended = new StrataChatMessage { Role = StrataChatRole.User };
            ordinary.Children.Add(appended);
            Pump(window);
            Assert.True(shell.HasNewContent);
            Assert.Equal(HorizontalAlignment.Right, appended.HorizontalAlignment);
            Assert.Equal(560, appended.MaxWidth);
            appended.Role = StrataChatRole.Assistant;
            Assert.Equal(HorizontalAlignment.Left, appended.HorizontalAlignment);
            Assert.Equal(760, appended.MaxWidth);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ReplacementAndRetemplatingRouteBringIntoViewAndPageKeysOnlyOnTheActiveHost() => fixture.Dispatch(() =>
    {
        var previous = new TranscriptPanel();
        var (shell, window) = Show(previous);
        try
        {
            var target = new Border();
            var viewport = new TranscriptPanel { Children = { target } };
            shell.Transcript = viewport;
            Pump(window);
            Assert.Null(previous.GetVisualParent());
            var oldViewer = shell.TranscriptScrollViewer;
            shell.Template = null;
            shell.ApplyTemplate();
            shell.ClearValue(TemplatedControl.TemplateProperty);
            Pump(window);
            var viewer = shell.TranscriptScrollViewer!;
            Assert.NotSame(oldViewer, viewer);
            Assert.Same(viewer.Presenter, viewport.GetVisualParent());
            Assert.True(StrataTextSelection.GetIsSelectionScope(viewport));
            var insets = viewport.ChromeInsets;
            var rect = new Rect(2, 3, 4, 5);
            target.BringIntoView(rect);
            Assert.Equal(new Rect(2, 3 - insets.Top, 4, 5 + insets.Top + insets.Bottom), viewport.BroughtIntoView);

            shell.PreserveViewport();
            shell.ScrollToVerticalOffset(100);
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.PageDown });
            var page = shell.ViewportHeight - insets.Top - insets.Bottom;
            Assert.Equal(100 + page, viewport.Offset.Y);
            previous.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.PageUp });
            Assert.Equal(100 + page, viewport.Offset.Y);
        }
        finally { window.Close(); }
    });

    private static (StrataChatShell Shell, Window Window) Show(Control transcript)
    {
        var shell = new StrataChatShell
        {
            Header = new Border { Height = 50 },
            Composer = new Border { Height = 80 },
            Transcript = transcript,
            ExtendsTranscriptBehindChrome = true
        };
        var window = new Window { Width = 400, Height = 640 };
        window.Styles.Add(new StyleInclude(new Uri("avares://StrataTheme/"))
        {
            Source = new Uri("avares://StrataTheme/StrataTheme.axaml")
        });
        // Strata expects the application theme to supply the viewer's native presenter.
        window.Styles.Add(new Style(selector => selector.OfType<ScrollViewer>())
        {
            Setters =
            {
                new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ScrollViewer>((_, scope) =>
                    new ScrollContentPresenter { Name = "PART_ContentPresenter" }.RegisterInNameScope(scope)))
            }
        });
        window.Content = shell;
        window.Show();
        shell.ApplyTemplate();
        Pump(window);
        return (shell, window);
    }

    private static Border Part(StrataChatShell shell, string name) =>
        shell.GetVisualDescendants().OfType<Border>().Single(border => border.Name == name);

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class TranscriptPanel : Panel, IStrataTranscriptViewport
    {
        private Thickness _insets;
        public void RequestFollow() => InvalidateMeasure();

        public Thickness ChromeInsets
        {
            get => _insets;
            set
            {
                Offset = Offset.WithY(Offset.Y + value.Top - _insets.Top);
                _insets = value;
                RaiseScrollInvalidated(EventArgs.Empty);
            }
        }

        public bool IsLogicalScrollEnabled => true;
        public bool CanHorizontallyScroll { get; set; }
        public bool CanVerticallyScroll { get; set; }
        public Size Extent => new(Viewport.Width, 4000 + _insets.Top + _insets.Bottom);
        public Size Viewport => Bounds.Size;
        public Vector Offset { get; set; }
        public Size ScrollSize => new(0, 50);
        public Size PageScrollSize => Viewport;
        public event EventHandler? ScrollInvalidated;
        public void RaiseScrollInvalidated(EventArgs e) => ScrollInvalidated?.Invoke(this, e);
        public Control? GetControlInDirection(NavigationDirection direction, Control? from) => null;
        public Rect? BroughtIntoView { get; private set; }

        public bool BringIntoView(Control target, Rect targetRect)
        {
            BroughtIntoView = targetRect;
            return true;
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            RaiseScrollInvalidated(EventArgs.Empty);
        }
    }
}
