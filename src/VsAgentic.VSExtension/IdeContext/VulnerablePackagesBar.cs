using System.IO;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
using NuGet.VisualStudio;
using VsAgentic.Services.IdeContext;
using Task = System.Threading.Tasks.Task;

namespace VsAgentic.VSExtension.IdeContext;

/// <summary>
/// A bar in Solution Explorer, under NuGet's own, when the solution has
/// packages with known vulnerabilities: "Fix with VsAgentic | Show details |
/// Don't show for this solution". Extensions cannot add a link to NuGet's bar.
///
/// The packages come from the logs that NuGet restore writes into each
/// project's assets file, not from the Error List: NuGet's bar showed on a
/// solution whose Error List had no NuGet Audit warning. They are read when a
/// solution opens and after each restore Visual Studio runs. Projects that use
/// packages.config have no assets file and are not covered.
/// </summary>
internal sealed class VulnerablePackagesBar : IVsInfoBarUIEvents, IVsSolutionEvents
{
    private static readonly Guid s_outputPaneGuid = new("7b1d6a52-3f0e-4a8e-9c55-0e5a2d6f1b43");

    // Restore raises its event once per pass, and a solution load adds
    // projects one by one; one read follows a burst of them.
    private static readonly TimeSpan s_settle = TimeSpan.FromMilliseconds(700);

    // A file restore is still writing cannot be read; it is tried again once.
    private static readonly TimeSpan s_retry = TimeSpan.FromSeconds(3);

    private readonly AsyncPackage _package;

    // Per assets file: when it was written and what it held, so a read after
    // a restore that changed nothing parses nothing. Background thread only.
    private readonly Dictionary<string, (DateTime Written, IReadOnlyList<PackageVulnerability> Found)> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _cacheLock = new();

    // A solution that opens, or a project that loads, is restored next, and
    // NuGet shows its bar after that restore. Waiting for it puts this bar
    // under NuGet's; without a restore event the files are read anyway.
    private static readonly TimeSpan s_waitForRestore = TimeSpan.FromSeconds(10);

    private CancellationTokenSource? _pending;
    private bool _hasRestoreEvents;
    private uint _solutionEventsCookie;

    // UI thread only from here.
    private IReadOnlyList<PackageVulnerability> _current = [];
    private IVsInfoBarUIElement? _element;
    private uint _elementCookie;
    private string? _shownSignature;
    private string? _closedSignature;
    private bool _closingOurselves;

    public VulnerablePackagesBar(AsyncPackage package) => _package = package;

    public async Task InitializeAsync(CancellationToken ct)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(ct);

        if (await _package.GetServiceAsync(typeof(SVsSolution)) is IVsSolution solution)
            solution.AdviseSolutionEvents(this, out _solutionEventsCookie);

        try
        {
            if (await _package.GetServiceAsync(typeof(SComponentModel)) is IComponentModel componentModel)
                SubscribeToRestore(componentModel);
        }
        catch (Exception ex)
        {
            // Visual Studio before 17.2 has no restore events: the bar then
            // follows the solution only as it was when it opened.
            Log($"No NuGet restore events: {ex.Message}");
        }

