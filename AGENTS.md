# AGENTS.md

Repository operating manual for coding agents in Strata.

## 1) Mission

- Maintain a production-grade Avalonia theme library (`StrataTheme`) and a reliable demo app (`StrataDemo`).
- Prefer minimal, surgical changes with strong visual consistency.
- Keep agent output immediately runnable: compile, demo-run when UI changes, package when version changes.

## 2) First-Contact Startup (empty-state workflow)

When starting from zero context, do this in order:

1. Read `README.md` for package usage and token vocabulary.
2. Read `src/StrataTheme/StrataTheme.axaml` to understand style include graph.
3. Inspect related control pair in `src/StrataTheme/Controls/` (`.cs` + `.axaml`).
4. Inspect demo usage in `demo/StrataDemo/MainWindow.axaml`.
5. Build (`dotnet build`) before editing if repo state is unknown.

## 3) Repo Map

- `src/StrataTheme`
	- `Controls/*.cs`: behavior, state, pseudo-classes, routed events.
	- `Controls/*.axaml`: templates, visual states, transitions.
	- `Tokens/*.axaml`: semantic design tokens and theme variants.
	- `StrataTheme.axaml`: central include list (must include new control styles).
	- `StrataTheme.csproj`: package metadata and version.
- `demo/StrataDemo`
	- `MainWindow.axaml`: showcase pages and usage examples.
	- `MainWindow.axaml.cs`: interaction wiring/demo logic.
	- `MainViewModel.cs`: demo state and localization bindings.
	- `Localization/Strings.cs`: user-facing localized strings + RTL flow support.

## 4) Hard Constraints

- Do not use WPF-only attributes such as `TemplatePartAttribute` or `PseudoClassesAttribute`.
- Document template parts and pseudo-classes in XML docs (`<remarks>`), not via unsupported attributes.
- Use concise, readable C# with clear names. Avoid one-letter variable names.
- Avoid hard-coded colors/metrics when token exists (`Brush.*`, `Radius.*`, `Stroke.*`, `Font.*`, `Size.*`, `Space.*`).
- Keep controls keyboard-accessible (`Enter`, `Space`, `Escape` as relevant).
- Keep public APIs stable unless user explicitly requests breaking changes.
- Preserve existing style language and component architecture.
- Prefer fixing root cause over patching symptoms.
- Avoid unrelated refactors.

## 5) Control Authoring Playbook

For a new custom control, complete all steps:

1. Add behavior file: `src/StrataTheme/Controls/<ControlName>.cs`.
2. Add template/style file: `src/StrataTheme/Controls/<ControlName>.axaml`, with the whole look in the control's `ControlTheme` (see "Where a style goes" below).
3. Register style include in `src/StrataTheme/StrataTheme.axaml`.
4. Add demo usage block in `demo/StrataDemo/MainWindow.axaml`.
5. Add XML docs for public class/properties/events (including template parts and pseudo-classes in remarks).
6. Validate with build and demo run.

Expected behavior standards:

- Use `StyledProperty` / `DirectProperty` / routed events for state and actions.
- Set pseudo-classes in code-behind (`PseudoClasses.Set(...)`).
- Add focus-visible treatment in AXAML.
- Use subtle transitions; avoid heavy keyframe usage when transitions suffice.

### Where a style goes

Avalonia tries every rule of the app, of the window and of each element above a control on every control it creates, and keeps nothing from one control to the next. That is about 0.1 µs per rule and control on a fast PC, and several times as much in a browser or on a phone. So what counts is how many rules stand above how many controls. A control's own `ControlTheme` is tried on that control alone.

| What it styles | Where it goes |
|---|---|
| A control: its look, states (`^:pointerover`), variants (`^.accent`) and parts (`^ /template/ Border#PART_Surface`) | Its `ControlTheme` |
| Plain controls that share a look in a few places | A `ControlTheme` with a key, set with `Theme="{StaticResource …}"`, or with `PieceTheme("…")` on what a control builds in code. Base a button's on `StrataPlainButton` |
| Words and icons inside a button | No rule: they take the button's font and color, a `TextBlock` once it has `Theme="{StaticResource StrataPlainText}"` |
| Other content, which no theme reaches | The `Styles` of the element around it. For a look many elements have, a small type with a theme of its own (`MarkdownBorder`) |
| A size or color that a host may want otherwise | A token (`Stroke.Button`), which a host can set for the whole app or for one part of a page |
| Text, windows and popups | App-wide. `AppWideStyleTests` lists these few and fails when one is added |

In the rules that remain:

