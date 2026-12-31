namespace VsAgentic.VSExtension.Commands;

/// <summary>
/// Groups of the Visual Studio main menu (guidSHLMainMenu, vsshlids.h) that
/// the keyboard commands are placed in.
/// </summary>
/// <remarks>
/// Tools › Options › Environment › Keyboard lists a command only when the
/// command itself names its place (CommandConfiguration.Placements). A
/// command placed through a menu of the extension (MenuChild) is left out,
/// and its key cannot be changed there. A command can name only a group of
/// Visual Studio, so the commands go into the menus Visual Studio uses for
/// the same kind of command.
/// </remarks>
internal static class ShellMenuGroups
{
    public static readonly Guid MainMenu = new("d309f791-903f-11d0-9efc-00a0c911004f");

    /// <summary>IDG_VS_GOTO: Edit › Go To, with Go To All, Go To File and Go To Recent File.</summary>
    public const uint EditGoTo = 0x0622;

    /// <summary>IDG_VS_VIEW_NAVIGATE: View, with Navigate Backward and Navigate Forward.</summary>
    public const uint ViewNavigate = 0x0137;
}
