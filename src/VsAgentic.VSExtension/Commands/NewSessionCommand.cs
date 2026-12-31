using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Shell;

namespace VsAgentic.VSExtension.Commands;

/// <summary>
/// "New VsAgentic Session" (Ctrl+Shift+Alt+N): opens a new chat with the
/// caret in its message box. The user can change the key in Tools › Options ›
/// Environment › Keyboard.
/// </summary>
[VisualStudioContribution]
public class NewSessionCommand : Command
{
    public NewSessionCommand(VisualStudioExtensibility extensibility)
        : base(extensibility)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("New VsAgentic Session")
    {
        Shortcuts = [new CommandShortcutConfiguration(ModifierKey.ControlShiftLeftAlt, Key.N)],
        Placements = [CommandPlacement.VsctParent(ShellMenuGroups.MainMenu, ShellMenuGroups.EditGoTo, 0xFF01)],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsAgenticPackage.EnsureLoaded();
        await VsAgenticPackage.NewSessionAsync();
    }
}
