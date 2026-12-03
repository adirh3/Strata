using System;
using System.Numerics;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace StrataTheme.Controls;

/// <summary>
/// A modal dialog overlay with scrim, title bar, close button, and animated entrance.
/// Place as a child of a Panel that fills the window. Set <see cref="IsDialogOpen"/> to
/// show/hide. The dialog renders a semi-transparent scrim behind a centered card.
/// </summary>
/// <remarks>
/// <para><b>XAML usage:</b></para>
/// <code>
/// &lt;controls:StrataDialog Title="Import Cookies"
///                         IsDialogOpen="{Binding IsDialogOpen}"&gt;
///     &lt;StackPanel Spacing="8"&gt;
///         &lt;TextBlock Text="Dialog content here" /&gt;
///     &lt;/StackPanel&gt;
/// &lt;/controls:StrataDialog&gt;
/// </code>
/// <para><b>Template parts:</b> PART_Scrim (Border), PART_Card (Border), PART_TitleBar (Border), PART_CloseButton (Button),
/// PART_Footer (Border).</para>
/// <para><b>Pseudo-classes:</b> :open.</para>
/// </remarks>
public class StrataDialog : TemplatedControl
{
    private Border? _scrim;
    private Border? _card;
    private Button? _closeButton;

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<StrataDialog, string?>(nameof(Title));

    public static readonly StyledProperty<object?> DialogContentProperty =
        AvaloniaProperty.Register<StrataDialog, object?>(nameof(DialogContent));

    /// <summary>
    /// Optional content pinned below the scrolling body, above the card's bottom edge. Use it for the
    /// dialog's actions so they stay reachable however long <see cref="DialogContent"/> grows.
    /// </summary>
    public static readonly StyledProperty<object?> DialogFooterProperty =
        AvaloniaProperty.Register<StrataDialog, object?>(nameof(DialogFooter));

    public static readonly StyledProperty<bool> IsDialogOpenProperty =
        AvaloniaProperty.Register<StrataDialog, bool>(nameof(IsDialogOpen));

    public static readonly StyledProperty<double> MaxDialogWidthProperty =
        AvaloniaProperty.Register<StrataDialog, double>(nameof(MaxDialogWidth), 480);

    /// <summary>
    /// Whether the card shows its title bar (the title and a close button). Content that draws its own header, such
    /// as a full-bleed hero, hides it and offers its own way to close.
    /// </summary>
    public static readonly StyledProperty<bool> ShowsTitleBarProperty =
        AvaloniaProperty.Register<StrataDialog, bool>(nameof(ShowsTitleBar), true);

    /// <summary>The space around <see cref="DialogContent"/>; zero lets the content reach the card's edges.</summary>
    public static readonly StyledProperty<Thickness> ContentPaddingProperty =
        AvaloniaProperty.Register<StrataDialog, Thickness>(nameof(ContentPadding), new Thickness(20, 16, 20, 20));

    /// <summary>Command executed when the dialog is closed (close button, scrim click, or Escape).</summary>
    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<StrataDialog, ICommand?>(nameof(CloseCommand));

    /// <summary>Optional parameter for <see cref="CloseCommand"/>.</summary>
    public static readonly StyledProperty<object?> CloseCommandParameterProperty =
        AvaloniaProperty.Register<StrataDialog, object?>(nameof(CloseCommandParameter));

    static StrataDialog()
    {
        IsDialogOpenProperty.Changed.AddClassHandler<StrataDialog>((d, _) => d.OnOpenChanged());
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public object? DialogContent
    {
        get => GetValue(DialogContentProperty);
        set => SetValue(DialogContentProperty, value);
    }

    /// <summary>Gets or sets content pinned below the scrolling body (typically the dialog's actions).</summary>
    public object? DialogFooter
    {
        get => GetValue(DialogFooterProperty);
        set => SetValue(DialogFooterProperty, value);
    }

    public bool IsDialogOpen
    {
        get => GetValue(IsDialogOpenProperty);
        set => SetValue(IsDialogOpenProperty, value);
    }

    public double MaxDialogWidth
    {
        get => GetValue(MaxDialogWidthProperty);
        set => SetValue(MaxDialogWidthProperty, value);
    }

    public bool ShowsTitleBar
    {
        get => GetValue(ShowsTitleBarProperty);
        set => SetValue(ShowsTitleBarProperty, value);
    }

    public Thickness ContentPadding
    {
        get => GetValue(ContentPaddingProperty);
        set => SetValue(ContentPaddingProperty, value);
    }

    /// <summary>Gets or sets the command executed when the dialog is closed.</summary>
    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    /// <summary>Gets or sets the optional parameter for <see cref="CloseCommand"/>.</summary>
    public object? CloseCommandParameter
    {
        get => GetValue(CloseCommandParameterProperty);
        set => SetValue(CloseCommandParameterProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_closeButton is not null)
            _closeButton.Click -= OnCloseButtonClick;
        if (_scrim is not null)
            _scrim.PointerPressed -= OnScrimPointerPressed;

        base.OnApplyTemplate(e);

        _scrim = e.NameScope.Find<Border>("PART_Scrim");
        _card = e.NameScope.Find<Border>("PART_Card");
        _closeButton = e.NameScope.Find<Button>("PART_CloseButton");

        if (_closeButton is not null)
            _closeButton.Click += OnCloseButtonClick;

        if (_scrim is not null)
            _scrim.PointerPressed += OnScrimPointerPressed;

        OnOpenChanged();
    }

    private void OnCloseButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        IsDialogOpen = false;
        CommandHelper.Execute(CloseCommand, CloseCommandParameter);
    }

    private void OnScrimPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        IsDialogOpen = false;
        CommandHelper.Execute(CloseCommand, CloseCommandParameter);
    }

    private void OnOpenChanged()
    {
        var open = IsDialogOpen;
        PseudoClasses.Set(":open", open);
        IsVisible = open;
        IsHitTestVisible = open;

        if (open && _card is not null)
            Dispatcher.UIThread.Post(() => PlayEntrance(_card), DispatcherPriority.Loaded);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsDialogOpen)
        {
            IsDialogOpen = false;
            CommandHelper.Execute(CloseCommand, CloseCommandParameter);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private static void PlayEntrance(Control card)
    {
        var visual = ElementComposition.GetElementVisual(card);
        if (visual is null) return;

        var compositor = visual.Compositor;

        var bounds = card.Bounds;
        var cx = (float)(bounds.Width / 2);
        var cy = (float)(bounds.Height / 2);
        visual.CenterPoint = new Vector3(cx, cy, 0);

        var scaleAnim = compositor.CreateStableVector3KeyFrameAnimation();
        scaleAnim.Target = "Scale";
        scaleAnim.InsertKeyFrame(0f, new Vector3(0.95f, 0.95f, 1f));
        scaleAnim.InsertKeyFrame(1f, new Vector3(1f));
        scaleAnim.Duration = TimeSpan.FromMilliseconds(200);

        var opacityAnim = compositor.CreateStableScalarKeyFrameAnimation();
        opacityAnim.Target = "Opacity";
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(0.4f, 1f);
        opacityAnim.InsertKeyFrame(1f, 1f);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(200);

        var group = compositor.CreateAnimationGroup();
        group.Add(scaleAnim);
        group.Add(opacityAnim);

        visual.StartAnimationGroup(group);
    }
}
