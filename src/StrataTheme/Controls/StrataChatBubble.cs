using System;
using System.Collections.Generic;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace StrataTheme.Controls;

/// <summary>How far an outgoing bubble has travelled. The host words it in <see cref="StrataChatBubble.Receipt"/>.</summary>
public enum StrataBubbleDelivery
{
    None,
    /// <summary>Not handed over yet.</summary>
    Sending,
    /// <summary>Delivered, not read yet.</summary>
    Sent,
    /// <summary>Read by the other side.</summary>
    Seen,
    /// <summary>Could not be delivered: the receipt reads as an error.</summary>
    Failed
}

/// <summary>
/// A message bubble for one-to-one chat, in the style of messaging apps: outgoing bubbles on the right in
/// the user's bubble colour, incoming ones on the left on glass. Consecutive bubbles from one side read
/// as a group (<see cref="IsContinuation"/>), a reaction hangs from the bubble's lower edge, a quote of the
/// message it answers leads it, and a short receipt ("Seen", "Edited") may sit under it.
/// </summary>
/// <remarks>
/// <para>The bubble holds only its words. Under a mouse, its actions (reply, edit, copy) and its time appear
/// beside it, in the room the bubble leaves free, and a bubble that can be reacted to raises a pill of emoji
/// over its top corner, so a reaction is one click away. The pill floats over what is above it rather than
/// taking room, so a host that clips each item must let the bubble's row overflow upward.
/// Hosts on touch screens turn <see cref="ShowsActions"/> off and offer their own menu.</para>
/// <para><b>Template parts:</b> PART_Bubble (Border), PART_Actions (Panel), PART_ReactionLayer (Canvas),
/// PART_ReactionBar (Border), PART_ReactionChoices (Panel).</para>
/// <para><b>Pseudo-classes:</b> :outgoing, :incoming, :continuation, :quoted, :reacted, :reactable,
/// :keyboard-focus, :has-receipt, :media, :sending, :sent, :seen, :failed.</para>
/// </remarks>
public class StrataChatBubble : ContentControl
{
    // What the actions and the time take beside the bubble: three 28px buttons, the time and their gaps.
    private const double ActionsReserve = 140;

    // The pill of emoji sits this far in from the bubble's corner and dips this far over its top edge:
    // onto its border and padding, never its words.
    private const double ReactionBarInset = 8;
    private const double ReactionBarOverlap = 8;

    private static readonly IReadOnlyList<string> DefaultReactionChoices = ["👍", "❤️", "😂", "😮", "🙏"];

    public static readonly StyledProperty<bool> IsOutgoingProperty =
        AvaloniaProperty.Register<StrataChatBubble, bool>(nameof(IsOutgoing));

    /// <summary>The bubble follows another from the same side: it tucks closer and drops its tail.</summary>
    public static readonly StyledProperty<bool> IsContinuationProperty =
        AvaloniaProperty.Register<StrataChatBubble, bool>(nameof(IsContinuation));

    /// <summary>When the message was sent, shown beside the bubble while the pointer rests on it.</summary>
    public static readonly StyledProperty<string?> TimestampProperty =
        AvaloniaProperty.Register<StrataChatBubble, string?>(nameof(Timestamp));

    /// <summary>A short caption under the bubble, such as "Seen" or "Edited"; null for none.</summary>
    public static readonly StyledProperty<string?> ReceiptProperty =
        AvaloniaProperty.Register<StrataChatBubble, string?>(nameof(Receipt));

    public static readonly StyledProperty<StrataBubbleDelivery> DeliveryProperty =
        AvaloniaProperty.Register<StrataChatBubble, StrataBubbleDelivery>(nameof(Delivery));

    /// <summary>The reaction shown on the bubble's lower edge, such as "❤️"; null for none.</summary>
    public static readonly StyledProperty<string?> ReactionProperty =
        AvaloniaProperty.Register<StrataChatBubble, string?>(nameof(Reaction));

    public static readonly StyledProperty<string?> QuoteAuthorProperty =
        AvaloniaProperty.Register<StrataChatBubble, string?>(nameof(QuoteAuthor));

    public static readonly StyledProperty<string?> QuoteTextProperty =
        AvaloniaProperty.Register<StrataChatBubble, string?>(nameof(QuoteText));

    /// <summary>The bubble holds a picture, a chart or a file rather than words: it frames it closely, at full width.</summary>
    public static readonly StyledProperty<bool> IsMediaProperty =
        AvaloniaProperty.Register<StrataChatBubble, bool>(nameof(IsMedia));

