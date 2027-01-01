using System;
using Avalonia.Controls;

namespace StrataTheme.Controls;

/// <summary>
/// The markdown's own border, for its cells, quotes, code shells and rules; its control theme in Markdown.axaml tells them
/// apart by name. An application's <c>Border.some-class</c> styles select exactly <see cref="Border"/>, so they skip these
/// instead of attaching to each one inactive, setters and resource bindings included: dozens per border, which made long
/// documents slow to build.
/// </summary>
internal class MarkdownBorder : Border
{
    protected override Type StyleKeyOverride => typeof(MarkdownBorder);
}
