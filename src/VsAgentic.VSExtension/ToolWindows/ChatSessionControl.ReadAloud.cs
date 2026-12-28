using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace VsAgentic.VSExtension.ToolWindows;

public partial class ChatSessionControl
{
    private void OnReadAloudRequested(string messageId, string text) =>
        ReplyReader.ToggleAsync(this, messageId, text).FileAndForget("VsAgentic/ReadAloud");

    /// <summary>Marks the reply that is being read, or none (null).</summary>
    internal void ShowReading(string? messageId) =>
        ChatWebView.SetReadingAsync(messageId).FileAndForget("VsAgentic/ReadAloud");

    internal void ShowReadingError(string message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        VsShellUtilities.ShowMessageBox(
            ServiceProvider.GlobalProvider,
            message,
            "Read aloud",
            OLEMSGICON.OLEMSGICON_WARNING,
            OLEMSGBUTTON.OLEMSGBUTTON_OK,
            OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
    }
}
