using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Shell;

namespace VsAgentic.VSExtension.Commands;

/// <summary>
/// "Next VsAgentic Chat" (Ctrl+Shift+Alt+Down): the next open chat in the
/// order of the session list. Ctrl+Tab goes through code files as well. The
/// user can change the key in Tools › Options › Environment › Keyboard.
/// </summary>
[VisualStudioContribution]
public class NextChatCommand : Command
{
    public NextChatCommand(VisualStudioExtensibility extensibility)
        : base(extensibility)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Next VsAgentic Chat")
    {
        Shortcuts = [new CommandShortcutConfiguration(ModifierKey.ControlShiftLeftAlt, Key.Down)],
        Placements = [CommandPlacement.VsctParent(ShellMenuGroups.MainMenu, ShellMenuGroups.ViewNavigate, 0xFF00)],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsAgenticPackage.EnsureLoaded();
        await VsAgenticPackage.SwitchChatAsync(1);
    }
}

/// <summary>
/// "Previous VsAgentic Chat" (Ctrl+Shift+Alt+Up): the open chat before the
/// current one in the order of the session list.
/// </summary>
[VisualStudioContribution]
public class PreviousChatCommand : Command
{
    public PreviousChatCommand(VisualStudioExtensibility extensibility)
        : base(extensibility)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Previous VsAgentic Chat")
    {
        Shortcuts = [new CommandShortcutConfiguration(ModifierKey.ControlShiftLeftAlt, Key.Up)],
        Placements = [CommandPlacement.VsctParent(ShellMenuGroups.MainMenu, ShellMenuGroups.ViewNavigate, 0xFF01)],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsAgenticPackage.EnsureLoaded();
        await VsAgenticPackage.SwitchChatAsync(-1);
    }
}