- Ask for the parent, `Border.row > TextBlock`, rather than any ancestor. With a blank, every `TextBlock` listens to each `Border` above it for as long as it lives, and the rule also reaches the tooltips and flyouts opened from in there.
- A class on a common type (`Border.row`) makes an object for every `Border` below the rule, with the class or without it.

Moving a rule changes what it wins over. From strongest to weakest:

1. A value set where the control is used.
2. Rules with a class, a pseudo-class or a property in the selector: those of the app, the window and the elements above, then those of the outer control's theme (`/template/`), then those of the control's own theme.
3. What a template sets on its own parts.
4. Rules with only types and names, in the same order, and last a theme's plain setters.

Between equals the element nearest the control wins, then the later rule. Two apps that include the same files in a different order can therefore look different. And a value that a theme's states or a derived theme should change belongs in a rule of the theme, not in its template.

Five more traps:

- A value written in a template with `{DynamicResource}` counts as set by the template (3), not where the control is used (1), and that includes the `DataTemplate` of a list. A class rule beat it. Once the rule becomes a theme, such a value shows for the first time; once a part moves into a template, such a value stops showing. Look for both after a move.
- In a comma list, an alternative without a class or a state makes the whole rule as weak as it is: `Button#Save, Button#Save:pointerover` never beats a theme's hover. Write the states as rules of their own.
- A brush written inside a theme's nested rule with a dynamic color comes out without that color. Give the brush a key and use it with `DynamicResource`.
- A control with its own template clips its shadow unless its theme sets `ClipToBounds` to `False`.
- `Flyout.Hide()` takes the card off its page while it still fades out. The next time it opens it has its themes but none of the page's rules, so keep a card's looks in themes.

Check a moved rule in every theme variant: at rest, under the pointer, pressed, focused and disabled.

## 6) Localization + RTL Playbook (demo)

- All user-facing shell/demo text should come from localization source (`demo/StrataDemo/Localization/Strings.cs`).
- Keep bindings compatible with live language switching.
- For layout-sensitive additions, verify RTL behavior (alignment, spacing, icon/text order where applicable).
- If adding new user-facing text, add both EN + HE keys.

## 7) Animation & Avalonia Gotchas

- Prefer `TransformOperationsTransition` for transform animation.
- Do not rely on unsupported keyframe animation targets (e.g., some `RenderTransform` keyframe scenarios can fail at runtime).
- If build fails with locked `StrataDemo.exe`, stop running demo process and rebuild.
- Forgetting to register new control AXAML in `StrataTheme.axaml`.
- Rules for one control among the app-wide styles, which every control of every app then pays for: see "Where a style goes". Classes that a host puts on its own content, such as a sheet's `sheet-item`, have no control of ours around them and stay app-wide.
- Adding user-facing demo text without localization keys.

## 8) Strata Design Principles

Strata is not just a set of styles. It is a system with visual and behavioral rules that should remain coherent across all controls and pages.

### A) Token-first, never value-first

- Every visual choice should come from semantic tokens first.
- Use direct literals only when no token exists and the value is intentionally one-off.
- If a value repeats, add/extend a token rather than duplicating literals.

### B) Professional readability over decorative styling

- Prioritize legibility for dense, enterprise-like UIs.
- Maintain clear hierarchy: display/headline/title/subtitle/body/caption.
- Avoid visual noise (extra shadows, unnecessary borders, flashy gradients).

### C) Layered surfaces with restrained contrast

- Differentiate surfaces primarily through tone and keylines, not heavy elevation.
- Preserve the Surface0/1/2 and BorderSubtle/Default rhythm.
- Keep cards/panels visually calm so data and actions remain primary.

### D) Signature geometry and spacing consistency

- Respect existing corner-radius language (base vs interactive vs overlay).
- Keep spacing on the existing scale (`Space.*`, `Padding.*`, `Size.*`).
- Do not invent ad-hoc spacing patterns in isolated controls.

### E) Motion should communicate state, not decorate

- Motion must explain interaction/state changes (expand, select, stream, progress).
- Keep durations short and easing smooth; avoid theatrical movement.
- Prefer transitions and composition-safe animations over complex keyframe choreography.

### F) Accessibility is a baseline, not an enhancement

- Ensure keyboard parity for pointer interactions.
- Provide visible focus states for all interactive controls.
- Preserve contrast quality across Light/Dark/HighContrast variants.
- Do not hide critical status solely in color; include text/state affordances when needed.

### G) Composable controls and stable APIs

- New controls should be composable in host layouts and templates.
- Expose state through dependency properties and routed events.
- Avoid breaking public API shape unless explicitly requested.

### H) Localization and RTL readiness by default

- User-facing demo shell text should be localizable.
- New layout patterns should tolerate both LTR and RTL flow direction.
- Avoid hard assumptions about icon/text order where direction matters.

