using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Logging;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StrataTheme.Animation;

namespace StrataTheme.Controls;

// Position the toolbar before Avalonia attaches and styles the template. Moving it
// afterwards makes every assistant answer style its entire action subtree twice.
internal sealed class MessageLayoutTemplate : IControlTemplate
{
    public bool ReadOnlyAnswer { get; set; }

    [Avalonia.Metadata.Content]
    public required IControlTemplate Layout { get; set; }

    public TemplateResult<Control>? Build(TemplatedControl control)
    {
        var result = Layout.Build(control);
        if (result?.NameScope is not { } scope || control is not StrataChatMessage message)
            return result;

        if (ReadOnlyAnswer)
        {
            if (scope.Find<Button>("PART_EditButton") is { Parent: Panel editRow } edit)
                editRow.Children.Remove(edit);
            if (scope.Find<Button>("PART_RegenerateButton") is { Parent: Panel retryRow } retry)
                retryRow.Children.Remove(retry);
        }
        if (message.Role == StrataChatRole.Assistant
            && scope.Find<Border>("PART_ActionLayer") is { Parent: Panel row } actions
            && scope.Find<WrapPanel>("PART_HeaderRow") is { } footer
            && !ReferenceEquals(row, footer))
        {
            row.Children.Remove(actions);
            footer.Children.Insert(0, actions);
        }
        return result;
    }
}

/// <summary>The role of a chat message sender.</summary>
public enum StrataChatRole
{
    /// <summary>Message from the AI assistant.</summary>
    Assistant,
    /// <summary>Message from the human user.</summary>
    User,
    /// <summary>System-level instruction or notice.</summary>
    System,
    /// <summary>Tool-call result output.</summary>
    Tool
}

/// <summary>The clipboard representation chosen for a chat message copy action.</summary>
public enum StrataCopyFormat
{
    /// <summary>Plain clipboard text.</summary>
    Text,
    /// <summary>Markdown source plus a plain-text fallback.</summary>
    Markdown,
    /// <summary>Rendered HTML plus a plain-text fallback.</summary>
    RichText,
}

/// <summary>Event arguments for <see cref="StrataChatMessage.EditConfirmed"/> carrying the edited text.</summary>
public class StrataEditConfirmedEventArgs : RoutedEventArgs
{
    /// <summary>The edited text that the user confirmed.</summary>
    public string NewText { get; }

    public StrataEditConfirmedEventArgs(RoutedEvent routedEvent, string newText) : base(routedEvent)
    {
        NewText = newText;
    }
}

/// <summary>Describes a requested copy and an optional host clipboard write.</summary>
public class StrataCopyRequestedEventArgs : RoutedEventArgs
{
    /// <summary>The requested text, before the clipboard write.</summary>
    public string Text { get; }

    /// <summary>True when the copy action targeted selected text instead of the whole message.</summary>
    public bool IsSelection { get; }

    /// <summary>The clipboard representation chosen by the user.</summary>
    public StrataCopyFormat Format { get; }

    /// <summary>A host may supply its clipboard write; Strata awaits it instead of writing twice.</summary>
    public Task? ClipboardWriteTask { get; set; }

    public StrataCopyRequestedEventArgs(
        RoutedEvent routedEvent,
        string text,
        bool isSelection,
        StrataCopyFormat format = StrataCopyFormat.Text) : base(routedEvent)
    {
        Text = text;
        IsSelection = isSelection;
        Format = format;
    }
}

/// <summary>Event arguments for <see cref="StrataChatMessage.ReplyRequested"/> carrying the text being replied to.</summary>
public class StrataReplyRequestedEventArgs : RoutedEventArgs
{
    /// <summary>
    /// The selected excerpt when <see cref="IsSelection"/> is true; otherwise the message's extracted
    /// text, which hosts that keep their own copy of the message may ignore.
    /// </summary>
    public string Text { get; }

    /// <summary>True when the reply targets selected text rather than the whole message.</summary>
    public bool IsSelection { get; }

    public StrataReplyRequestedEventArgs(RoutedEvent routedEvent, string text, bool isSelection) : base(routedEvent)
    {
        Text = text;
        IsSelection = isSelection;
    }
}

/// <summary>The words the user chose to ask about in the selection pill.</summary>
public sealed class StrataAskRequestedEventArgs(RoutedEvent routedEvent, string text) : RoutedEventArgs(routedEvent)
{
    public string Text { get; } = text;
}

/// <summary>The message menu and the selection captured before the menu takes focus.</summary>
public sealed class StrataMessageMenuEventArgs(RoutedEvent routedEvent, IList<object> items, string? selectedText)
    : RoutedEventArgs(routedEvent)
{
    /// <summary>The built-in menu items. Hosts can insert their own before the menu opens.</summary>
    public IList<object> Items { get; } = items;

    /// <summary>The selected words, including ranges across blocks, or null for a plain right-click.</summary>
    public string? SelectedText { get; } = selectedText;
}

/// <summary>
/// A chat message bubble with role-dependent styling, an assistant action footer and user hover toolbar,
/// inline edit mode, and streaming indicator. Supports any content (text, markdown, controls).
/// </summary>
/// <remarks>
/// <para><b>XAML usage:</b></para>
/// <code>
/// &lt;controls:StrataChatMessage Role="User"&gt;
///     &lt;SelectableTextBlock Text="Hello, world!" TextWrapping="Wrap" /&gt;
/// &lt;/controls:StrataChatMessage&gt;
///
/// &lt;controls:StrataChatMessage Role="Assistant" IsStreaming="True"&gt;
///     &lt;controls:StrataMarkdown Markdown="{Binding ResponseMarkdown}" IsInline="True" /&gt;
/// &lt;/controls:StrataChatMessage&gt;
/// </code>
/// <para><b>Template parts:</b> PART_Bubble (Border), PART_EditArea (Border), PART_EditBox (TextBox),
/// PART_StreamBar (Border), PART_ActionBar (StackPanel), PART_CopyButton (Button),
/// PART_EditButton (Button), PART_RegenerateButton (Button), PART_SaveButton (Button), PART_CancelButton (Button),
/// PART_ReplyButton (Button, optional), PART_ShareButton (Button, optional), PART_MoreButton (Button, optional),
/// PART_HeaderRow (WrapPanel), PART_BubbleRow (Grid), PART_Timestamp (TextBlock),
/// PART_ActionTimestamp (TextBlock, optional: a user message's time beside its actions).</para>
/// <para>Use the <c>compact-user-meta</c> class to move user timestamps next to the actions,
/// or below the bubble on reveal with the Hosted theme. A supplied author stays above the bubble. The <c>relayed</c>
/// class marks a user-side message the user didn't write: neutral glass instead of the user's bubble.</para>
/// <para><b>Pseudo-classes:</b> :assistant, :user, :system, :tool, :streaming, :editing, :editable, :host-scrolling,
/// :has-meta, :has-author, :has-timestamp, :has-status, :can-reply, :can-share, :reply-source, :menu-open, :copied,
/// :progress-update.</para>
/// <para><b>Replies:</b> when <see cref="CanReply"/> is set the message offers a Reply action beside its meta
/// row, a Reply item in its context menu, and a floating Reply pill over selected text. All three raise
/// <see cref="ReplyRequested"/>; the host decides what replying means.</para>
/// <para><b>Comments:</b> when <see cref="CanComment"/> is set the selection pill also offers Comment, which opens a
/// small editor at the selection, and the context menu offers it too. Each comment raises
/// <see cref="CommentRequested"/>; excerpts the host sets in <see cref="CommentHighlights"/> are marked in the text,
/// and a click on a mark opens that comment.</para>
/// <para><b>Questions:</b> <see cref="CanAsk"/> adds Ask to the selection pill. It raises
/// <see cref="AskRequested"/> with the selected words, independently of Reply and Comment.</para>
/// </remarks>
public partial class StrataChatMessage : TemplatedControl
{
    private const double TouchDragThreshold = 10;

    private Border? _streamBar;
    private Border? _bubble;
    private Border? _actionLayer;
    private StackPanel? _root;
    private WrapPanel? _headerRow;
    private Grid? _bubbleRow;
    private Border? _editArea;
    private Border? _editSeparator;
    private Border? _retrySeparator;
    private TextBox? _editBox;
    private TextBlock? _editHint;
    private Button? _copyButton;
    private Button? _editButton;
    private Button? _retryButton;
    private Button? _saveButton;
    private Button? _cancelButton;
    private Button? _moreButton;
    private IDisposable? _copyFeedbackReset;
    private int _pendingCopies;
    private ContextMenu? _contextMenu;
    private Control? _editAreaChild;
    private readonly HashSet<TextBlock> _observedTextBlocks = new();
    private readonly HashSet<StrataMarkdown> _observedMarkdownControls = new();
    private readonly HashSet<Control> _contextMenuTargets = new();
    private bool _originalContentWasMarkdown;
    private IPointer? _touchPressPointer;
    private Point _touchPressPosition;
    private bool _touchDragExceeded;

    // Tracks visual-tree attachment so the deferred stream-pulse start (posted to the dispatcher)
    // never begins a Forever composition animation on an already-detached, off-tree visual.
    private bool _isAttachedToVisualTree;

    // Mirrors the streaming-pulse start/stop state machine (see IsStreamPulseActiveForTest).
    private bool _streamPulseActive;

    // ── Cached state to skip redundant updates ──
    private bool _cachedEditVisible;
    private bool _cachedRetryVisible;
    private bool _contextMenuBuilt;
    private StrataChatRole _lastMenuRole;
    private bool _lastMenuIsEditing;
    private bool _lastMenuIsEditable;
    private bool _lastMenuIsStreaming;
    private bool _lastMenuHasSelection;
    private SelectableTextBlock? _contextMenuSelectionSource;
    private int _contextMenuSelectionStart;
    private int _contextMenuSelectionEnd;
    private string? _contextMenuSelectionText;
    private bool _lastMenuCanReply;
    private string? _lastMenuLink;
    private StrataMarkdown? _contextMenuLinkOwner;
    private string? _contextMenuLink;

    // ── Reply affordances ──
    private Button? _replyButton;
    private Button? _shareButton;
    // The selection pill is created on first use: most messages are never selected, so they never pay
    // for the popup and its buttons. The popup keeps one child, which holds the pill or the comment editor
    // that replaces it: a popup that is open shows the child it opened with.
    private Popup? _selectionReplyPopup;
    private Decorator? _selectionPopupContent;
    private Border? _selectionActions;
    private SelectableTextBlock? _selectionReplySource;
    private readonly List<ScrollViewer> _selectionReplyScrollOwners = new();
    private string? _selectionReplyText;
    private bool _selectionReplyFollowsSelection;
    private bool _lastMenuCanComment;

    // Room around the pill and the editor inside their popup, for their shadows; the pill floats this far above the text.
    private const double SelectionPopupShadowRoom = 24;
    private const double SelectionPillGap = 6;

    /// <summary>Message role. Controls alignment, colour, and available actions.</summary>
    public static readonly StyledProperty<StrataChatRole> RoleProperty =
        AvaloniaProperty.Register<StrataChatMessage, StrataChatRole>(nameof(Role), StrataChatRole.Assistant);