    /// <summary>Whether the bubble offers its hover actions (a bubble still being written, or one on a touch screen, does not).</summary>
    public static readonly StyledProperty<bool> ShowsActionsProperty =
        AvaloniaProperty.Register<StrataChatBubble, bool>(nameof(ShowsActions), true);

    public static readonly StyledProperty<IReadOnlyList<string>> ReactionChoicesProperty =
        AvaloniaProperty.Register<StrataChatBubble, IReadOnlyList<string>>(nameof(ReactionChoices), DefaultReactionChoices);

    /// <summary>Reacts with the emoji passed as the parameter. Reacting with the current reaction removes it.</summary>
    public static readonly StyledProperty<ICommand?> ReactCommandProperty =
        AvaloniaProperty.Register<StrataChatBubble, ICommand?>(nameof(ReactCommand));

    public static readonly StyledProperty<ICommand?> ReplyCommandProperty =
        AvaloniaProperty.Register<StrataChatBubble, ICommand?>(nameof(ReplyCommand));

    public static readonly StyledProperty<ICommand?> EditCommandProperty =
        AvaloniaProperty.Register<StrataChatBubble, ICommand?>(nameof(EditCommand));

    public static readonly StyledProperty<ICommand?> CopyCommandProperty =
        AvaloniaProperty.Register<StrataChatBubble, ICommand?>(nameof(CopyCommand));

    /// <summary>The accessible name of the pill of quick reactions.</summary>
    public static readonly StyledProperty<string> ReactLabelProperty =
        AvaloniaProperty.Register<StrataChatBubble, string>(nameof(ReactLabel), "React");

    public static readonly StyledProperty<string> ReplyLabelProperty =
        AvaloniaProperty.Register<StrataChatBubble, string>(nameof(ReplyLabel), "Reply");

    public static readonly StyledProperty<string> EditLabelProperty =
        AvaloniaProperty.Register<StrataChatBubble, string>(nameof(EditLabel), "Edit");

    public static readonly StyledProperty<string> CopyLabelProperty =
        AvaloniaProperty.Register<StrataChatBubble, string>(nameof(CopyLabel), "Copy");

    /// <summary>The widest a bubble grows, before <see cref="MaxWidthRatio"/> of the space it is given.</summary>
    public static readonly StyledProperty<double> BubbleMaxWidthProperty =
        AvaloniaProperty.Register<StrataChatBubble, double>(nameof(BubbleMaxWidth), 560);

    public static readonly StyledProperty<double> MaxWidthRatioProperty =
        AvaloniaProperty.Register<StrataChatBubble, double>(nameof(MaxWidthRatio), 0.8);

    /// <summary>Pops the bubble in when it first appears; off for bubbles read from history.</summary>
    public static readonly StyledProperty<bool> PlaysEntranceProperty =
        AvaloniaProperty.Register<StrataChatBubble, bool>(nameof(PlaysEntrance));

    private Border? _bubble;
    private Border? _reactionBar;
    private Panel? _reactionChoices;
    private bool _entrancePlayed;

    static StrataChatBubble()
    {
        AffectsMeasure<StrataChatBubble>(BubbleMaxWidthProperty, MaxWidthRatioProperty, ShowsActionsProperty, IsMediaProperty);
    }

