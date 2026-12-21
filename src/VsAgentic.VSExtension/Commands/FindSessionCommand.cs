using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Shell;

namespace VsAgentic.VSExtension.Commands;

/// <summary>
/// "Find VsAgentic Session" (Ctrl+Shift+Alt+F): the session list with the
/// caret in its search box. Enter opens the first match. The user can change
/// the key in Tools › Options › Environment › Keyboard.
/// </summary>
[VisualStudioContribution]
public class FindSessionCommand : Command
{
    public FindSessionCommand(VisualStudioExtensibility extensibility)
        : base(extensibility)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Find VsAgentic Session")
    {
        Shortcuts = [new CommandShortcutConfiguration(ModifierKey.ControlShiftLeftAlt, Key.F)],
        Placements = [CommandPlacement.VsctParent(ShellMenuGroups.MainMenu, ShellMenuGroups.EditGoTo, 0xFF02)],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsAgenticPackage.EnsureLoaded();
        await VsAgenticPackage.FindSessionAsync();
    }
}
