# Strata UI Theme for Avalonia

A modern, token-driven Avalonia theme designed for professional desktop applications.  
Strata UI prioritizes readability, consistency, and accessible contrast across Light, Dark, and High Contrast variants.

---

## Quick Start

### 1. Add the project reference

```xml
<ProjectReference Include="path/to/StrataTheme/StrataTheme.csproj" />
```

Or, if published as a NuGet package:

```xml
<PackageReference Include="StrataUI.Theme" Version="0.3.90" />
```

### 2. Apply the theme in `App.axaml`

```xml
<Application xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             x:Class="YourApp.App"
             RequestedThemeVariant="Light">
  <Application.Styles>
    <SimpleTheme />
    <StyleInclude Source="avares://StrataTheme/StrataTheme.axaml" />
  </Application.Styles>
</Application>
```

> **Note:** `SimpleTheme` provides base templates for controls that Strata does not fully re-template. Strata's styles layer on top and override all visual properties.

## Built-in control localization

Library-owned menus, viewer chrome, status labels, emoji captions and elapsed-time text use the
existing `InteractiveLabels` English/Hebrew tables. Set `CultureInfo.CurrentUICulture` before creating
controls. `{controls:InteractiveLabel key}` defers its lookup until the target is created, so loading
the theme before the host reads its saved language does not freeze template text in English.
Host-specific wording should still use each control's existing label properties, resolved after its
saved language is loaded.

`StrataMarkdown.InteractionLanguage` also selects its generated copy/link/image text and is passed to
nested markdown content. Localization changes captions only: category values, model/provider IDs,
interaction status tokens and authored content keep their original values.

Markdown images also render inside table cells, using the same loader and viewer as paragraph
images. Absolute local image paths accept URI escapes such as `%20` for spaces; an existing
literal filename takes precedence. File URIs are decoded only once, and remote image URLs
keep their URI escaping.

---

## Entrance motion

`SlideFadeEntrance.PlayComposited` reveals an attached host without changing its measured
layout. Completion, explicit stop, hiding, detaching and replaying restore the renderer's
resting opacity and translation, including when cleanup interrupts an unfinished frame.
The host must let the entrance own its opacity, transform and transitions.
`LeaveComposited` plays the exit and calls `left` to hide or remove the host. If an ancestor
is detached, the callback waits until detachment finishes. Stopping or replaying cancels it.

## Popup motion

Strata popups share one render-thread scale/fade lifecycle: 220 ms to open by default and
150 ms to close, without overshoot or entrance replays after layout/style changes.
Combo boxes expand from their placement target's center and height; menus, flyouts,
submenus and tooltips use the nearest placement anchor (the pointer for context menus).
Origins are resolved after layout, including inherited transforms and display scaling.
An entrance stays pending until asynchronously populated content has a non-zero layout.
Closing immediately disables popup input, finishes the exit before releasing the host,
and a quick reopen continues from the current animated state instead of snapping.
If the placement target is hidden or detached, or if clearing or changing it moves the anchor
during the exit, the host is released immediately instead of animating at the wrong
position. Popup owners that want the full exit should keep the target and content in
place until `Popup.Closed`. Tooltips retain their entrance animation but dismiss
immediately: Avalonia clears their placement bindings
and theme context on close, so retaining the host for an exit would make the tooltip jump
and recolor before disappearing.

`PopupAnimationHelper.EnableOpenAnimation` opts into expansion and takes precedence
over `EnableOverlayAnimation`, which the theme enables for other popups. Existing
`OverlayAnimationHelper.AnimateOpen` presenter styles use the same lifecycle, not a
second animation. To opt out, set both popup properties and the presenter's
`AnimateOpen` property to `False`.

`PopupAnimationHelper.OpenAnimationDuration` optionally changes one popup's
opening time, without changing its 150 ms exit or other popups. Composer popups
use the standard 220 ms opening. Model and mode pickers with the `composer` class
use that same timing; standalone pickers keep their 120 ms opening. Pickers still
scale and fade from nearly full size rather than expanding from their button's height.

Composer autocomplete uses the model picker's soft elevation, with space around its shadow
and an inset rounded clip for the frost, tint and scrollable suggestions.

## Chat text selection and copying

Chat shells share one selection across their transcript, including paragraphs, lists,
tables, code and adjacent messages. Messages and standalone markdown also provide a
selection scope on their own. Set `StrataTextSelection.IsSelectionScope="True"` on a
custom transcript host to join its text blocks. Mouse dragging, edge scrolling,
Shift-click extension and Ctrl+C / Cmd+C work across the scope. Ctrl+A / Cmd+A selects
the focused message. Right-click and menu focus preserve the highlight; Escape clears it.
Selection respects clipped inset content, and edge scrolling uses its own scroll area
when selecting inside a table or reasoning panel. Edge scrolling starts when the pointer
moves to drag a selection, not on a stationary click or Shift-click.
Editable fields, buttons and touch scrolling keep their own interactions.

`StrataChatMessage.PreparingContextMenu` bubbles before the message menu opens, whether
from a right-click or the overflow button. A host can add to `Items` using `SelectedText`,
the same selection that Copy uses, or `null` for an unselected message. Table cells and
headers use the same message, link and selection actions as paragraphs. **Copy table**
copies just that table as plain text, Markdown or rich text. The table's copy button
keeps its own format menu, and standalone tables offer link actions above their formats.

### Touch selection

Set `StrataTextSelection.IsLongPressSelectionEnabled="True"` (inherited) on a phone surface to select
text as phones do: a long press or a double tap selects the word under the finger in place, and keeping
the finger down grows the selection word by word across the message's blocks. Handles move either end,
and a bar floats beside the selection with Copy, the host's `StrataTextSelection.TouchActions` and
Select all. A `StrataTextSelectionAction` is a label, a `StrataIcons` geometry and a command, offered
while the command can run for the selection and run with a `StrataTextSelectionRequest`: the words and
the message or document they came from. Scrolling keeps the selection while the bar steps aside until the
page settles; a tap elsewhere, Back or Escape lets it go. A finger anywhere on a `StrataMarkdown`'s text,
between its lines or past a short line's end, takes the press (only the glyphs take a mouse); a swipe always
scrolls, and a right-click does what a long press does. Chinese and Japanese, written without spaces, select
a Han character or kana at a time (a katakana word whole) rather than the run up to the next punctuation.
A selection stays within one message or document; a long document shown in parts (sections built as they
near the screen) sets `StrataTextSelection.TouchDocumentText` to its whole text on the element holding the
parts, so a selection runs across them and Select all copies the whole document, also the parts not built
yet. Copy gives rendered Markdown as readable plain text, and text shown as it is written (a file, a tool's
output) exactly as it is.
`SelectAllForTouch` selects a whole root, as a message menu's Select text does; `ClearTouchSelection` and
`HasTouchSelection` let a host end or check one; and `TouchSelectionStartedEvent` lets the host answer a
long press with the platform's haptic tick.

Hebrew and mixed-direction text use the same rendered glyph coordinates for pointer
selection as LTR text. Selection hit bounds include RTL mirroring and scaling, including
clipped paragraphs and table cells, so dragging does not jump into neighboring content.

Markdown's renderer-only helper styles are scoped to its content tree, including derived
Markdown controls, avoiding inactive style subscriptions on unrelated application controls.
Full-screen image-viewer helpers remain available in their separate overlay; colors, themes
and text rendering are unchanged.
Image quick actions appear while the image is hovered or contains keyboard focus; a table's
copy button brightens while its table is hovered.

Markdown paragraphs, lists and quotes follow their visible prose, independently of the interface
language; inline code and hidden link destinations do not override that direction. Table column
order follows the headers, while each cell keeps its own text direction. Inline code is an isolated
left-to-right fragment, with its rounded background aligned to the actual bidirectional text layout
through wrapping and streaming. Selection and copying omit the renderer's padding and isolation marks.
The composer and plain transcript text follow the first strong character, so a long English command
does not flip a sentence that starts in Hebrew or Arabic. Tool field values and results also choose
their own direction without changing the surrounding interface. Source-code presenters and terminal
commands/output stay left-to-right in RTL layouts.

Full-screen images and Mermaid diagrams support pinch-to-zoom and dragging on touch screens.
Pinch and move your fingers together to zoom and pan in one gesture, then lift one finger to keep
dragging with the other. Inline diagrams use two fingers so one-finger swipes still scroll the chat.
Zoomed photos can be repositioned by touch even when they fit on one axis, and you can drag any
edge toward the center of the viewer to inspect it.
Images offer double-tap zoom/fit and a zoom toolbar; diagrams retain double-tap-to-fit.
Viewers respect system-bar safe areas and close on Android Back as well as Escape, before
the application's underlying navigation. Hosts with native input overlays can consult
`StrataFullScreenOverlay.IsPresented` to keep those editors behind a viewer.