    public bool IsOutgoing { get => GetValue(IsOutgoingProperty); set => SetValue(IsOutgoingProperty, value); }
    public bool IsContinuation { get => GetValue(IsContinuationProperty); set => SetValue(IsContinuationProperty, value); }
    public string? Timestamp { get => GetValue(TimestampProperty); set => SetValue(TimestampProperty, value); }
    public string? Receipt { get => GetValue(ReceiptProperty); set => SetValue(ReceiptProperty, value); }
    public StrataBubbleDelivery Delivery { get => GetValue(DeliveryProperty); set => SetValue(DeliveryProperty, value); }
    public string? Reaction { get => GetValue(ReactionProperty); set => SetValue(ReactionProperty, value); }
    public string? QuoteAuthor { get => GetValue(QuoteAuthorProperty); set => SetValue(QuoteAuthorProperty, value); }
    public string? QuoteText { get => GetValue(QuoteTextProperty); set => SetValue(QuoteTextProperty, value); }
    public bool IsMedia { get => GetValue(IsMediaProperty); set => SetValue(IsMediaProperty, value); }
    public bool ShowsActions { get => GetValue(ShowsActionsProperty); set => SetValue(ShowsActionsProperty, value); }
    public IReadOnlyList<string> ReactionChoices { get => GetValue(ReactionChoicesProperty); set => SetValue(ReactionChoicesProperty, value); }
    public ICommand? ReactCommand { get => GetValue(ReactCommandProperty); set => SetValue(ReactCommandProperty, value); }
    public ICommand? ReplyCommand { get => GetValue(ReplyCommandProperty); set => SetValue(ReplyCommandProperty, value); }
    public ICommand? EditCommand { get => GetValue(EditCommandProperty); set => SetValue(EditCommandProperty, value); }
    public ICommand? CopyCommand { get => GetValue(CopyCommandProperty); set => SetValue(CopyCommandProperty, value); }
    public string ReactLabel { get => GetValue(ReactLabelProperty); set => SetValue(ReactLabelProperty, value); }
    public string ReplyLabel { get => GetValue(ReplyLabelProperty); set => SetValue(ReplyLabelProperty, value); }
    public string EditLabel { get => GetValue(EditLabelProperty); set => SetValue(EditLabelProperty, value); }
    public string CopyLabel { get => GetValue(CopyLabelProperty); set => SetValue(CopyLabelProperty, value); }
    public double BubbleMaxWidth { get => GetValue(BubbleMaxWidthProperty); set => SetValue(BubbleMaxWidthProperty, value); }
    public double MaxWidthRatio { get => GetValue(MaxWidthRatioProperty); set => SetValue(MaxWidthRatioProperty, value); }
    public bool PlaysEntrance { get => GetValue(PlaysEntranceProperty); set => SetValue(PlaysEntranceProperty, value); }

    /// <summary>Whether the bubble offers its pill of emoji: it can be reacted to, under a mouse.</summary>
    public bool CanReact => ReactCommand is not null && ShowsActions;

    public StrataChatBubble()
    {
        UpdatePseudoClasses();
        AddHandler(GotFocusEvent, OnDescendantGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    // Focus a pointer gives (clicking the words) stays put after the pointer leaves, so only focus the keyboard
    // brings raises the actions and the reactions, as the pointer resting on the bubble does; and only then are the
    // emoji stops to Tab to.
    private void OnDescendantGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.NavigationMethod is not (NavigationMethod.Tab or NavigationMethod.Directional))
            return;
        PseudoClasses.Set(":keyboard-focus", true);
        EnsureReactionChoices();
        SetChoicesFocusable(true);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_reactionBar is not null)
            _reactionBar.SizeChanged -= OnReactionBarSizeChanged;

