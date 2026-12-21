using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Shell;

namespace VsAgentic.VSExtension.Commands;

/// <summary>
/// "Next VsAgentic Prompt": scrolls the transcript to the user's next message.
/// </summary>
/// <remarks>
/// The command has no default shortcut. A shortcut declared through
/// <see cref="CommandShortcutConfiguration"/> is global even when it names a
/// UI context, so Alt+Down would leave the code editor and every other window.
/// The chat window answers Alt+Up and Alt+Down itself instead: the input box
/// in WPF, the transcript in the page. A user can bind another key to this
/// command in Tools › Options › Keyboard, under the "VsAgentic Chat" scope.
/// </remarks>
[VisualStudioContribution]
public class NextPromptCommand : Command
{
    public NextPromptCommand(VisualStudioExtensibility extensibility)
        : base(extensibility)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Next VsAgentic Prompt")
    {
        Placements = [CommandPlacement.VsctParent(ShellMenuGroups.MainMenu, ShellMenuGroups.ViewNavigate, 0xFF02)],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsAgenticPackage.EnsureLoaded();
        await VsAgenticPackage.JumpToPromptAsync(1);
    }
}

/// <summary>
/// "Previous VsAgentic Prompt": scrolls the transcript to the user's previous
/// message. See <see cref="NextPromptCommand"/> for why it has no shortcut.
/// </summary>
[VisualStudioContribution]
public class PreviousPromptCommand : Command
{
    public PreviousPromptCommand(VisualStudioExtensibility extensibility)
        : base(extensibility)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Previous VsAgentic Prompt")
    {
        Placements = [CommandPlacement.VsctParent(ShellMenuGroups.MainMenu, ShellMenuGroups.ViewNavigate, 0xFF03)],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsAgenticPackage.EnsureLoaded();
        await VsAgenticPackage.JumpToPromptAsync(-1);
    }
}