Selection controllers are created on first use and shared by the outermost scope;
nested messages and markdown do not allocate duplicate controllers. Keyboard selection
does not create a scroll timer, and the transcript skips per-turn selection checks when
no selection is active.

Code blocks keep their complete text layout and scroll extent, but record only nearby lines for
unselected text. A viewport of prepared lines on either side avoids rebuilding drawing commands
on every small scroll. Selection and detached image/export rendering retain the complete-text path;
no bitmap caches or extra GPU textures are used.

Fenced Text and Markdown blocks wrap long lines to the available width, including long unbroken
values. Text aliases (`text`, `txt`, `plain`, `plaintext`, `plain-text`) and Markdown aliases
(`markdown`, `md`) are case-insensitive; unlabelled fences are treated as plain text.
Other languages preserve source layout with horizontal scrolling. There is no wrap button.
Wrapping is visual only: selection and Copy preserve the original source, including during streaming.
Standalone `StrataCodeBlock.TextWrapping` defaults to `NoWrap` for existing scroll hosts.

Scrollbar thumbs keep their visual inset inside the template (the thumb's `Padding`), not on the thumb's layout bounds.
This preserves Avalonia's drag-position correction so small mouse movements continue scrolling
reliably in both directions, including ordinary and nested scroll viewers.

The message's copy button copies the whole message. Its context menu has one `Copy as`
group for Plain text, Markdown and Rich text, each copying the selection when there is
one or the message otherwise. There are no separate selection-copy or whole-turn-copy
entries. The footer button and Ctrl+C / Cmd+C supply HTML and readable text so the paste target chooses.
Hosts localize `CopyAsLabel`, `CopyPlainTextLabel` and `SelectAllLabel` alongside the
existing labels.
A `CopyRequested` handler can set `ClipboardWriteTask`; Strata awaits it instead of
writing to the clipboard again, and shows copied feedback only after success.

Formatted copying converts cards and comparisons to headings and content, charts
to data tables, confidence to a percentage and explanation, sources to links, and
interactions to ordinary forms, lists and tables with their current values.
Unanswered quizzes do not reveal their answer key. Markdown retains standard Mermaid
fences; rich copying includes a rendered diagram image when its visual is available,
otherwise readable Mermaid source. Invalid definitions are retained as code and logged.

## Tool progress

Set `StrataAiToolCall.Progress` to the latest complete Markdown update from a running tool.
Its expanded details render headings, lists, links and code, and refresh when `Progress` changes.
The progress is hidden when the call completes, fails or stops. `StrataToolDetails.Progress`
provides the same Markdown surface for custom hosts; parameters and plain-text results/errors
keep their existing presentation.

## Model picker

Rich model items implementing `IStrataModelOption` may supply `ProviderName` to
group rows by the host's provider or account. `ModelId` stays the selection value,
and pinned items still appear first. Leaving `ProviderName` unset preserves the
existing model-id grouping. Use `ModelItemTemplate` for clean model names and
badges without encoding provider information in the model identifier.

`SelectionAliases` can group several configured model values under one row.
The picker checks and highlights that row for any alias and preserves an already
selected variant when the row is chosen again. `SelectedModelDisplayName` gives
the matching row's display name for a compact selected-value template without
changing the host's saved selection.

`SortPriority` places a host's leading choice before versioned models within its
provider (higher first, default zero), without changing pinned items' order.

A host that draws its own list, such as a touch bottom sheet, can call
`StrataModelPicker.GetModelSections(models)` to list the same items in the
picker's sections and order: pinned items first in their own order, then each
provider as it first appears, priority then newest version. Each `StrataModelSection`
carries the heading the picker draws over it.

The popup focuses search when opened. Search matches every query word against
the model ID, optional `IStrataModelOption.DisplayName`, account and model provider;
case, spaces and punctuation do not need to match the ID exactly. The pin toggle
beside search narrows the results to pinned models without changing the selected
model. One highlight follows both the pointer and Up/Down (skipping group
headings) and is scrolled into view with its heading; Enter chooses the
highlighted model, Ctrl+P (⌘P on macOS) pins or unpins it when `ModelPinCommand`
is set, and Escape closes the popup and restores focus to its button. A focused
button (the pin filter or a segment) keeps its own keys. The pin buttons' tooltips
and accelerator keys show the shortcut. Choosing a model leaves the
reasoning/context controls available. Reopening starts with the full catalog
again, scrolled to and checking the current model.

The layout follows a command-palette shape: a borderless search header, then
single-line rows grouped under small uppercase headings, then a settings footer.
A check marks the current model; group headings, model names and the search text
share one leading edge. A row's pin button appears with the pointer, and pinned
rows use a filled accent pin. Hosts can align right-hand metadata with the
`model-meta` (and `model-meta emphasis`) text classes and show a short status beside
the name with `model-status` / `model-status warning`. Row and footer styles are
scoped to the list and footer, and each row is kept to a minimal control tree,
because a virtualized list restyles every control of a row when it recycles it.
The footer appears only when the current model offers reasoning or context
choices. It has no text labels or icons, so it never sets the popup's width: each
choice is a segmented control spanning the same width as the search field's
Strata line. Segments share spare width evenly and shrink proportionally
(trimming labels) only when space runs out. `ReasoningLabel` and `ContextLabel`
are each control's tooltip and every segment's accessible help text, and the
control's accessible name reads the label with its current value (for example
"Reasoning: High").

Hosts can show a short note about the current model along the bottom of the open
picker with `SelectedModelNote` (for example, the plan it uses), and a link beside
it with `SelectedModelNoteActionLabel` and `SelectedModelNoteCommand`. The note row
(`PART_ModelPickerNote`) is hidden while the note is empty, and its link while the
command is null. `StrataChatComposer` forwards them as `ModelNote`,
`ModelNoteActionLabel` and `ModelNoteCommand`.

The search field has no outline; while it has focus, the composer's Strata line
grows along the header divider. The popup stays in the window's overlay layer:
`StrataBackdropBlur` samples only the pixels already drawn beneath the picker,
with a quiet theme-colored glass tint above it. It does not repaint the whole
window through a `VisualBrush`, and does not retain a window-content reference.
Model rows, search and reasoning/context controls stay sharp. The frost follows
popup placement and size; on non-Skia renderers the tint remains the fallback.
No native popup window is needed.

Rows are virtualized and recycled, unchanged catalogs retain their item source,
and batched catalog/pin updates produce one refresh rather than rebuilding every
row. A newly realized row builds its content once, including with non-recycling
host templates. The host's catalog-refresh command runs after the opening click
handler, once search has focus; a closed or superseded entrance skips that callback.
Reasoning/context segments are retained when their choices have not changed.
Localize `SearchWatermark`, `NoResultsText`, `ModelsLabel` (the list's accessible
name), `PinnedLabel`, `ReasoningLabel` and `ContextLabel` in the host. The
`PART_ModelPickerList` template part is now a `ListBox` with a finite viewport,
not a `StackPanel` inside an outer `ScrollViewer`.

## Bottom sheets

`StrataBottomSheet` keeps its content mounted through a 300 ms entrance and 240 ms exit.
The entrance eases into place; the exit eases at both ends rather than accelerating into a snap.
The slide, surface fade and scrim fade run on the render thread, so loading or streaming on the
UI thread does not stall them or remeasure the payload on each frame. Reopening during an exit
continues from the current rendered position; dragging takes over from the moving sheet.
Use `Description` for supporting header text and `ShowCloseButton` for an explicit close
action. Localize `CloseLabel` in the host. The close button, scrim, grip and Escape respect
`IsDismissable`; the close button does not capture a drag. Hosts still own safe-area/keyboard
spacing through `SheetMargin` and can style the `PART_Grip`, `PART_HeaderContent`,
`PART_Description` and `PART_CloseButton` (class `sheet-close`) template parts.

Glass sheets are opt-in, like the glass composer. `PART_Backdrop` is a hidden
`StrataBackdropBlur` beneath the sheet surface; it shares the surface's corner radius and moves
with the slide and drag. Styling it visible frosts only the page beneath the sheet—the page
around it stays sharp behind the scrim. Give the sheet surface a translucent background, as
the tint and rim are painted above the frost. On renderers without Skia the tint is the fallback.

Picker rows use `Button.sheet-item`, with the class `selected` and a trailing
`PathIcon.sheet-check` marking the current choice.

