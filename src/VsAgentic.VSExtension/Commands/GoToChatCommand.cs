using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Shell;

namespace VsAgentic.VSExtension.Commands;

/// <summary>
/// "Go to VsAgentic Chat" (Ctrl+Shift+Alt+G): from anywhere in Visual Studio
/// to the message box of the chat the user was last in. The user can change
/// the key in Tools › Options › Environment › Keyboard.
/// </summary>
[VisualStudioContribution]
public class GoToChatCommand : Command
{
    public GoToChatCommand(VisualStudioExtensibility extensibility)
        : base(extensibility)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Go to VsAgentic Chat")
    {
        Shortcuts = [new CommandShortcutConfiguration(ModifierKey.ControlShiftLeftAlt, Key.G)],
        Placements = [CommandPlacement.VsctParent(ShellMenuGroups.MainMenu, ShellMenuGroups.EditGoTo, 0xFF00)],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsAgenticPackage.EnsureLoaded();
        await VsAgenticPackage.GoToChatAsync();
    }
}