### I) Demo quality should reflect package quality

- Demo blocks are product examples, not throwaway snippets.
- New controls should be demonstrated in realistic and edge-case states.
- Keep demo content aligned with intended real-world usage.

### J) What to avoid

- Random visual experiments that deviate from Strata language.
- Hard-coded colors when semantic brushes exist.
- Control-specific hacks that bypass tokens/state model.
- Over-animation that competes with content.

## 9) Validation Checklist

Run based on scope:

- Always: `dotnet build`
- Any UI/theme/control change: `dotnet run --project demo/StrataDemo/StrataDemo.csproj`
- Package/version change: `dotnet pack src/StrataTheme/StrataTheme.csproj -c Release -o ./nupkg`

Do not mark complete until required validation passes.

## 10) UI Testing with Avalonia MCP

Strata has an Avalonia MCP server configured in `.vscode/mcp.json`. This gives you live access to the running demo app — you can see the UI, click buttons, type text, inspect controls, check bindings, and take screenshots. **Use it.**

**Every time you make a UI or control change, you must test it with the MCP tools.** Don't just build and hope it works — run the demo, poke at it, and confirm your changes look and behave correctly.

### Workflow

1. Run `dotnet tool restore` once to ensure the CLI tool is available
2. Start the demo: `dotnet run --project demo/StrataDemo/StrataDemo.csproj`
3. Use the MCP tools to verify your work

### What to test and how

- **Did your control actually render?** Use `find_control` to search by name (`#MyControl`) or type (`Button`). If it's not found, something is wrong.
- **Are properties set correctly?** Use `get_control_properties` to check values, visibility, enabled state, dimensions — anything you set in XAML or code-behind.
- **Do bindings work?** Use `get_data_context` to check ViewModel state, and `get_binding_errors` to catch broken bindings. Binding errors are silent failures — always check.
- **Does interaction work?** Use `click_control` to press buttons, `input_text` to type into text fields, `set_property` to change values at runtime. Verify the app responds correctly.
- **Does it look right?** Use `take_screenshot` to capture the window or a specific control. Check layout, alignment, and visual appearance.
- **Is the tree structure correct?** Use `get_visual_tree` or `get_logical_tree` to verify parent-child relationships and nesting.
- **What's focused?** Use `get_focused_element` to check focus behavior after interactions.
- **Styles applied?** Use `get_applied_styles` to inspect CSS classes, pseudo-classes, and style setters on a control.

### Control identifiers

Many tools take a `controlId` parameter. Three formats work:
- `#Name` — matches by `Name` property (e.g., `#SendButton`)
- `TypeName` — first control of that type (e.g., `TextBox`)
- `TypeName[n]` — nth control of that type, 0-indexed (e.g., `Button[2]`)

### When to use it

- After adding or modifying any XAML or code-behind UI code
- After changing data bindings or ViewModel properties that affect the UI
- After styling changes — verify pseudo-classes and setters apply
- When debugging layout issues — inspect bounds, margins, and visibility
- When a feature "should work" but you're not sure — take a screenshot and see

## 11) Versioning + Packaging

- If change is externally visible (new control/behavior/style API), bump `Version` in `src/StrataTheme/StrataTheme.csproj`.
- Keep `README.md` package example reasonably aligned with current package version.
- Package output goes to `nupkg/` and should remain ignored by git.

## 12) Performance Benchmarking (Demo-only)

Use this when asked to validate chat render/scroll/stream performance.

### Command

- Run benchmark mode (headless-ish automation through the demo app):
	- `dotnet run --project demo/StrataDemo/StrataDemo.csproj -- --chat-perf --chat-perf-report artifacts/chat-perf-report.json`
- Optional target render timer:
	- `dotnet run --project demo/StrataDemo/StrataDemo.csproj -- --chat-perf --chat-perf-target-fps 120 --chat-perf-report artifacts/chat-perf-report.json`

### Output contract

- Writes a JSON report to the path passed in `--chat-perf-report`.
- Prints `CHAT_PERF_*` lines to stdout for quick extraction.
- Includes `renderEvidence` fields to confirm the benchmark actually rendered the Chat Performance page.

### Guardrails (important)

- Benchmarking is **complementary and optional**; it must not affect normal app startup.
- Keep benchmark-only logic under `demo/StrataDemo`.
- Do **not** add benchmark/debug-only public API to `src/StrataTheme` controls.
- Do not commit generated benchmark JSON artifacts unless explicitly requested.

## 13) Commit Hygiene

- Use clear, scoped commit messages tied to the actual change set.
- Group related control + theme + demo updates together.
- Do not include generated artifacts unless explicitly requested.
