using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace VsAgentic.VSExtension.ExternalAgents;

/// <summary>
/// One question with Allow and Deny in an info bar of the main window. Closing
/// the bar counts as Deny.
/// </summary>
internal sealed class ExternalAgentQuestion : IVsInfoBarUIEvents
{
    private const string Allow = "allow";
    private const string Deny = "deny";

    private readonly TaskCompletionSource<bool> _answer =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private uint _eventCookie;

    private ExternalAgentQuestion()
    {
    }

    /// <summary>
    /// Shows the question and waits for the answer. The bar is removed when the
    /// token is cancelled.
    /// </summary>
    public static async Task<bool> AskAsync(string text, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

        var question = new ExternalAgentQuestion();
        var element = question.Show(text);
        try
        {
            using (cancellationToken.Register(() => question._answer.TrySetCanceled()))
                return await question._answer.Task;
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            // Does nothing when the user already closed the bar.
            if (question._eventCookie != 0) element.Close();
        }
    }

    private IVsInfoBarUIElement Show(string text)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (Package.GetGlobalService(typeof(SVsShell)) is not IVsShell shell
            || ErrorHandler.Failed(shell.GetProperty((int)__VSSPROPID7.VSSPROPID_MainWindowInfoBarHost, out object hostObject))
            || hostObject is not IVsInfoBarHost host
            || Package.GetGlobalService(typeof(SVsInfoBarUIFactory)) is not IVsInfoBarUIFactory factory)
        {
            throw new InvalidOperationException("The main window has no info bar.");
        }

        var element = factory.CreateInfoBar(new InfoBarModel(
            textSpans: new[] { new InfoBarTextSpan(text) },
            actionItems: new InfoBarActionItem[]
            {
                new InfoBarButton("Allow", Allow),
                new InfoBarButton("Deny", Deny),
            },
            image: KnownMonikers.StatusSecurityWarning,
            isCloseButtonVisible: true));
        element.Advise(this, out _eventCookie);
        host.AddInfoBar(element);
        return element;
    }

    public void OnActionItemClicked(IVsInfoBarUIElement infoBarUIElement, IVsInfoBarActionItem actionItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _answer.TrySetResult(actionItem.ActionContext as string == Allow);
        infoBarUIElement.Close();
    }

    public void OnClosed(IVsInfoBarUIElement infoBarUIElement)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _answer.TrySetResult(false);
        if (_eventCookie == 0) return;
        infoBarUIElement.Unadvise(_eventCookie);
        _eventCookie = 0;
    }
}
