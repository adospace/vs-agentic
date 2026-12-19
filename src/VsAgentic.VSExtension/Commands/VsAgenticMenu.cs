using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace VsAgentic.VSExtension.Commands;

/// <summary>
/// Extensions › VsAgentic: the keyboard commands, each with its shortcut.
/// A command without a place in a menu runs from its shortcut, but
/// Tools › Options › Environment › Keyboard does not list it, so its key
/// could not be changed.
/// </summary>
internal static class VsAgenticMenu
{
    [VisualStudioContribution]
    public static MenuConfiguration Menu => new("VsAgentic")
    {
        Placements = [CommandPlacement.KnownPlacements.ExtensionsMenu],
        Children =
        [
            MenuChild.Command<GoToChatCommand>(),
            MenuChild.Command<NewSessionCommand>(),
            MenuChild.Command<FindSessionCommand>(),
        ],
    };
}
