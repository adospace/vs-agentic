using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.VSExtension.ToolWindows;

public partial class ChatSessionControl
{
    private void OnReadAloudRequested(string messageId, string text) =>
        ReplyReader.ToggleAsync(this, messageId, text).FileAndForget("VsAgentic/ReadAloud");

    private void OnReadAloudOptionsRequested() =>
        ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
        {
            // Options is modal, and WebView2 does not allow a dialog inside
            // the event it is raising.
            await Task.Yield();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            VsAgenticPackage.ShowReadingOptions();
        }).FileAndForget("VsAgentic/ReadAloud");

    /// <summary>Marks the reply that is being read, and the tab of its chat, or none (null).</summary>
    internal void ShowReading(string? messageId)
    {
        if (DataContext is ChatSessionViewModel vm) vm.IsReadingAloud = messageId is not null;
        ChatWebView.SetReadingAsync(messageId).FileAndForget("VsAgentic/ReadAloud");
    }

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