        base.OnApplyTemplate(e);
        _bubble = e.NameScope.Find<Border>("PART_Bubble");
        _reactionBar = e.NameScope.Find<Border>("PART_ReactionBar");
        _reactionChoices = e.NameScope.Find<Panel>("PART_ReactionChoices");
        if (_reactionBar is not null)
            _reactionBar.SizeChanged += OnReactionBarSizeChanged;
    }

    // The pill sizes itself once its emoji are built; it is placed again from its new size.
    private void OnReactionBarSizeChanged(object? sender, SizeChangedEventArgs e) => InvalidateArrange();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (PlaysEntrance && !_entrancePlayed)
        {
            _entrancePlayed = true;
            Classes.Add("entering");
            Dispatcher.UIThread.Post(() => Classes.Remove("entering"), DispatcherPriority.Render);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_bubble is not null)
        {
            var limit = BubbleMaxWidth;
            if (!double.IsInfinity(availableSize.Width) && availableSize.Width > 0)
            {
                var room = Math.Min(availableSize.Width * MaxWidthRatio,
                    ShowsActions ? availableSize.Width - ActionsReserve : availableSize.Width);
                limit = Math.Min(limit, Math.Max(120, room));
            }

            _bubble.MaxWidth = limit;
            // Media gets the whole width, so a chart or a picture never measures itself into a sliver.
            _bubble.Width = IsMedia ? limit : double.NaN;
        }

        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        PlaceReactionBar();
        return arranged;
    }

    // The pill hangs from the bubble's leading corner, where its reaction lands too. The other side's messages sit
    // across the chat, so in a back-and-forth it covers nothing; a bubble narrower than the pill lets it run on into
    // the free room beside it. The pill and the bubble share the row's origin.
    private void PlaceReactionBar()
    {
        if (_reactionBar is null || _bubble is null || !CanReact)
            return;

        var bubble = _bubble.Bounds;
        var left = IsOutgoing
            ? bubble.Right - ReactionBarInset - _reactionBar.DesiredSize.Width
            : bubble.Left + ReactionBarInset;
        var top = bubble.Top - _reactionBar.DesiredSize.Height + ReactionBarOverlap;

        if (!Canvas.GetLeft(_reactionBar).Equals(left))
            Canvas.SetLeft(_reactionBar, left);
        if (!Canvas.GetTop(_reactionBar).Equals(top))
            Canvas.SetTop(_reactionBar, top);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        EnsureReactionChoices();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsOutgoingProperty
            || change.Property == IsContinuationProperty
            || change.Property == DeliveryProperty
            || change.Property == ReactionProperty
            || change.Property == ReceiptProperty
            || change.Property == QuoteTextProperty
            || change.Property == IsMediaProperty
            || change.Property == ReactCommandProperty
            || change.Property == ShowsActionsProperty)
        {
            UpdatePseudoClasses();
        }

        if (change.Property == ReactionProperty)
            MarkCurrentReaction();
        else if (change.Property == ReactionChoicesProperty)
        {
            _reactionChoices?.Children.Clear();
            if (IsPointerOver || Classes.Contains(":keyboard-focus"))
                EnsureReactionChoices();
        }
        else if (change.Property == IsKeyboardFocusWithinProperty && !IsKeyboardFocusWithin)
        {
            PseudoClasses.Set(":keyboard-focus", false);
            SetChoicesFocusable(false);
        }
    }

    private void UpdatePseudoClasses()
    {
        PseudoClasses.Set(":outgoing", IsOutgoing);
        PseudoClasses.Set(":incoming", !IsOutgoing);
        PseudoClasses.Set(":continuation", IsContinuation);
        PseudoClasses.Set(":quoted", !string.IsNullOrWhiteSpace(QuoteText));
        PseudoClasses.Set(":reacted", !string.IsNullOrWhiteSpace(Reaction));
        PseudoClasses.Set(":reactable", CanReact);
        PseudoClasses.Set(":has-receipt", !string.IsNullOrWhiteSpace(Receipt));
        PseudoClasses.Set(":media", IsMedia);
        PseudoClasses.Set(":sending", Delivery == StrataBubbleDelivery.Sending);
        PseudoClasses.Set(":sent", Delivery == StrataBubbleDelivery.Sent);
        PseudoClasses.Set(":seen", Delivery == StrataBubbleDelivery.Seen);
        PseudoClasses.Set(":failed", Delivery == StrataBubbleDelivery.Failed);
    }

    // The emoji are built the first time the pointer or the keyboard reaches the bubble, not for every
    // bubble in a long chat.
    private void EnsureReactionChoices()
    {
        if (_reactionChoices is null || _reactionChoices.Children.Count > 0 || !CanReact)
            return;

        var theme = this.PieceTheme("StrataBubbleReaction");
        foreach (var emoji in ReactionChoices)
        {
            // Its own text block: the theme sizes every bare string as body text, too small for an emoji to read.
            var choice = new Button
            {
                Theme = theme,
                Tag = emoji,
                Focusable = Classes.Contains(":keyboard-focus"),
                Content = new TextBlock
                {
                    Text = emoji,
                    FontSize = 19,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                },
            };
            AutomationProperties.SetName(choice, emoji);
            choice.Click += OnReactionChosen;
            _reactionChoices.Children.Add(choice);
        }

        MarkCurrentReaction();
    }

    // Only the keyboard focuses an emoji. One a click focused would keep focus once the pill hides, where Space or
    // Enter would take the reaction back unseen; unfocusable, a click leaves focus where it was.
    private void SetChoicesFocusable(bool focusable)
    {
        if (_reactionChoices is null)
            return;

        foreach (var choice in _reactionChoices.Children)
            choice.Focusable = focusable;
    }

    private void MarkCurrentReaction()
    {
        if (_reactionChoices is null)
            return;

        foreach (var choice in _reactionChoices.Children)
            choice.Classes.Set("current", choice is Button { Tag: string emoji } && emoji == Reaction);
    }

    private void OnReactionChosen(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: string emoji } && ReactCommand?.CanExecute(emoji) == true)
            ReactCommand.Execute(emoji);
    }
}
