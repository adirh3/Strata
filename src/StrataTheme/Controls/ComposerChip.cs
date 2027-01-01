using Avalonia.Controls;

namespace StrataTheme.Controls;

/// <summary>
/// A chip on the composer: what the next message carries, or one of the host's in
/// <see cref="StrataChatComposer.ContextChipsContent"/>. A type of its own keeps the chips' styles off every other
/// <see cref="Border"/>.
/// </summary>
public class ComposerChip : Border;
