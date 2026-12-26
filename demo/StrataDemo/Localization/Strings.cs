using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace StrataDemo.Localization;

/// <summary>
/// Provides localized strings with live language switching and FlowDirection awareness.
/// Use <see cref="CreateProxy"/> to get a bindable proxy for XAML.
/// </summary>
public sealed class Strings
{
    public static Strings Instance { get; } = new();

    private CultureInfo _culture = CultureInfo.CurrentUICulture;

    public CultureInfo Culture
    {
        get => _culture;
        set => _culture = value;
    }

    /// <summary>Returns "RightToLeft" for RTL cultures (Hebrew, Arabic), "LeftToRight" otherwise.</summary>
    public string FlowDirection => _culture.TextInfo.IsRightToLeft ? "RightToLeft" : "LeftToRight";

    public bool IsRtl => _culture.TextInfo.IsRightToLeft;

    public string this[string key]
    {
        get
        {
            var lang = _culture.TwoLetterISOLanguageName;
            if (Resources.TryGetValue(lang, out var dict) && dict.TryGetValue(key, out var val))
                return val;
            if (Resources.TryGetValue("en", out var fallback) && fallback.TryGetValue(key, out var fb))
                return fb;
            return $"[{key}]";
        }
    }

    /// <summary>Creates a new proxy with a unique reference so Avalonia re-evaluates all indexer bindings.</summary>
    public StringsProxy CreateProxy() => new(this);

    // ──────────────────────── String tables ────────────────────────

