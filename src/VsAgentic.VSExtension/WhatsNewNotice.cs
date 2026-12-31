using System;
using System.Diagnostics;
using System.IO;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using VsAgentic.Services.Configuration;

namespace VsAgentic.VSExtension;

/// <summary>
/// On the first start after VsAgentic was updated, shows a banner in the main
/// window with a link to what is new in that version. Visual Studio installs
/// extension updates on its own when it closes, and its Extension Manager shows
/// no release notes, so this is the one place a user hears about the changes.
/// </summary>
internal sealed class WhatsNewNotice : IVsInfoBarUIEvents
{
    private const string ReleasesUrl = "https://github.com/adospace/vs-agentic/releases/tag/v";

    private Version? _version;
    private uint _eventCookie;

    private static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "VsAgentic", "logs");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"updatechecker-{DateTime.Now:yyyyMMdd}.log");
            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} WhatsNew: {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never throw.
        }
    }

    /// <summary>
    /// Records the running version and shows the banner when this is the first
    /// start after an update. The version is recorded even when the banner is
    /// turned off, so turning it on later does not bring back an old update.
    /// </summary>
    public void ShowIfUpdated(bool enabled)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        var running = UpdateChecker.ReadRunningVersion();
        if (running is null)
        {
            Log("running version unknown");
            return;
        }

        var instance = ReadInstanceName();
        var updated = new WhatsNewMark(instance).Update(running);
        Log($"instance = {instance}, running = {running}, updated = {updated?.ToString() ?? "<none>"}, enabled = {enabled}");
        if (updated is null || !enabled) return;

        _version = updated;
        if (!TryGetInfoBarHost(out var host, out var factory)) return;

        var model = new InfoBarModel(
            textSpans: new[]
            {
                new InfoBarTextSpan($"VsAgentic was updated to {updated}. "),
            },
            actionItems: new[]
            {
                new InfoBarHyperlink("What's new", "open"),
            },
            image: KnownMonikers.StatusInformation,
            isCloseButtonVisible: true);

        var element = factory.CreateInfoBar(model);
        element.Advise(this, out _eventCookie);
        host.AddInfoBar(element);
    }

    /// <summary>
    /// The last part of the instance's registry root, such as "18.0_1a2b3c4d", with
    /// "Exp" at the end in the experimental instance.
    /// </summary>
    private static string ReadInstanceName()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (Package.GetGlobalService(typeof(SVsShell)) is IVsShell shell
            && ErrorHandler.Succeeded(shell.GetProperty((int)__VSSPROPID.VSSPROPID_VirtualRegistryRoot, out object root))
            && root is string path
            && path.Length > 0)
        {
            return path.Substring(path.LastIndexOf('\\') + 1);
        }

        return "default";
    }

    private static bool TryGetInfoBarHost(out IVsInfoBarHost host, out IVsInfoBarUIFactory factory)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        host = null!;
        factory = null!;

        if (Package.GetGlobalService(typeof(SVsShell)) is not IVsShell shell) return false;

        if (ErrorHandler.Failed(shell.GetProperty((int)__VSSPROPID7.VSSPROPID_MainWindowInfoBarHost, out object hostObj))
            || hostObj is not IVsInfoBarHost h)
        {
            return false;
        }

        if (Package.GetGlobalService(typeof(SVsInfoBarUIFactory)) is not IVsInfoBarUIFactory f) return false;

        host = h;
        factory = f;
        return true;
    }

    public void OnClosed(IVsInfoBarUIElement infoBarUIElement)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_eventCookie != 0)
        {
            infoBarUIElement.Unadvise(_eventCookie);
            _eventCookie = 0;
        }
    }

    public void OnActionItemClicked(IVsInfoBarUIElement infoBarUIElement, IVsInfoBarActionItem actionItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (actionItem.ActionContext is "open" && _version is not null)
        {
            var url = ReleasesUrl + _version;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log($"failed to open {url}: {ex.Message}");
            }
        }

        infoBarUIElement.Close();
    }
}