```xml
<sc:StrataBottomSheet Classes="glass"
                     Title="Projects"
                     ShowCloseButton="True"
                     SheetMargin="12"
                     IsOpen="{Binding IsProjectPickerOpen}">
  <!-- Touch-friendly choices -->
</sc:StrataBottomSheet>
```

```xml
<Style Selector="sc|StrataBottomSheet.glass /template/ sc|StrataBackdropBlur#PART_Backdrop">
  <Setter Property="IsVisible" Value="True" />
  <Setter Property="BlurRadius" Value="24" />
</Style>
<Style Selector="sc|StrataBottomSheet.glass /template/ Border#PART_Sheet">
  <Setter Property="Background" Value="#C71B1E29" />
</Style>
```

## Message sharing

Set `StrataChatMessage.CanShare="True"` to offer an action-strip and context-menu
share action. Localize `ShareLabel` in the host and handle the bubbling
`ShareRequested` event to choose what sharing means for your application.
The action is opt-in, keyboard accessible, and unavailable while the message is
streaming or being edited. It never copies, sends or executes content itself.

## Message action strip

A finished assistant `StrataChatMessage` ends with a quiet footer: icon-only actions first, then the
author/model caption and time, wrapping on narrow widths without resizing the answer. Copy, Reply
(`CanReply`), Share (`CanShare`), Edit (`IsEditable`), Retry (`CanRegenerate`), and the overflow menu share
one outline-icon style, with each label provided as a tooltip and accessible name. Their hover and focus chrome
stays inside the message, which clips to its bounds; the footer appears once streaming ends and stays steady
while the shell scrolls.
User-message side actions retain their labelled hover, keyboard-focus, and touch-tap reveal behavior.
The overflow menu reuses the message context menu, including formatted copy and optional
branching (`CanFork`). Copy briefly shows a confirmation checkmark.

For a fixed-role desktop transcript that edits in its composer, use the
`StrataChatMessage.Prompt` (compact user metadata) and `StrataChatMessage.Answer` themes.
They inherit the same bubble and action states, without creating the inline editor or
both label and icon variants in every row. Use `StrataChatMessage.ReadOnlyAnswer` when Edit
and Retry belong only to the prompt. Use the default theme for changing roles,
inline editing or status footers. `StrataChatMessage.Hosted` is for hosts that supply
their own actions as well as their own editor.

The floating selection pill fades out in place when the selection is dismissed.
Its placement anchor is released only after the popup host closes; selecting another excerpt
during the exit keeps the new selection's position and quote.

`CanAsk` adds **Ask** (`AskLabel`) after the other enabled actions. It raises `AskRequested`
with the selected text without starting a reply or a comment.

With `CanComment`, the pill offers Comment, and the message context menu offers
`CommentSelectionLabel` on a selection. Comment turns the pill into a frosted editor under the
selection (Enter saves, Shift+Enter breaks the line, Esc cancels; a click elsewhere keeps what was
written) and raises `CommentRequested` with the excerpt and the note. The excerpt stays marked while
the note is written. The host returns the comments it holds as `CommentHighlights`
(`StrataCommentHighlight`: the excerpt, the note and a host `Tag`), which the message marks over its
text with an accent wash and underline; a click on a mark (anywhere but on a link in it) reopens its
note to change or remove it (`IsRemoval`). `CommentLabel`, `CommentPlaceholder` and `CommentRemoveLabel` are localizable.
`StrataMarkdown` shown on its own marks the same way: give it `CommentHighlights` (and an
`ActiveCommentHighlight` to light the one being written or changed), and a tap on a mark raises
`CommentHighlightTapped` with it, so a touch host can reopen its note.

## Messaging bubbles

`StrataChatBubble` is a messaging-app bubble for one person's conversation: the user's on the trailing side
(`IsOutgoing`), the other's on the leading side, a bubble after one from the same side tucked in
(`IsContinuation`). With `ShowsActions`, hovering shows its `Timestamp` and actions beside it, inside the
bubble's own bounds: Reply, Edit and Copy, each offered only when its command is set and each label
localizable. A bubble with a `ReactCommand` also raises a pill of its `ReactionChoices` over its leading top
corner (`:reactable`; `ReactLabel` names the pill). The actions and the pill show while the pointer is on the
bubble or after the keyboard brings focus in (`:keyboard-focus`); only then are the emoji stops to Tab to, so a
click on one reacts and leaves focus where it was.
The pill floats over what is above the bubble, so a host that clips each item must let it overflow. The `Reaction`
pill and the `Receipt` caption (`Delivery="Failed"` colours it as an error) sit under the bubble.
`QuoteAuthor`/`QuoteText` show a quoted message, `IsMedia`
frames a picture, chart or file closely at full width, and `BubbleMaxWidth`/`MaxWidthRatio` bound its width.
Touch hosts set `ShowsActions="False"` and offer the same actions from their own long-press menu.
`StrataAvatar` draws a round face — a `Source` image, else a `Glyph` scaled by `GlyphScale` on its background —
with an optional `Presence` dot.

Set `TimestampToolTip` to the full date/time while keeping `Timestamp` short. Hosts can
localize `CopyLabel`, `CopyAsLabel`, `CopyPlainTextLabel`, `CopyMarkdownLabel`, `CopyRichTextLabel`,
`SelectAllLabel`, `CopiedLabel`, and `MoreActionsLabel`, alongside the existing reply/fork labels.
Disable Edit and Retry when the host does not implement those actions.

For user bubbles whose host supplies its own actions and edit surface, use
`Theme="{StaticResource StrataChatMessage.Hosted}"`. It keeps the standard bubble,
author and timestamp parts and their role styling without constructing a hidden
desktop action strip or inline editor. Edit and Retry are disabled in this theme;
the host remains responsible for those actions. The default theme is unchanged.

Give a message on the user's side that they didn't write (another chat or an agent sent it) the
`relayed` class: it wears the transcript's neutral glass and text colours instead of the user's bubble.
Mark a sender header inside the bubble `strata-message-metadata` to exclude it from the message's text and copies.

`StrataReadMore` folds long content in place. Content much taller than `CollapsedHeight` shows its
beginning, fading out, over a Read more button; anything shorter shows whole and builds no button. The
button's words come from `InteractiveLabels`. Folding a chat message whose beginning has scrolled away
brings it back to the shell's reading line, and setting `IsExpanded` from code applies at once.
Dragging a selection across a fold skips hidden text; copying the whole message still includes it.

Set `IsProgressUpdate="True"` on an assistant message that is narration written while the
assistant works (`:progress-update`). An update never carries the answer's footer. Folded into a
`StrataTurnSummary` with the work it narrates, it reads quieter than the answer, in secondary text;
outside one, such as the update beside the step in progress, it keeps the answer's voice. The summary
marks what it folds with the inherited `StrataTurnSummary.IsWithinSummary`. Only the colour changes, so a
message that turns out to be an update when it finishes does not reflow. Folded, its content takes the
quieter colour by inheritance, `StrataMarkdown` included: the bubble sets the inherited
`StrataChatMessage.IsWithinQuietUpdate`, which content that sets its own text colour can read too. When a
reader opens a summary, its content is revealed from the top while it fades in, and closing folds it away
the same way. The content keeps its natural layout throughout, so a scrolling area inside never shows a
scroll bar mid-motion, and the motion starts once the content has been laid out, so content that takes a
moment to build does not use it up. A reader's own toggle also stops an ancestor `StrataChatShell` from
following its tail, so the row stays under the pointer. Changes made in code, such as opening the row to
show a search hit, apply at once so positions inside are final, as does every change when the control has
the `motion-disabled` class. Hosts that want a bounded area for long content bound their own content.

## Markdown images

Loaded local and online markdown images have a keyboard-accessible expand button
in their top-right corner. It opens the same full-screen overlay as Mermaid diagrams,
fits the image without cropping, and loads a screen-sized decode on demand while
keeping inline previews limited to 640 by 480 pixels (240 by 180 within text).
Use the viewer's arrow buttons or Left/Right keys on desktop, or swipe sideways
on touch screens while the image is fitted, to browse images in the same Markdown
message in order. Each occurrence has its own position, even when it shares a
source with another image or its inline preview hasn't loaded yet.
Escape or the close button restores the previous window state and keyboard focus.
Removing the image closes its viewer and releases its larger bitmap. If the larger
image cannot be loaded, the viewer displays an error and keeps the inline preview
if available. Without a preview, image actions are disabled, but navigation stays available.

## App links in markdown