        // The package loads in the background, often after the solution.
        if (IsSolutionOpen()) Schedule(UntilRestore);
    }

    // A method of its own, so that a missing NuGet assembly fails here, inside
    // the caller's try, and not when InitializeAsync is compiled.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void SubscribeToRestore(IComponentModel componentModel)
    {
        var events = componentModel.GetService<IVsNuGetProjectUpdateEvents>();

        // Raised on a thread pool thread; NuGet waits for the handler, so it
        // only schedules the read.
        events.SolutionRestoreFinished += _ => Schedule();
        _hasRestoreEvents = true;
    }

    private TimeSpan UntilRestore => _hasRestoreEvents ? s_waitForRestore : s_settle;

    private void Schedule(TimeSpan? delay = null)
    {
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _pending, cts)?.Cancel();

        _ = _package.JoinableTaskFactory.RunAsync(async () =>
        {
            try
            {
                await Task.Delay(delay ?? s_settle, cts.Token);
                await RefreshAsync(cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log($"Refresh failed: {ex}");
            }
        });
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
        var projects = ReadProjects();

        await TaskScheduler.Default;
        var found = new List<PackageVulnerability>();
        var unreadable = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (projectPath, assetsPath) in projects)
        {
            ct.ThrowIfCancellationRequested();
            if (!seen.Add(assetsPath)) continue;

            var read = Read(projectPath, assetsPath, out var failed);
            unreadable |= failed;
            found.AddRange(read);
        }

        lock (_cacheLock)
        {
            foreach (var gone in _cache.Keys.Where(k => !seen.Contains(k)).ToList())
                _cache.Remove(gone);
        }

        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
        Update(found);

        if (unreadable) Schedule(s_retry);
    }

    /// <summary>What the file held when last read, unless it was written since.</summary>
    private IReadOnlyList<PackageVulnerability> Read(string projectPath, string assetsPath, out bool failed)
    {
        failed = false;
        DateTime written;
        try
        {
            written = File.Exists(assetsPath) ? File.GetLastWriteTimeUtc(assetsPath) : DateTime.MinValue;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            written = DateTime.MinValue;
        }

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(assetsPath, out var cached) && cached.Written == written)
                return cached.Found;
        }

        var found = VulnerablePackages.TryReadAssetsFile(assetsPath, projectPath);
        if (found is null)
        {
            failed = true;
            lock (_cacheLock)
                return _cache.TryGetValue(assetsPath, out var previous) ? previous.Found : [];
        }

        lock (_cacheLock)
            _cache[assetsPath] = (written, found);
        return found;
    }

    /// <summary>The loaded projects' files and their assets files. UI thread.</summary>
    private List<(string ProjectPath, string AssetsPath)> ReadProjects()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var projects = new List<(string, string)>();

        if (Package.GetGlobalService(typeof(SVsSolution)) is not IVsSolution solution) return projects;

        var none = Guid.Empty;
        if (ErrorHandler.Failed(solution.GetProjectEnum((uint)__VSENUMPROJFLAGS.EPF_LOADEDINSOLUTION, ref none, out var hierarchies))
            || hierarchies is null)
            return projects;

        var one = new IVsHierarchy[1];
        while (hierarchies.Next(1, one, out var fetched) == VSConstants.S_OK && fetched == 1)
        {
            var hierarchy = one[0];

            // The document name keeps the case of the path on disk; the
            // canonical name, the fallback, is in lower case.
            string? projectPath = null;
            if (hierarchy is not IVsProject project
                || ErrorHandler.Failed(project.GetMkDocument((uint)VSConstants.VSITEMID.Root, out projectPath)))
                hierarchy.GetCanonicalName((uint)VSConstants.VSITEMID.Root, out projectPath);

            if (string.IsNullOrEmpty(projectPath)
                || !projectPath.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
                continue;

            projects.Add((projectPath!, AssetsPathOf(hierarchy, projectPath!)));
        }

        return projects;
    }

    /// <summary>
    /// The project's ProjectAssetsFile property, which a project can move with
    /// MSBuildProjectExtensionsPath; obj\project.assets.json without it.
    /// </summary>
    private static string AssetsPathOf(IVsHierarchy hierarchy, string projectPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var projectDir = Path.GetDirectoryName(projectPath) ?? "";

        try
        {
            if (hierarchy is IVsBuildPropertyStorage storage
                && ErrorHandler.Succeeded(storage.GetPropertyValue("ProjectAssetsFile", "", (uint)_PersistStorageType.PST_PROJECT_FILE, out var value))
                && !string.IsNullOrWhiteSpace(value))
                return Path.GetFullPath(Path.Combine(projectDir, value.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Runtime.InteropServices.COMException)
        {
        }

        return Path.Combine(projectDir, "obj", "project.assets.json");
    }

    private void Update(IReadOnlyList<PackageVulnerability> found)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _current = found;

        if (found.Count == 0)
        {
            CloseBar();
            _closedSignature = null;
            return;
        }

        var signature = VulnerablePackages.Signature(found);
        if (signature == _closedSignature || signature == ReadHiddenSignature())
        {
            CloseBar();
            return;
        }

        if (_element is not null && signature == _shownSignature) return;

        CloseBar();
        ShowBar(VulnerablePackages.Summary(found), signature);
    }

    private void ShowBar(string summary, string signature)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (Package.GetGlobalService(typeof(SVsUIShell)) is not IVsUIShell shell
            || Package.GetGlobalService(typeof(SVsInfoBarUIFactory)) is not IVsInfoBarUIFactory factory)
            return;

        // NuGet hosts its bar on the same frame. The frame is created when
        // Solution Explorer has not been opened yet, but not shown.
        var solutionExplorer = new Guid(ToolWindowGuids80.SolutionExplorer);
        if (ErrorHandler.Failed(shell.FindToolWindow((uint)__VSFINDTOOLWIN.FTW_fForceCreate, ref solutionExplorer, out var frame))
            || frame is null
            || ErrorHandler.Failed(frame.GetProperty((int)__VSFPROPID7.VSFPROPID_InfoBarHost, out var hostObj))
            || hostObj is not IVsInfoBarHost host)
        {
            Log("No info bar host on Solution Explorer");
            return;
        }

        // The links go in the text, as in NuGet's bar. As action items they
        // stack in a column of their own, and in a narrow Solution Explorer
        // the last one fell below the bar's edge.
        var model = new InfoBarModel(
            textSpans:
            [
                new InfoBarTextSpan(summary + " "),
                new InfoBarHyperlink("Fix with VsAgentic", "fix"),
                new InfoBarTextSpan(" | "),
                new InfoBarHyperlink("Show details", "details"),
                new InfoBarTextSpan(" | "),
                new InfoBarHyperlink("Don't show for this solution", "hide"),
            ],
            image: KnownMonikers.StatusWarning,
            isCloseButtonVisible: true);

        var element = factory.CreateInfoBar(model);
        element.Advise(this, out _elementCookie);
        host.AddInfoBar(element);
        _element = element;
        _shownSignature = signature;
    }

    private void CloseBar()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_element is null) return;

        _closingOurselves = true;
        try
        {
            _element.Close();
        }
        finally
        {
            _closingOurselves = false;
        }
    }

    public void OnClosed(IVsInfoBarUIElement infoBarUIElement)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_elementCookie != 0)
        {
            infoBarUIElement.Unadvise(_elementCookie);
            _elementCookie = 0;
        }

        // Closed with its ×: gone until the packages change or the solution
        // closes, as NuGet's bar does.
        if (!_closingOurselves) _closedSignature = _shownSignature;

        _element = null;
        _shownSignature = null;
    }

    public void OnActionItemClicked(IVsInfoBarUIElement infoBarUIElement, IVsInfoBarActionItem actionItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        switch (actionItem.ActionContext as string)
        {
            case "fix":
                // The bar stays: it goes when the packages are fixed.
                var problems = _current.Select(v => v.ToProblem()).ToList();
                VsAgenticPackage.Start(() => VsAgenticPackage.FixInChatAsync(problems));
                break;

            case "details":
                ShowDetails();
                break;

            case "hide":
                if (_shownSignature is not null) WriteHiddenSignature(_shownSignature);
                CloseBar();
                break;
        }
    }

    private void ShowDetails()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (Package.GetGlobalService(typeof(SVsOutputWindow)) is not IVsOutputWindow output) return;

        var guid = s_outputPaneGuid;
        if (ErrorHandler.Failed(output.GetPane(ref guid, out var pane)) || pane is null)
        {
            output.CreatePane(ref guid, "VsAgentic: Vulnerable Packages", fInitVisible: 1, fClearWithSolution: 1);
            if (ErrorHandler.Failed(output.GetPane(ref guid, out pane)) || pane is null) return;
        }

        pane.Clear();
        pane.OutputStringThreadSafe(VulnerablePackages.Details(_current));
        pane.Activate();

        if (Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell shell)
        {
            var outputWindow = new Guid(ToolWindowGuids80.Outputwindow);
            if (ErrorHandler.Succeeded(shell.FindToolWindow((uint)__VSFINDTOOLWIN.FTW_fForceCreate, ref outputWindow, out var frame)))
                frame?.Show();
        }
    }

    private static bool IsSolutionOpen()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return Package.GetGlobalService(typeof(SVsSolution)) is IVsSolution solution
               && ErrorHandler.Succeeded(solution.GetProperty((int)__VSPROPID.VSPROPID_IsSolutionOpen, out var open))
               && open is true;
    }

    private static string? SolutionFile()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Package.GetGlobalService(typeof(SVsSolution)) is not IVsSolution solution) return null;
        solution.GetSolutionInfo(out _, out var file, out _);
        return string.IsNullOrEmpty(file) ? null : file;
    }

    // "Don't show for this solution": one line per solution, the signature of
    // the packages it was hidden for, a tab, and the solution file.
    private static string HiddenPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VsAgentic", "vulnerable-packages-hidden.txt");

    private static string? ReadHiddenSignature()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (SolutionFile() is not { } solution) return null;

        try
        {
            if (!File.Exists(HiddenPath)) return null;
            foreach (var line in File.ReadAllLines(HiddenPath, Encoding.UTF8))
            {
                var tab = line.IndexOf('\t');
                if (tab > 0 && string.Equals(line.Substring(tab + 1), solution, StringComparison.OrdinalIgnoreCase))
                    return line.Substring(0, tab);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Could not read {HiddenPath}: {ex.Message}");
        }

        return null;
    }

    private static void WriteHiddenSignature(string signature)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (SolutionFile() is not { } solution) return;

        try
        {
            var lines = File.Exists(HiddenPath)
                ? File.ReadAllLines(HiddenPath, Encoding.UTF8)
                    .Where(l => l.IndexOf('\t') is var tab && tab > 0
                                && !string.Equals(l.Substring(tab + 1), solution, StringComparison.OrdinalIgnoreCase))
                    .ToList()
                : new List<string>();

            lines.Add($"{signature}\t{solution}");
            Directory.CreateDirectory(Path.GetDirectoryName(HiddenPath)!);
            File.WriteAllLines(HiddenPath, lines, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The bar then comes back when the solution opens again.
            Log($"Could not write {HiddenPath}: {ex.Message}");
        }
    }

    private static void Log(string message) =>
        System.Diagnostics.Debug.WriteLine($"VsAgentic VulnerablePackagesBar: {message}");

    // IVsSolutionEvents: the bar follows the solution and its loaded projects.
    public int OnAfterOpenSolution(object pUnkReserved, int fNewSolution)
    {
        Schedule(UntilRestore);
        return VSConstants.S_OK;
    }

    public int OnAfterLoadProject(IVsHierarchy pStubHierarchy, IVsHierarchy pRealHierarchy)
    {
        Schedule(UntilRestore);
        return VSConstants.S_OK;
    }

    public int OnAfterOpenProject(IVsHierarchy pHierarchy, int fAdded)
    {
        // A project added to an open solution; at solution load the solution's own event follows.
        if (fAdded != 0) Schedule(UntilRestore);
        return VSConstants.S_OK;
    }

    public int OnBeforeUnloadProject(IVsHierarchy pRealHierarchy, IVsHierarchy pStubHierarchy)
    {
        Schedule();
        return VSConstants.S_OK;
    }

    public int OnBeforeCloseProject(IVsHierarchy pHierarchy, int fRemoved)
    {
        if (fRemoved != 0) Schedule();
        return VSConstants.S_OK;
    }

    public int OnAfterCloseSolution(object pUnkReserved)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Interlocked.Exchange(ref _pending, null)?.Cancel();
        CloseBar();
        _current = [];
        _closedSignature = null;
        lock (_cacheLock) _cache.Clear();
        return VSConstants.S_OK;
    }

    public int OnQueryCloseProject(IVsHierarchy pHierarchy, int fRemoving, ref int pfCancel) => VSConstants.S_OK;
    public int OnQueryCloseSolution(object pUnkReserved, ref int pfCancel) => VSConstants.S_OK;
    public int OnBeforeCloseSolution(object pUnkReserved) => VSConstants.S_OK;
    public int OnQueryUnloadProject(IVsHierarchy pRealHierarchy, ref int pfCancel) => VSConstants.S_OK;
}
