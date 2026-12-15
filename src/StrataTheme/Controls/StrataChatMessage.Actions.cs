using System.Collections.Generic;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace StrataTheme.Controls;

/// <summary>A whole-message action a host adds to the message's context menu, such as Pin.</summary>
public sealed class StrataChatMessageAction
{
    /// <param name="label">What the menu item says.</param>
    /// <param name="icon">The item's line icon (a <see cref="StrataIcons"/> geometry), or null for a label alone.</param>
    /// <param name="command">Run with <paramref name="commandParameter"/>. The item is disabled while it cannot run.</param>
    /// <param name="commandParameter">What the command runs with.</param>
    public StrataChatMessageAction(string label, Geometry? icon, ICommand command, object? commandParameter = null)
    {
        Label = label;
        Icon = icon;
        Command = command;
        CommandParameter = commandParameter;
    }

    public string Label { get; }
    public Geometry? Icon { get; }
    public ICommand Command { get; }
    public object? CommandParameter { get; }
}

/// <summary>Host actions: whole-message actions in the context menu (<see cref="MessageActions"/>).</summary>
public partial class StrataChatMessage
{
    /// <summary>
    /// Whole-message actions the host adds to the context menu, after Reply, Comment and Share and before Fork.
    /// Hidden while editing. Assign a new list to change them: the menu rebuilds when the list instance changes.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyList<StrataChatMessageAction>?> MessageActionsProperty =
        AvaloniaProperty.Register<StrataChatMessage, IReadOnlyList<StrataChatMessageAction>?>(nameof(MessageActions));

    public IReadOnlyList<StrataChatMessageAction>? MessageActions
    {
        get => GetValue(MessageActionsProperty);
        set => SetValue(MessageActionsProperty, value);
    }

    private IReadOnlyList<StrataChatMessageAction>? _lastMenuMessageActions;

    /// <summary>Adds the host's whole-message actions to the context menu, after a separator.</summary>
    private void AddMessageActionMenuItems(List<object> items)
    {
        if (MessageActions is not { Count: > 0 } actions || IsEditing)
            return;

        items.Add(new Separator());
        foreach (var action in actions)
        {
            var item = new MenuItem
            {
                Header = action.Label,
                Icon = action.Icon is { } icon ? new StrataLineIcon { Data = icon, Width = 14, Height = 14 } : null,
                Command = action.Command,
                CommandParameter = action.CommandParameter
            };
            items.Add(item);
        }
    }
}