    private static readonly Dictionary<string, Dictionary<string, string>> Resources = new()
    {
        ["en"] = new()
        {
            ["Chat.Share"] = "Share prompt",
            ["ModelPicker.Search"] = "Search models...",
            ["ModelPicker.Reasoning"] = "Reasoning",
            ["ModelPicker.Context"] = "Context",
            ["ModelPicker.NoResults"] = "No models found",
            ["ModelPicker.Models"] = "Models",
            ["ModelPicker.Pinned"] = "Pinned",
            // App chrome
            ["AppTitle"] = "Strata UI – Design System Preview",
            ["DiffViewer"] = "Shared diff viewer",
            ["DiffViewer.Subtitle"] = "Syntax-highlighted source, old/new line numbers, and hunk navigation for desktop and mobile.",
            ["DesignSystem"] = "Design System",
            ["Pages"] = "PAGES",

            // Navigation
            ["Nav.Dashboard"] = "Dashboard",
            ["Nav.FormControls"] = "Form Controls",
            ["Nav.DataGrid"] = "Data Grid",
            ["Nav.Components"] = "Components",
            ["Nav.UxControls"] = "UX Controls",
            ["Nav.AiControls"] = "AI Controls",
            ["Interactive.Title"] = "Native interactive responses",
            ["Interactive.Description"] = "Edit locally, then submit a clear choice. Demo actions show a receipt below; no agent or network is invoked.",
            ["Interactive.Receipt"] = "Demo submission receipt",
            ["Interactive.Form"] = "One form, fewer questions",
            ["Interactive.Checklist"] = "Your progress",
            ["Interactive.Results"] = "Choose and compare",
            ["Interactive.Explorer"] = "Places to stay this weekend",
            ["Interactive.Calculator"] = "Explore a what-if",
            ["Interactive.Steps"] = "Set up your new router",
            ["Interactive.Budget"] = "Plan this month's budget",
            ["Interactive.Loan"] = "Estimate a mortgage",
            ["Interactive.Recipe"] = "Scale the recipe",
            ["Interactive.Quiz"] = "Practice with feedback",
            ["Nav.Settings"] = "Settings",
            ["Nav.ChatExperience"] = "Chat Experience",
            ["Nav.ChatPerformance"] = "Chat Performance",

            // Sidebar toggles
            ["DarkMode"] = "Dark Mode",
            ["Compact"] = "Compact",

            // Dashboard
            ["Dashboard"] = "Dashboard",
            ["Dashboard.Subtitle"] = "System metrics, type hierarchy, and control quality at a glance.",
            ["TotalRevenue"] = "TOTAL REVENUE",
            ["RevenueUp"] = "↑ 12.5% from last month",
            ["ActiveClients"] = "ACTIVE CLIENTS",
            ["NewThisWeek"] = "4 new this week",
            ["Completion"] = "COMPLETION",
            ["TypeScale"] = "Type Scale",
            ["Buttons"] = "Buttons",
            ["Buttons.Subtitle"] = "Action hierarchy: primary, secondary, subtle, and destructive.",
            ["Primary"] = "Primary",
            ["Default"] = "Default",
            ["Subtle"] = "Subtle",
            ["Delete"] = "Delete",
            ["Disabled"] = "Disabled",

            // Forms
            ["FormControls"] = "Form Controls",
            ["FormControls.Subtitle"] = "Inputs, selections, toggles, and progress indicators.",
            ["TextInput"] = "Text Input",
            ["TextInput.Subtitle"] = "Click a field to see the focus indicator.",
            ["NumericInput"] = "Numeric input",
            ["FullName"] = "Full name",
            ["EnterYourName"] = "Enter your name...",
            ["EmailDisabled"] = "Email (disabled)",
            ["DisabledInput"] = "Disabled input",
            ["Selection"] = "Selection",
            ["Selection.Subtitle"] = "Dropdown menus and continuous value sliders.",
            ["Region"] = "Region",
            ["ChooseOption"] = "Choose an option...",
            ["Volume"] = "Volume",
            ["StrataComboBox"] = "StrataComboBox",
            ["StrataComboBox.Subtitle"] = "Enhanced combo box with single-select, multi-select, and search filtering.",
            ["StrataComboBox.Single"] = "Single Select",
            ["StrataComboBox.Multi"] = "Multi Select",
            ["StrataComboBox.MultiPlaceholder"] = "Select items...",
            ["StrataComboBox.Search"] = "Searchable",
            ["StrataComboBox.SearchPlaceholder"] = "Search & select...",
            ["StrataComboBox.SearchWatermark"] = "Type to filter...",
            ["StrataComboBox.SelectAll"] = "Select all",
            ["CheckBox"] = "CheckBox",
            ["CheckBox.Subtitle"] = "Binary and tri-state toggles.",
            ["EnableNotifications"] = "Enable notifications",
            ["AutoSaveDrafts"] = "Auto-save drafts",
            ["Indeterminate"] = "Indeterminate",
            ["RadioButton"] = "RadioButton",
            ["RadioButton.Subtitle"] = "Mutually exclusive single-select.",
            ["Small"] = "Small",
            ["Medium"] = "Medium",
            ["Large"] = "Large",
            ["ToggleSwitch"] = "ToggleSwitch",
            ["ToggleSwitch.Subtitle"] = "On/off switches for boolean settings.",
            ["WiFi"] = "Wi-Fi",
            ["Bluetooth"] = "Bluetooth",
            ["Progress"] = "Progress",
            ["Progress.Subtitle"] = "Track and visualize completion.",

            // DataGrid
            ["DataGrid"] = "DataGrid",
            ["DataGrid.Subtitle"] = "Tabular data with sorting, selection, and resizable columns.",
            ["DataGrid.Markdown"] = "Markdown Columns",
            ["DataGrid.Markdown.Subtitle"] = "Rich inline markdown in cell templates — bold, italic, inline code, and mixed formatting.",

            // Components
            ["Components"] = "Components",
            ["Components.Subtitle"] = "Navigation patterns, disclosure controls, and layered interaction surfaces.",
            ["TabControl"] = "TabControl",
            ["TabControl.Subtitle"] = "Organize content into switchable views.",
            ["Overview"] = "Overview",
            ["Activity"] = "Activity",
            ["Analytics"] = "Analytics",
            ["Expander"] = "Expander",
            ["Expander.Subtitle"] = "Progressive disclosure — reveal details on demand.",
            ["BackdropBlur"] = "Backdrop blur",
            ["BackdropBlur.Subtitle"] = "Frosted glass for chrome that floats over moving content.",
            ["BackdropBlur.ScrollHint"] = "Scroll this list: text and color pass under the bar and are frosted instead of cut off at its edge.",
            ["BackdropBlur.LayerHint"] = "The glass is a leaf control placed beneath a translucent surface, which supplies the tint and content.",
            ["AdvancedSettings"] = "Advanced Settings",
            ["EnableExperimental"] = "Enable experimental features",
            ["VerboseLogging"] = "Verbose logging",
            ["CustomEndpoint"] = "Custom endpoint URL...",
            ["About"] = "About",
            ["ListBox"] = "ListBox",
            ["ListBox.Subtitle"] = "Scrollable single-select item list.",
            ["OverlayPanel"] = "Overlay Panel",
            ["OverlayPanel.Subtitle"] = "Elevated dialog surface for confirmations.",
            ["ConfirmAction"] = "Confirm Action",
            ["ConfirmAction.Body"] = "This action cannot be undone. Are you sure?",
            ["Cancel"] = "Cancel",
            ["Confirm"] = "Confirm",

            // Flyouts
            ["Flyouts"] = "Flyouts",
            ["Flyouts.Subtitle"] = "Lightweight popups anchored to a trigger — for info, confirmation, or quick actions.",
            ["Flyouts.Simple"] = "Info flyout",
            ["Flyouts.ShowInfo"] = "Show Info",
            ["Flyouts.InfoTitle"] = "Quick tip",
            ["Flyouts.InfoBody"] = "Flyouts display contextual content without leaving the current view. They dismiss on outside click.",
            ["Flyouts.Confirm"] = "Confirm flyout",
            ["Flyouts.Delete"] = "Delete Item",
            ["Flyouts.DeleteTitle"] = "Delete this item?",
            ["Flyouts.DeleteBody"] = "This will permanently remove the item and all associated data. This action cannot be undone.",
            ["Flyouts.DeleteConfirm"] = "Yes, Delete",
            ["Flyouts.Menu"] = "Menu flyout",
            ["Flyouts.Actions"] = "Actions ▾",
            ["Flyouts.MenuItem.Edit"] = "Edit",
            ["Flyouts.MenuItem.Duplicate"] = "Duplicate",
            ["Flyouts.MenuItem.Archive"] = "Archive",
            ["Flyouts.MenuItem.Delete"] = "Delete",

            // Context Menus
            ["ContextMenus"] = "Context Menus",
            ["ContextMenus.Subtitle"] = "Right-click surfaces — edit actions, nested submenus, and keyboard shortcuts.",
            ["ContextMenus.Cut"] = "Cut",
            ["ContextMenus.Copy"] = "Copy",
            ["ContextMenus.Paste"] = "Paste",
            ["ContextMenus.SelectAll"] = "Select All",
            ["ContextMenus.EditArea"] = "Edit Area",
            ["ContextMenus.EditHint"] = "Right-click for clipboard actions",
            ["ContextMenus.ViewDetails"] = "View Details",
            ["ContextMenus.Share"] = "Share",
            ["ContextMenus.ShareEmail"] = "Email",
            ["ContextMenus.ShareLink"] = "Copy Link",
            ["ContextMenus.ShareSlack"] = "Slack",
            ["ContextMenus.Rename"] = "Rename",
            ["ContextMenus.MoveTo"] = "Move To",
            ["ContextMenus.Folder.Archive"] = "Archive",
            ["ContextMenus.Folder.Projects"] = "Projects",
            ["ContextMenus.Folder.Starred"] = "Starred",
            ["ContextMenus.Delete"] = "Delete",
            ["ContextMenus.FileCard"] = "File Card",
            ["ContextMenus.FileHint"] = "Right-click for file actions & submenus",

            // Settings
            ["Settings"] = "Settings",
            ["Settings.Subtitle"] = "Appearance, notifications, and regional configuration.",
            ["Appearance"] = "Appearance",
            ["Appearance.Subtitle"] = "Choose your preferred visual style.",
            ["CompactDensity"] = "Compact Density",
            ["Notifications"] = "Notifications",
            ["Notifications.Subtitle"] = "Manage how you receive alerts and updates.",
            ["EnableEmailNotifications"] = "Enable email notifications",
            ["EnablePushNotifications"] = "Enable push notifications",
            ["WeeklyDigest"] = "Weekly digest",
            ["RegionLanguage"] = "Region & Language",
            ["RegionLanguage.Subtitle"] = "Set your locale and display preferences.",
            ["Language"] = "Language",
            ["SelectLanguage"] = "Select language...",
            ["Timezone"] = "Timezone",
            ["SelectTimezone"] = "Select timezone...",

            // Settings descriptions
            ["DarkMode.Desc"] = "Switch between light and dark color schemes",
            ["CompactDensity.Desc"] = "Reduce spacing for information-dense layouts",
            ["EnableEmailNotifications.Desc"] = "Receive updates and alerts via email",
            ["EnablePushNotifications.Desc"] = "Get real-time browser push notifications",
            ["WeeklyDigest.Desc"] = "Receive a weekly summary of activity",
            ["Language.Desc"] = "Set the display language for the interface",
            ["Timezone.Desc"] = "Choose your local timezone for timestamps",

            // Settings – Accessibility group
            ["Accessibility"] = "Accessibility",
            ["Accessibility.Subtitle"] = "Enhance readability and interaction for all users.",
            ["HighContrast"] = "High contrast",
            ["HighContrast.Desc"] = "Increase contrast for better visibility",
            ["ReduceMotion"] = "Reduce motion",
            ["ReduceMotion.Desc"] = "Minimise animations throughout the interface",
            ["FontSize"] = "Font size",
            ["FontSize.Desc"] = "Adjust the base text size for the interface",

            // Settings – Data & Privacy group
            ["DataPrivacy"] = "Data & Privacy",
            ["DataPrivacy.Subtitle"] = "Control telemetry and data sharing preferences.",
            ["SendDiagnostics"] = "Send diagnostics",
            ["SendDiagnostics.Desc"] = "Share crash reports and usage data to improve the product",
            ["PersonalisedAds"] = "Personalised content",
            ["PersonalisedAds.Desc"] = "Allow tailored suggestions based on usage patterns",

            // Settings – Startup group
            ["Startup"] = "Startup",
            ["Startup.Subtitle"] = "Control what happens when the application launches.",
            ["RestoreSession"] = "Restore previous session",
            ["RestoreSession.Desc"] = "Reopen windows and tabs from the last session",
            ["CheckUpdates"] = "Check for updates",
            ["CheckUpdates.Desc"] = "Automatically check for new versions on startup",

            // Settings – Date & Time group
            ["DateTimeFormat"] = "Date & Time",
            ["DateTimeFormat.Subtitle"] = "Configure how dates and times are displayed.",
            ["DateFormat"] = "Date format",
            ["DateFormat.Desc"] = "Choose the format for displaying dates",
            ["Use24Hour"] = "Use 24-hour clock",
            ["Use24Hour.Desc"] = "Display time in 24-hour format instead of AM/PM",

            // Mermaid Diagrams
            ["MermaidDiagrams"] = "Mermaid Diagrams",
            ["MermaidDiagrams.Subtitle"] = "Flowcharts, sequences, state machines, class diagrams, timelines, and quadrant charts rendered from standard Mermaid syntax via StrataMarkdown.",
            ["MermaidDiagrams.Footer"] = "Use ```mermaid fenced blocks with graph/flowchart, sequenceDiagram, stateDiagram-v2, classDiagram, timeline, or quadrantChart syntax. Pie and xychart-beta also supported.",

            // Math formulas
            ["MathFormulas"] = "Math Formulas",
            ["MathFormulas.Subtitle"] = "LaTeX math in text, lists, tables, and equations of its own, drawn natively via StrataMarkdown.",
            ["MathFormulas.Content"] = "The roots of $ax^2 + bx + c = 0$ are $x = \\frac{-b \\pm \\sqrt{b^2 - 4ac}}{2a}$. The area under a bell curve is:\n\n$$\\int_{-\\infty}^{\\infty} e^{-x^2}\\,dx = \\sqrt{\\pi}$$\n\n| **Measure** | **Formula** |\n|---|---|\n| Mean | $\\bar{x} = \\frac{1}{n} \\sum_{i=1}^{n} x_i$ |\n| Variance | $\\sigma^2 = \\frac{1}{n} \\sum_{i=1}^{n} (x_i - \\bar{x})^2$ |\n\n- Prices such as $5 and $20 stay text, and so does `$x$` in code.\n- A command Strata doesn't draw shows its source: $\\unknown{x}$.",
            ["MathFormulas.WideContent"] = "In a narrow column, a long formula such as $a_{1} + a_{2} + a_{3} + a_{4} + a_{5} + a_{6} + a_{7} + a_{8} + a_{9} + a_{10} + a_{11} + a_{12} + a_{13} + a_{14} + a_{15} = 0$ goes on over several lines.",
            ["MathFormulas.Footer"] = "Write $...$ or \\(...\\) within text, and $$...$$, \\[...\\], or a ```math fence for an equation of its own.",

            // RTL chart regression samples
            ["RtlCharts"] = "RTL Chart Regression Samples",
            ["RtlCharts.Subtitle"] = "Hebrew and mixed-direction labels across line, bar, donut, and pie charts.",
            ["RtlCharts.Footer"] = "These samples intentionally stay in Hebrew when the demo UI is English so chart direction regressions are easy to reproduce.",

            // Hebrew RTL markdown samples
            ["MarkdownHebrewSamples"] = "Hebrew RTL Markdown Samples",
            ["MarkdownHebrewSamples.Subtitle"] = "Dedicated Hebrew samples for validating RTL selection, caret placement, inline code, mixed-direction text, and wrapped lines.",
            ["MarkdownHebrewSamples.SelectionTitle"] = "בדיקת בחירת טקסט",
            ["MarkdownHebrewSamples.SelectionContent"] =
                """
                ### פסקת בדיקה
                זהו טקסט בעברית שמיועד לבדוק בחירה מדויקת של טקסט כאשר השורה נשברת, ויש באמצע מילים כמו latency, rollback ו-incident IR-4471.

                > נסו ללחוץ בתחילת שורה, באמצע מילה, ובסוף פסקה כדי לוודא שהסימון מתחיל בדיוק במקום שנבחר.

                1. בחרו מילה קצרה כמו `מדד`
                2. בחרו רצף מעורב עם docs/guide.md ו-09:57
                3. בדקו גם קישור כמו [מסמך רלוונטי](https://example.com/runbook)
                """,
            ["MarkdownHebrewSamples.MixedTitle"] = "דוגמת כיוון מעורב",
            ["MarkdownHebrewSamples.MixedContent"] =
                """
                זהו בלוק נוסף בסגנון צ׳אט כדי לבדוק פסקאות ארוכות יותר עם מזהים באנגלית כמו build-2481, הנתיב api/orders, והגדרה `MaxBatchBytes = 262144`.

                בשורה הבאה יש **טקסט מודגש**, _טקסט נטוי_, ו-~~טקסט מחוק~~ כדי לוודא שגם עם עיצוב inline הסימון נשאר צמוד לאות שנלחצה.

                זרימת עבודה: בקשה → אימות → עיבוד → תשובה.
                רצף אנגלי מוטמע: **Plan → Build → Test → Ship**.

                ולבסוף נוסיף משפט עם כתובת support@example.com ועם הערך `RightToLeft` כדי לבדוק רצפים לועזיים בתוך טקסט עברי רציף.

                `dotnet run --project StrataDemo.csproj` מפעיל את הדוגמה, ו-`Dictionary<string, int>` נשאר רצף אחד.

                English text keeps `inline code` and [source links](https://example.com) aligned inside this RTL surface.

                | פעולה | פקודה |
                | --- | --- |
                | הפעלה | `dotnet run` |
                """,
            ["Markdown.ImagesHint"] = "Local and online images have an expand button. View an image full screen, then press Esc or Close to return.",
            ["MarkdownHebrewSamples.Footer"] = "These samples stay in Hebrew even when the demo UI is English so RTL selection issues are easy to reproduce.",

            // Charts
            ["Chart.Revenue"] = "Revenue Trend",
            ["Chart.Revenue.Subtitle"] = "Monthly revenue with actual vs. forecast comparison.",
            ["Chart.Budget"] = "Department Budget",
            ["Chart.Budget.Subtitle"] = "Year-over-year budget allocation by department.",
            ["Chart.Distribution"] = "Project Distribution",
            ["Chart.Distribution.Subtitle"] = "Resource allocation across project categories.",
            ["Chart.Clients"] = "Client Segments",
            ["Chart.Clients.Subtitle"] = "Client distribution by segment type.",

            // Chat Experience
            ["Chat.User1"] = "Review incident IR-4471 and recommend a mitigation plan.",
            ["Chat.Assistant1"] = "Allocation bursts in the serializer hot path caused GC pause inflation, degrading p95 latency by 340 ms during peak traffic windows.",
            ["Chat.Editing"] = "I'm now comparing against pre-change baselines to isolate regressions introduced by this patch.",
            ["Chat.Markdown"] = "# Suggested fix\nUse a staged rollout and cap payload size for hot serializer paths.\n\n```csharp\npublic static bool ShouldRollback(double p95Ms, double gcPauseMs)\n{\n    if (p95Ms > 250 || gcPauseMs > 80)\n        return true;\n\n    return false;\n}\n```\n\n- Gate rollout at 10%, 50%, 100%\n- Roll back immediately on threshold breach\n\n> **Warning:** The ~~old retry logic~~ has been replaced with _circuit breaker_ pattern.\n\n- [x] Update serializer config\n- [x] Deploy canary build\n- [ ] Monitor for 30 minutes\n- [ ] Approve full rollout",
            ["Chat.InlineCode"] = "The config lives in `appsettings.json` under the `Serializer` section. See the file `HotPathSerializer.cs` for the allocation site, and make sure `MaxBatchBytes` is set before deploying.",
            ["Chat.ToolTitle"] = "Scale worker pool and cap batch payload",
            ["Chat.ToolDesc"] = "Setting batch_max_bytes = 262144 reduces serializer pressure.",
            ["Chat.Streaming"] = "Additionally, I'd recommend setting up an automated alert on the GC pause duration metric\u2026",
            ["Chat.System"] = "Workspace policies loaded. Grounded citations enabled.",
            ["Chat.TypingLabel1"] = "Validating behavior with targeted tests next so findings are evidence-based",
            ["Chat.TypingLabel2"] = "Generating response\u2026",
            ["Chat.TypingPaused"] = "Paused",
            ["Chat.Placeholder1"] = "Ask for follow-up changes",
            ["Chat.Placeholder2"] = "What would you like to know?",
            ["Chat.DictationTitle"] = "Dictation",
            ["Chat.DictationDescription"] = "While dictating, the voice bar takes the tools' place: the time, a live waveform, the language it listens for and discard (Esc). Words still being heard wait in quiet text; the microphone's check finishes, and Enter finishes and sends.",
            ["Chat.DictationPlaceholder"] = "Listening\u2026 speak naturally",
            ["Chat.DictationDraft"] = "Draft the release notes for this week",
            ["Chat.DictationPreview"] = "and mention the faster voice typing",
            ["Chat.DictationToggle"] = "Dictate",
            ["Chat.DictationLanguage"] = "Dictation language",
            ["Chat.DictationMoreLanguages"] = "More languages",
            ["Chat.HoldDictationDescription"] = "On touch (HoldToDictate): hold the microphone to record until you let go, tap it to keep recording until the check, or slide it left to discard.",
            ["Chat.HoldDictationPlaceholder"] = "Message",
            ["Chat.DictationHoldHint"] = "Slide to cancel",
            ["Chat.SuggestionA"] = "Summarize",
            ["Chat.SuggestionB"] = "Root cause",
            ["Chat.SuggestionC"] = "Action items",
            ["Chat.ShellHeader"] = "Incident Assistant",
            ["Chat.ShellSubtitle"] = "workspace / prod",
            ["Chat.Presence"] = "Connected",
            ["Chat.ShellUser"] = "What caused the latency spike?",
            ["Chat.ShellAssistant"] = "GC pause inflation from allocation bursts in the serializer hot path during peak traffic.",
            ["Chat.ShellTyping"] = "Checking deployment logs\u2026",
            ["Chat.Reply"] = "Reply",
            ["Chat.ReplyToSelection"] = "Reply to selection",
            ["Chat.MessageActionsDescription"] = "Assistant actions sit below the answer beside the model: copy, share, reply, edit, retry, or more actions. Hover the time for the full date.",
            ["Chat.TimestampFull"] = "Sunday, October 11, 2026 09:42:00 (+03:00)",
            ["Chat.CopyMessage"] = "Copy message",
            ["Chat.CopySelection"] = "Copy selected text",
            ["Chat.CopyAs"] = "Copy as",
            ["Chat.CopyPlainText"] = "Plain text",
            ["Chat.SelectMessage"] = "Select message",
            ["Chat.CopyMarkdown"] = "Markdown",
            ["Chat.CopyRichText"] = "Rich text",
            ["Chat.CopyTurn"] = "Copy entire response",
            ["Chat.SelectionSample"] = "## One continuous selection\n\nDrag from this **paragraph** through the list and code below. Right-click without losing your selection.\n\n- Copy into a document with formatting\n- Choose Markdown or plain text under Copy as\n\n```csharp\nConsole.WriteLine(\"Hello, Strata!\");\n```\n\nKeep dragging into the next message to select across bubbles.",
            ["Chat.Copied"] = "Copied",
            ["Chat.MoreActions"] = "More actions",
            ["Chat.FollowUp"] = "Follow up\u2026",
            ["Chat.MixedRtlLead"] = "שלום אני adir. זה משפט בדיקה ראשון כדי לוודא שהיישור פועל נכון גם כשיש מילים באנגלית באמצע. עכשיו נוסיף עוד משפט בעברית עם timestamp 09:57 ו-reference לקובץ docs/guide.md.",
            ["Chat.MixedLtrLead"] = "hello I am אדיר. This is the first verification sentence to confirm alignment stays left even when Hebrew appears inline. Next sentence adds more English context with incident IR-4471 and deployment notes.",
            // Approvals
            ["Approvals.ModeHeader"] = "How much can the agent do on its own?",
            ["Approvals.ModeDescription"] = "Applies to this chat right away.",
            ["Approvals.FullAccess"] = "Full access",
            ["Approvals.FullAccessSummary"] = "Acts without asking",
            ["Approvals.AutoReview"] = "Auto-review",
            ["Approvals.AutoReviewSummary"] = "Routine actions run, risky ones wait",
            ["Approvals.AskFirst"] = "Ask first",
            ["Approvals.AskFirstSummary"] = "Asks before it acts",
            ["Approvals.Subtitle"] = "A request that waits for a person: the action, its intent and a reviewer's note, then the choices. Once answered it folds into a one-line receipt.",
            ["Approvals.RunCommand"] = "Run a command",
            ["Approvals.EditFile"] = "Edit a file",
            ["Approvals.UseBrowser"] = "Use your browser",
            ["Approvals.CommandIntention"] = "Clear out installers older than three months",
            ["Approvals.Reviewer"] = "Reviewer:",
            ["Approvals.ReviewerNote"] = "Deletes files in bulk. Worth a look before it runs.",
            ["Approvals.NeedsYou"] = "Needs you",
            ["Approvals.Allow"] = "Allow",
            ["Approvals.Deny"] = "Deny",
            ["Approvals.AllowedByYou"] = "Allowed by you",
            ["Approvals.DeniedByYou"] = "Denied by you",

            ["Think.Working"] = "Working\u2026",
            ["Think.Progress"] = "1/3 done \u00b7 2 running",
            ["Think.ReadFiles"] = "Reading project files",
            ["Think.CheckTests"] = "Checking focused tests",
            ["Think.Details"] = "Full operation details replace the live preview when expanded. Collapse to return to the running activity rows.",

            // Chat Performance
            ["ChatPerf.Title"] = "Chat Performance Lab",
            ["ChatPerf.Subtitle"] = "Automated stress benchmark for chat scrolling and streaming frame-time stability.",
            ["ChatPerf.Presence"] = "Perf Lab",
            ["ChatPerf.ShellTitle"] = "Transcript Stress Harness",
            ["ChatPerf.ShellSubtitle"] = "simple transcript · auto-scroll + streaming",
            ["ChatPerf.Seed"] = "Seed Transcript",
            ["ChatPerf.Run"] = "Run Benchmark",
            ["ChatPerf.Stop"] = "Stop",
            ["ChatPerf.ScenarioTitle"] = "Scenario",
            ["ChatPerf.Scenario"] = "1,200 chat messages + auto-scroll + large markdown streaming payload. Runs two back-to-back stress passes and measures FPS, frame-time p95, worst frame, and slow-frame ratio.",
            ["ChatPerf.ResultsTitle"] = "Results",
            ["ChatPerf.StatusLabel"] = "Status",
            ["ChatPerf.StatusIdle"] = "Idle",
            ["ChatPerf.FirstPassLabel"] = "First Pass",
            ["ChatPerf.SecondPassLabel"] = "Second Pass",
            ["ChatPerf.DeltaLabel"] = "Pass Delta",
            ["ChatPerf.NoResults"] = "No results yet.",
            ["ChatPerf.StatusSeeded"] = "Transcript seeded with many messages. Run benchmark to record two stress passes.",
            ["ChatPerf.StatusRunningFirstPass"] = "Running first stress pass…",
            ["ChatPerf.StatusRunningSecondPass"] = "Running second stress pass…",
            ["ChatPerf.StatusCompleted"] = "Benchmark complete. Review the two passes for steady-state drift under streaming + scroll stress.",
            ["ChatPerf.StatusCancelled"] = "Benchmark canceled.",
        },

        ["he"] = new()
        {
            ["Chat.Share"] = "שיתוף פרומפט",
            ["ModelPicker.Search"] = "חיפוש מודלים...",
            ["ModelPicker.Reasoning"] = "חשיבה",
            ["ModelPicker.Context"] = "הקשר",
            ["ModelPicker.NoResults"] = "לא נמצאו מודלים",
            ["ModelPicker.Models"] = "מודלים",
            ["ModelPicker.Pinned"] = "מוצמדים",
            // App chrome
            ["AppTitle"] = "Strata UI – תצוגה מקדימה של מערכת העיצוב",
            ["DiffViewer"] = "תצוגת שינויים משותפת",
            ["DiffViewer.Subtitle"] = "הדגשת תחביר, מספרי שורות ישנים וחדשים וניווט בין שינויים במחשב ובנייד.",
            ["DesignSystem"] = "מערכת עיצוב",
            ["Pages"] = "עמודים",

            // Navigation
            ["Nav.Dashboard"] = "לוח בקרה",
            ["Nav.FormControls"] = "פקדי טפסים",
            ["Nav.DataGrid"] = "טבלת נתונים",
            ["Nav.Components"] = "רכיבים",
            ["Nav.UxControls"] = "פקדי UX",
            ["Nav.AiControls"] = "פקדי AI",
            ["Interactive.Title"] = "תשובות אינטראקטיביות",
            ["Interactive.Description"] = "ערוך מקומית ואז שלח בחירה ברורה. פעולות ההדגמה מציגות קבלה למטה, ללא סוכן או רשת.",
            ["Interactive.Receipt"] = "קבלת שליחה בהדגמה",
            ["Interactive.Form"] = "טופס אחד, פחות שאלות",
            ["Interactive.Checklist"] = "ההתקדמות שלך",
            ["Interactive.Results"] = "בחירה והשוואה",
            ["Interactive.Explorer"] = "מקומות לינה לסוף השבוע",
            ["Interactive.Calculator"] = "בחינת תרחיש",
            ["Interactive.Steps"] = "התקנת הנתב החדש",
            ["Interactive.Budget"] = "תכנון התקציב החודשי",
            ["Interactive.Loan"] = "הערכת משכנתא",
            ["Interactive.Recipe"] = "התאמת המתכון",
            ["Interactive.Quiz"] = "תרגול עם משוב",
            ["Nav.Settings"] = "הגדרות",
            ["Nav.ChatExperience"] = "חוויית צ׳אט",
            ["Nav.ChatPerformance"] = "ביצועי צ׳אט",

            // Sidebar toggles
            ["DarkMode"] = "מצב כהה",
            ["Compact"] = "צפוף",

            // Dashboard
            ["Dashboard"] = "לוח בקרה",
            ["Dashboard.Subtitle"] = "מדדי מערכת, היררכיית טיפוסים ואיכות פקדים במבט אחד.",
            ["TotalRevenue"] = "הכנסות כוללות",
            ["RevenueUp"] = "↑ 12.5% מהחודש הקודם",
            ["ActiveClients"] = "לקוחות פעילים",
            ["NewThisWeek"] = "4 חדשים השבוע",
            ["Completion"] = "השלמה",
            ["TypeScale"] = "סולם טיפוגרפי",
            ["Buttons"] = "כפתורים",
            ["Buttons.Subtitle"] = "היררכיית פעולות: ראשי, משני, עדין והרסני.",
            ["Primary"] = "ראשי",
            ["Default"] = "ברירת מחדל",
            ["Subtle"] = "עדין",
            ["Delete"] = "מחיקה",
            ["Disabled"] = "מושבת",

            // Forms
            ["FormControls"] = "פקדי טפסים",
            ["FormControls.Subtitle"] = "שדות קלט, בחירות, מתגים ומחווני התקדמות.",
            ["TextInput"] = "קלט טקסט",
            ["TextInput.Subtitle"] = "לחצו על שדה כדי לראות את מחוון המיקוד.",
            ["NumericInput"] = "קלט מספרי",
            ["FullName"] = "שם מלא",
            ["EnterYourName"] = "הזינו את שמכם...",
            ["EmailDisabled"] = "אימייל (מושבת)",
            ["DisabledInput"] = "קלט מושבת",
            ["Selection"] = "בחירה",
            ["Selection.Subtitle"] = "תפריטים נפתחים ומחוונים.",
            ["Region"] = "אזור",
            ["ChooseOption"] = "בחרו אפשרות...",
            ["Volume"] = "עוצמה",
            ["StrataComboBox"] = "StrataComboBox",
            ["StrataComboBox.Subtitle"] = "תיבה משולבת עם בחירה בודדת, מרובה וסינון חיפוש.",
            ["StrataComboBox.Single"] = "בחירה בודדת",
            ["StrataComboBox.Multi"] = "בחירה מרובה",
            ["StrataComboBox.MultiPlaceholder"] = "בחרו פריטים...",
            ["StrataComboBox.Search"] = "ניתן לחיפוש",
            ["StrataComboBox.SearchPlaceholder"] = "חפשו ובחרו...",
            ["StrataComboBox.SearchWatermark"] = "הקלידו לסינון...",
            ["StrataComboBox.SelectAll"] = "בחר הכל",
            ["CheckBox"] = "תיבת סימון",
            ["CheckBox.Subtitle"] = "מתגי דו-מצב ותלת-מצב.",
            ["EnableNotifications"] = "הפעלת התראות",
            ["AutoSaveDrafts"] = "שמירה אוטומטית של טיוטות",
            ["Indeterminate"] = "לא מוגדר",
            ["RadioButton"] = "כפתור בחירה",
            ["RadioButton.Subtitle"] = "בחירה בודדת מתוך קבוצה.",
            ["Small"] = "קטן",
            ["Medium"] = "בינוני",
            ["Large"] = "גדול",
            ["ToggleSwitch"] = "מתג",
            ["ToggleSwitch.Subtitle"] = "מתגי הפעלה/כיבוי להגדרות.",
            ["WiFi"] = "Wi-Fi",
            ["Bluetooth"] = "Bluetooth",
            ["Progress"] = "התקדמות",
            ["Progress.Subtitle"] = "מעקב והמחשת השלמה.",

            // DataGrid
            ["DataGrid"] = "טבלת נתונים",
            ["DataGrid.Subtitle"] = "נתונים טבלאיים עם מיון, בחירה ועמודות ניתנות לשינוי גודל.",
            ["DataGrid.Markdown"] = "עמודות Markdown",
            ["DataGrid.Markdown.Subtitle"] = "Markdown עשיר בתוך תאי טבלה — מודגש, נטוי, קוד משובץ ועיצוב מעורב.",

            // Components
            ["Components"] = "רכיבים",
            ["Components.Subtitle"] = "תבניות ניווט, פקדי חשיפה ומשטחי אינטראקציה שכבתיים.",
            ["TabControl"] = "לשוניות",
            ["TabControl.Subtitle"] = "ארגון תוכן בתצוגות ניתנות למעבר.",
            ["Overview"] = "סקירה",
            ["Activity"] = "פעילות",
            ["Analytics"] = "אנליטיקה",
            ["Expander"] = "מרחיב",
            ["Expander.Subtitle"] = "חשיפה הדרגתית — הצגת פרטים לפי דרישה.",
            ["BackdropBlur"] = "טשטוש רקע",
            ["BackdropBlur.Subtitle"] = "זכוכית חלבית לרכיבים שצפים מעל תוכן בתנועה.",
            ["BackdropBlur.ScrollHint"] = "גללו את הרשימה: טקסט וצבע נעים מתחת לסרגל ומטושטשים במקום להיחתך בקצה שלו.",
            ["BackdropBlur.LayerHint"] = "רכיב הזכוכית ממוקם מתחת למשטח שקוף למחצה שמספק את הגוון ואת התוכן.",
            ["AdvancedSettings"] = "הגדרות מתקדמות",
            ["EnableExperimental"] = "הפעלת תכונות ניסיוניות",
            ["VerboseLogging"] = "רישום מפורט",
            ["CustomEndpoint"] = "כתובת endpoint מותאמת...",
            ["About"] = "אודות",
            ["ListBox"] = "רשימה",
            ["ListBox.Subtitle"] = "רשימת פריטים נגללת עם בחירה בודדת.",
            ["OverlayPanel"] = "חלונית שכבת-על",
            ["OverlayPanel.Subtitle"] = "משטח דו-שיח מורם לאישורים.",
            ["ConfirmAction"] = "אישור פעולה",
            ["ConfirmAction.Body"] = "לא ניתן לבטל פעולה זו. האם להמשיך?",
            ["Cancel"] = "ביטול",
            ["Confirm"] = "אישור",

            // Flyouts
            ["Flyouts"] = "חלוניות קופצות",
            ["Flyouts.Subtitle"] = "חלוניות קלות המעוגנות לפקד — למידע, אישור או פעולות מהירות.",
            ["Flyouts.Simple"] = "חלונית מידע",
            ["Flyouts.ShowInfo"] = "הצג מידע",
            ["Flyouts.InfoTitle"] = "טיפ מהיר",
            ["Flyouts.InfoBody"] = "חלוניות קופצות מציגות תוכן הקשרי ללא עזיבת התצוגה הנוכחית. הן נסגרות בלחיצה חיצונית.",
            ["Flyouts.Confirm"] = "חלונית אישור",
            ["Flyouts.Delete"] = "מחק פריט",
            ["Flyouts.DeleteTitle"] = "למחוק פריט זה?",
            ["Flyouts.DeleteBody"] = "פעולה זו תסיר לצמיתות את הפריט ואת כל הנתונים המשויכים. לא ניתן לבטלה.",
            ["Flyouts.DeleteConfirm"] = "כן, מחק",
            ["Flyouts.Menu"] = "תפריט קופץ",
            ["Flyouts.Actions"] = "פעולות ▾",
            ["Flyouts.MenuItem.Edit"] = "עריכה",
            ["Flyouts.MenuItem.Duplicate"] = "שכפול",
            ["Flyouts.MenuItem.Archive"] = "ארכיון",
            ["Flyouts.MenuItem.Delete"] = "מחיקה",

            // Context Menus
            ["ContextMenus"] = "תפריטי הקשר",
            ["ContextMenus.Subtitle"] = "משטחי לחיצה ימנית — פעולות עריכה, תפריטי משנה וקיצורי מקלדת.",
            ["ContextMenus.Cut"] = "גזור",
            ["ContextMenus.Copy"] = "העתק",
            ["ContextMenus.Paste"] = "הדבק",
            ["ContextMenus.SelectAll"] = "בחר הכל",
            ["ContextMenus.EditArea"] = "אזור עריכה",
            ["ContextMenus.EditHint"] = "לחצו ימני לפעולות לוח",
            ["ContextMenus.ViewDetails"] = "הצג פרטים",
            ["ContextMenus.Share"] = "שתף",
            ["ContextMenus.ShareEmail"] = "דוא״ל",
            ["ContextMenus.ShareLink"] = "העתק קישור",
            ["ContextMenus.ShareSlack"] = "Slack",
            ["ContextMenus.Rename"] = "שנה שם",
            ["ContextMenus.MoveTo"] = "העבר אל",
            ["ContextMenus.Folder.Archive"] = "ארכיון",
            ["ContextMenus.Folder.Projects"] = "פרויקטים",
            ["ContextMenus.Folder.Starred"] = "מסומנים בכוכב",
            ["ContextMenus.Delete"] = "מחיקה",
            ["ContextMenus.FileCard"] = "כרטיס קובץ",
            ["ContextMenus.FileHint"] = "לחצו ימני לפעולות קובץ ותפריטי משנה",

            // Settings
            ["Settings"] = "הגדרות",
            ["Settings.Subtitle"] = "מראה, התראות והגדרות אזוריות.",
            ["Appearance"] = "מראה",
            ["Appearance.Subtitle"] = "בחרו את הסגנון החזותי המועדף.",
            ["CompactDensity"] = "צפיפות גבוהה",
            ["Notifications"] = "התראות",
            ["Notifications.Subtitle"] = "ניהול קבלת עדכונים והתראות.",
            ["EnableEmailNotifications"] = "הפעלת התראות בדוא״ל",
            ["EnablePushNotifications"] = "הפעלת התראות Push",
            ["WeeklyDigest"] = "סיכום שבועי",
            ["RegionLanguage"] = "אזור ושפה",
            ["RegionLanguage.Subtitle"] = "קביעת מיקום ותצוגה.",
            ["Language"] = "שפה",
            ["SelectLanguage"] = "בחרו שפה...",
            ["Timezone"] = "אזור זמן",
            ["SelectTimezone"] = "בחרו אזור זמן...",

            // Settings descriptions
            ["DarkMode.Desc"] = "מעבר בין ערכות צבעים בהירה וכהה",
            ["CompactDensity.Desc"] = "צמצום רווחים לממשקים צפופים",
            ["EnableEmailNotifications.Desc"] = "קבלת עדכונים והתראות בדוא״ל",
            ["EnablePushNotifications.Desc"] = "התראות Push בזמן אמת בדפדפן",
            ["WeeklyDigest.Desc"] = "קבלת סיכום שבועי של הפעילות",
            ["Language.Desc"] = "הגדרת שפת התצוגה של הממשק",
            ["Timezone.Desc"] = "בחירת אזור הזמן המקומי לחותמות זמן",

            // Settings – Accessibility group
            ["Accessibility"] = "נגישות",
            ["Accessibility.Subtitle"] = "שיפור קריאות ואינטראקציה לכלל המשתמשים.",
            ["HighContrast"] = "ניגודיות גבוהה",
            ["HighContrast.Desc"] = "הגברת הניגודיות לנראות טובה יותר",
            ["ReduceMotion"] = "צמצום תנועה",
            ["ReduceMotion.Desc"] = "הפחתת אנימציות בממשק",
            ["FontSize"] = "גודל גופן",
            ["FontSize.Desc"] = "התאמת גודל הטקסט הבסיסי בממשק",

            // Settings – Data & Privacy group
            ["DataPrivacy"] = "נתונים ופרטיות",
            ["DataPrivacy.Subtitle"] = "שליטה בהעדפות טלמטריה ושיתוף נתונים.",
            ["SendDiagnostics"] = "שליחת אבחון",
            ["SendDiagnostics.Desc"] = "שיתוף דוחות קריסה ונתוני שימוש לשיפור המוצר",
            ["PersonalisedAds"] = "תוכן מותאם אישית",
            ["PersonalisedAds.Desc"] = "הצעות מותאמות על פי דפוסי שימוש",

            // Settings – Startup group
            ["Startup"] = "הפעלה",
            ["Startup.Subtitle"] = "שליטה בהתנהגות בעת הפעלת היישום.",
            ["RestoreSession"] = "שחזור הפעלה קודמת",
            ["RestoreSession.Desc"] = "פתיחת חלונות ולשוניות מההפעלה האחרונה",
            ["CheckUpdates"] = "בדיקת עדכונים",
            ["CheckUpdates.Desc"] = "בדיקה אוטומטית של גרסאות חדשות בהפעלה",

            // Settings – Date & Time group
            ["DateTimeFormat"] = "תאריך ושעה",
            ["DateTimeFormat.Subtitle"] = "הגדרת תצוגת תאריכים ושעות.",
            ["DateFormat"] = "תבנית תאריך",
            ["DateFormat.Desc"] = "בחירת התבנית להצגת תאריכים",
            ["Use24Hour"] = "שעון 24 שעות",
            ["Use24Hour.Desc"] = "הצגת שעה בתבנית 24 שעות במקום AM/PM",

            // Mermaid Diagrams
            ["MermaidDiagrams"] = "תרשימי Mermaid",
            ["MermaidDiagrams.Subtitle"] = "תרשימי זרימה, רצפים, מכונות מצב, תרשימי מחלקות, צירי זמן ותרשימי רבעים מתחביר Mermaid סטנדרטי באמצעות StrataMarkdown.",
            ["MermaidDiagrams.Footer"] = "השתמשו בבלוקי ```mermaid עם graph/flowchart, sequenceDiagram, stateDiagram-v2, classDiagram, timeline או quadrantChart. תמיכה גם ב-pie ו-xychart-beta.",

            // Math formulas
            ["MathFormulas"] = "נוסחאות מתמטיות",
            ["MathFormulas.Subtitle"] = "נוסחאות LaTeX בתוך טקסט, רשימות וטבלאות וגם כמשוואות נפרדות, ש-StrataMarkdown מצייר ישירות.",
            ["MathFormulas.Content"] = "השורשים של $ax^2 + bx + c = 0$ הם $x = \\frac{-b \\pm \\sqrt{b^2 - 4ac}}{2a}$. השטח מתחת לעקומת הפעמון הוא:\n\n$$\\int_{-\\infty}^{\\infty} e^{-x^2}\\,dx = \\sqrt{\\pi}$$\n\n| **מדד** | **נוסחה** |\n|---|---|\n| ממוצע | $\\bar{x} = \\frac{1}{n} \\sum_{i=1}^{n} x_i$ |\n| שונות | $\\sigma^2 = \\frac{1}{n} \\sum_{i=1}^{n} (x_i - \\bar{x})^2$ |\n\n- מחירים כמו $5 או $20 נשארים טקסט, וכך גם `$x$` בתוך קוד.\n- פקודה ש-Strata לא מציירת מוצגת כפי שנכתבה: $\\unknown{x}$.",
            ["MathFormulas.WideContent"] = "בעמודה צרה, נוסחה ארוכה כמו $a_{1} + a_{2} + a_{3} + a_{4} + a_{5} + a_{6} + a_{7} + a_{8} + a_{9} + a_{10} + a_{11} + a_{12} + a_{13} + a_{14} + a_{15} = 0$ נמשכת על פני כמה שורות.",
            ["MathFormulas.Footer"] = "כתבו \u2066$...$\u2069 או \u2066\\(...\\)\u2069 בתוך טקסט, ו-\u2066$$...$$\u2069, \u2066\\[...\\]\u2069 או בלוק \u2066```math\u2069 למשוואה נפרדת.",

            // RTL chart regression samples
            ["RtlCharts"] = "דוגמאות רגרסיה לתרשימי RTL",
            ["RtlCharts.Subtitle"] = "תוויות בעברית ובכיווניות מעורבת בתרשימי קו, עמודות, טבעת ועוגה.",
            ["RtlCharts.Footer"] = "הדוגמאות נשארות בעברית גם כאשר ממשק הדמו באנגלית, כדי שיהיה קל לשחזר רגרסיות כיווניות בתרשימים.",

            // Hebrew RTL markdown samples
            ["MarkdownHebrewSamples"] = "דוגמאות Markdown בעברית",
            ["MarkdownHebrewSamples.Subtitle"] = "דוגמאות ייעודיות בעברית לבדיקת בחירת RTL, מיקום סמן, קוד inline, טקסט מעורב ועטיפת שורות.",
            ["MarkdownHebrewSamples.SelectionTitle"] = "בדיקת בחירת טקסט",
            ["MarkdownHebrewSamples.SelectionContent"] =
                """
                ### פסקת בדיקה
                זהו טקסט בעברית שמיועד לבדוק בחירה מדויקת של טקסט כאשר השורה נשברת, ויש באמצע מילים כמו latency, rollback ו-incident IR-4471.

                > נסו ללחוץ בתחילת שורה, באמצע מילה, ובסוף פסקה כדי לוודא שהסימון מתחיל בדיוק במקום שנבחר.

                1. בחרו מילה קצרה כמו `מדד`
                2. בחרו רצף מעורב עם docs/guide.md ו-09:57
                3. בדקו גם קישור כמו [מסמך רלוונטי](https://example.com/runbook)
                """,
            ["MarkdownHebrewSamples.MixedTitle"] = "דוגמת כיוון מעורב",
            ["MarkdownHebrewSamples.MixedContent"] =
                """
                זהו בלוק נוסף בסגנון צ׳אט כדי לבדוק פסקאות ארוכות יותר עם מזהים באנגלית כמו build-2481, הנתיב api/orders, והגדרה `MaxBatchBytes = 262144`.

                בשורה הבאה יש **טקסט מודגש**, _טקסט נטוי_, ו-~~טקסט מחוק~~ כדי לוודא שגם עם עיצוב inline הסימון נשאר צמוד לאות שנלחצה.

                זרימת עבודה: בקשה → אימות → עיבוד → תשובה.
                רצף אנגלי מוטמע: **Plan → Build → Test → Ship**.

                ולבסוף נוסיף משפט עם כתובת support@example.com ועם הערך `RightToLeft` כדי לבדוק רצפים לועזיים בתוך טקסט עברי רציף.

                `dotnet run --project StrataDemo.csproj` מפעיל את הדוגמה, ו-`Dictionary<string, int>` נשאר רצף אחד.

                English text keeps `inline code` and [source links](https://example.com) aligned inside this RTL surface.

                | פעולה | פקודה |
                | --- | --- |
                | הפעלה | `dotnet run` |
                """,
            ["Markdown.ImagesHint"] = "לתמונות מקומיות ומקוונות יש כפתור הרחבה. הציגו תמונה במסך מלא, ואז לחצו על Esc או סגירה כדי לחזור.",
            ["MarkdownHebrewSamples.Footer"] = "הדוגמאות נשארות בעברית גם כאשר ממשק הדמו באנגלית, כדי שיהיה קל לשחזר בעיות בחירה ב-RTL.",

            // Charts
            ["Chart.Revenue"] = "מגמת הכנסות",
            ["Chart.Revenue.Subtitle"] = "הכנסות חודשיות עם השוואה לתחזית.",
            ["Chart.Budget"] = "תקציב מחלקות",
            ["Chart.Budget.Subtitle"] = "הקצאת תקציב שנתית לפי מחלקה.",
            ["Chart.Distribution"] = "חלוקת פרויקטים",
            ["Chart.Distribution.Subtitle"] = "הקצאת משאבים בין קטגוריות פרויקטים.",
            ["Chart.Clients"] = "פלחי לקוחות",
            ["Chart.Clients.Subtitle"] = "התפלגות לקוחות לפי סוג פלח.",

            // Chat Experience
            ["Chat.User1"] = "בדוק את תקלה IR-4471 והמלץ על תוכנית מיטיגציה.",
            ["Chat.Assistant1"] = "פרצי הקצאות זיכרון במסלול החם של הסריאליזר גרמו להשהיות GC ממושכות, שהובילו לירידה של 340 מ״ש בזמן התגובה באחוזון ה-95 בחלונות התנועה השיאית.",
            ["Chat.Editing"] = "אני משווה כעת מול קווי בסיס קודמים כדי לזהות רגרסיות שנגרמו מתיקון זה.",
            ["Chat.Markdown"] = "# תיקון מוצע\nהשתמשו בפריסה הדרגתית והגבילו את גודל המטען עבור נתיבי סריאליזר חמים.\n\n```csharp\npublic static bool ShouldRollback(double p95Ms, double gcPauseMs)\n{\n    if (p95Ms > 250 || gcPauseMs > 80)\n        return true;\n\n    return false;\n}\n```\n\n- שלב ראשון: פריסה ל-10%\n- שלב שני: פריסה ל-50%, שלב שלישי: פריסה ל-100%\n- חזרה לאחור מיידית בחריגת סף\n\n> **אזהרה:** ~~לוגיקת הניסיון מחדש הישנה~~ הוחלפה ב-_circuit breaker_.\n\n- [x] עדכון הגדרות סריאליזר\n- [x] פריסת גרסת קנרי\n- [ ] ניטור למשך 30 דקות\n- [ ] אישור פריסה מלאה",
            ["Chat.InlineCode"] = "הקונפיגורציה נמצאת ב-`appsettings.json` תחת המקטע `Serializer`. ראו את הקובץ `HotPathSerializer.cs` לזיהוי מוקד ההקצאות, וודאו ש-`MaxBatchBytes` מוגדר לפני הפריסה.",
            ["Chat.ToolTitle"] = "הגדלת מאגר Workers והגבלת גודל מטען",
            ["Chat.ToolDesc"] = "הגדרת batch_max_bytes = 262144 מפחיתה את הלחץ על הסריאליזר.",
            ["Chat.Streaming"] = "בנוסף, הייתי ממליץ להגדיר התראה אוטומטית על מדד זמן השהיית ה-GC\u2026",
            ["Chat.System"] = "מדיניות מרחב העבודה נטענה. ציטוטים מבוססים הופעלו.",
            ["Chat.TypingLabel1"] = "מאמת התנהגות עם בדיקות ממוקדות כדי שהממצאים יהיו מבוססי ראיות",
            ["Chat.TypingLabel2"] = "מייצר תשובה\u2026",
            ["Chat.TypingPaused"] = "מושהה",
            ["Chat.Placeholder1"] = "בקשו שינויים נוספים",
            ["Chat.Placeholder2"] = "מה תרצו לדעת?",
            ["Chat.DictationTitle"] = "הכתבה",
            ["Chat.DictationDescription"] = "בזמן הכתבה, סרגל הקול תופס את מקום הכלים: הזמן, גל קול חי, השפה שאליה הוא מקשיב וביטול (Esc). מילים שעדיין נשמעות ממתינות בטקסט שקט; ה־✓ של המיקרופון מסיים, ו־Enter מסיים ושולח.",
            ["Chat.DictationPlaceholder"] = "מקשיב\u2026 פשוט לדבר",
            ["Chat.DictationDraft"] = "נסח את הערות השחרור של השבוע",
            ["Chat.DictationPreview"] = "וציין את ההקלדה הקולית המהירה יותר",
            ["Chat.DictationToggle"] = "הכתבה",
            ["Chat.DictationLanguage"] = "שפת ההכתבה",
            ["Chat.DictationMoreLanguages"] = "שפות נוספות",
            ["Chat.HoldDictationDescription"] = "במגע (HoldToDictate): להחזיק את המיקרופון כדי להקליט עד שמשחררים, להקיש כדי להמשיך להקליט עד ה־✓, או להחליק שמאלה כדי לבטל.",
            ["Chat.HoldDictationPlaceholder"] = "הודעה",
            ["Chat.DictationHoldHint"] = "החלקה לביטול",
            ["Chat.SuggestionA"] = "סכם",
            ["Chat.SuggestionB"] = "סיבת שורש",
            ["Chat.SuggestionC"] = "פעולות נדרשות",
            ["Chat.ShellHeader"] = "עוזר תקלות",
            ["Chat.ShellSubtitle"] = "סביבת עבודה / ייצור",
            ["Chat.Presence"] = "מחובר",
            ["Chat.ShellUser"] = "מה גרם לעלייה החדה בזמן התגובה?",
            ["Chat.ShellAssistant"] = "השהיות GC ממושכות עקב פרצי הקצאות זיכרון במסלול החם של הסריאליזר בשעות השיא.",
            ["Chat.ShellTyping"] = "בודק יומני פריסה\u2026",
            ["Chat.Reply"] = "השב",
            ["Chat.ReplyToSelection"] = "השב לטקסט שנבחר",
            ["Chat.MessageActionsDescription"] = "פעולות העוזר נמצאות מתחת לתשובה, ליד שם המודל: העתקה, שיתוף, תגובה, עריכה או פעולות נוספות. רחפו מעל השעה לתאריך המלא.",
            ["Chat.TimestampFull"] = "יום ראשון, 11 באוקטובר 2026 09:42:00 (+03:00)",
            ["Chat.CopyMessage"] = "העתק הודעה",
            ["Chat.CopySelection"] = "העתק את הטקסט שנבחר",
            ["Chat.CopyAs"] = "העתק בתור",
            ["Chat.CopyPlainText"] = "טקסט רגיל",
            ["Chat.SelectMessage"] = "בחר הודעה",
            ["Chat.CopyMarkdown"] = "Markdown",
            ["Chat.CopyRichText"] = "טקסט מעוצב",
            ["Chat.SelectionSample"] = "## בחירה רציפה אחת\n\nגרור מה**פסקה** הזאת דרך הרשימה והקוד שמתחתיה. לחיצה ימנית שומרת על הבחירה.\n\n- העתק למסמך עם העיצוב\n- בחר Markdown או טקסט רגיל בתפריט ההעתקה\n\n```csharp\nConsole.WriteLine(\"Hello, Strata!\");\n```\n\nאפשר להמשיך לגרור גם אל ההודעה הבאה.",
            ["Chat.CopyTurn"] = "העתק את כל תגובת העוזר",
            ["Chat.Copied"] = "הועתק",
            ["Chat.MoreActions"] = "פעולות נוספות",
            ["Chat.FollowUp"] = "שאלת המשך\u2026",
            ["Chat.MixedRtlLead"] = "שלום אני adir. זה משפט בדיקה ראשון כדי לוודא שהיישור פועל נכון גם כשיש מילים באנגלית באמצע. עכשיו נוסיף עוד משפט בעברית עם timestamp 09:57 ו-reference לקובץ docs/guide.md.",
            ["Chat.MixedLtrLead"] = "hello I am אדיר. This is the first verification sentence to confirm alignment stays left even when Hebrew appears inline. Next sentence adds more English context with incident IR-4471 and deployment notes.",
            // Approvals
            ["Approvals.ModeHeader"] = "כמה הסוכן יכול לעשות בעצמו?",
            ["Approvals.ModeDescription"] = "חל על הצ'אט הזה מיד.",
            ["Approvals.FullAccess"] = "גישה מלאה",
            ["Approvals.FullAccessSummary"] = "פועל בלי לשאול",
            ["Approvals.AutoReview"] = "בדיקה אוטומטית",
            ["Approvals.AutoReviewSummary"] = "פעולות שגרתיות רצות, מסוכנות ממתינות",
            ["Approvals.AskFirst"] = "לשאול קודם",
            ["Approvals.AskFirstSummary"] = "שואל לפני שהוא פועל",
            ["Approvals.Subtitle"] = "בקשה שממתינה לאדם: הפעולה, הכוונה שלה והערת הבודק, ואז האפשרויות. אחרי המענה היא מתקפלת לשורת אישור אחת.",
            ["Approvals.RunCommand"] = "הרצת פקודה",
            ["Approvals.EditFile"] = "עריכת קובץ",
            ["Approvals.UseBrowser"] = "שימוש בדפדפן",
            ["Approvals.CommandIntention"] = "מחיקת מתקינים בני יותר משלושה חודשים",
            ["Approvals.Reviewer"] = "הבודק:",
            ["Approvals.ReviewerNote"] = "מוחק קבצים בכמות גדולה. כדאי להציץ לפני שזה רץ.",
            ["Approvals.NeedsYou"] = "ממתין לך",
            ["Approvals.Allow"] = "לאשר",
            ["Approvals.Deny"] = "לדחות",
            ["Approvals.AllowedByYou"] = "אושר על ידך",
            ["Approvals.DeniedByYou"] = "נדחה על ידך",

            // Chat Performance
            ["Think.Working"] = "עובד\u2026",
            ["Think.Progress"] = "1/3 הושלמו \u00b7 2 בריצה",
            ["Think.ReadFiles"] = "קורא את קובצי הפרויקט",
            ["Think.CheckTests"] = "בודק את הבדיקות הממוקדות",
            ["Think.Details"] = "פרטי הפעולות המלאים מחליפים את התצוגה המקדימה בעת הרחבה. צמצמו כדי לחזור לשורות הפעילות.",

            ["ChatPerf.Title"] = "מעבדת ביצועי צ׳אט",
            ["ChatPerf.Subtitle"] = "בדיקת עומס אוטומטית לגלילה וסטרימינג בצ׳אט עם יציבות זמני פריים.",
            ["ChatPerf.Presence"] = "מעבדת ביצועים",
            ["ChatPerf.ShellTitle"] = "רתמת עומס לטרנסקריפט",
            ["ChatPerf.ShellSubtitle"] = "טרנסקריפט פשוט · גלילה אוטומטית + סטרימינג",
            ["ChatPerf.Seed"] = "טעינת טרנסקריפט",
            ["ChatPerf.Run"] = "הרצת בנצ׳מרק",
            ["ChatPerf.Stop"] = "עצור",
            ["ChatPerf.ScenarioTitle"] = "תרחיש",
            ["ChatPerf.Scenario"] = "1,200 הודעות צ׳אט + גלילה אוטומטית + מטען Markdown גדול בסטרימינג. מורצות שתי מדידות עומס רצופות ונמדדים FPS, זמן פריים p95, פריים גרוע ביותר ושיעור פריימים איטיים.",
            ["ChatPerf.ResultsTitle"] = "תוצאות",
            ["ChatPerf.StatusLabel"] = "סטטוס",
            ["ChatPerf.StatusIdle"] = "ממתין",
            ["ChatPerf.FirstPassLabel"] = "מעבר ראשון",
            ["ChatPerf.SecondPassLabel"] = "מעבר שני",
            ["ChatPerf.DeltaLabel"] = "פער בין המעברים",
            ["ChatPerf.NoResults"] = "אין תוצאות עדיין.",
            ["ChatPerf.StatusSeeded"] = "הטרנסקריפט נטען עם הרבה הודעות. הריצו בנצ׳מרק לשתי מדידות עומס רצופות.",
            ["ChatPerf.StatusRunningFirstPass"] = "מריץ מדידת עומס ראשונה…",
            ["ChatPerf.StatusRunningSecondPass"] = "מריץ מדידת עומס שנייה…",
            ["ChatPerf.StatusCompleted"] = "הבנצ׳מרק הושלם. בחנו את שני המעברים כדי לזהות סטייה במצב יציב תחת סטרימינג + גלילה.",
            ["ChatPerf.StatusCancelled"] = "הבנצ׳מרק בוטל.",
        }
    };
}

/// <summary>
/// Lightweight proxy that wraps <see cref="Strings"/> with a new object reference
/// so Avalonia's binding system re-evaluates all <c>{Binding Strings[Key]}</c> paths.
/// </summary>
public sealed class StringsProxy
{
    private readonly Strings _inner;
    internal StringsProxy(Strings inner) => _inner = inner;

    public string this[string key] => _inner[key];
    public string FlowDirection => _inner.FlowDirection;
    public bool IsRtl => _inner.IsRtl;
}
