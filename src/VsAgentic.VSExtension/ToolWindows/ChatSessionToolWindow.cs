using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace VsAgentic.VSExtension.ToolWindows;

[Guid("b2c3d4e5-f6a7-4b8c-9d0e-1f2a3b4c5d6e")]
public class ChatSessionToolWindow : ToolWindowPane, IVsWindowFrameNotify2
{
    public ChatSessionControl ChatControl { get; }

    /// <summary>
    /// Raised when the tool window frame is closed by the user (e.g. clicking X).
    /// </summary>
    public event Action? Closed;

    /// <summary>
    /// Asked before the user closes the window; false keeps it open. Not asked
    /// when the extension closes it.
    /// </summary>
    public Func<bool>? ConfirmClose { get; set; }

    /// <summary>Whether it was the user who closed the window.</summary>
    public bool ClosedByUser { get; private set; }

    private bool _closingByExtension;

    public ChatSessionToolWindow() : base(null)
    {
        Caption = "VsAgentic Chat";
        ChatControl = new ChatSessionControl();
        Content = ChatControl;
    }

    protected override void Initialize()
    {
        base.Initialize();

        // Ctrl+F runs Edit.Find and F3 / Shift+F3 run Edit.FindNext and
        // Edit.FindPrevious. Visual Studio translates these keys into the
        // commands before WPF sees them, and unhandled, Edit.Find opens the
        // Find in Files dialog, which has nothing to search in a chat. The
        // active window gets a command first, so the pane answers them with
        // the chat's own find bar. While the chat page has the focus, the page
        // sees the keys itself and the commands do not run.
        if (GetService(typeof(IMenuCommandService)) is IMenuCommandService commands)
        {
            AddFindCommand(commands, VSConstants.VSStd97CmdID.Find, () => ChatControl.OpenFind());
            AddFindCommand(commands, VSConstants.VSStd97CmdID.FindNext, () => ChatControl.FindNext(1));
            AddFindCommand(commands, VSConstants.VSStd97CmdID.FindPrev, () => ChatControl.FindNext(-1));
        }
    }

    private static void AddFindCommand(IMenuCommandService commands, VSConstants.VSStd97CmdID id, Action run)
    {
        commands.AddCommand(new MenuCommand(
            (_, _) => run(),
            new CommandID(VSConstants.GUID_VSStandardCommandSet97, (int)id)));
    }

    /// <summary>
    /// Closes the window without a question: the session was deleted or
    /// archived, or the solution changed. The save options of CloseFrame do not
    /// tell this apart in OnClose, so the pane keeps it itself.
    /// </summary>
    public void CloseWithoutAsking()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Frame is not IVsWindowFrame frame) return;

        _closingByExtension = true;
        try
        {
            frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
        }
        finally
        {
            _closingByExtension = false;
        }
    }

    /// <summary>
    /// The shell calls this on the pane before the window closes, and keeps the
    /// window when it returns an error.
    /// </summary>
    int IVsWindowFrameNotify2.OnClose(ref uint pgrfSaveOptions)
    {
        if (_closingByExtension) return VSConstants.S_OK;

        if (ConfirmClose?.Invoke() == false)
            return VSConstants.OLE_E_PROMPTSAVECANCELLED;

        ClosedByUser = true;
        return VSConstants.S_OK;
    }

    protected override void OnClose()
    {
        ChatControl.Shutdown();
        Closed?.Invoke();
        base.OnClose();
    }
}