    /// <summary>Optional author name displayed in the metadata row.</summary>
    public static readonly StyledProperty<string> AuthorProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(Author), string.Empty);

    /// <summary>Optional timestamp displayed in the metadata row.</summary>
    public static readonly StyledProperty<string> TimestampProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(Timestamp), string.Empty);

    /// <summary>Full date and time shown when hovering over the timestamp.</summary>
    public static readonly StyledProperty<string?> TimestampToolTipProperty =
        AvaloniaProperty.Register<StrataChatMessage, string?>(nameof(TimestampToolTip));

    /// <summary>Status text shown below assistant messages (e.g. "Took 1.2 s").</summary>
    public static readonly StyledProperty<string> StatusTextProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(StatusText), string.Empty);

    /// <summary>Message content. Can be any control, SelectableTextBlock, or StrataMarkdown.</summary>
    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<StrataChatMessage, object?>(nameof(Content));

    /// <summary>When true, shows a pulsing accent bar indicating content is still arriving.</summary>
    public static readonly StyledProperty<bool> IsStreamingProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(IsStreaming));

    /// <summary>Whether the Edit button appears in the hover toolbar.</summary>
    public static readonly StyledProperty<bool> IsEditableProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(IsEditable), true);

    /// <summary>Whether the host supports retrying this message.</summary>
    public static readonly StyledProperty<bool> CanRegenerateProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(CanRegenerate), true);

    /// <summary>Localized labels for the copy actions and their confirmation.</summary>
    public static readonly StyledProperty<string> CopyLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CopyLabel), "Copy message");
    public static readonly StyledProperty<string> CopySelectionLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CopySelectionLabel), "Copy selected text");
    public static readonly StyledProperty<string> CopyMarkdownLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CopyMarkdownLabel), "Markdown");
    public static readonly StyledProperty<string> CopyRichTextLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CopyRichTextLabel), "Rich text");
    public static readonly StyledProperty<string> CopyAsLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CopyAsLabel), "Copy as");
    public static readonly StyledProperty<string> CopyPlainTextLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CopyPlainTextLabel), "Plain text");
    public static readonly StyledProperty<string> SelectAllLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(SelectAllLabel), "Select message");
    public static readonly StyledProperty<string> CopyTurnLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CopyTurnLabel), "Copy entire response");
    public static readonly StyledProperty<string> CopiedLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(CopiedLabel), "Copied");

    /// <summary>Localized accessible label for the overflow menu.</summary>
    public static readonly StyledProperty<string> MoreActionsLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(MoreActionsLabel), "More actions");

    /// <summary>Whether the message is currently in inline-edit mode.</summary>
    public static readonly StyledProperty<bool> IsEditingProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(IsEditing));

    /// <summary>When false, Edit invokes the host command without opening the inline editor.</summary>
    public static readonly StyledProperty<bool> UseInlineEditProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(UseInlineEdit), true);

    /// <summary>
    /// Whether the context menu offers "Fork from here", which lets the host branch the
    /// conversation into a new chat containing everything up to and including this message.
    /// Off by default so hosts that have no fork concept are unaffected.
    /// </summary>
    public static readonly StyledProperty<bool> CanForkProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(CanFork));

    /// <summary>Menu label for the fork action, so hosts can localize it.</summary>
    public static readonly StyledProperty<string> ForkMenuHeaderProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(ForkMenuHeader), "Fork from here");

    /// <summary>
    /// Whether the message can be replied to. Enables a Reply action beside the meta row, a Reply item
    /// in the context menu, and a floating Reply pill over selected text — all raising
    /// <see cref="ReplyRequested"/>. Off by default so hosts without a reply concept are unaffected.
    /// </summary>
    public static readonly StyledProperty<bool> CanReplyProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(CanReply));

    /// <summary>Whether the selection pill offers Ask. Off unless the host handles side questions.</summary>
    public static readonly StyledProperty<bool> CanAskProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(CanAsk));

    /// <summary>Short, host-localizable caption for the selection pill's Ask action.</summary>
    public static readonly StyledProperty<string> AskLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(AskLabel), "Ask");

    /// <summary>Opt-in share action in the metadata row and context menu. Hidden while streaming or editing.</summary>
    public static readonly StyledProperty<bool> CanShareProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(CanShare));

    /// <summary>Host-localizable label for the share action.</summary>
    public static readonly StyledProperty<string> ShareLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(ShareLabel), "Share");

    /// <summary>
    /// Marks the message as the target of the reply the host is composing, keeping its Reply action
    /// visible and accented so the composer and its source stay visibly connected.
    /// </summary>
    public static readonly StyledProperty<bool> IsReplySourceProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(IsReplySource));

    /// <summary>
    /// Marks an assistant progress update — narration written while the assistant works. An update never
    /// carries the answer's footer of actions or metadata. Folded into a <see cref="StrataTurnSummary"/> with
    /// the work it narrates, it reads quieter than the answer; outside one it keeps the answer's voice. Only
    /// the colour changes, so a message that becomes an update when it finishes does not reflow.
    /// </summary>
    public static readonly StyledProperty<bool> IsProgressUpdateProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(IsProgressUpdate));

    /// <summary>
    /// True for everything inside a progress update that reads in the quieter voice. It is inherited, so it
    /// reaches content however and whenever the content attaches; content that sets its own text colour,
    /// such as <see cref="StrataMarkdown"/>, reads it to take that voice. A selector over the message's
    /// logical tree is not enough: a host can attach content before it joins that tree.
    /// </summary>
    public static readonly AttachedProperty<bool> IsWithinQuietUpdateProperty =
        AvaloniaProperty.RegisterAttached<StrataChatMessage, Control, bool>("IsWithinQuietUpdate", inherits: true);

    public static bool GetIsWithinQuietUpdate(Control control) => control.GetValue(IsWithinQuietUpdateProperty);

    public static void SetIsWithinQuietUpdate(Control control, bool value) => control.SetValue(IsWithinQuietUpdateProperty, value);

    /// <summary>
    /// True for everything inside the user's own bubble, whose fill needs text colours of its own. Inherited for the
    /// reason <see cref="IsWithinQuietUpdateProperty"/> is, and read the same way.
    /// </summary>
    public static readonly AttachedProperty<bool> IsWithinUserBubbleProperty =
        AvaloniaProperty.RegisterAttached<StrataChatMessage, Control, bool>("IsWithinUserBubble", inherits: true);

    public static bool GetIsWithinUserBubble(Control control) => control.GetValue(IsWithinUserBubbleProperty);

    public static void SetIsWithinUserBubble(Control control, bool value) => control.SetValue(IsWithinUserBubbleProperty, value);

    /// <summary>Label of the whole-message Reply action and the selection pill, so hosts can localize it.</summary>
    public static readonly StyledProperty<string> ReplyLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(ReplyLabel), "Reply");

    /// <summary>Context-menu label used when text is selected, so hosts can localize it.</summary>
    public static readonly StyledProperty<string> ReplySelectionLabelProperty =
        AvaloniaProperty.Register<StrataChatMessage, string>(nameof(ReplySelectionLabel), "Reply to selection");

    /// <summary>Text value of the edit box when editing.</summary>
    public static readonly StyledProperty<string?> EditTextProperty =
        AvaloniaProperty.Register<StrataChatMessage, string?>(nameof(EditText));

    /// <summary>When true (default), confirming an edit writes EditText back into Content.</summary>
    public static readonly StyledProperty<bool> ApplyEditToContentProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(ApplyEditToContent), true);

    /// <summary>
    /// Indicates that the containing chat shell is actively scrolling.
    /// When true, the message can simplify hover visuals to reduce scroll jank.
    /// </summary>
    public static readonly StyledProperty<bool> IsHostScrollingProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(IsHostScrolling));

    /// <summary>
    /// Pins the message action bar (copy / edit / regenerate) visible.
    ///
    /// The action bar is otherwise revealed by <c>:pointerover</c> / <c>:focus-within</c>, neither of
    /// which a finger can produce, so on a touch device those commands would be unreachable. The
    /// control toggles this on touch or pen taps (and on mouse clicks if enabled by the host).
    /// </summary>
    public static readonly StyledProperty<bool> AreActionsRevealedProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(AreActionsRevealed));

    public static readonly StyledProperty<bool> RevealActionsOnClickProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(RevealActionsOnClick));

    /// <summary>
    /// The message's own menu, opened by a right-click, a long press or More. A host that answers those itself (a phone,
    /// where a long press selects text) turns it off to hide More and skip building the menu. On by default.
    /// </summary>
    public static readonly StyledProperty<bool> HasContextMenuProperty =
        AvaloniaProperty.Register<StrataChatMessage, bool>(nameof(HasContextMenu), true);

    public static readonly RoutedEvent<StrataCopyRequestedEventArgs> CopyRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, StrataCopyRequestedEventArgs>(nameof(CopyRequested), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<RoutedEventArgs> CopyTurnRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, RoutedEventArgs>(nameof(CopyTurnRequested), RoutingStrategies.Bubble);

    /// <summary>Raised when the user picks "Fork from here" on this message.</summary>
    public static readonly RoutedEvent<RoutedEventArgs> ForkRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, RoutedEventArgs>(nameof(ForkRequested), RoutingStrategies.Bubble);

    /// <summary>Raised when the host should share this message or the task that produced it.</summary>
    public static readonly RoutedEvent<RoutedEventArgs> ShareRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, RoutedEventArgs>(nameof(ShareRequested), RoutingStrategies.Bubble);

    /// <summary>Raised when the user asks to reply to this message or to text selected inside it.</summary>
    public static readonly RoutedEvent<StrataReplyRequestedEventArgs> ReplyRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, StrataReplyRequestedEventArgs>(nameof(ReplyRequested), RoutingStrategies.Bubble);

    /// <summary>Raised when the user chooses Ask on a selection.</summary>
    public static readonly RoutedEvent<StrataAskRequestedEventArgs> AskRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, StrataAskRequestedEventArgs>(nameof(AskRequested), RoutingStrategies.Bubble);

    /// <summary>Raised when the context or overflow menu is built, before it is shown.</summary>
    public static readonly RoutedEvent<StrataMessageMenuEventArgs> PreparingContextMenuEvent =
        RoutedEvent.Register<StrataChatMessage, StrataMessageMenuEventArgs>(nameof(PreparingContextMenu), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<RoutedEventArgs> RegenerateRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, RoutedEventArgs>(nameof(RegenerateRequested), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<RoutedEventArgs> EditRequestedEvent =
        RoutedEvent.Register<StrataChatMessage, RoutedEventArgs>(nameof(EditRequested), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<StrataEditConfirmedEventArgs> EditConfirmedEvent =
        RoutedEvent.Register<StrataChatMessage, StrataEditConfirmedEventArgs>(nameof(EditConfirmed), RoutingStrategies.Bubble);

    /// <summary>Command executed when the user copies message text. Parameter is the extracted text string.</summary>
    public static readonly StyledProperty<ICommand?> CopyCommandProperty =
        AvaloniaProperty.Register<StrataChatMessage, ICommand?>(nameof(CopyCommand));

    /// <summary>Optional parameter for <see cref="CopyCommand"/>.</summary>
    public static readonly StyledProperty<object?> CopyCommandParameterProperty =
        AvaloniaProperty.Register<StrataChatMessage, object?>(nameof(CopyCommandParameter));

    /// <summary>Command executed when the user requests regeneration.</summary>
    public static readonly StyledProperty<ICommand?> RegenerateCommandProperty =
        AvaloniaProperty.Register<StrataChatMessage, ICommand?>(nameof(RegenerateCommand));

    /// <summary>Optional parameter for <see cref="RegenerateCommand"/>.</summary>
    public static readonly StyledProperty<object?> RegenerateCommandParameterProperty =
        AvaloniaProperty.Register<StrataChatMessage, object?>(nameof(RegenerateCommandParameter));

    /// <summary>Command executed when the user begins editing.</summary>
    public static readonly StyledProperty<ICommand?> EditCommandProperty =
        AvaloniaProperty.Register<StrataChatMessage, ICommand?>(nameof(EditCommand));

    /// <summary>Optional parameter for <see cref="EditCommand"/>.</summary>
    public static readonly StyledProperty<object?> EditCommandParameterProperty =
        AvaloniaProperty.Register<StrataChatMessage, object?>(nameof(EditCommandParameter));

    /// <summary>Command executed when the user confirms an edit. Parameter is the new text string.</summary>
    public static readonly StyledProperty<ICommand?> EditConfirmedCommandProperty =
        AvaloniaProperty.Register<StrataChatMessage, ICommand?>(nameof(EditConfirmedCommand));

    /// <summary>Optional parameter for <see cref="EditConfirmedCommand"/>. When null, the edited text is passed.</summary>
    public static readonly StyledProperty<object?> EditConfirmedCommandParameterProperty =
        AvaloniaProperty.Register<StrataChatMessage, object?>(nameof(EditConfirmedCommandParameter));

    static StrataChatMessage()
    {
        StrataTextSelection.IsSelectionScopeProperty.OverrideDefaultValue<StrataChatMessage>(true);
        RoleProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnRoleChanged());
        CanForkProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        HasContextMenuProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnHasContextMenuChanged());
        CanReplyProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnCanReplyChanged());
        CanShareProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) =>
        {
            c.PseudoClasses.Set(":can-share", c.CanShare);
            c.InvalidateContextMenu();
            c.OnMetaChanged();
        });
        ShareLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        IsReplySourceProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.PseudoClasses.Set(":reply-source", c.IsReplySource));
        IsProgressUpdateProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.PseudoClasses.Set(":progress-update", c.IsProgressUpdate));
        ReplyLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        ReplySelectionLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        CanCommentProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnCanCommentChanged());
        CommentSelectionLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        CommentHighlightsProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnCommentHighlightsChanged());
        ContentProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnContentChanged());
        IsStreamingProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnStreamingChanged());
        IsEditingProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnEditingChanged());
        IsEditableProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnEditableChanged());
        CanRegenerateProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.UpdateActionBarLayout());
        CopyLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        CopySelectionLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        CopyMarkdownLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        CopyRichTextLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        CopyAsLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        CopyPlainTextLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        SelectAllLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        CopyTurnLabelProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.InvalidateContextMenu());
        IsHostScrollingProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnHostScrollingChanged());
        AuthorProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnMetaChanged());
        TimestampProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnMetaChanged());
        StatusTextProperty.Changed.AddClassHandler<StrataChatMessage>((c, _) => c.OnStatusChanged());
    }

    public StrataChatMessage()
    {
        AddHandler(PointerPressedEvent, OnTouchPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnTouchPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnTouchPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, OnTouchPointerCaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
        // Selectable text handles (and captures) its own pointer input, so the selection pill listens to
        // handled events too: tunnel on press to dismiss, bubble on release once the selection is final.
        AddHandler(PointerPressedEvent, OnSelectionPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnSelectionPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        // A default never changes, so nothing would tell of it until the template is applied, which then styles its parts twice.
        UpdateAllPseudoClasses();
    }

    public event EventHandler<StrataCopyRequestedEventArgs>? CopyRequested
    { add => AddHandler(CopyRequestedEvent, value); remove => RemoveHandler(CopyRequestedEvent, value); }
    public event EventHandler<RoutedEventArgs>? CopyTurnRequested
    { add => AddHandler(CopyTurnRequestedEvent, value); remove => RemoveHandler(CopyTurnRequestedEvent, value); }
    public event EventHandler<RoutedEventArgs>? ForkRequested
    { add => AddHandler(ForkRequestedEvent, value); remove => RemoveHandler(ForkRequestedEvent, value); }
    public event EventHandler<RoutedEventArgs>? ShareRequested
    { add => AddHandler(ShareRequestedEvent, value); remove => RemoveHandler(ShareRequestedEvent, value); }
    public event EventHandler<StrataReplyRequestedEventArgs>? ReplyRequested
    { add => AddHandler(ReplyRequestedEvent, value); remove => RemoveHandler(ReplyRequestedEvent, value); }
    public event EventHandler<StrataAskRequestedEventArgs>? AskRequested
    { add => AddHandler(AskRequestedEvent, value); remove => RemoveHandler(AskRequestedEvent, value); }
    /// <summary>Lets the host add actions for this message or the current selection.</summary>
    public event EventHandler<StrataMessageMenuEventArgs>? PreparingContextMenu
    { add => AddHandler(PreparingContextMenuEvent, value); remove => RemoveHandler(PreparingContextMenuEvent, value); }
    public event EventHandler<RoutedEventArgs>? RegenerateRequested
    { add => AddHandler(RegenerateRequestedEvent, value); remove => RemoveHandler(RegenerateRequestedEvent, value); }
    public event EventHandler<RoutedEventArgs>? EditRequested
    { add => AddHandler(EditRequestedEvent, value); remove => RemoveHandler(EditRequestedEvent, value); }
    public event EventHandler<StrataEditConfirmedEventArgs>? EditConfirmed
    { add => AddHandler(EditConfirmedEvent, value); remove => RemoveHandler(EditConfirmedEvent, value); }

    public ICommand? CopyCommand { get => GetValue(CopyCommandProperty); set => SetValue(CopyCommandProperty, value); }
    public object? CopyCommandParameter { get => GetValue(CopyCommandParameterProperty); set => SetValue(CopyCommandParameterProperty, value); }
    public ICommand? RegenerateCommand { get => GetValue(RegenerateCommandProperty); set => SetValue(RegenerateCommandProperty, value); }
    public object? RegenerateCommandParameter { get => GetValue(RegenerateCommandParameterProperty); set => SetValue(RegenerateCommandParameterProperty, value); }
    public ICommand? EditCommand { get => GetValue(EditCommandProperty); set => SetValue(EditCommandProperty, value); }
    public object? EditCommandParameter { get => GetValue(EditCommandParameterProperty); set => SetValue(EditCommandParameterProperty, value); }
    public ICommand? EditConfirmedCommand { get => GetValue(EditConfirmedCommandProperty); set => SetValue(EditConfirmedCommandProperty, value); }
    public object? EditConfirmedCommandParameter { get => GetValue(EditConfirmedCommandParameterProperty); set => SetValue(EditConfirmedCommandParameterProperty, value); }

    public StrataChatRole Role { get => GetValue(RoleProperty); set => SetValue(RoleProperty, value); }
    public string Author { get => GetValue(AuthorProperty); set => SetValue(AuthorProperty, value); }
    public string Timestamp { get => GetValue(TimestampProperty); set => SetValue(TimestampProperty, value); }
    public string? TimestampToolTip { get => GetValue(TimestampToolTipProperty); set => SetValue(TimestampToolTipProperty, value); }
    public string StatusText { get => GetValue(StatusTextProperty); set => SetValue(StatusTextProperty, value); }
    public object? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
    public bool IsStreaming { get => GetValue(IsStreamingProperty); set => SetValue(IsStreamingProperty, value); }
    public bool IsEditable { get => GetValue(IsEditableProperty); set => SetValue(IsEditableProperty, value); }
    public bool CanRegenerate { get => GetValue(CanRegenerateProperty); set => SetValue(CanRegenerateProperty, value); }
    public string CopyLabel { get => GetValue(CopyLabelProperty); set => SetValue(CopyLabelProperty, value); }
    public string CopySelectionLabel { get => GetValue(CopySelectionLabelProperty); set => SetValue(CopySelectionLabelProperty, value); }
    public string CopyMarkdownLabel { get => GetValue(CopyMarkdownLabelProperty); set => SetValue(CopyMarkdownLabelProperty, value); }
    public string CopyRichTextLabel { get => GetValue(CopyRichTextLabelProperty); set => SetValue(CopyRichTextLabelProperty, value); }
    public string CopyAsLabel { get => GetValue(CopyAsLabelProperty); set => SetValue(CopyAsLabelProperty, value); }
    public string CopyPlainTextLabel { get => GetValue(CopyPlainTextLabelProperty); set => SetValue(CopyPlainTextLabelProperty, value); }
    public string SelectAllLabel { get => GetValue(SelectAllLabelProperty); set => SetValue(SelectAllLabelProperty, value); }
    public string CopyTurnLabel { get => GetValue(CopyTurnLabelProperty); set => SetValue(CopyTurnLabelProperty, value); }
    public string CopiedLabel { get => GetValue(CopiedLabelProperty); set => SetValue(CopiedLabelProperty, value); }
    public string MoreActionsLabel { get => GetValue(MoreActionsLabelProperty); set => SetValue(MoreActionsLabelProperty, value); }
    public bool IsEditing { get => GetValue(IsEditingProperty); set => SetValue(IsEditingProperty, value); }
    public bool UseInlineEdit { get => GetValue(UseInlineEditProperty); set => SetValue(UseInlineEditProperty, value); }
    public string? EditText { get => GetValue(EditTextProperty); set => SetValue(EditTextProperty, value); }
    public bool ApplyEditToContent { get => GetValue(ApplyEditToContentProperty); set => SetValue(ApplyEditToContentProperty, value); }
    public bool CanFork { get => GetValue(CanForkProperty); set => SetValue(CanForkProperty, value); }
    public string ForkMenuHeader { get => GetValue(ForkMenuHeaderProperty); set => SetValue(ForkMenuHeaderProperty, value); }
    public bool CanReply { get => GetValue(CanReplyProperty); set => SetValue(CanReplyProperty, value); }
    public bool CanAsk { get => GetValue(CanAskProperty); set => SetValue(CanAskProperty, value); }
    public string AskLabel { get => GetValue(AskLabelProperty); set => SetValue(AskLabelProperty, value); }
    public bool IsReplySource { get => GetValue(IsReplySourceProperty); set => SetValue(IsReplySourceProperty, value); }
    public bool IsProgressUpdate { get => GetValue(IsProgressUpdateProperty); set => SetValue(IsProgressUpdateProperty, value); }
    public string ReplyLabel { get => GetValue(ReplyLabelProperty); set => SetValue(ReplyLabelProperty, value); }
    public string ReplySelectionLabel { get => GetValue(ReplySelectionLabelProperty); set => SetValue(ReplySelectionLabelProperty, value); }

    /// <summary>
    /// Reply glyph (a curved arrow pointing back), drawn as a vector so it renders on every platform.
    /// Public so hosts can reuse it in their own reply affordances (e.g. a quote in the composer).
    /// </summary>
    public static Geometry ReplyIconGeometry => Geometry.Parse(
        "M10 9V5l-7 7 7 7v-4.1c5 0 8.5 1.6 11 5.1-1-5-4-10-11-11z");

    /// <summary>
    /// Gets or sets whether the containing chat shell is currently scrolling.
    /// </summary>
    public bool IsHostScrolling { get => GetValue(IsHostScrollingProperty); set => SetValue(IsHostScrollingProperty, value); }

    /// <summary>
    /// Gets or sets whether the action bar is pinned visible (the touch equivalent of hovering).
    /// </summary>
    public bool AreActionsRevealed { get => GetValue(AreActionsRevealedProperty); set => SetValue(AreActionsRevealedProperty, value); }
    /// <summary>Also toggle the reveal on a primary mouse click, for hosts that don't use a hover bar.</summary>
    public bool RevealActionsOnClick { get => GetValue(RevealActionsOnClickProperty); set => SetValue(RevealActionsOnClickProperty, value); }

    /// <inheritdoc cref="HasContextMenuProperty"/>
    public bool HasContextMenu { get => GetValue(HasContextMenuProperty); set => SetValue(HasContextMenuProperty, value); }
    public bool CanShare { get => GetValue(CanShareProperty); set => SetValue(CanShareProperty, value); }
    public string ShareLabel { get => GetValue(ShareLabelProperty); set => SetValue(ShareLabelProperty, value); }

    /// <summary>Vector share icon, independent of platform icon fonts.</summary>
    public static Geometry ShareIconGeometry => Geometry.Parse(
        "M18 16.08c-.76 0-1.44.3-1.96.77L8.91 12.7c.05-.23.09-.46.09-.7s-.04-.47-.09-.7l7.05-4.11A2.99 2.99 0 0 0 21 5a3 3 0 1 0-5.91.7L8.04 9.81a3 3 0 1 0 0 4.38l7.12 4.16c-.04.21-.06.43-.06.65A2.9 2.9 0 1 0 18 16.08z");

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        DetachTemplatePartHandlers();
        ResetCopyFeedback();

        base.OnApplyTemplate(e);
        // Stop any pulse on the outgoing stream bar before it is replaced, so a re-templated control
        // cannot leave a Forever animation running on the discarded visual.
        StopStreamPulse();
        _streamBar = e.NameScope.Find<Border>("PART_StreamBar");
        _bubble = e.NameScope.Find<Border>("PART_Bubble");
        _actionLayer = e.NameScope.Find<Border>("PART_ActionLayer");
        _root = e.NameScope.Find<StackPanel>("PART_Root");
        _headerRow = e.NameScope.Find<WrapPanel>("PART_HeaderRow");
        _bubbleRow = e.NameScope.Find<Grid>("PART_BubbleRow");
        _editArea = e.NameScope.Find<Border>("PART_EditArea");
        _editBox = e.NameScope.Find<TextBox>("PART_EditBox");
        _editHint = e.NameScope.Find<TextBlock>("PART_EditHint");
        _editAreaChild = _editArea?.Child;

        _copyButton = e.NameScope.Find<Button>("PART_CopyButton");
        var regenBtn = e.NameScope.Find<Button>("PART_RegenerateButton");
        var editBtn = e.NameScope.Find<Button>("PART_EditButton");
        _saveButton = e.NameScope.Find<Button>("PART_SaveButton");
        _cancelButton = e.NameScope.Find<Button>("PART_CancelButton");
        _editSeparator = e.NameScope.Find<Border>("PART_EditSep");
        _retrySeparator = e.NameScope.Find<Border>("PART_RegenerateSep");
        _editButton = editBtn;
        _retryButton = regenBtn;
        _replyButton = e.NameScope.Find<Button>("PART_ReplyButton");
        _shareButton = e.NameScope.Find<Button>("PART_ShareButton");
        _moreButton = e.NameScope.Find<Button>("PART_MoreButton");

        UpdateActionPlacement();
        AttachTemplatePartHandlers();

        AttachContextMenu();

        UpdateAllPseudoClasses();
        OnContentChanged();
        UpdateActionBarLayout(force: true);
        UpdateEditAreaMount();
        // A new template replaced the visual children: the comment marks go back on top of it.
        _marks?.Reattach();
        if (IsStreaming)
            Dispatcher.UIThread.Post(StartStreamPulse, DispatcherPriority.Loaded);

        // Seed EditText when entering editing from XAML (Content may not be set
        // yet when IsEditing fires during initialization).
        if (IsEditing)
            Dispatcher.UIThread.Post(SeedEditTextFromContent, DispatcherPriority.Loaded);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        StrataTextSelection.UpdateSelectionScope(this);

        _isAttachedToVisualTree = true;
        // Transcript virtualization can detach and reattach the same already-templated message
        // instance. OnApplyTemplate is not called on that plain reattach, so any handlers cleaned up
        // during detach must be restored here.
        AttachTemplatePartHandlers();
        AttachContextMenu();
        AttachContentObserversAndApply(Content);

        if (IsStreaming)
            Dispatcher.UIThread.Post(StartStreamPulse, DispatcherPriority.Loaded);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == AreActionsRevealedProperty)
            OnActionsRevealedChanged();
    }

    private void OnTouchPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type is not (PointerType.Touch or PointerType.Pen)
            && !(RevealActionsOnClick && e.Pointer.Type == PointerType.Mouse
                 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
            return;

        if (_touchPressPointer is not null)
        {
            // A primary press after a completed scroll means the old pointer was captured and
            // released by the scroll recognizer without routing release back through this message.
            if (!e.Pointer.IsPrimary)
                return;
            ClearTouchPress();
        }
        if (IsInteractiveTouchSource(e.Source, e))
            return;

        _touchPressPointer = e.Pointer;
        _touchPressPosition = e.GetPosition(this);
        _touchDragExceeded = false;
    }

    private void OnTouchPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(_touchPressPointer, e.Pointer))
            return;

        var current = e.GetPosition(this);
        var dx = current.X - _touchPressPosition.X;
        var dy = current.Y - _touchPressPosition.Y;
        _touchDragExceeded |= (dx * dx) + (dy * dy) >= TouchDragThreshold * TouchDragThreshold;
    }

    /// <summary>
    /// Touch/pen tap toggles the action bar, because a finger cannot hover and the bar is otherwise
    /// only reachable through <c>:pointerover</c>. Hosts may opt into the same gesture for mouse clicks.
    /// Interactive descendants and Markdown links are excluded at press time.
    /// </summary>
    private void OnTouchPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var ownsRelease = ReferenceEquals(_touchPressPointer, e.Pointer);
        var wasTouchDrag = ownsRelease && _touchDragExceeded;
        if (!ownsRelease)
            return;

        ClearTouchPress();

        if (wasTouchDrag || IsEditing || IsHostScrolling)
            return;

        if (e.InitialPressMouseButton is not (MouseButton.Left or MouseButton.None))
            return;

        AreActionsRevealed = !AreActionsRevealed;
    }

    private void OnTouchPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (ReferenceEquals(_touchPressPointer, e.Pointer))
            ClearTouchPress();
    }

    private void ClearTouchPress()
    {
        _touchPressPointer = null;
        _touchDragExceeded = false;
    }

    private bool IsInteractiveTouchSource(object? source, PointerEventArgs e)
    {
        if (source is SelectableTextBlock textBlock
            && textBlock.FindAncestorOfType<StrataMarkdown>() is { } markdown
            && markdown.GetLinkAtPoint(textBlock, e.GetPosition(textBlock)) is not null)
        {
            return true;
        }

        for (var visual = source as Visual; visual is not null && !ReferenceEquals(visual, this);
             visual = visual.GetVisualParent())
        {
            if (visual is Button or TextBox or ToggleButton or Slider or ScrollBar)
                return true;
        }

        return false;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttachedToVisualTree = false;
        ClearTouchPress();
        HideSelectionReply();
        ResetCopyFeedback();
        _contextMenu?.Close();

        // Stop the streaming pulse while the composition visual is still attached (before base runs).
        // A Forever composition animation left running when the visual detaches keeps ticking on the
        // render thread; the compositor only deactivates it if a later parent re-sync fires, so under
        // transcript virtualization it can leak indefinitely. Over a long streaming session those
        // orphaned animations accumulate and starve the render thread (broken animations, the
        // navigation menu ceasing to composite, and global slowdown).
        StopStreamPulse();

        DetachTemplatePartHandlers();
        DetachContextMenuHandlers();
        DetachContentObservers();
        base.OnDetachedFromVisualTree(e);
    }

    private void AttachTemplatePartHandlers()
    {
        if (_copyButton is not null)
        {
            _copyButton.Click -= OnCopyButtonClick;
            _copyButton.Click += OnCopyButtonClick;
        }

        if (_retryButton is not null)
        {
            _retryButton.Click -= OnRegenerateButtonClick;
            _retryButton.Click += OnRegenerateButtonClick;
        }

        if (_editButton is not null)
        {
            _editButton.Click -= OnEditButtonClick;
            _editButton.Click += OnEditButtonClick;
        }

        if (_saveButton is not null)
        {
            _saveButton.Click -= OnSaveButtonClick;
            _saveButton.Click += OnSaveButtonClick;
        }

        if (_cancelButton is not null)
        {
            _cancelButton.Click -= OnCancelButtonClick;
            _cancelButton.Click += OnCancelButtonClick;
        }

        if (_editBox is not null)
        {
            _editBox.RemoveHandler(KeyDownEvent, OnEditBoxKeyDown);
            _editBox.AddHandler(KeyDownEvent, OnEditBoxKeyDown, RoutingStrategies.Tunnel);
        }

        if (_replyButton is not null)
        {
            _replyButton.Click -= OnReplyButtonClick;
            _replyButton.Click += OnReplyButtonClick;
        }
        if (_shareButton is not null)
        {
            _shareButton.Click -= OnShareButtonClick;
            _shareButton.Click += OnShareButtonClick;
        }
        if (_moreButton is not null)
        {
            _moreButton.Click -= OnMoreButtonClick;
            _moreButton.Click += OnMoreButtonClick;
        }
    }

    private void DetachTemplatePartHandlers()
    {
        if (_copyButton is not null) _copyButton.Click -= OnCopyButtonClick;
        if (_retryButton is not null) _retryButton.Click -= OnRegenerateButtonClick;
        if (_editButton is not null) _editButton.Click -= OnEditButtonClick;
        if (_saveButton is not null) _saveButton.Click -= OnSaveButtonClick;
        if (_cancelButton is not null) _cancelButton.Click -= OnCancelButtonClick;
        if (_editBox is not null) _editBox.RemoveHandler(KeyDownEvent, OnEditBoxKeyDown);
        if (_replyButton is not null) _replyButton.Click -= OnReplyButtonClick;
        if (_shareButton is not null) _shareButton.Click -= OnShareButtonClick;
        if (_moreButton is not null) _moreButton.Click -= OnMoreButtonClick;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Key == Key.Escape && _selectionReplyPopup?.IsOpen == true)
        {
            e.Handled = true;
            if (_commentDraft is not null)
                CancelComment();
            else
                HideSelectionReply();
            return;
        }

        var commandModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (!e.Handled && e.Key == Key.C && e.KeyModifiers == commandModifier)
        {
            e.Handled = true;
            await CopyMessageAndNotifyAsync(StrataCopyFormat.RichText);
        }
    }

    private async void OnCopyButtonClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await CopyMessageAndNotifyAsync(StrataCopyFormat.RichText, wholeMessage: true);
    }

    private void OnMoreButtonClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_contextMenu is null || sender is not Control anchor)
            return;

        CaptureContextMenuSelection();
        BuildMenuFor(anchor);
        _contextMenu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        _contextMenu.Open(anchor);
    }

    private void OnRegenerateButtonClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RaiseEvent(new RoutedEventArgs(RegenerateRequestedEvent));
        CommandHelper.Execute(RegenerateCommand, RegenerateCommandParameter);
    }

    private void OnShareButtonClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (CanShare && !IsStreaming && !IsEditing && Role != StrataChatRole.System)
            RaiseEvent(new RoutedEventArgs(ShareRequestedEvent));
    }

    private void OnEditButtonClick(object? sender, RoutedEventArgs e) { e.Handled = true; BeginEdit(); }
    private void OnSaveButtonClick(object? sender, RoutedEventArgs e) { e.Handled = true; ConfirmEdit(); }
    private void OnCancelButtonClick(object? sender, RoutedEventArgs e) { e.Handled = true; CancelEdit(); }

    private void OnHasContextMenuChanged()
    {
        PseudoClasses.Set(":no-menu", !HasContextMenu);
        if (HasContextMenu)
        {
            if (_isAttachedToVisualTree)
                AttachContextMenu();
            return;
        }

        if (_contextMenu is not { } menu)
            return;
        menu.Close();
        DetachContextMenuHandlers();
        _contextMenu = null;
        _contextMenuBuilt = false;
        foreach (var owner in new Control?[] { this, _bubble, _moreButton }.Concat(_contextMenuTargets))
        {
            if (ReferenceEquals(owner?.ContextMenu, menu))
                owner!.ContextMenu = null;
        }
        _contextMenuTargets.Clear();
    }

    private void DetachContextMenuHandlers()
    {
        if (_contextMenu is not null)
        {
            _contextMenu.Opening -= OnContextMenuOpening;
            _contextMenu.Closing -= OnContextMenuClosing;
            _contextMenu.Opened -= OnContextMenuOpened;
            _contextMenu.Closed -= OnContextMenuClosed;
        }
        if (_bubble is not null)
        {
            _bubble.RemoveHandler(PointerPressedEvent, InterceptRightClickPress);
            _bubble.RemoveHandler(PointerReleasedEvent, InterceptRightClickRelease);
        }
    }

    private void AttachContextMenu()
    {
        if (_bubble is null || !HasContextMenu)
            return;

        _contextMenu ??= new ContextMenu();
        _contextMenu.Opening -= OnContextMenuOpening;
        _contextMenu.Opening += OnContextMenuOpening;
        _contextMenu.Closing -= OnContextMenuClosing;
        _contextMenu.Closing += OnContextMenuClosing;
        _contextMenu.Opened -= OnContextMenuOpened;
        _contextMenu.Opened += OnContextMenuOpened;
        _contextMenu.Closed -= OnContextMenuClosed;
        _contextMenu.Closed += OnContextMenuClosed;

        _bubble.ContextMenu = _contextMenu;
        ContextMenu = _contextMenu;
        if (_moreButton is not null)
            _moreButton.ContextMenu = _contextMenu;
        ApplyMessageContextMenu(Content);

        // Snapshot selected text before child controls can react to the right-click,
        // then open the message-owned menu on release so whole-message actions remain available.
        _bubble.RemoveHandler(PointerPressedEvent, InterceptRightClickPress);
        _bubble.AddHandler(PointerPressedEvent, InterceptRightClickPress, RoutingStrategies.Tunnel);
        _bubble.RemoveHandler(PointerReleasedEvent, InterceptRightClickRelease);
        _bubble.AddHandler(PointerReleasedEvent, InterceptRightClickRelease, RoutingStrategies.Tunnel);
    }

    private void InterceptRightClickPress(object? sender, PointerPressedEventArgs e)
    {
        if (_contextMenu is null || _bubble is null)
            return;

        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            return;

        if (TargetHasOwnContextMenu(e.Source))
            return;

        e.Handled = true;
        CaptureContextMenuLink(e);
        CaptureContextMenuSelection();
    }

    /// <summary>Remembers the link a right-click landed on, so the menu can offer to open or copy it.</summary>
    private void CaptureContextMenuLink(PointerEventArgs e)
    {
        _contextMenuLinkOwner = null;
        _contextMenuLink = null;
        if (e.Source is not SelectableTextBlock textBlock
            || textBlock.FindAncestorOfType<StrataMarkdown>() is not { } markdown
            || markdown.GetLinkAtPoint(textBlock, e.GetPosition(textBlock)) is not { } link)
            return;
        _contextMenuLinkOwner = markdown;
        _contextMenuLink = link;
    }

    private void InterceptRightClickRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (_contextMenu is null || _bubble is null)
            return;

        if (e.InitialPressMouseButton != MouseButton.Right)
            return;

        // Defer to a child that owns its own context menu/flyout (e.g. a file attachment chip)
        // so its actions aren't shadowed by the whole-message menu.
        if (TargetHasOwnContextMenu(e.Source))
            return;

        e.Handled = true;
        RestoreContextMenuSelection();
        BuildMenuFor(e.Source as Visual);
        _contextMenu.Open(_bubble);
    }

    /// <summary>
    /// Walks from the right-click target up to (but excluding) the message bubble, reporting whether any
    /// embedded control on the way owns its own context flyout or a distinct context menu. Used so nested
    /// controls with bespoke right-click menus (e.g. file attachment chips) keep them instead of always
    /// getting the message-level menu. Text controls (<see cref="TextBlock"/>/<see cref="TextBox"/>) are
    /// skipped so their framework-default selection flyouts don't shadow the whole-message menu.
    /// </summary>
    private bool TargetHasOwnContextMenu(object? source)
    {
        var current = source as Visual;
        while (current is not null && !ReferenceEquals(current, _bubble) && !ReferenceEquals(current, this))
        {
            if (current is Control control && current is not TextBlock && current is not TextBox)
            {
                // A loaded markdown picture builds its own menu on ContextRequested.
                if (control.ContextFlyout is not null || StrataMarkdown.HasImageMenu(control))
                    return true;

                if (control.ContextMenu is not null && !ReferenceEquals(control.ContextMenu, _contextMenu))
                    return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }

    private void OnContextMenuOpening(object? sender, EventArgs e)
    {
        HideSelectionReply();
        RestoreContextMenuSelection();
        RebuildContextMenuItems();
    }

    private void OnContextMenuClosing(object? sender, CancelEventArgs e)
        => ResetContextMenuSelection();

    private void OnContextMenuOpened(object? sender, RoutedEventArgs e)
    {
        PseudoClasses.Set(":menu-open", true);
        RestoreContextMenuSelection();
    }

    private void OnContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        PseudoClasses.Set(":menu-open", false);
        if (_contextMenu is not null)
            _contextMenu.Placement = PlacementMode.Pointer;
        _contextMenuLinkOwner = null;
        _contextMenuLink = null;
        ResetContextMenuSelection();
    }

    private void ResetContextMenuSelection()
    {
        _contextMenuSelectionSource = null;
        _contextMenuSelectionText = null;
        InvalidateContextMenu();
    }

    private void CaptureContextMenuSelection()
    {
        _contextMenuSelectionSource = null;
        _contextMenuSelectionText = StrataTextSelection.GetSelectedText(this)
            ?? ChatContentExtractor.ExtractSelectedText(Content);

        var selectedBlock = FindSelectedTextBlock(Content);
        if (selectedBlock is null)
            return;

        _contextMenuSelectionSource = selectedBlock;
        _contextMenuSelectionStart = selectedBlock.SelectionStart;
        _contextMenuSelectionEnd = selectedBlock.SelectionEnd;
    }

    private void RestoreContextMenuSelection()
    {
        StrataTextSelection.PreserveSelection(this);
        if (_contextMenuSelectionSource is null || string.IsNullOrEmpty(_contextMenuSelectionText))
            return;

        if (!string.IsNullOrEmpty(_contextMenuSelectionSource.SelectedText))
            return;

        _contextMenuSelectionSource.SelectionStart = _contextMenuSelectionStart;
        _contextMenuSelectionSource.SelectionEnd = _contextMenuSelectionEnd;
    }

    private static SelectableTextBlock? FindSelectedTextBlock(object? content)
    {
        if (content is null)
            return null;

        if (content is SelectableTextBlock stb)
            return HasTextSelection(stb) ? stb : null;

        if (content is ContentControl contentControl)
        {
            var fromContent = FindSelectedTextBlock(contentControl.Content);
            if (fromContent is not null)
                return fromContent;
        }

        if (content is Decorator decorator)
        {
            var fromChild = FindSelectedTextBlock(decorator.Child);
            if (fromChild is not null)
                return fromChild;
        }

        if (content is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                var fromChild = FindSelectedTextBlock(child);
                if (fromChild is not null)
                    return fromChild;
            }
        }

        if (content is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                var fromItem = FindSelectedTextBlock(item);
                if (fromItem is not null)
                    return fromItem;
            }
        }

        if (content is Control control)
        {
            foreach (var child in control.GetVisualChildren())
            {
                var fromVisual = FindSelectedTextBlock(child);
                if (fromVisual is not null)
                    return fromVisual;
            }
        }

        return null;
    }

    private static bool HasTextSelection(SelectableTextBlock stb)
        => stb.SelectionStart != stb.SelectionEnd && !string.IsNullOrEmpty(stb.SelectedText);

    private void RebuildContextMenuItems()
    {
        // Keyboard requests have no pointer target. Keep the focused table's copy formats.
        var focused = IsKeyboardFocusWithin ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() : null;
        BuildMenuFor(focused as Visual);
    }

    private void BuildMenuFor(Visual? target)
    {
        if (_contextMenu is null)
            return;

        var selection = MenuSelection();
        var hasSelection = selection is not null;

        // Skip rebuild if state hasn't changed since last build.
        if (target is null && _contextMenuBuilt &&
            _lastMenuRole == Role &&
            _lastMenuIsEditing == IsEditing &&
            _lastMenuIsEditable == IsEditable &&
            _lastMenuIsStreaming == IsStreaming &&
            _lastMenuHasSelection == hasSelection &&
            _lastMenuCanReply == CanReply &&
            _lastMenuCanComment == CanComment &&
            string.Equals(_lastMenuLink, _contextMenuLink, StringComparison.Ordinal))
            return;

        _lastMenuRole = Role;
        _lastMenuIsEditing = IsEditing;
        _lastMenuIsEditable = IsEditable;
        _lastMenuIsStreaming = IsStreaming;
        _lastMenuHasSelection = hasSelection;
        _lastMenuCanReply = CanReply;
        _lastMenuCanComment = CanComment;
        _lastMenuLink = _contextMenuLink;
        _contextMenuBuilt = true;

        var items = new List<object>();

        if (_contextMenuLinkOwner is { } linkOwner && _contextMenuLink is { } link)
            linkOwner.AddLinkMenuItems(items, link);

        if (StrataMarkdown.CreateTableCopyItem(target, this) is { } copyTable)
            items.Add(copyTable);

        var copyAs = new MenuItem { Name = "CopyAsMenuItem", Header = CopyAsLabel };
        foreach (var (label, format) in new[]
        {
            (CopyPlainTextLabel, StrataCopyFormat.Text),
            (CopyMarkdownLabel, StrataCopyFormat.Markdown),
            (CopyRichTextLabel, StrataCopyFormat.RichText)
        })
        {
            var formatItem = new MenuItem { Name = $"Copy{format}MenuItem", Header = label };
            formatItem.Click += async (_, _) => await CopyMessageAndNotifyAsync(format);
            copyAs.Items.Add(formatItem);
        }
        items.Add(copyAs);

        var selectAll = new MenuItem
        {
            Header = SelectAllLabel,
            InputGesture = new KeyGesture(Key.A, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)
        };
        selectAll.Click += (_, _) => StrataTextSelection.SelectAll(this);
        items.Add(selectAll);

        var selectionIsWithinMessage = StrataTextSelection.GetSelection(this)
            .All(range => this.IsVisualAncestorOf(range.Block));
        var canComment = CanComment && hasSelection;
        if ((CanReply || canComment) && !IsEditing && selectionIsWithinMessage)
        {
            items.Add(new Separator());
            if (CanReply)
            {
                var replyItem = new MenuItem
                {
                    Header = hasSelection ? ReplySelectionLabel : ReplyLabel,
                    Icon = CreateReplyMenuIcon()
                };
                replyItem.Click += (_, _) => RequestReplyFromContextMenu();
                items.Add(replyItem);
            }

            if (canComment)
            {
                var commentItem = new MenuItem
                {
                    Name = "CommentMenuItem",
                    Header = CommentSelectionLabel,
                    Icon = new StrataLineIcon { Data = StrataIcons.ChatMessage, Width = 14, Height = 14 }
                };
                commentItem.Click += (_, _) => RequestCommentFromContextMenu();
                items.Add(commentItem);
            }
        }

        if (CanShare && !IsStreaming && !IsEditing && Role != StrataChatRole.System)
        {
            var shareItem = new MenuItem
            {
                Header = ShareLabel,
                Icon = new PathIcon { Data = ShareIconGeometry, Width = 12, Height = 12 }
            };
            shareItem.Click += OnShareButtonClick;
            items.Add(shareItem);
        }

        if (!IsEditing && CanFork)
        {
            items.Add(new Separator());

            var forkItem = new MenuItem
            {
                Header = string.IsNullOrWhiteSpace(ForkMenuHeader) ? InteractiveLabels.Current["forkFromHere"] : ForkMenuHeader,
                Icon = CreateForkMenuIcon()
            };
            forkItem.Click += (_, _) => RaiseEvent(new RoutedEventArgs(ForkRequestedEvent));
            items.Add(forkItem);
        }

        if (IsEditing)
        {
            if (IsEditable)
            {
                items.Add(new Separator());

                var saveItem = new MenuItem { Header = InteractiveLabels.Current["save"], Icon = CreateMenuIcon("\uE74E") };
                saveItem.Click += (_, _) => ConfirmEdit();
                items.Add(saveItem);

                var cancelItem = new MenuItem { Header = InteractiveLabels.Current["cancelInput"], Icon = CreateMenuIcon("\uE711") };
                cancelItem.Click += (_, _) => CancelEdit();
                items.Add(cancelItem);
            }
        }

        RaiseEvent(new StrataMessageMenuEventArgs(PreparingContextMenuEvent, items, selection));
        _contextMenu.ItemsSource = items;
    }

    private void InvalidateContextMenu()
    {
        _contextMenuBuilt = false;
    }

    private static TextBlock CreateMenuIcon(string glyph)
    {
        return new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12,
            Width = 14,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
    }

    /// <summary>
    /// Fork glyph drawn as a vector: one node branching into two. The icon fonts ship no
    /// branch/fork glyph, so a path keeps the menu item from falling back to an empty box.
    /// Public so hosts can render the same glyph in their own fork affordances.
    /// </summary>
    public static Geometry ForkIconGeometry => Geometry.Parse(
        "M9.4 6a2.6 2.6 0 1 0 5.2 0a2.6 2.6 0 1 0-5.2 0zM10.9 6a1.1 1.1 0 1 1 2.2 0a1.1 1.1 0 1 1-2.2 0z" +
        "M4.4 18a2.6 2.6 0 1 0 5.2 0a2.6 2.6 0 1 0-5.2 0zM5.9 18a1.1 1.1 0 1 1 2.2 0a1.1 1.1 0 1 1-2.2 0z" +
        "M14.4 18a2.6 2.6 0 1 0 5.2 0a2.6 2.6 0 1 0-5.2 0zM15.9 18a1.1 1.1 0 1 1 2.2 0a1.1 1.1 0 1 1-2.2 0z" +
        "M11.3 8.6h1.4v2.8h-1.4zM6.3 11.4h11.4v1.4H6.3zM6.3 12.8h1.4v2.6H6.3zM16.3 12.8h1.4v2.6h-1.4z");

    private static PathIcon CreateForkMenuIcon() => new()
    {
        Data = ForkIconGeometry,
        Width = 12,
        Height = 12,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
    };

    private static PathIcon CreateReplyMenuIcon() => new()
    {
        Data = ReplyIconGeometry,
        Width = 12,
        Height = 12,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
    };

    private readonly record struct MessageCopyResult(string Text, bool IsSelection);

    private async Task CopyMessageAndNotifyAsync(StrataCopyFormat format, bool wholeMessage = false)
    {
        var copy = wholeMessage
            ? new MessageCopyResult(ChatContentExtractor.ExtractCopyMarkdown(Content).Trim(), false)
            : ExtractCopyText();
        if (string.IsNullOrWhiteSpace(copy.Text))
            return;
        _pendingCopies++;
        try
        {
            var request = new StrataCopyRequestedEventArgs(CopyRequestedEvent, copy.Text, copy.IsSelection, format);
            RaiseEvent(request);
            if (request.ClipboardWriteTask is { } hostWrite)
                await hostWrite;
            else
                await CopyMessageTextAsync(copy, format);
            CommandHelper.Execute(CopyCommand, CopyCommandParameter ?? copy.Text);
            if (!_isAttachedToVisualTree) return;
            ResetCopyFeedback();
            PseudoClasses.Set(":copied", true);
            _copyFeedbackReset = DispatcherTimer.RunOnce(ResetCopyFeedback, TimeSpan.FromSeconds(2));
        }
        catch (Exception error)
        {
            Logger.TryGet(LogEventLevel.Error, "Clipboard")?.Log(
                this, "Could not copy message: {Error}", error.Message);
        }
        finally { _pendingCopies--; }
    }

    private void ResetCopyFeedback()
    {
        _copyFeedbackReset?.Dispose();
        _copyFeedbackReset = null;
        PseudoClasses.Set(":copied", false);
    }

    private async Task CopyMessageTextAsync(MessageCopyResult copy, StrataCopyFormat format)
    {
        var text = copy.Text;
        if (copy.IsSelection)
        {
            var ranges = StrataTextSelection.GetSelection(this);
            if (ranges.Count > 0)
                text = ChatClipboardData.SelectionMarkdown(ranges);
        }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
            ?? throw new InvalidOperationException("The system clipboard is unavailable.");
        using var data = format switch
        {
            StrataCopyFormat.Markdown => ChatClipboardData.CreateMarkdown(text),
            StrataCopyFormat.RichText => ChatClipboardData.CreateRichText(text,
                copy.IsSelection ? StrataTextSelection.GetSelectionRoot(this) : Content as Control),
            _ => ChatClipboardData.CreateText(copy.IsSelection && StrataTextSelection.GetSelection(this).Count == 0
                ? copy.Text : MarkdownClipboardFormatter.ToPlainText(text)),
        };
        await clipboard.SetDataAsync(data);
    }

    private MessageCopyResult ExtractCopyText()
    {
        if (IsEditing && !string.IsNullOrWhiteSpace(EditText))
            return new MessageCopyResult(EditText!, false);

        if (MenuSelection() is { } selected)
            return new MessageCopyResult(selected, true);

        return new MessageCopyResult(ChatContentExtractor.ExtractCopyMarkdown(Content).Trim(), false);
    }

    private string? MenuSelection()
    {
        if (StrataTextSelection.GetSelectedText(this) is { Length: > 0 } selection)
            return selection;
        if (_contextMenuSelectionText is { Length: > 0 })
            return _contextMenuSelectionText;
        return ChatContentExtractor.ExtractSelectedText(Content) is { Length: > 0 } text ? text : null;
    }

    // ── Replies ─────────────────────────────────────────

    private void OnCanReplyChanged()
    {
        PseudoClasses.Set(":can-reply", CanReply);
        PseudoClasses.Set(":can-share", CanShare);
        InvalidateContextMenu();
    }

    private void OnReplyButtonClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RaiseReplyRequested(ChatContentExtractor.ExtractText(Content).Trim(), isSelection: false);
    }

    private void RequestReplyFromContextMenu()
    {
        var selected = _contextMenuSelectionText;
        if (string.IsNullOrEmpty(selected))
            selected = ChatContentExtractor.ExtractSelectedText(Content);

        if (!string.IsNullOrWhiteSpace(selected))
            RaiseReplyRequested(selected, isSelection: true);
        else
            RaiseReplyRequested(ChatContentExtractor.ExtractText(Content).Trim(), isSelection: false);
    }

    private void RaiseReplyRequested(string text, bool isSelection)
    {
        HideSelectionReply();
        RaiseEvent(new StrataReplyRequestedEventArgs(ReplyRequestedEvent, text, isSelection));
    }

    private void OnSelectionPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_selectionReplyPopup?.IsOpen == true)
            HideSelectionReply();
    }

    private bool HasSelectionActions => CanReply || CanComment || CanAsk;

    private void OnSelectionPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Only the text the pointer just selected counts. Another block can still hold an older,
        // programmatic selection (a host highlight never takes focus, so it never clears), and the
        // pill must not reply to that.
        if (!HasSelectionActions || IsEditing || e.InitialPressMouseButton != MouseButton.Left
            || e.Source is not SelectableTextBlock textBlock)
        {
            return;
        }

        var releasePoint = e.GetPosition(textBlock);
        // The text finishes its own release handling (and any focus change) before the selection is read.
        Dispatcher.UIThread.Post(() => ShowSelectionReply(textBlock, releasePoint), DispatcherPriority.Background);
    }

    /// <summary>
    /// Shows the floating actions above the selection the pointer
    /// just finished in <paramref name="textBlock"/>. A plain click selects nothing: on a comment's mark it opens
    /// that comment, elsewhere it shows nothing.
    /// </summary>
    internal void ShowSelectionReply(SelectableTextBlock textBlock, Point releasePoint)
    {
        HideSelectionReply();
        // Words selected by touch have a bar of their own.
        if (!HasSelectionActions || IsEditing || !_isAttachedToVisualTree || StrataTextSelection.HasTouchSelection(this))
            return;

        var selectedText = StrataTextSelection.GetActiveSelectedText(this) ?? textBlock.SelectedText;
        if (string.IsNullOrWhiteSpace(selectedText))
        {
            TryOpenHighlightedComment(textBlock, releasePoint);
            return;
        }

        var popup = EnsureSelectionReplyPopup();
        _selectionPopupContent!.Child = EnsureSelectionActions();
        popup.PlacementTarget = textBlock;
        popup.PlacementRect = GetSelectionAnchor(textBlock, releasePoint);
        popup.PlacementAnchor = PopupAnchor.Top;
        popup.PlacementGravity = PopupGravity.Top;
        popup.HorizontalOffset = 0;
        popup.VerticalOffset = SelectionPopupShadowRoom - SelectionPillGap;
        TrackSelectionReplySource(textBlock, followSelection: true);
        _selectionReplyText = selectedText;
        // IsOpen rather than Open(): a pill still fading out from the last selection is resumed by
        // PopupAnimationHelper, where Open() would be ignored until the fade finishes.
        popup.IsOpen = true;
    }

    /// <summary>
    /// Anchor for the selection pill: the top of the selected line nearest the pointer, at the
    /// pointer's horizontal position clamped into that line, so the pill appears right where the
    /// selection ended without covering the line being read.
    /// </summary>
    private static Rect GetSelectionAnchor(SelectableTextBlock textBlock, Point pointer)
    {
        var start = Math.Min(textBlock.SelectionStart, textBlock.SelectionEnd);
        var length = Math.Abs(textBlock.SelectionEnd - textBlock.SelectionStart);
        // Text layout rects are relative to the content box, inside the padding.
        var origin = new Vector(textBlock.Padding.Left, textBlock.Padding.Top);

        Rect? anchorLine = null;
        var bestDistance = double.MaxValue;
        foreach (var rect in textBlock.TextLayout.HitTestTextRange(start, length))
        {
            if (rect.Width <= 0 || rect.Height <= 0)
                continue;

            var line = rect.Translate(origin);
            var distance = Math.Max(0, Math.Max(line.Top - pointer.Y, pointer.Y - line.Bottom));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                anchorLine = line;
            }
        }

        return anchorLine is { } selectedLine
            ? new Rect(Math.Clamp(pointer.X, selectedLine.Left, selectedLine.Right), selectedLine.Top, 1, selectedLine.Height)
            : new Rect(0, 0, Math.Max(1, textBlock.Bounds.Width), 1);
    }

    private Popup EnsureSelectionReplyPopup()
    {
        if (_selectionReplyPopup is not null)
            return _selectionReplyPopup;

        // The popup's host clips to its bounds: the padding gives the pill's and the editor's shadows room to fall
        // off, and draws nothing, so the pointer passes through it.
        _selectionPopupContent = new Decorator { Name = "PART_SelectionPopupContent", Padding = new Thickness(SelectionPopupShadowRoom) };
        var popup = new Popup
        {
            Child = _selectionPopupContent,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupAnchor.Top,
            PlacementGravity = PopupGravity.Top,
            VerticalOffset = SelectionPopupShadowRoom - SelectionPillGap,
            IsLightDismissEnabled = true,
            // A click elsewhere dismisses the pill AND still does what the user clicked, e.g. starting
            // a new selection or focusing the composer.
            OverlayDismissEventPassThrough = true
        };
        PopupAnimationHelper.SetEnableOverlayAnimation(popup, true);
        popup.Closed += OnSelectionReplyPopupClosed;
        popup.PropertyChanged += OnSelectionReplyPopupPropertyChanged;

        // Logically parented to the message so the pill resolves theme resources and styles.
        LogicalChildren.Add(popup);
        _selectionReplyPopup = popup;
        return popup;
    }

    /// <summary>The pill over a selection: Reply, Comment and Ask share one accent capsule.</summary>
    private Border EnsureSelectionActions()
    {
        if (_selectionActions is not null)
            return _selectionActions;

        var reply = CreateSelectionAction("PART_SelectionReplyButton", StrataIcons.Reply, ReplyLabelProperty);
        reply.Click += OnSelectionReplyClick;
        reply[!IsVisibleProperty] = this[!CanReplyProperty];

        var comment = CreateSelectionAction("PART_SelectionCommentButton", StrataIcons.ChatMessage, CommentLabelProperty);
        comment.Click += OnSelectionCommentClick;
        comment[!IsVisibleProperty] = this[!CanCommentProperty];

        var ask = CreateSelectionAction("PART_SelectionAskButton", StrataIcons.ChatSpark, AskLabelProperty);
        ask.Click += OnSelectionAskClick;
        ask[!IsVisibleProperty] = this[!CanAskProperty];

        // Comment can appear when streaming ends, while the selection is still open.
        var beforeComment = new Border { Classes = { "strata-selection-divider" } };
        var beforeAsk = new Border { Classes = { "strata-selection-divider" } };
        void UpdateDividers()
        {
            beforeComment.IsVisible = reply.IsVisible && comment.IsVisible;
            beforeAsk.IsVisible = ask.IsVisible && (reply.IsVisible || comment.IsVisible);
            if (!HasSelectionActions && _commentDraft is null)
                HideSelectionReply();
        }
        void OnActionChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == IsVisibleProperty)
                UpdateDividers();
        }
        reply.PropertyChanged += OnActionChanged;
        comment.PropertyChanged += OnActionChanged;
        ask.PropertyChanged += OnActionChanged;
        UpdateDividers();

        var actions = new Border
        {
            Name = "PART_SelectionActions",
            Styles = { new SelectionActionStyles() },
            Child = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Children = { reply, beforeComment, comment, beforeAsk, ask }
            }
        };
        actions.Classes.Add("strata-selection-actions");
        _selectionActions = actions;
        return actions;
    }

    private Button CreateSelectionAction(string name, Geometry icon, StyledProperty<string> label)
    {
        var button = new Button
        {
            Name = name,
            // Never takes focus from the text, and acts on press: a focus change on press could
            // otherwise clear the very selection being acted on before a release-click lands.
            Focusable = false,
            ClickMode = ClickMode.Press,
            [!AutomationProperties.NameProperty] = this[!label],
            Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new StrataLineIcon
                    {
                        Data = icon,
                        Width = 14,
                        Height = 14,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        [!TextBlock.TextProperty] = this[!label]
                    }
                }
            }
        };
        button.Classes.Add("strata-selection-action");
        return button;
    }

    private void OnSelectionReplyClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var text = _selectionReplyText;
        HideSelectionReply();
        if (!string.IsNullOrWhiteSpace(text))
            RaiseEvent(new StrataReplyRequestedEventArgs(ReplyRequestedEvent, text, isSelection: true));
    }

    private void OnSelectionAskClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var text = _selectionReplyText;
        HideSelectionReply();
        if (CanAsk && !string.IsNullOrWhiteSpace(text))
            RaiseEvent(new StrataAskRequestedEventArgs(AskRequestedEvent, text));
    }

    /// <summary>Closes the pill, or the comment editor, which keeps anything newly written as a comment.</summary>
    private void HideSelectionReply()
    {
        _selectionReplyText = null;
        StopTrackingSelectionReplySource();
        if (_selectionReplyPopup is { IsOpen: true } popup)
            popup.Close();
        // An editor still holding its draft here was never shown (already closing): nothing to keep.
        _commentDraft = null;
        if (_marks?.HasDraftOrActive == true)
            ClearDraftMark();
    }

    private void OnSelectionReplyPopupPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // Every way the editor closes passes here, light dismiss included, at once rather than after the
        // exit animation, which a new selection may cut short.
        if (e.Property == Popup.IsOpenProperty && e.NewValue is false)
            CommitCommentDraftOnDismiss();
    }

    private void OnSelectionReplyPopupClosed(object? sender, EventArgs e)
    {
        // Light dismiss closes the popup directly; drop the selection it was tracking.
        _selectionReplyText = null;
        StopTrackingSelectionReplySource();
        if (sender is Popup popup)
        {
            // Keep the anchor through the animated exit. A new selection can reopen or retarget
            // the popup during Closed, so release it only after the host is gone and stays closed.
            Dispatcher.UIThread.Post(() =>
            {
                if (!popup.IsOpen && popup.Child?.IsAttachedToVisualTree() != true)
                    popup.PlacementTarget = null;
            }, DispatcherPriority.Background);
        }
    }

    private void TrackSelectionReplySource(SelectableTextBlock textBlock, bool followSelection)
    {
        StopTrackingSelectionReplySource();
        _selectionReplySource = textBlock;
        _selectionReplyFollowsSelection = followSelection;
        // The pill acts on the selection, so it goes when the selection changes. The editor has its
        // excerpt already, and keeps its place while the text gives focus to it.
        if (followSelection)
            textBlock.PropertyChanged += OnSelectionReplySourcePropertyChanged;
        textBlock.DetachedFromVisualTree += OnSelectionReplySourceDetached;

        // Popups do not follow their anchor: the pill closes as soon as anything scrolls the text (the
        // transcript, or an inner scroller such as a code block or table), and the editor is placed again.
        foreach (var scrollViewer in textBlock.GetVisualAncestors().OfType<ScrollViewer>())
        {
            scrollViewer.ScrollChanged += OnSelectionReplyScrollChanged;
            _selectionReplyScrollOwners.Add(scrollViewer);
        }
    }

    private void StopTrackingSelectionReplySource()
    {
        if (_selectionReplySource is { } source)
        {
            source.PropertyChanged -= OnSelectionReplySourcePropertyChanged;
            source.DetachedFromVisualTree -= OnSelectionReplySourceDetached;
            _selectionReplySource = null;
        }

        foreach (var scrollViewer in _selectionReplyScrollOwners)
            scrollViewer.ScrollChanged -= OnSelectionReplyScrollChanged;
        _selectionReplyScrollOwners.Clear();
    }

    private void OnSelectionReplySourcePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != SelectableTextBlock.SelectionStartProperty
            && e.Property != SelectableTextBlock.SelectionEndProperty
            && e.Property != TextBlock.TextProperty)
        {
            return;
        }

        // Deferred: pressing the pill can move focus and clear the selection a moment before the
        // pill's own click is handled.
        Dispatcher.UIThread.Post(HideSelectionReplyIfStale, DispatcherPriority.Background);
    }

    private void HideSelectionReplyIfStale()
    {
        if (!_selectionReplyFollowsSelection)
            return;

        if (_selectionReplySource is not { } source
            || !string.Equals(source.SelectedText, _selectionReplyText, StringComparison.Ordinal))
        {
            HideSelectionReply();
        }
    }

    private void OnSelectionReplySourceDetached(object? sender, VisualTreeAttachmentEventArgs e)
        => HideSelectionReply();

    private void OnSelectionReplyScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.OffsetDelta.X) <= 0.5 && Math.Abs(e.OffsetDelta.Y) <= 0.5)
            return;

        if (_commentDraft is not null)
            FollowCommentAnchor();
        else
            HideSelectionReply();
    }

    private void BeginEdit()
    {
        if (!UseInlineEdit)
        {
            RaiseEvent(new RoutedEventArgs(EditRequestedEvent));
            CommandHelper.Execute(EditCommand, EditCommandParameter);
            return;
        }

        // If EditText is already populated (e.g. via MVVM binding), use it as-is.
        // Only fall back to extracting from visual content when no binding provides the text.
        if (string.IsNullOrEmpty(EditText))
        {
            if (Content is StrataMarkdown markdown)
            {
                EditText = markdown.Markdown ?? string.Empty;
                _originalContentWasMarkdown = true;
            }
            else if (Content is TextBlock tb)
            {
                EditText = tb.Text ?? string.Empty;
                _originalContentWasMarkdown = false;
            }
            else
            {
                EditText = ChatContentExtractor.ExtractText(Content).Trim();
                _originalContentWasMarkdown = false;
            }
        }

        IsEditing = true;
        RaiseEvent(new RoutedEventArgs(EditRequestedEvent));
        CommandHelper.Execute(EditCommand, EditCommandParameter);

        // Focus the edit box and place cursor at end
        Dispatcher.UIThread.Post(() =>
        {
            if (_editBox is null) return;
            _editBox.Focus();
            _editBox.CaretIndex = _editBox.Text?.Length ?? 0;
        }, DispatcherPriority.Loaded);
    }

    private void ConfirmEdit()
    {
        var newText = EditText ?? string.Empty;

        if (ApplyEditToContent)
        {
            if (Content is StrataMarkdown existingMarkdown)
            {
                existingMarkdown.Markdown = newText;
            }
            else if (Content is SelectableTextBlock existingSelectableTextBlock)
            {
                existingSelectableTextBlock.Text = newText;
            }
            else if (Content is TextBlock existingTextBlock)
            {
                Content = CreateSelectableTextBlock(newText, existingTextBlock);
            }
            else if (_originalContentWasMarkdown)
            {
                Content = new StrataMarkdown
                {
                    Markdown = newText,
                    IsInline = true
                };
            }
            else
            {
                Content = CreateSelectableTextBlock(newText);
            }
        }

        IsEditing = false;
        RaiseEvent(new StrataEditConfirmedEventArgs(EditConfirmedEvent, newText));
        CommandHelper.Execute(EditConfirmedCommand, EditConfirmedCommandParameter ?? newText);
    }

    private void CancelEdit()
    {
        IsEditing = false;
    }

    private static SelectableTextBlock CreateSelectableTextBlock(string text, TextBlock? source = null)
    {
        var textBlock = new SelectableTextBlock
        {
            Text = text,
            TextWrapping = source?.TextWrapping ?? TextWrapping.Wrap
        };

        if (source is null)
            return textBlock;

        textBlock.FontSize = source.FontSize;
        textBlock.FontFamily = source.FontFamily;
        textBlock.FontStyle = source.FontStyle;
        textBlock.FontWeight = source.FontWeight;
        textBlock.FontStretch = source.FontStretch;
        textBlock.Foreground = source.Foreground;
        textBlock.TextAlignment = source.TextAlignment;
        textBlock.LineHeight = source.LineHeight;
        textBlock.Margin = source.Margin;
        textBlock.FlowDirection = source.FlowDirection;
        textBlock.HorizontalAlignment = source.HorizontalAlignment;
        textBlock.VerticalAlignment = source.VerticalAlignment;
        textBlock.MinWidth = source.MinWidth;
        textBlock.MaxWidth = source.MaxWidth;

        foreach (var className in source.Classes)
            textBlock.Classes.Add(className);

        return textBlock;
    }

    private void OnEditBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        { e.Handled = true; CancelEdit(); }
        else if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        { e.Handled = true; ConfirmEdit(); }
    }

    private void OnRoleChanged()
    {
        var role = Role;
        PseudoClasses.Set(":assistant", role == StrataChatRole.Assistant);
        PseudoClasses.Set(":user", role == StrataChatRole.User);
        PseudoClasses.Set(":system", role == StrataChatRole.System);
        PseudoClasses.Set(":tool", role == StrataChatRole.Tool);
        UpdateActionPlacement();
        UpdateActionBarLayout(force: true);
        InvalidateContextMenu();
    }

    private void OnEditableChanged()
    {
        PseudoClasses.Set(":editable", IsEditable);
        UpdateActionBarLayout();
        InvalidateContextMenu();
    }

    private void OnHostScrollingChanged()
    {
        PseudoClasses.Set(":host-scrolling", IsHostScrolling);
        if (!IsHostScrolling)
        {
            UpdateActionBarLayout();
            InvalidateContextMenu();
        }
    }

    private void OnActionsRevealedChanged()
    {
        PseudoClasses.Set(":actions-revealed", AreActionsRevealed);
    }

    private void OnMetaChanged()
    {
        PseudoClasses.Set(":has-meta", !string.IsNullOrWhiteSpace(Author) || !string.IsNullOrWhiteSpace(Timestamp));
        PseudoClasses.Set(":has-author", !string.IsNullOrWhiteSpace(Author));
        PseudoClasses.Set(":has-timestamp", !string.IsNullOrWhiteSpace(Timestamp));
    }

    private void OnStatusChanged()
    {
        PseudoClasses.Set(":has-status", !string.IsNullOrWhiteSpace(StatusText));
    }

    private void OnEditingChanged()
    {
        UpdateEditAreaMount();
        PseudoClasses.Set(":editing", IsEditing);
        UpdateActionBarLayout();
        InvalidateContextMenu();
        if (IsEditing)
            HideSelectionReply();

        // Auto-seed EditText from Content when entering edit mode via property
        if (IsEditing)
            SeedEditTextFromContent();
    }

    private void SeedEditTextFromContent()
    {
        if (!string.IsNullOrEmpty(EditText))
            return;

        if (Content is StrataMarkdown markdown)
        {
            EditText = markdown.Markdown ?? string.Empty;
            _originalContentWasMarkdown = true;
        }
        else if (Content is TextBlock tb)
        {
            EditText = tb.Text ?? string.Empty;
            _originalContentWasMarkdown = false;
        }
        else if (Content is not null)
        {
            EditText = ChatContentExtractor.ExtractText(Content).Trim();
            _originalContentWasMarkdown = false;
        }
    }

    private void OnContentChanged()
    {
        DetachContentObservers();
        AttachContentObserversAndApply(Content);
    }

    // Only an untouched, idle bubble may change owners without leaving the visual tree.
    // Open menus, selection actions and edit/stream work belong to the original message.
    internal bool CanRebindTranscriptMessage =>
        !IsEditing && !IsStreaming && !AreActionsRevealed && !IsReplySource
        && _touchPressPointer is null && _pendingCopies == 0 && _copyFeedbackReset is null && _selectionReplyPopup is null
        && _marks?.Layer is null && _contextMenu is null or { IsOpen: false, Items.Count: 0 }
        && _contextMenuSelectionSource is null && _contextMenuLinkOwner is null;

    internal void RefreshTranscriptMessage() => OnContentChanged();

    private void DetachContentObservers()
    {
        foreach (var textBlock in _observedTextBlocks)
            textBlock.PropertyChanged -= OnObservedTextBlockPropertyChanged;
        _observedTextBlocks.Clear();

        foreach (var markdown in _observedMarkdownControls)
            markdown.PropertyChanged -= OnObservedMarkdownPropertyChanged;
        _observedMarkdownControls.Clear();

        foreach (var target in _contextMenuTargets)
        {
            if (ReferenceEquals(target.ContextMenu, _contextMenu))
                target.ContextMenu = null;
        }
        _contextMenuTargets.Clear();
    }

    private void AttachContentObserversAndApply(object? content)
    {
        if (content is null)
            return;

        ApplyMessageContextMenu(content);

        if (content is TextBlock textBlock)
        {
            if (_observedTextBlocks.Add(textBlock))
                textBlock.PropertyChanged += OnObservedTextBlockPropertyChanged;
            ApplyDirectionalTextAlignment(textBlock);
            return;
        }

        if (content is StrataMarkdown markdown)
        {
            if (_observedMarkdownControls.Add(markdown))
                markdown.PropertyChanged += OnObservedMarkdownPropertyChanged;
            ApplyDirectionalMarkdownAlignment(markdown);
            return;
        }

        if (content is ContentControl contentControl)
        {
            AttachContentObserversAndApply(contentControl.Content);
            return;
        }

        if (content is Decorator decorator)
        {
            AttachContentObserversAndApply(decorator.Child);
            return;
        }

        if (content is Panel panel)
        {
            foreach (var child in panel.Children)
                AttachContentObserversAndApply(child);
        }

        // Removed: full visual tree scan via GetVisualDescendants().
        // Known content types (TextBlock, StrataMarkdown, Panel, Decorator,
        // ContentControl) are handled above. Unknown controls don't need
        // directional-text observation.
    }

    private void ApplyMessageContextMenu(object? content)
    {
        if (_contextMenu is null || content is not Control control)
            return;

        if (control.ContextMenu is not null && !ReferenceEquals(control.ContextMenu, _contextMenu))
            return;

        control.ContextMenu = _contextMenu;
        _contextMenuTargets.Add(control);
    }

    private void OnObservedTextBlockPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is TextBlock textBlock && e.Property == TextBlock.TextProperty)
            ApplyDirectionalTextAlignment(textBlock);
    }

    private void OnObservedMarkdownPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is StrataMarkdown markdown && e.Property == StrataMarkdown.MarkdownProperty)
            ApplyDirectionalMarkdownAlignment(markdown);
    }

    private static void ApplyDirectionalTextAlignment(TextBlock textBlock)
    {
        var direction = StrataTextDirectionDetector.DetectLeading(textBlock.Text)
                        ?? StrataTextDirectionDetector.Detect(textBlock.Text);
        if (direction is null)
            return;

        if (textBlock.FlowDirection != direction.Value)
            textBlock.FlowDirection = direction.Value;

        var targetTextAlignment = direction.Value == FlowDirection.RightToLeft
            ? TextAlignment.Right
            : TextAlignment.Left;
        if (textBlock.TextAlignment != targetTextAlignment)
            textBlock.TextAlignment = targetTextAlignment;
    }

    private static void ApplyDirectionalMarkdownAlignment(StrataMarkdown markdown)
    {
        var direction = StrataTextDirectionDetector.DetectLeading(markdown.Markdown)
                        ?? StrataTextDirectionDetector.Detect(markdown.Markdown);
        if (direction is null)
            return;

        if (markdown.FlowDirection != direction.Value)
            markdown.FlowDirection = direction.Value;
    }

    private void OnStreamingChanged()
    {
        PseudoClasses.Set(":streaming", IsStreaming);
        UpdateActionBarLayout();
        InvalidateContextMenu();
        if (IsStreaming) StartStreamPulse(); else StopStreamPulse();
    }

    /// <summary>Sets all pseudo-classes. Used only during initial template application.</summary>
    private void UpdateAllPseudoClasses()
    {
        var role = Role;
        PseudoClasses.Set(":assistant", role == StrataChatRole.Assistant);
        PseudoClasses.Set(":user", role == StrataChatRole.User);
        PseudoClasses.Set(":system", role == StrataChatRole.System);
        PseudoClasses.Set(":tool", role == StrataChatRole.Tool);
        PseudoClasses.Set(":streaming", IsStreaming);
        PseudoClasses.Set(":editing", IsEditing);
        PseudoClasses.Set(":editable", IsEditable);
        PseudoClasses.Set(":host-scrolling", IsHostScrolling);
        PseudoClasses.Set(":actions-revealed", AreActionsRevealed);
        PseudoClasses.Set(":has-meta", !string.IsNullOrWhiteSpace(Author) || !string.IsNullOrWhiteSpace(Timestamp));
        PseudoClasses.Set(":has-author", !string.IsNullOrWhiteSpace(Author));
        PseudoClasses.Set(":has-timestamp", !string.IsNullOrWhiteSpace(Timestamp));
        PseudoClasses.Set(":has-status", !string.IsNullOrWhiteSpace(StatusText));
        PseudoClasses.Set(":can-reply", CanReply);
        PseudoClasses.Set(":reply-source", IsReplySource);
        PseudoClasses.Set(":progress-update", IsProgressUpdate);
    }

    private void UpdateActionBarLayout(bool force = false)
    {
        // The side layer's hit testing and opacity change while scrolling, not its
        // measured width. Otherwise messages rewrap just as they enter the viewport.
        var canShowActions = !IsEditing && Role != StrataChatRole.System;
        var showEdit = canShowActions && IsEditable;
        var showRetry = canShowActions && CanRegenerate && !IsStreaming && Role is StrataChatRole.Assistant or StrataChatRole.Tool;

        // Skip DOM updates when values haven't changed
        if (!force && showEdit == _cachedEditVisible && showRetry == _cachedRetryVisible)
            return;

        _cachedEditVisible = showEdit;
        _cachedRetryVisible = showRetry;

        if (_editButton is not null)
            _editButton.IsVisible = showEdit;

        if (_retryButton is not null)
            _retryButton.IsVisible = showRetry;

        if (_editSeparator is not null)
            _editSeparator.IsVisible = showEdit && Role != StrataChatRole.Assistant;

        if (_retrySeparator is not null)
            _retrySeparator.IsVisible = showRetry && Role != StrataChatRole.Assistant;
    }

    private void UpdateActionPlacement()
    {
        if (_actionLayer is null || _headerRow is null || _bubbleRow is null)
            return;

        Panel target = Role == StrataChatRole.Assistant ? _headerRow : _bubbleRow;
        if (!ReferenceEquals(_actionLayer.Parent, target))
        {
            if (_actionLayer.Parent is Panel previous)
                previous.Children.Remove(_actionLayer);
            // Assistant actions lead the footer, so they keep their place whatever the caption's length.
            target.Children.Insert(target == _headerRow ? 0 : target.Children.Count, _actionLayer);
        }

        if (_root is not null && _root.Children.IndexOf(_headerRow) is var current and >= 0)
        {
            var contentEnd = _editArea is not null
                ? _root.Children.IndexOf(_editArea)
                : _root.Children.IndexOf(_bubbleRow);
            var index = Role != StrataChatRole.Assistant ? 0
                : current < contentEnd ? contentEnd
                : contentEnd + 1;
            // Moving keeps the header attached, so its subtree isn't styled again.
            if (index != current)
                _root.Children.Move(current, index);
        }
    }

    private void UpdateEditAreaMount()
    {
        if (_editArea is null)
            return;

        if (IsEditing)
        {
            if (_editArea.Child is null && _editAreaChild is not null)
                _editArea.Child = _editAreaChild;
            return;
        }

        if (_editArea.Child is not null)
            _editArea.Child = null;
    }

    private void StartStreamPulse()
    {
        // Guard stale/asynchronous starts. This runs from the dispatcher (posted by OnApplyTemplate
        // and OnAttachedToVisualTree) and directly from OnStreamingChanged, so by the time it executes
        // the message may have stopped streaming or been detached by transcript virtualization.
        // Starting a Forever animation on a detached (off-tree) visual would orphan it — no parent
        // re-sync will ever stop it — so only start while still streaming AND attached.
        if (!IsStreaming || !_isAttachedToVisualTree || _streamBar is null) return;

        // The start/stop state machine is engaged (guard passed). Tracked separately from compositor
        // internals so the detach/guard contract is observable to tests via IsStreamPulseActiveForTest.
        _streamPulseActive = true;

        LifecycleOpacityPulse.SetFromOpacity(_streamBar, 0.3);
        LifecycleOpacityPulse.SetToOpacity(_streamBar, 1);
        LifecycleOpacityPulse.SetDuration(_streamBar, TimeSpan.FromMilliseconds(1400));
        LifecycleOpacityPulse.SetEasing(_streamBar, LifecycleOpacityPulseEasing.CompositorDefault);
        LifecycleOpacityPulse.SetIsActive(_streamBar, true);
    }

    private void StopStreamPulse()
    {
        _streamPulseActive = false;
        if (_streamBar is null) return;
        LifecycleOpacityPulse.SetIsActive(_streamBar, false);
        var visual = ElementComposition.GetElementVisual(_streamBar);
        if (visual is null) return;

        visual.StopAnimation("Opacity");
        visual.Opacity = 0f;
    }

    /// <summary>
    /// Test-only view of the streaming-pulse state machine: <see langword="true"/> once
    /// <see cref="StartStreamPulse"/> has engaged the Forever pulse (after its streaming/attachment
    /// guard) and <see langword="false"/> after <see cref="StopStreamPulse"/>. Exposed to
    /// <c>Lumi.Tests</c> via <c>InternalsVisibleTo</c> to assert the detach-stops-and-does-not-restart
    /// contract without reaching into compositor internals.
    /// </summary>
    internal bool IsStreamPulseActiveForTest => _streamPulseActive;
}