An app can give links of its own a meaning, such as links to its conversations or documents
(`[Trip plan](myapp://doc/42)`), by setting `StrataMarkdown.AppLinkHandler` once at startup to a
`StrataAppLinkHandler`. Links it `Handles` show as chips that start with the line icon from `GetIcon`
instead of as underlined web links (also when written as a numbered citation), keep their label on
copy, and take their hover card's content from `CreateCard` inside the usual link card (none when it
returns null); a click on the chip, its card or a message's Open link calls `Open`. Without a handler
they stay ordinary links.

## Native interactive responses

`StrataActionReceipt` presents the user's action as a compact, right-aligned bubble in the user
message color: an action icon (`Action`: use, compare, submit, remaining, assumptions, discuss,
more), title, and summary. Inputs are a frozen `Detail` string, realized only when the disclosure opens;
"Key: value" paragraphs render as an aligned table and other paragraphs as titled prose. A quiet
meta row beneath the bubble shows lifecycle status (hidden once `Status` is `ReplyReady`) and a
**Show original** link. `SourceRequested` is a navigation event, never an agent/tool invocation.
`TouchMode` provides touch-sized actions.

For a pending input tool, set `StrataInteractiveBlock.InputStatus` to `Waiting`, `Submitted`,
`Canceled`, or `Expired` and acknowledge `Requested` through `Completion`. Waiting forms and
shortlists use the same controls with an accent stratum line and a **Needs your input** pill, but
submit to the existing task; `cancel` ends the request. Submitted input collapses to a one-line
summary with a **Sent** pill and an inputs disclosure; expired input keeps a summary of its draft
without dispatching new work. Ordinary answer widgets leave `InputStatus` null.

`StrataMarkdown` recognizes closed JSON fences named `form`, `checklist`, `results`, `calculator`,
`quiz`, and `explorer`. It creates `StrataInteractiveBlock` controls using validated native
definitions. Partial streaming fences stay inactive; invalid completed definitions report an
error with their original source. Definitions never execute scripts, arbitrary formulas, or tool
commands. Stable `id` values must be unique within an answer.

Hosts bind `InteractionStates` (`IReadOnlyDictionary<string,string>`), `InteractionLanguage`,
`InteractionsHosted`, and `CanSubmitInteractions`. Set `InteractionTouchMode` for 48-DIP controls
and bottom-sheet date/selection pickers; it also lays tables out for touch, as phones and browsers
always do: columns sized to their content, the table at its full height, scrolling sideways as a
whole when it is wider than its room, and copy and full-screen tools under it. `StrataInteractiveBlock.ClosePicker()` closes an open sheet
for system back navigation. `StrataInteractiveBlock.Requested` bubbles both local state edits
(`Action == null`; typed text and numbers once editing ends, other choices immediately) and
explicit submissions. Persist state with the owning message,
not only a render cache; acknowledge requests with `Completion` (`Task<InteractiveActionResult>`).
Use `InteractiveSubmission.Build` to produce a validated user request for the existing agent flow.
Buttons are not authority to run commands or bypass permission gates.

```xml
<sc:StrataMarkdown Markdown="{Binding Answer}"
                  InteractionStates="{Binding InteractionStates}"
                  InteractionsHosted="True"
                  CanSubmitInteractions="{Binding IsReady}"
                  InteractionLanguage="en"
                  IsInline="True" />
```

Standalone `StrataInteractiveBlock` exposes `Definition`, `StateJson`, `Language`, `TouchMode`,
`IsHosted`, and `CanSubmit`. The AI Controls demo shows every type, the input-request states, and
an action receipt. Hosts with native overlays can observe `PickerPresentationChangedEvent` for the
picker lifetime. `InteractionPickerHost` / `PickerHost` lets a host keep sheets inside its local
device/modal layer instead of using the top-level overlay. The sheets have the class `touch-picker` and
rows of `sheet-item`; put rules for either on that host or further out.

Every block shares one card language built from Strata tokens: an icon tile and title, optional
description, a meta pill (progress ring, question position, or request state), the body, and one
action row with a short status beside it. Forms render short option sets as chips, numbers with
an inline unit or currency symbol, and dates as an input-styled calendar button. Checklists use
round indicators, optional per-item `meta`, and `numbered` step guides that highlight the next
step. Choices are selectable cards. Quizzes use lettered options with correct/incorrect states.

The bounded calculator templates are `bill-split`, `savings`, `servings`, `budget`, and `loan`.
Each leads with a headline metric; budgets and loans add a proportional allocation bar, savings a
growth chart, and servings an ingredient table with kitchen fractions. `InteractiveFormat`
presents money from the definition's currency code without converting it. They update locally
and use the same numeric contract on every platform. Forms, checklists, result selection, quiz
feedback, and calculator edits retain their state during streaming append and history
reattachment. Hosts own persisted state and action errors.

