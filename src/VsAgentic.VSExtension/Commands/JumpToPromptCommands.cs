using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Shell;
using VsAgentic.VSExtension.ToolWindows;

namespace VsAgentic.VSExtension.Commands;

/// <summary>
/// "Next VsAgentic Prompt" (Alt+Down in a chat): scrolls the transcript to the
/// user's next message. The key is bound in the chat window's scope, so
/// Alt+Down keeps its meaning in the code editor and in Solution Explorer.
/// Keys pressed in the transcript page do not reach Visual Studio; the page
/// answers Alt+Up and Alt+Down itself.
/// </summary>
[VisualStudioContribution]
public class NextPromptCommand : Command
{
    public NextPromptCommand(VisualStudioExtensibility extensibility)
        : base(extensibility)
    {
    }

    public override CommandConfiguration CommandConfiguration => new("Next VsAgentic Prompt")
    {
        Shortcuts = [new CommandShortcutConfiguration(ModifierKey.LeftAlt, Key.Down, ChatKeyBindingScope.Guid)],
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
/// "Previous VsAgentic Prompt" (Alt+Up in a chat): scrolls the transcript to
/// the user's previous message.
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
        Shortcuts = [new CommandShortcutConfiguration(ModifierKey.LeftAlt, Key.Up, ChatKeyBindingScope.Guid)],
        Placements = [CommandPlacement.VsctParent(ShellMenuGroups.MainMenu, ShellMenuGroups.ViewNavigate, 0xFF03)],
    };

    public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsAgenticPackage.EnsureLoaded();
        await VsAgenticPackage.JumpToPromptAsync(-1);
    }
}