An `explorer` holds researched options that share attributes: `items` (1-40, each with optional
`subtitle`, `badge`, `summary`, `pros`, `cons`, `url`, `image`, and `values` keyed by attribute)
and `attributes` (`text`, `number`, `money`, `rating`, or `boolean`, with an optional `unit` and
`better` of `lower` or `higher`; value keys that are not declared are inferred).
`InteractiveExplorerModel` derives everything else, so the control, submissions, receipts and copy
agree: filters (chips for short text values, "must have" chips for features, "up to" or "and up"
sliders for numbers, in the direction that is better), sort orders, the card's headline figure,
and the best value per attribute. The control shows picture cards or a sortable table (cards when
options have pictures; a table for seven or more plain options with two or more attributes), opens
an option as an inline detail page with previous/next (arrow keys) and Escape back, and compares up
to four picked options side by side with the best value marked and a meter per ranked attribute. On
narrow widths such as a phone, each attribute's label heads its row so the options share the whole
width (the labels stay in view when there are too many to fit and they scroll sideways), and the sort shows only its icon,
or the sorted attribute and its direction. Pictures load
through the markdown image pipeline (public web hosts or absolute local paths) with a tinted
monogram until they arrive. A host that sets `StrataInteractiveBlock.ShowsLinkPreviews` also gives
an option without its own `image` its `url`'s preview picture (the page's Open Graph or Twitter
image, as messaging apps preview a link): each page is read once per run, only up to the end of its
head, through the same guarded client as images. An option's own `image` wins, and its preview
stands in when that fails to load; cards keep their compact layout until a first picture arrives,
so links without previews never leave a row of placeholder tiles. A host whose views should not reach
the web themselves (a phone showing a computer's answers) also sets
`StrataInteractiveBlock.ExplorerPictureLoader`: the control then asks it for each option's picture
bytes instead of loading them (the host finds the option's own image, else its link's preview while
`ShowsLinkPreviews` is on) and decodes them as it decodes any picture, reading no pages or pictures
itself. View, sort, search, filters, and
picks are saved state; the open
detail page or comparison is not. Actions are `use` (the picked options), `compare` (from the
comparison), and `more` (offered when filters leave two or fewer options; it sends the filters).
Model-facing text keeps invariant numbers with their units; receipts and copy use the culture.

## Question input state

An answered `StrataQuestionCard` opens from its chip in 220 ms and folds back in 170 ms,
with eased size and opacity changes that keep the question and options at their natural
layout. A reader's toggle preserves the chat viewport; reversing mid-motion continues
from the current size. Programmatic changes and `motion-disabled` apply immediately.

`StrataQuestionCard.HasInput` is a read-only property indicating that the card contains
free text or selected options. Hosts can bind it `OneWayToSource` to protect unsubmitted
answers when navigating or applying an update. It reports input independently of
`IsAnswered`; hosts should ignore confirmed answers when checking for unsent work.

## Shared code diffs

`StrataDiffView` renders unified Git patches, snapshots, or captured edits with change colors,
old/new line numbers and hunk navigation. Desktop uses TextMate grammars; Android and WebAssembly
use native-free lexical highlighting for keywords, strings, numbers, comments and type names.
Tab to the diff viewport to scroll it with the arrow keys.
Set `TouchMode="True"` and `CodeFontSize="14"` for touch-sized navigation and scroll-safe code.
Touch panning clamps each axis independently, so minor finger drift at the top or bottom
does not block horizontal scrolling through long lines.

```xml
<sc:StrataDiffView UnifiedDiffText="{Binding DiffText}" FilePath="{Binding FilePath}"
                   TouchMode="True" CodeFontSize="14" />
```

The parser/models live in `StrataTheme.Diff`; applications do not need their own copy.

## Reasoning cards

`StrataThink` caps its expanded content viewport at 240 device-independent pixels.
Short reasoning stays content-sized; longer or growing reasoning gets an automatic
vertical scrollbar without scrolling the header away. `MaxContentHeight` can adjust
the limit, or be set to `Infinity` for tool/source hosts that need an unbounded layout.
The limit applies both while reasoning is active and after it finishes.

## Running activity previews

`StrataThink.PreviewContent` displays lightweight activity rows below the progress header
while `IsActive` is true and the card is collapsed. Clicking the header or pressing Enter/Space
replaces the preview with the full `Content`. Finishing returns a collapsed card to its compact
pill; reasoning controls without a preview retain their compact pill presentation. Preview and detail content are only
hosted while visible. Set `MaxWidth` to bound the responsive card in a transcript column.

```xml
<sc:StrataThink Label="{Binding Label}" Meta="{Binding Meta}"
                IsActive="{Binding IsActive}" IsExpanded="{Binding IsExpanded}"
                ProgressValue="{Binding ProgressValue}" MaxWidth="560">
  <sc:StrataThink.PreviewContent>
    <ItemsControl ItemsSource="{Binding ActivityPreview}" />
  </sc:StrataThink.PreviewContent>
  <sc:StrataThink.Content>
    <ItemsControl ItemsSource="{Binding AllOperations}" />
  </sc:StrataThink.Content>
</sc:StrataThink>
```

## Transcript glass

The transcript controls share the glass of the chat header's pills and follow-up chips, with line
icons and colour reserved for state. The tokens are `Brush.GlassFill`/`GlassFillHover`,
`Brush.GlassRim`/`GlassRimHover`, `Brush.GlassDivider`, `Brush.GlassRowHover`, `Brush.GlassWell`
(recessed details and console output), `Brush.GlassAccentTint` (a chosen answer), and
`Shadow.GlassChip`/`Shadow.GlassCard`; high contrast uses solid fills without shadows. Their fill
and rim transitions use `PremultipliedBrushTransition`: a plain `BrushTransition` from
`Transparent` (white at zero alpha) flashes light grey on the way in and out.

- `StrataThink` is a chip (`Icon` from `StrataIcons`, `Label`, `Meta`) that grows into a card when
  opened or while it previews live work, with the Strata line as its progress. A collapsed chip at
  work carries a feathered Strata line beneath it. `HasError` turns the icon the danger colour once
  the work has settled.
- `StrataAiToolCall` and `StrataTerminalPreview` are rows inside a card: icon, name, detail (a
  command in the console typeface) and a short outcome, all 31px tall. Opening a row shows its
  details or output in a well. `StrataToolDetails` lays out a step's details: parameters written as
  `**Key:** value` lines become an aligned list of fields (anything else stays markdown), and the
  result follows below a divider, as the error when the step failed. It builds its content when first
  measured, so details that stay folded away cost nothing.
- `StrataElapsedText` counts up from `Since` ("8s", "1m 04s") once a second while attached; live
  rows use it for how long each step has been running.
- `StrataTurnSummary` is a quiet fold line whose content hangs from a thin rail; it shows an alert
  icon when something it folds failed.
- `StrataQuestionCard` is a glass card with full-width option rows and an optional free-text field;
  once answered it folds to one line with the answer, which opens back to the whole question and
  its options with the answer marked (`IsExpanded`, `:expanded`). `TouchMode` makes every option, the reply
  field and its buttons 48px targets at the body size (`:touch`).
- `StrataAgentRun.inline` and `StrataTypingIndicator` wear the chip glass. An inline run is one
  31px row (avatar, task, agent) that states its outcome as quiet text with a line icon, with
  `HeaderAction` after it.

## Composer focus and entrance motion

`StrataChatComposer` keeps the thin Stratum gradient under its input, without a gradient border
around the composer. On focus, the line draws from left to right over 400 ms; a contrasting,
feathered highlight then travels for two seconds and stops, leaving the static line until focus
leaves. Refocusing replays the sequence; typing and resizing do not extend it. Motion does not
change layout. The sweep and its pending timers stop on blur, hiding, or detachment. Apply
`Classes="motion-disabled"` to show the static focus line immediately without either animation.
The `glass` composer draws a finer line (1.5 px) feathered at both ends, and no ring: focus keeps the
glass as clear while its rim brightens, its shadow deepens and its top edge catches the light. The
composer stays at full size at rest and while the user writes (`:engaged`: focus in the composer,
or in one of its own menus and lists, which open in the overlay layer); focus never scales it.
Desktop composers give the
text room, 18 px around it (12 px under chips) with 10 px around the toolbar; `Classes="mobile"` keeps
its own touch metrics, and draws the glass composer's fine, feathered line, inset so it fades out before
its pill's curve.

`StrataTheme.Animation.SlideFadeEntrance.Play(host)` gives an attached, visible entrance host
a short rise and fade without animating its layout. Call it only for newly presented content,
not recycled history. The helper owns the host's opacity, render transform and transitions;
use a dedicated host when content already animates those properties.

For content that can contend with loading or streaming work, use
`SlideFadeEntrance.PlayComposited(host)`. Its fade and translation run on the render thread
without changing the logical effective viewport or scroll anchors. The queued start joins
the next composition commit after binding/layout. `StopComposited(host)` cancels it;
hiding, detaching and completion also release the animation. Existing `Play` behavior is unchanged.

## Composer toolbar: +, skills and connectors

The toolbar reads left to right as what a message brings in, then the model and the one action:

- **+** (`PART_AddButton`) opens a glass menu of everything a message can bring in: files
  (`AttachCommand`), the three most recent `AvailableChats` not already chosen, **All chats**, then
  Skills, Agents, Connectors and Project, each shown only when the host offers it. **All chats** and
  **Agents** open their own searchable lists at the + button (`PART_ChatPicker`, `PART_AgentPicker`,
  whose pills are hidden). The agent list offers `AvailableAgents`, leads with the agent answering
  now, and applies a choice like `@` (`AgentName`/`AgentValue`/`AgentGlyph`); choosing the current
  agent again removes it through `AgentRemovedCommand`, like its chip's remove button. Rows that
  have a typing shortcut show its key (`#`, `/`, `@`, `$`); ↑/↓/Home/End walk the rows and Esc closes.
  Every label is a property (`AddFilesLabel`, `AddConnectorsCountFormat`, `AddMenuHint`, …) so hosts
  can localize them. The + button hides when there is nothing to add and on `Classes="mobile"`.
- **Skills** and **Connectors** keep the two most used lists one click away. Both are quiet text
  capsules with line icons; `StrataConnectorPicker.Label` names the connector capsule beside its
  neutral count, and below 600 px wide both shrink to their icons.
- The model picker takes the `quiet` class in the composer: plain text and a line chevron beside
  the send button.
- The send button sends, steers and stops as before. With `QueueCommand` bound, a busy draft can
  wait for the running turn instead: Ctrl+Enter (Cmd+Enter on macOS; Ctrl+Shift+Enter when
  `SendWithEnter` is off) queues it (`QueueRequested`), and right-clicking the send button offers
  steer, queue and stop & send, each with its shortcut. `OffersStopInSendMenu` adds Stop session,
  which stops the turn and keeps the draft, and opens the menu for a busy draft even without
  `QueueCommand`, for hosts such as a phone where the send button is the only way to stop. Without
  either the button has no menu. Menu items show
  their `InputGesture` in the platform's notation (`StrataKeyGestureConverter`). With `CanVoice`, a microphone beside it
  dictates (`VoiceRequested`/`VoiceCommand`); while `IsRecording` the microphone becomes a check that
  finishes dictation and send steps aside. `DictateLabel` and `StopDictatingLabel` name the microphone.
  Touch composers (`Classes="mobile"`) show it as a 48dp glyph; see [Composer dictation](#composer-dictation).
  While Lumi works a gradient ring breathes around the stop button.

Toolbar glyphs are `StrataLineIcon`s: one round-capped stroke on a 24-unit grid in the inherited
foreground, drawn from `StrataIcons`. Each access to a `StrataIcons` geometry parses a new one, so
none is shared across renderers.

## Composer dictation

While `IsRecording`, the voice bar takes the tools' place and the model steps aside: a breathing dot,
the time (or `VoiceStatus`, such as "Starting…"), a `StrataVoiceWaveform` drawing `VoiceLevel`
(0 to 1, set as often as audio arrives) and a discard button that runs `VoiceCancelCommand`
(`CancelDictationLabel` names it). Escape discards too, the microphone's check finishes, and Enter finishes
and sends: the composer sends while recording even before any text arrived, so the host can finish
dictation first and send what was heard. `VoicePreview` shows the words heard so far in quiet text
where they will land, in the empty prompt or under the text already there, newest words in view and
in their own direction.

With `VoiceLanguages`, a pill before the discard button shows `SelectedVoiceLanguage` (each language
shows as its `ToString()`) and opens a menu of them, the chosen one checked, with `MoreVoiceLanguages`
under `MoreVoiceLanguagesLabel`; choosing one sets `SelectedVoiceLanguage` (two-way) and returns to the
prompt. `VoiceLanguageLabel` names the pill.

`HoldToDictate` makes the microphone record the way messaging apps do: pressing it runs `VoiceCommand`
at once, and letting go after a hold (`VoiceHoldDuration`, 350 ms) runs it again to finish, while a quick
tap leaves it recording until the next tap. While it is held (`:voice-holding`) the bar shows
`VoiceHoldHint` ("Slide to cancel") in the waveform's place and hides discard; sliding the microphone
110 px toward the start edge runs `VoiceCancelCommand`. The press keeps gesture recognizers along its
route (a drawer's swipe) out of it, so a slide never becomes anything else. Keyboard and accessibility
activation still start and finish with a click. On touch (`Classes="mobile"`) recording opens the
compact composer to its two rows, so the prompt and the keyboard stay put and the voice bar takes the
toolbar row, and the held microphone swells under the finger.

`StrataVoiceWaveform` also works on its own: rounded bars scroll in from the end edge while
`IsActive`, each the loudest `Level` of its moment, over quiet dots where nothing was heard yet.

## Composer context: skills and chats

`StrataComposerPicker` is a toolbar pill that opens a searchable glass list for choosing context.
The pill shows its `Label` and how many `SelectedItems` are chosen; the list leads with the chosen
items (in the order fixed when it opens), ranks matches as you type, and takes ↑/↓, Enter and Esc.
`ManageLabel`/`ManageCommand` add a footer link, and `CloseOnSelect` suits a pick-one list. The
picker never edits `SelectedItems` itself: it raises `ItemToggled` and its host decides.

`StrataChatComposer` has two. **Skills** offers `AvailableSkills` and fills `SkillItems` (removals
go through `SkillRemovedCommand`; `SkillsManageCommand` adds the footer link). **Chats** offers
`AvailableChats` and edits `ChatItems` directly, reporting removals with `ChatRemoved`;
`ChatsRequestedCommand` runs just before chats are shown so the host can refresh them on demand.
The Chats list has no pill of its own: the + menu opens it, anchored to the + button.
Typing `#` lists matching chats before files. A picker hides while its host offers no list
(`AvailableSkills` or `AvailableChats` is null) and on `Classes="mobile"`; an empty list opens on an
empty state instead. Below 600 px wide the Skills pill shrinks to its icon.

What a message carries (agent, project, skills and chats) shows as chips above the text. On the
desktop a chip keeps no room for its remove button: it ends just after its name and, while the
pointer or the keyboard is on it, widens by the button in 180 ms (at once with `motion-disabled`) to
show it. The chips row breaks its rows by the chips' resting widths and keeps that room free at the
end of each, so a chip widens in place instead of jumping to the next row. Touch chips
(`Classes="mobile"`) always show their remove button.

## Composer paste

The desktop composer's Paste command preserves explicit Markdown clipboard data as-is and
converts HTML/RTF rich text to editable Markdown, including links, emphasis, headings, lists,
code and tables. Native Windows CF_HTML, macOS HTML/RTF and Linux MIME formats are supported.
Source copied from code editors keeps its original whitespace and Markdown rather than converting
syntax-highlighted HTML. Normal-weight Google Docs wrappers do not make the pasted document bold.
Ctrl+Shift+V (Cmd+Shift+V on macOS), or **Paste as plain text** in the input's context menu,
inserts only the clipboard's plain-text representation, bypassing host attachment/context imports.
Lumi's host paste handler shares the `ChatClipboardText` reader after its own formats.
Fonts, colours and other presentation without a Markdown equivalent are not retained.

Set `StrataChatComposer.HighlightsMarkdown="True"` to style the draft as you type or paste.
The built-in text box shows headings, emphasis, strikethrough, inline and fenced code, and
web links. The punctuation and link destinations stay editable. Click to place the caret,
or Ctrl+click (Cmd+click on macOS) to open a link. The input menu opens or copies the
link you right-clicked, or the link at the caret when opened by keyboard. No page or image
is fetched for a draft.

## Composer lists

A new line after a list item in the composer's own text box starts the next one: `- ` and `* ` repeat,
`- [ ] ` starts another open task, and `1. ` or `1) ` counts on, moving the numbers after it up. A new
line on an item left empty ends the list instead. Each is one undo step. A last item still empty when the
message is sent is left out of it. The new-line key is the Enter that doesn't send: Shift+Enter with
`SendWithEnter`, plain Enter without it.

## Mobile composer
`StrataChatComposer` with `Classes="mobile"` supports an optional `IsCompact` presentation.
Set it only for an unfocused, empty draft, then clear it on input focus or when draft content
is present. The layout smoothly unfolds from one row into an editor above the secondary tools;
it does not clip or replace the editor. `LeadingContent` supplies a persistent leading action
such as attachment, alongside the always-available Send/Stop action, which is the desktop's button
in every state: a 38 px disc in a 48 px target. Existing `ToolbarContent` remains the secondary
tools area. Selected context and attachments stay visible in either state.
Mobile context chips use one horizontally scrollable row so extra skills do not crowd the editor.
Keep multiline drafts expanded when focus leaves. Native hosts should release actual input
focus on keyboard dismissal, not merely change this presentation property.
`IsCompact` defaults to `false`. On desktop, only `IsMessaging="True"` composers opt into
the single row with `IsCompact="True"`, retaining the desktop send and stop controls.
The regular desktop composer keeps its expanded layout.

When native editor content cannot sit underneath an overlay, set `IsEditorContentVisible`
to `false`. The composer keeps the host instance and shows the bound draft in its read-only
Avalonia editor instead; restore the property when native input can be presented again.

The transcript in `StrataChatShell` respects the standard attached
`ScrollViewer.VerticalScrollBarVisibility` property. It defaults to `Auto`; use `Hidden`
for a touch canvas without rails while keeping scrolling enabled.

For a virtualized transcript, an `IStrataTranscriptViewport` becomes the scroll presenter's
direct child. Report offsets, extent and the full viewport in DIPs; apply `ChromeInsets`
inside the viewport rather than wrapping the panel in another presenter. The panel owns
compensation when content above the reader changes. Implement `RequestFollow` by invalidating
layout and consulting `IsFollowingTail` at measure time, not by capturing an offset. Lumi
reports actual movement via the internal `OnViewportInput` hook, never compensated offsets.
Use `ScrollGeneration` to abandon stale asynchronous navigation. A physical transcript still
uses the shell's padding and role alignment. During mouse selection, a held pointer scrolls
at the edge of the visible area, past any inner scroller that has reached its boundary.

Both transcript paths use the shell's `:scrolling` state to suppress message hover
effects and tooltip service, including for newly attached rows. The assistant footer remains
interactive and the side tools reserve the same width throughout. Virtualized Markdown
doesn't publish an empty initial presenter. Behind the initial reveal or off screen, the
host may prepare its parsed groups in slices before publishing the row's height. No
additional Markdown dispatcher runs that work. Source text, line height, copying and selection
don't wait for syntax colors; changing the text, language or theme, or detaching the block,
invalidates pending highlighting. On a web page without threads, highlighting runs in short
steps between input and frames. Standalone `StrataCodeBlock` remains synchronous.

Set `ExtendsTranscriptBehindChrome` to run the transcript edge to edge underneath the header
and composer, which then float above it. The scroll content keeps measured margins so it rests
clear of both; a growing header preserves a reader's position, and a growing composer re-pins a
following tail. The scroll-to-bottom button floats above the composer, and both hosts take taps
on their empty space instead of passing them to the transcript beneath. Style the chrome with
`:content-under-header` and `:content-under-composer`, which are set only while scrolled content
is actually behind each host. The default (`false`) keeps the docked desktop layout unchanged.
`ExtendsTranscriptBehindHeader` does the same for the header alone (`:header-overlay`): the
transcript runs under a floating header while the composer stays docked in its own row, for hosts
whose composer keeps its own edge. `ExtendsTranscriptBehindChrome` takes precedence. In either
mode, content brought into view and keyboard pages land clear of the floating chrome, the vertical
scrollbar keeps clear of it too, and hosts that scroll to content by offset can read
`TopChromeInset`.

Set `ShowsTranscriptRail` to replace the transcript's scrollbar with `StrataTranscriptRail`
(`:transcript-rail`): a slim thumb at rest that, hovered, opens into marks for the places a host
supplies through `TranscriptMarksRequested` (raised only while the rail is open; call
`InvalidateTranscriptMarks` when they move), previews the one nearest the pointer beside the rail,
and lands it when clicked: through `TranscriptMarkInvoked` when the host handles it, otherwise by
scrolling it to the reading line, `ReadingLineGap` below a floating header (`ReadingLineInset`).
Hosts whose header frosts the content beneath it set the gap past the frost. Dragging the thumb
previews the place being passed, the wheel over the rail scrolls the transcript, and the rail
stacks above the floating chrome, so a frosted header or composer never covers it. A mark's `Kind`
sets how it reads: a `Message` (something the user said) is a tick previewed as the user's bubble, a
`Card` (something that asked the user, such as a question) a dot previewed as a card (`:card`); an
optional `Label` captions either preview.

`StrataPresence.SplitToIsland(point, followFieldHeight: false)` anchors a companion light
to both coordinates of a floating surface, such as a translucent composer. The existing
one-argument overload keeps desktop side islands level with the main presence field.
Changing `Intensity` also eases an already-anchored companion light to the new brightness
without replaying its split or moving its anchor.

`LifecycleOpacityPulse.IsPaused` is an inherited visual-subtree pause for application
backgrounding. Activity pulses, progress sweeps, typing dots, streaming rails, and opt-in
working presence stop while paused and resume from their existing activity state. Hiding or
detaching an activity indicator also stops its loop; hosts do not need to clear its busy state.
Opacity-pulse cancellation goes through the compositor batch so a status that starts and stops in
one UI update cannot leave an invisible animation driving frames after the status clears.

## Backdrop blur

`StrataBackdropBlur` frosts whatever was drawn beneath its bounds earlier in the frame: a blurred,
optionally saturated copy clipped to `CornerRadius`. It draws no tint or content, so place it
directly under a translucent surface that supplies both. `Fade` (`Top`/`Bottom`) with `FadeLength`
dissolves the frost toward one edge for scroll-edge bands. `HorizontalFadeLength` additionally feathers
both side edges in device-independent pixels (off by default) with the same eased ramp, without an
offscreen opacity mask that would interfere with backdrop sampling. It combines with the vertical fade.
Size a band past the content it covers by its feather, so the feather falls on empty space and content
never shows through it. `SamplesBeyondEdges` also takes in what
lies just around the glass (three blur radii on every side), so content nearing the rim blurs into
it as real glass does instead of the clamped edge stretching it; it suits small floating glass such
as a navigation pill, whose host must not clip it. On a full redraw (including moving sheets),
the glass blurs the captured pixels directly, without copying them into a second surface. It
keeps that unblurred capture and only creates a writable copy when a partial redraw (such as
a caret blink) needs to patch it. Only freshly drawn pixels are copied into that patch. The filter
can sample the whole capture but only produces the pixels the current redraw can replace. The
fade mask is reused while the glass stays in place. Once partial redraws settle, one timer per
render root repaints its glass together to update the frost outside the changed region. Motion in
one window neither repaints another window nor delays its repair. Keep Avalonia's default
single-rectangle clipping: Skia's clip bounds do not identify holes in a disjoint region.
It requires the Skia renderer; elsewhere it draws nothing and the
translucent surface remains the fallback. Disposing a frost makes its owning platform graphics
context current before releasing its GPU textures, so removing the last glass does not retain its
capture until another glass renders. If the renderer does not expose that platform context, or the
context cannot be made current (it was lost, or its OpenGL backend could not bind it), release waits
for a frost rendered under the original context or for Skia to abandon it, rather than issuing an
off-context delete or failing the compositor batch that disposed the frost.

Floating controls can be glass of their own. `StrataGlassButton` is an opt-in button theme
(`Theme="{DynamicResource StrataGlassButton}"`) whose frost, `PART_Backdrop`, is painted before
the surface's tint, rim and shadow, with matching bounds, corner radius and press transform.
The filter never resamples the foreground chrome. Give the button a translucent `Background`.
`StrataChatComposer` exposes a hidden `PART_Backdrop` behind its
surface, the chat shell's scroll-to-bottom button a hidden `PART_ScrollToBottomBackdrop`, and
`StrataTypingIndicator` a hidden `PART_Backdrop` behind its pill (`PART_Surface`), for hosts that
float it over moving content; hosts enable any of them by style. `Classes="glass"` turns the composer's on (14 px, saturation 1.3), under a
translucent surface: the theme's overlay surface at two thirds with a hairline rim, so it stays a shade
above whatever it floats on. The composer does not clip to its bounds, so the card's shadow falls softly past its
rounded corners. Hosts can keep the frost off until content actually runs beneath the composer, for
example by following `StrataChatShell.IsContentUnderComposer`. Plain buttons and the default
composer draw no frost.

## Responsive navigation and sheets

`StrataNavigationDrawer` uses one measured panel for touch tracking, button toggles and interrupted
animations. A closed panel rests hidden in place rather than translated off screen, so its content keeps
the viewport it opens with: a virtualized list in it does not lay all its rows out again each time the
next open begins. `IsModal` defaults to `true`; set it to `false` for a docked layout that should not dim
or block the conversation. A docked host can follow `Progress` to move and resize its conversation
alongside the pane, keeping the released area filled during gestures and button animation.
`CanOpenFromAnywhere` enables chat-area
swipes while preserving vertical scrolling, editable text and consumable horizontal scrolling.
Scrim taps dismiss on release so they do not interrupt a closing swipe. `CompleteMotion()` lands a
settle in progress at its open or closed state at once, for changes the user should not watch slide
(such as switching top-level places); a drag in progress is left to the finger.

`StrataBottomSheet.SheetMargin` insets only the sheet, leaving the scrim edge-to-edge. Include
the host's safe-area and keyboard insets in that margin instead of padding the entire overlay.
The grip and title share a touch-sized drag surface; release either settles back or continues
the exit from the current finger position. `IsPresented` and the bubbling `PresentationChanged`
event keep native overlays behind the sheet until its exit finishes. A zero margin preserves
the edge-attached layout.

## Theme Variants

### Light / Dark Toggle

Set `RequestedThemeVariant` on the `Application`:

```csharp
Application.Current.RequestedThemeVariant = ThemeVariant.Dark;  // or ThemeVariant.Light
```

### High Contrast

```csharp
Application.Current.RequestedThemeVariant = new ThemeVariant("HighContrast", ThemeVariant.Dark);
```

---

## Density Modes

Strata ships two density presets: **Comfortable** (default) and **Compact**.

### Swap density at runtime

Load the desired density dictionary into `Application.Resources`:

```csharp
var uri = isCompact
    ? new Uri("avares://StrataTheme/Tokens/Density.Compact.axaml")
    : new Uri("avares://StrataTheme/Tokens/Density.Comfortable.axaml");

var dict = (ResourceDictionary)AvaloniaXamlLoader.Load(uri);
Application.Current.Resources.MergedDictionaries.Clear();
Application.Current.Resources.MergedDictionaries.Add(dict);
```

Density affects control heights, padding, spacing, and font sizes.

---

## Design Principles

| Principle | Description |
|---|---|
| **Token-driven** | All values come from semantic tokens — no hard-coded values in templates. |
| **Professional readability** | Optimized for data-heavy UIs with clear typographic hierarchy. |
| **Accessible contrast** | Targets WCAG AA+ contrast ratios across all variants. |
| **Distinctive geometry** | Base radius 6 / Interactive 10 / Overlay 14, with accent indicator bars as the Strata signature. |
| **Minimal shadows** | Uses hairline keylines and subtle surface tone shifts instead of drop shadows. |
| **Density-aware** | Two presets (Comfortable / Compact) controlled via token swap. |

---

## Token Reference

### Surface & Background

| Token | Usage |
|---|---|
| `Color.Background` / `Brush.Background` | App background |
| `Color.Surface0` / `Brush.Surface0` | Primary card / panel surface |
| `Color.Surface1` / `Brush.Surface1` | Slightly elevated surface |
| `Color.Surface2` / `Brush.Surface2` | More elevated / header surface |
| `Color.SurfaceOverlay` / `Brush.SurfaceOverlay` | Popup / dialog surface |

### Text

| Token | Usage |
|---|---|
| `Brush.TextPrimary` | Primary body text |
| `Brush.TextSecondary` | Secondary / label text |
| `Brush.TextTertiary` | Hint / caption text |
| `Brush.TextDisabled` | Disabled text |
| `Brush.TextOnAccent` | Text on accent-colored backgrounds |
| `Brush.TextOnDanger` | Text on danger-colored backgrounds |
| `Brush.TextLink` | Hyperlink text |

### Interactive / Accent

| Token | Usage |
|---|---|
| `Brush.AccentDefault` | Primary action button, selected states |
| `Brush.AccentHover` | Pointer-over accent |
| `Brush.AccentPressed` | Pressed accent |
| `Brush.AccentSubtle` | Selected item background |
| `Brush.AccentSubtleHover` | Selected + hovered background |

### Danger

| Token | Usage |
|---|---|
| `Brush.DangerDefault` | Destructive action button |
| `Brush.DangerHover` / `Brush.DangerPressed` | Danger interaction states |
| `Brush.DangerSubtle` | Error background tint |

### Control

| Token | Usage |
|---|---|
| `Brush.ControlDefault` | Button / input rest state |
| `Brush.ControlHover` / `Brush.ControlPressed` | Interaction states |
| `Brush.ControlDisabled` | Disabled control background |

### Subtle (ghost)

| Token | Usage |
|---|---|
| `Brush.SubtleDefault` | Transparent rest state |
| `Brush.SubtleHover` / `Brush.SubtlePressed` | Ghost button hover/press |

### Border

| Token | Usage |
|---|---|
| `Brush.BorderDefault` | Standard control border |
| `Brush.BorderSubtle` | Separator / divider line |
| `Brush.BorderStrong` | Emphasized / hover border |
| `Brush.BorderFocus` | Focus ring |
| `Brush.BorderError` | Validation error border |

### Selection

| Token | Usage |
|---|---|
| `Brush.SelectionBackground` | Text selection background |
| `Brush.SelectionText` | Text selection foreground |

### Typography

| Token | Value (Comfortable) |
|---|---|
| `Font.Family` | Inter / Segoe UI / system sans |
| `Font.FamilyMono` | Cascadia Code / Consolas |
| `Font.SizeCaption` | 11 |
| `Font.SizeBody` | 14 |
| `Font.SizeSubtitle` | 16 |
| `Font.SizeTitle` | 20 |
| `Font.SizeHeadline` | 26 |
| `Font.SizeDisplay` | 34 |

### Geometry

| Token | Value |
|---|---|
| `Radius.Base` | 6 |
| `Radius.Interactive` | 10 |
| `Radius.Overlay` | 14 |
| `Radius.Full` | 9999 (pill) |
| `Stroke.Thin` | 1 |
| `Stroke.Focus` | 2 |
| `Stroke.Button` | 1 (a button's rim; 0 makes an app's buttons flat) |

### Spacing & Sizing

| Token | Comfortable | Compact |
|---|---|---|
| `Size.ControlHeightS` | 28 | 24 |
| `Size.ControlHeightM` | 36 | 30 |
| `Size.ControlHeightL` | 44 | 36 |
| `Padding.Control` | 12,6 | 8,4 |
| `Space.S` | 8 | 6 |
| `Space.M` | 12 | 8 |
| `Space.L` | 16 | 12 |

---

## Styled Controls

- **Window** — background, foreground, base font
- **TextBlock / Label** — base font and color, with `.caption` and `.body-strong`; the demo's `App.axaml` shows the rest of a type scale
- **Button** — variants: default, `.accent`, `.subtle`, `.danger`
- **TextBox** — with watermark, focus ring, error state
- **CheckBox** — with checkmark, indeterminate dash
- **RadioButton** — with dot indicator
- **ToggleSwitch** — property-styled
- **ComboBox** — with styled dropdown popup and items
- **ListBox / ListBoxItem** — with accent selection indicator bar
- **TabControl / TabItem** — with bottom accent strip (Strata signature)
- **Slider** — custom thumb
- **ProgressBar** — rounded indicator
- **ScrollBar** — a slim thumb at rest; with the pointer on the bar a hairline track fades in and the thumb widens; dragging lights it in the accent
- **Menu / ContextMenu / MenuItem** — rounded popup with hover states
- **ToolTip** — compact, bordered
- **DataGrid** — styled headers, rows, selection, gridlines. Its rules are not part of `StrataTheme.axaml`: include
  `avares://StrataTheme/Controls/DataGrid.axaml` where a grid is shown, after Avalonia's own DataGrid theme, so that no
  other control is tested against them
- **Expander** — with rotating chevron
- **Dialog overlay** — a `Border` with the `StrataDialogSurface` theme

### CSS-like classes for Buttons

```xml
<Button Content="Save" Classes="accent" />
<Button Content="Delete" Classes="danger" />
<Button Content="More" Classes="subtle" />
```

A button of your own in the composer's toolbar takes the look of the tools around it (no fill at rest, a
catch of light under the pointer) with `Theme="{StaticResource StrataComposerTool}"`.

`StrataPlainButton` has no face at all: only its content, the keyboard's ring and the press. Base the theme of
a button that appears in one place on it (`BasedOn="{StaticResource StrataPlainButton}"`) rather than styling
a class app-wide, which Avalonia would try on every control the app creates.

A class of your own that hides the hover line, such as a list's rows, can take the button's flat
template instead, which has three parts rather than six:

```xml
<Style Selector="Button.list-row">
  <Setter Property="Template" Value="{StaticResource StrataFlatButton}" />
</Style>
```

### Dialog-style overlay

```xml
<Border Theme="{StaticResource StrataDialogSurface}">
  <StackPanel Spacing="12">
    <TextBlock Classes="body-strong" Text="Confirm" />
    <TextBlock Text="Are you sure?" />
    <Button Classes="accent" Content="OK" />
  </StackPanel>
</Border>
```

### Coming from 0.3.89

Avalonia tries every rule in an app's `Styles` on every control the app creates, so looks that belong to one
control moved into that control's theme. What an app of yours may have used:

| Before | From 0.3.90 |
|---|---|
| `Border` with the class `strata-dialog` | `Theme="{StaticResource StrataDialogSurface}"` |
| `Button` with the class `composer-tool` | `Theme="{StaticResource StrataComposerTool}"` |
| `TextBlock` with the class `body`, `subtitle`, `title`, `headline`, `display`, `secondary`, `tertiary` or `mono`, `Border` with the class `strata-card` | Styles of your own; the demo's `App.axaml` has these to copy |
| `Border` with the class `strata-overlay-scrim` | `Background="{DynamicResource Brush.OverlayScrim}"` |
| DataGrid styles that came with the theme | Include `Controls/DataGrid.axaml` where a grid is shown, as described above |
| `Brush.ComposerCountText` | Removed; nothing used it |
| `StrataCodeBlock.ResolveGrammar(options, registry, language)` | `ResolveGrammar(registry, language)`; the registry knows its languages |
| Styles that reach into a template | `PART_Capsule` became `PART_ChartCapsule` and `PART_TableCapsule` in a chart, `PART_DiagramCapsule` and `PART_SourceCapsule` in a Mermaid diagram. `StrataReadMore`'s button has a `PART_Label` in place of `PART_ContentPresenter`. `ToggleSwitch` has no parts for On and Off texts |

---

## Project Structure

```
src/StrataTheme/
├── StrataTheme.axaml          ← Main entry (single include)
├── StrataTheme.csproj
├── Tokens/
│   ├── Colors.Light.axaml
│   ├── Colors.Dark.axaml
│   ├── Colors.HighContrast.axaml
│   ├── Typography.axaml
│   ├── Geometry.axaml
│   ├── Density.Comfortable.axaml
│   └── Density.Compact.axaml
└── Controls/
    ├── Button.axaml
    ├── CheckBox.axaml
    ├── ComboBox.axaml
    ├── DataGrid.axaml
    ├── Expander.axaml
    ├── ListBox.axaml
    ├── Menu.axaml
    ├── ProgressBar.axaml
    ├── RadioButton.axaml
    ├── ScrollBar.axaml
    ├── Separator.axaml
    ├── Slider.axaml
    ├── TabControl.axaml
    ├── TextBlock.axaml
    ├── TextBox.axaml
    ├── ToggleSwitch.axaml
    ├── ToolTip.axaml
    └── Window.axaml

demo/StrataDemo/
├── App.axaml / App.axaml.cs
├── MainWindow.axaml / MainWindow.axaml.cs
├── MainViewModel.cs
└── Program.cs
```

---

## Running the Demo

```bash
cd demo/StrataDemo
dotnet run
```

The demo shows all styled controls on one page with left navigation, theme toggle (Light/Dark), and density toggle (Comfortable/Compact).

---

## License

MIT
