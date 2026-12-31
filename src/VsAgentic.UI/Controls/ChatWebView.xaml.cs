using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Web.WebView2.Core;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Services;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.UI.Controls;

public partial class ChatWebView : UserControl
{
    /// <summary>
    /// Raised when the user clicks a file path link in rendered content, or
    /// picks an item from its right-click menu. The string argument is the raw
    /// path (possibly with :line suffix).
    /// </summary>
    public static event Action<string, FileLinkAction>? FileLinkRequested;

    /// <summary>
    /// Set by the host once its DI container is up. The control is created by
    /// XAML, so there is nothing to inject into — static, like
    /// <see cref="FileLinkRequested"/>. Defaults to a no-op logger.
    /// </summary>
    public static ILogger Logger { get; set; } = NullLogger.Instance;

    /// <summary>
    /// Set by the host. Takes file names without a folder, as the model wrote
    /// them in code spans, and returns the full path found for each; a name
    /// that is not found is left out. The page links a name only once it has
    /// a path, so a word that merely looks like a file name stays plain code.
    /// </summary>
    public static Func<IReadOnlyList<string>, Task<IReadOnlyDictionary<string, string>>>? FileNameResolver { get; set; }

    /// <summary>
    /// Set by the host. Takes the raw path of a file link whose menu has just
    /// opened and says what the menu should offer for it.
    /// </summary>
    public static Func<string, Task<FileLinkInfo?>>? FileLinkInfoProvider { get; set; }

    /// <summary>
    /// The page asks once per rendered message. A message rarely names more
    /// than a few files; the cap keeps a list of names from turning into a
    /// long search.
    /// </summary>
    private const int MaxFileNamesPerLookup = 50;

    // Names the page asked for that wait for the search; see ResolveFileNamesAsync.
    private readonly HashSet<string> _fileNamesToFind = new(StringComparer.OrdinalIgnoreCase);
    private bool _findingFileNames;

    /// <summary>
    /// How long a user data folder survives once its owner can no longer be
    /// confirmed. See <see cref="IsTooOld"/> and
    /// <see cref="PurgeLegacySharedFolder"/>.
    /// </summary>
    private const int StaleFolderMaxAgeDays = 7;

    /// <summary>
    /// Raised when the page asks for a zoom change: +1 in, -1 out, 0 back to
    /// 100%. Ctrl+wheel and Ctrl+/- land inside the browser whenever the
    /// pointer or focus is over the chat and never reach WPF, so the page
    /// forwards the intent here instead of zooming itself — the host owns the
    /// single level that the chat and the chrome around it share.
    /// </summary>
    public event Action<int>? ZoomChangeRequested;

    /// <summary>
    /// Raised when Ctrl+U is pressed while the page has the focus. WPF does
    /// not see that key, so the page forwards it.
    /// </summary>
    public event Action? AttachFilesRequested;

    /// <summary>
    /// Raised when the user presses "Run in background" on a running step.
    /// The argument is the step id.
    /// </summary>
    public event Action<string>? MoveToBackgroundRequested;

    /// <summary>
    /// Raised when the user presses the speaker button on a reply. The
    /// arguments are the message id and the text to read, without code and tables.
    /// </summary>
    public event Action<string, string>? ReadAloudRequested;

    /// <summary>Raised when the user presses the settings button on the reply that is being read.</summary>
    public event Action? ReadAloudOptionsRequested;

    /// <summary>Raised when the user pauses the reply that is being read, or lets it go on.</summary>
    public event Action? ReadAloudPauseRequested;

    /// <summary>
    /// Raised when the user presses "Diff" on a step that changed a file.
    /// The argument is the step id.
    /// </summary>
    public event Action<string>? DiffRequested;

    /// <summary>
    /// Raised when the user presses "Diff" on a file of the card that ends a
    /// turn. The arguments are the card id and the file's place on it.
    /// </summary>
    public event Action<string, int>? TurnDiffRequested;

    /// <summary>
    /// Raised when the user clicks a button on a row VsAgentic wrote (the
    /// setup check's fixes). The arguments are the row id and the action id.
    /// </summary>
    public event Action<string, string>? NoticeActionRequested;

    /// <summary>
    /// Raised when the user presses a pointer button anywhere in the rendered
    /// chat. The transcript is a browser child window, so a click in it is not
    /// a WPF mouse event and need not move WPF focus either — without this
    /// relay, reading the chat and clicking about in it would leave the host
    /// believing the session had never been looked at.
    /// </summary>
    public event Action? Clicked;

    /// <summary>
    /// Raised when the rendered chat gains or loses focus. WPF cannot answer
    /// that for a browser child window, and the host needs it to tell a
    /// session the user is sitting in from one they have walked away from.
    /// </summary>
    public event Action<bool>? ContentFocusChanged;

    private bool _isWebViewReady;
    private double _zoomFactor = ZoomLevels.Default;
    private readonly ConcurrentQueue<Func<Task>> _pendingOps = new();

    /// <summary>
    /// Scale applied to the rendered chat. Safe to set before the WebView has
    /// finished initializing; the value is re-applied once it has.
    /// </summary>
    public double ZoomFactor
    {
        get => _zoomFactor;
        set
        {
            _zoomFactor = value;
            ApplyZoomFactor();
        }
    }

    public ChatWebView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isWebViewReady)
        {
            await InitializeWebViewAsync();
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            var env = await CreateEnvironmentAsync();
            await WebView.EnsureCoreWebView2Async(env);
            MapImageHost();
            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            WebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;

            WebView.NavigationCompleted += OnNavigationCompleted;
            WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            // Links in replies open with target=_blank. Left alone, WebView2
            // opens them in a window of its own, a browser without the user's
            // profile, sign-ins or extensions. They go to the default browser.
            WebView.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            WebView.CoreWebView2.NavigationStarting += OnNavigationStarting;

            var html = LoadHtmlTemplate();
            WebView.NavigateToString(html);
        }
        catch (Exception ex)
        {
            // Nothing renders when this fails, and the symptom (an empty chat
            // pane next to a perfectly healthy CLI session) gives no hint as to
            // why — so this has to reach the log file, not just the debugger.
            Logger.LogError(ex, "[ChatWebView] WebView2 initialization failed; the chat pane will stay empty.");
        }
    }

    /// <summary>
    /// The setup check's line for the WebView2 runtime the chat is drawn
    /// with. Only asks which version is installed; nothing is started.
    /// </summary>
    public static SetupCheckItem CheckRuntime()
    {
        const string title = "Chat view (WebView2)";
        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            return string.IsNullOrEmpty(version)
                ? new SetupCheckItem(SetupCheckStatus.Error, title, NotInstalled, GetRuntime)
                : new SetupCheckItem(SetupCheckStatus.Ok, title, $"Runtime {version}.");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return new SetupCheckItem(SetupCheckStatus.Error, title, NotInstalled, GetRuntime);
        }
        catch (Exception ex)
        {
            return new SetupCheckItem(SetupCheckStatus.Warning, title, $"Could not check: {ex.Message}");
        }
    }

    /// <summary>Microsoft's download page for the Evergreen runtime.</summary>
    public const string RuntimeDownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";

    private const string NotInstalled =
        "The runtime is not installed, so the chat stays empty. Click Get WebView2 to open the download page, " +
        "install the Evergreen runtime and restart Visual Studio.";

    private static readonly SetupFix GetRuntime =
        new SetupFix(SetupFixKind.InstallWebView2, "Get WebView2", RuntimeDownloadUrl);

    /// <summary>
    /// Creates the WebView2 environment on a user data folder scoped to this
    /// process, so no two hosts ever contend for the same one.
    /// </summary>
    private static async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        var baseFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VsAgentic", "WebView2");

        // A user data folder belongs to one process at a time. Pointing a
        // second host at a folder another process already owns does not fail
        // where you would expect it to: CoreWebView2Environment.CreateAsync
        // still succeeds, and only CreateCoreWebView2Controller then fails with
        // HRESULT_FROM_WIN32(ERROR_INVALID_STATE). The chat pane is left empty
        // next to a CLI session that is working perfectly, which is a hard
        // symptom to place.
        //
        // Scoping the folder to the process removes the contention entirely,
        // and costs nothing: the chat is handed to the control through
        // NavigateToString with its HTML, CSS and JS inlined, so a shared
        // browser cache has nothing to carry between hosts.
        //
        // The folder carries the process start time as well as the id, because
        // Windows reuses ids. Without the start time a folder whose id has been
        // handed to an unrelated process looks owned for as long as that process
        // lives, and is never reclaimed; and a host can inherit the profile of a
        // predecessor that crashed with the same id, stale lock file included.
        // The time is a UTC file time: StartTime is Kind=Local, so ticks taken
        // either side of a DST shift would not compare equal.
        var processFolder = ProcessScopedFolder(baseFolder);
        PurgeStaleProcessFolders(baseFolder);
        PurgeLegacySharedFolder(baseFolder);
        return await CoreWebView2Environment.CreateAsync(null, processFolder);
    }

    /// <summary>
    /// Names a folder after the running process, as
    /// "{baseFolder}.p{id}.t{startTicks:x16}" — the form
    /// <see cref="PurgeStaleProcessFolders"/> reads back.
    /// </summary>
    private static string ProcessScopedFolder(string baseFolder)
    {
        using var process = Process.GetCurrentProcess();
        return $"{baseFolder}.p{process.Id}.t{process.StartTime.ToFileTimeUtc():x16}";
    }

    /// <summary>
    /// Deletes the single shared user data folder every host used before the
    /// move to process-scoped ones. It carries no owner in its name, so
    /// <see cref="PurgeStaleProcessFolders"/> cannot see it and it would
    /// otherwise stay on disk for good — a full browser profile, tens of
    /// megabytes, on the machine of everyone who upgrades.
    /// </summary>
    private static void PurgeLegacySharedFolder(string baseFolder)
    {
        try
        {
            if (!Directory.Exists(baseFolder)) return;

            // A host from an older build may still be running against this
            // folder, and its name holds no process id to ask about. Age is
            // what is left, under the same seven days as the process-scoped
            // folders — but the age of the profile, not of the folder. A
            // folder's own last write time only moves when its direct entries
            // change, and the profile is written deeper than that: a folder
            // last used in August can read March at the top.
            var profileState = Path.Combine(baseFolder, "EBWebView", "Local State");
            if (!File.Exists(profileState))
            {
                // Nothing here dates the profile, so nothing here says the
                // folder is unused. Keeping it costs a folder that is not the
                // one this cleanup is about; deleting it is a claim that was
                // never checked.
                Logger.LogDebug(
                    "[ChatWebView] Leaving the shared WebView2 folder '{Folder}': it has no EBWebView\\Local State to date it.",
                    baseFolder);
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(profileState)
                <= TimeSpan.FromDays(StaleFolderMaxAgeDays))
            {
                return;
            }

            Directory.Delete(baseFolder, recursive: true);
            Logger.LogDebug(
                "[ChatWebView] Reclaimed the shared WebView2 folder '{Folder}' left by builds before per-process folders.",
                baseFolder);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "[ChatWebView] Could not delete the shared WebView2 folder '{Folder}'.", baseFolder);
        }
    }

    /// <summary>
    /// Deletes folders left behind by hosts that are no longer running. Each one
    /// is a full browser profile, so they are not cheap to keep around.
    /// Best effort — a folder still held by a live process is simply skipped.
    /// </summary>
    private static void PurgeStaleProcessFolders(string baseFolder)
    {
        try
        {
            var parent = Path.GetDirectoryName(baseFolder);
            if (parent is null || !Directory.Exists(parent)) return;

            var prefix = Path.GetFileName(baseFolder) + ".p";

            foreach (var candidate in Directory.GetDirectories(parent, prefix + "*"))
            {
                var suffix = Path.GetFileName(candidate).Substring(prefix.Length);
                if (!TryParseOwner(suffix, out var processId, out var startTicks)) continue;
                if (IsOwnerAlive(processId, startTicks)) continue;

                try
                {
                    Directory.Delete(candidate, recursive: true);
                }
                catch (Exception ex)
                {
                    Logger.LogDebug(ex, "[ChatWebView] Could not delete stale WebView2 folder '{Folder}'.", candidate);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "[ChatWebView] Purge of stale WebView2 folders failed.");
        }
    }

    /// <summary>
    /// Reads the owning process out of a folder name suffix, which is either
    /// "{id}.t{startTicks:x16}" or the bare "{id}" written by earlier builds of
    /// this branch. A bare id leaves <paramref name="startTicks"/> at 0, meaning
    /// the start time is unknown.
    /// </summary>
    private static bool TryParseOwner(string suffix, out int processId, out long startTicks)
    {
        processId = 0;
        startTicks = 0;

        var separator = suffix.IndexOf(".t", StringComparison.Ordinal);
        if (separator < 0) return int.TryParse(suffix, out processId);

        return int.TryParse(suffix.Substring(0, separator), out processId)
            && long.TryParse(
                suffix.Substring(separator + 2),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out startTicks);
    }

    /// <summary>
    /// Whether the process that created a folder is still running, and so still
    /// owns it. The id alone cannot answer that, since Windows reuses ids — the
    /// start time is what settles it.
    /// </summary>
    private static bool IsOwnerAlive(int processId, long startTicks)
    {
        try
        {
            using var owner = Process.GetProcessById(processId);

            // Written before the start time went into the name: the id is all
            // there is to go on, so treat the folder as owned.
            if (startTicks == 0) return true;

            return owner.StartTime.ToFileTimeUtc() == startTicks;
        }
        catch (ArgumentException)
        {
            // No such process — the folder is orphaned.
            return false;
        }
        catch (Exception ex)
        {
            // StartTime throws Win32Exception when another user owns the process,
            // or when it runs elevated and we do not, and InvalidOperationException
            // when it exits mid-check. Ownership is unknown, so keep the folder
            // until it is old enough that no live owner is credible.
            Logger.LogDebug(
                ex, "[ChatWebView] Could not confirm the owner of the WebView2 folder for process {ProcessId}.", processId);
            return !IsTooOld(startTicks);
        }
    }

    /// <summary>
    /// Whether a folder is older than <see cref="StaleFolderMaxAgeDays"/>. Only
    /// consulted when the owner cannot be confirmed: without this, a folder we
    /// are not allowed to ask about stays on disk for good. Names are now unique
    /// per run rather than drawn from the small set of process ids, so nothing
    /// else puts a ceiling on what accumulates.
    /// </summary>
    private static bool IsTooOld(long startTicks)
    {
        try
        {
            return DateTime.UtcNow - DateTime.FromFileTimeUtc(startTicks)
                > TimeSpan.FromDays(StaleFolderMaxAgeDays);
        }
        catch (ArgumentOutOfRangeException)
        {
            // Not a file time this code wrote. Leave the folder alone.
            return false;
        }
    }

    // Images are served to the WebView over a virtual host instead of being
    // inlined as data URIs. A single screenshot runs to a megabyte or more, and
    // ExecuteScriptAsync takes the whole script as one string — pushing that
    // much base64 through it kills the WebView2 browser process outright, which
    // blanks the pane with no exception on our side.
    private const string ImageHost = "vsagentic-images";
    private string? _imageFolder;

    private void MapImageHost()
    {
        try
        {
            // A render cache, not storage: the session folder keeps the copies
            // that matter. Scoped to this control rather than to the process,
            // because every chat window has a control of its own — with one
            // folder per process, a second window opening would clear the files
            // the first is still serving. A fresh folder per control means there
            // is never anything to clear.
            //
            // The control folders sit under a process folder named as for the
            // user data folder, so the same purge reclaims what hosts that are
            // no longer running left behind.
            var baseFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VsAgentic", "WebView2Images");
            PurgeStaleProcessFolders(baseFolder);

            _imageFolder = Path.Combine(ProcessScopedFolder(baseFolder), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_imageFolder);

            // DenyCors, not Deny: the page comes from NavigateToString, so its
            // origin is not the virtual host and every <img> pointing at it is a
            // cross-origin request. Deny blocks those outright and the thumbnail
            // renders as a broken image. DenyCors lets subresources load while
            // still refusing fetch/XHR against the folder.
            WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                ImageHost, _imageFolder, CoreWebView2HostResourceAccessKind.DenyCors);
        }
        catch (Exception ex)
        {
            // Images then go to the page inline as data URIs, and a large one
            // can take the browser process down with it — see ImageHost.
            _imageFolder = null;
            Logger.LogError(ex, "[ChatWebView] Image host mapping failed; images will be sent inline.");
        }
    }

    /// <summary>
    /// Writes any data-URI images in the message to the mapped folder and
    /// rewrites them to short virtual-host URLs, so the script that carries the
    /// message stays small. Messages without images are returned unchanged.
    /// </summary>
    private ChatMessageData MaterializeImages(ChatMessageData data)
    {
        if (data.Images is not { Count: > 0 } || _imageFolder is null) return data;

        var urls = new List<string>(data.Images.Count);
        foreach (var image in data.Images)
        {
            urls.Add(WriteImage(image) ?? image);
        }

        return new ChatMessageData
        {
            Id = data.Id,
            Type = data.Type,
            Content = data.Content,
            ToolName = data.ToolName,
            Title = data.Title,
            Status = data.Status,
            ExpanderTitle = data.ExpanderTitle,
            BodyMode = data.BodyMode,
            Body = data.Body,
            IsStreaming = data.IsStreaming,
            ParentId = data.ParentId,
            Label = data.Label,
            Actions = data.Actions,
            Images = urls
        };
    }

    private string? WriteImage(string dataUri)
    {
        try
        {
            // data:<media type>;base64,<payload>
            var comma = dataUri.IndexOf(',');
            if (!dataUri.StartsWith("data:", StringComparison.Ordinal) || comma < 0)
                return null;

            var mediaType = dataUri.Substring(5, dataUri.IndexOf(';') - 5);
            var bytes = Convert.FromBase64String(dataUri.Substring(comma + 1));

            var extension = mediaType switch
            {
                "image/png" => ".png",
                "image/jpeg" => ".jpg",
                "image/gif" => ".gif",
                "image/webp" => ".webp",
                _ => ".bin",
            };

            // Content-addressed, so the same image reused across messages is
            // written once.
            string name;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                name = BitConverter.ToString(sha.ComputeHash(bytes), 0, 8).Replace("-", "") + extension;
            }

            var path = Path.Combine(_imageFolder!, name);
            if (!File.Exists(path))
                File.WriteAllBytes(path, bytes);

            return $"https://{ImageHost}/{name}";
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "[ChatWebView] Could not write an image to the image host folder; sending it inline.");
            return null;
        }
    }

    private static string LoadHtmlTemplate()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var showdownJs = ReadEmbeddedResource(assembly, "VsAgentic.UI.Assets.showdown.min.js");
        var highlightJs = ReadEmbeddedResource(assembly, "VsAgentic.UI.Assets.highlight.min.js");
        var templateHtml = ReadEmbeddedResource(assembly, "VsAgentic.UI.Assets.chat-template.html");
        return templateHtml.Replace("{{SHOWDOWN_JS}}", showdownJs).Replace("{{HIGHLIGHT_JS}}", highlightJs);
    }

    private static string ReadEmbeddedResource(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Pushes the current level at the control. Before CoreWebView2 exists this
    /// is a no-op rather than an error, which is why the level is kept in a
    /// field and re-applied when navigation completes.
    /// </summary>
    private void ApplyZoomFactor()
    {
        try
        {
            WebView.ZoomFactor = _zoomFactor;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ChatWebView zoom failed: {ex.Message}");
        }
    }

    private async void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _isWebViewReady = true;
        ApplyZoomFactor();

        // Replay queued operations
        while (_pendingOps.TryDequeue(out var op))
        {
            try { await op(); }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "[ChatWebView] Queued script operation failed.");
            }
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // No new window ever: the chat has nothing that needs one.
        e.Handled = true;
        if (e.IsUserInitiated) OpenInDefaultBrowser(e.Uri);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        // The page itself comes from NavigateToString. A web address here is a
        // link without a target: it would replace the chat with the page.
        if (WebLink.ToOpenableUri(e.Uri) is null) return;
        e.Cancel = true;
        if (e.IsUserInitiated) OpenInDefaultBrowser(e.Uri);
    }

    /// <summary>
    /// Hands a web or mail address to the shell, which opens the user's
    /// default browser or mail program. Anything else is dropped.
    /// </summary>
    private void OpenInDefaultBrowser(string? url)
    {
        var uri = WebLink.ToOpenableUri(url);
        if (uri is null)
        {
            Logger.LogInformation("[ChatWebView] Link not opened, only http, https and mailto go to the browser: {Url}", url);
            return;
        }
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "[ChatWebView] Could not open {Url} in the default browser.", uri.AbsoluteUri);
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var json = e.TryGetWebMessageAsString();
        if (json is null) return;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();

            if (type == "fileLink")
            {
                var path = root.GetProperty("path").GetString();
                var action = root.GetProperty("action").GetString() switch
                {
                    "open" => FileLinkAction.Open,
                    "openWithDefaultApp" => FileLinkAction.OpenWithDefaultApp,
                    "copyPath" => FileLinkAction.CopyPath,
                    "copyContents" => FileLinkAction.CopyContents,
                    "showInExplorer" => FileLinkAction.ShowInExplorer,
                    _ => (FileLinkAction?)null,
                };
                if (!string.IsNullOrEmpty(path) && action.HasValue)
                    FileLinkRequested?.Invoke(path!, action.Value);
            }
            else if (type == "fileLinkInfo")
            {
                var path = root.GetProperty("path").GetString();
                var request = root.GetProperty("request").GetInt32();
                if (!string.IsNullOrEmpty(path))
                    _ = DescribeFileLinkAsync(path!, request);
            }
            else if (type == "resolveFileNames")
            {
                foreach (var name in root.GetProperty("names").EnumerateArray()
                    .Select(n => n.GetString())
                    .Where(n => !string.IsNullOrEmpty(n) && n!.Length <= 255)
                    .Take(MaxFileNamesPerLookup))
                {
                    _fileNamesToFind.Add(name!);
                }
                if (!_findingFileNames && _fileNamesToFind.Count > 0)
                    _ = ResolveFileNamesAsync();
            }
            else if (type == "openUrl")
            {
                OpenInDefaultBrowser(root.GetProperty("url").GetString());
            }
            else if (type == "zoom")
            {
                ZoomChangeRequested?.Invoke(root.GetProperty("step").GetInt32());
            }
            else if (type == "attachFiles")
            {
                AttachFilesRequested?.Invoke();
            }
            else if (type == "moveToBackground")
            {
                var id = root.GetProperty("id").GetString();
                if (!string.IsNullOrEmpty(id))
                    MoveToBackgroundRequested?.Invoke(id!);
            }
            else if (type == "readAloud")
            {
                var id = root.GetProperty("id").GetString();
                var text = root.GetProperty("text").GetString();
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(text))
                    ReadAloudRequested?.Invoke(id!, text!);
            }
            else if (type == "readAloudOptions")
            {
                ReadAloudOptionsRequested?.Invoke();
            }
            else if (type == "readAloudPause")
            {
                ReadAloudPauseRequested?.Invoke();
            }
            else if (type == "diff")
            {
                var id = root.GetProperty("id").GetString();
                if (!string.IsNullOrEmpty(id))
                    DiffRequested?.Invoke(id!);
            }
            else if (type == "turnDiff")
            {
                var id = root.GetProperty("id").GetString();
                if (!string.IsNullOrEmpty(id) && root.TryGetProperty("index", out var index) && index.TryGetInt32(out var i))
                    TurnDiffRequested?.Invoke(id!, i);
            }
            else if (type == "noticeAction")
            {
                var id = root.GetProperty("id").GetString();
                var action = root.GetProperty("action").GetString();
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(action))
                    NoticeActionRequested?.Invoke(id!, action!);
            }
            else if (type == "click")
            {
                Clicked?.Invoke();
            }
            else if (type == "focus")
            {
                ContentFocusChanged?.Invoke(root.GetProperty("hasFocus").GetBoolean());
            }
        }
        catch
        {
            // Ignore malformed messages
        }
    }

    /// <summary>
    /// Looks the waiting names up and hands the answer back to the page. Every
    /// name gets an answer, found or not, so the page stops waiting for it.
    /// Only one search runs at a time: names the page asks for meanwhile wait,
    /// and the next search takes them together. The page asks for each name
    /// once, so the names waiting are no more than the chat holds.
    /// </summary>
    private async Task ResolveFileNamesAsync()
    {
        _findingFileNames = true;
        try
        {
            while (_fileNamesToFind.Count > 0)
            {
                var names = _fileNamesToFind.Take(MaxFileNamesPerLookup).ToList();
                foreach (var name in names) _fileNamesToFind.Remove(name);

                IReadOnlyDictionary<string, string> found = new Dictionary<string, string>();
                try
                {
                    if (FileNameResolver is { } resolver)
                        found = await resolver(names);
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[ChatWebView] File name lookup failed.");
                }

                var answer = names.ToDictionary(
                    n => n,
                    n => found.TryGetValue(n, out var path) ? path : null,
                    StringComparer.OrdinalIgnoreCase);
                await ExecuteOrQueueAsync($"fileNamesResolved({JsonSerializer.Serialize(answer)})");
            }
        }
        finally
        {
            _findingFileNames = false;
        }
    }

    /// <summary>
    /// Answers the menu that has just opened on a file link. The page shows
    /// the menu at once and fills in the program name when this arrives.
    /// </summary>
    private async Task DescribeFileLinkAsync(string path, int request)
    {
        FileLinkInfo? info = null;
        try
        {
            if (FileLinkInfoProvider is { } provider)
                info = await provider(path);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "[ChatWebView] File link info failed.");
        }
        if (info is null) return;

        var answer = new
        {
            found = info.Found,
            appName = info.AppName,
            appIcon = info.AppIcon,
            isProgram = info.IsProgram,
            textProblem = info.TextProblem,
            outsideWorkspace = info.OutsideWorkspace,
        };
        await ExecuteOrQueueAsync($"fileLinkInfo({request}, {JsonSerializer.Serialize(answer)})");
    }

    // --- Public API ---

    public Task AddMessageAsync(string id, ChatItemType type, ChatMessageData data)
    {
        // The script is built when it runs, not when it is queued: the image
        // host folder only exists after EnsureCoreWebView2Async, and a message
        // that arrives before then would otherwise be materialized against a
        // null folder and carry its images inline. See ExecuteOrQueueAsync.
        return ExecuteOrQueueAsync(() =>
            $"addMessage({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(type.ToString())}, {JsonSerializer.Serialize(MaterializeImages(data))})");
    }

    /// <summary>
    /// Replaces the buttons under a row VsAgentic wrote; an empty list
    /// removes them.
    /// </summary>
    public Task SetNoticeActionsAsync(string id, IReadOnlyList<ChatNoticeAction> actions)
    {
        return ExecuteOrQueueAsync(
            $"setNoticeActions({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(actions)})");
    }

    public Task UpdateContentAsync(string id, string content)
    {
        return ExecuteOrQueueAsync(
            $"updateContent({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(content)})");
    }

    public Task UpdateStatusAsync(string id, OutputItemStatus status, string expanderTitle)
    {
        return ExecuteOrQueueAsync(
            $"updateStatus({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(status.ToString())}, {JsonSerializer.Serialize(expanderTitle)})");
    }

    public Task SetBackgroundStateAsync(string id, BackgroundStepState state, string? summary)
    {
        return ExecuteOrQueueAsync(
            $"setBackgroundState({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(state.ToString())}, {JsonSerializer.Serialize(summary)})");
    }

    /// <summary>
    /// Offers "Run in background" on a step that is still running. The page
    /// takes the button away when the step completes or moves.
    /// </summary>
    public Task SetCanMoveToBackgroundAsync(string id)
    {
        return ExecuteOrQueueAsync(
            $"setCanMoveToBackground({JsonSerializer.Serialize(id)})");
    }

    /// <summary>
    /// Offers a diff on a step that changed a file, or shows
    /// <paramref name="summary"/> instead when there is no diff to show.
    /// </summary>
    public Task SetFileChangeAsync(string id, string? summary)
    {
        return ExecuteOrQueueAsync(
            $"setFileChange({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(summary)})");
    }

    /// <summary>Takes the Diff button from one file on a turn's card.</summary>
    public Task DropTurnDiffAsync(string cardId, int index)
    {
        return ExecuteOrQueueAsync(
            $"dropTurnDiff({JsonSerializer.Serialize(cardId)}, {index})");
    }

    /// <summary>
    /// Shows what the subagent of an Agent step is doing now. The page drops
    /// the line when the subagent ends.
    /// </summary>
    public Task SetStepProgressAsync(string id, string summary)
    {
        return ExecuteOrQueueAsync(
            $"setStepProgress({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(summary)})");
    }

    public Task SetBodyAsync(string id, string body, OutputBodyMode bodyMode)
    {
        return ExecuteOrQueueAsync(
            $"setBody({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(body)}, {JsonSerializer.Serialize(bodyMode.ToString())})");
    }

    /// <summary>
    /// Shows the images a tool step returned. Like the images of a message,
    /// they go to the page as virtual-host URLs, written when the script runs.
    /// </summary>
    public Task SetImagesAsync(string id, List<string> images)
    {
        return ExecuteOrQueueAsync(() =>
            $"setImages({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(MaterializeImages(new ChatMessageData { Images = images }).Images)})");
    }

    public Task CompleteMessageAsync(string id)
    {
        return ExecuteOrQueueAsync(
            $"completeMessage({JsonSerializer.Serialize(id)})");
    }

    /// <summary>
    /// Shows a side question in the panel over the bottom of the chat, with
    /// a placeholder until <see cref="SetSideAnswerAsync"/> brings its answer.
    /// Replaces the question shown before.
    /// </summary>
    public Task ShowSideQuestionAsync(string id, string question)
    {
        return ExecuteOrQueueAsync(
            $"showSideQuestion({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(question)})");
    }

    /// <summary>
    /// Puts the answer (Markdown) or the error into the panel, if it still
    /// shows the question with this id.
    /// </summary>
    public Task SetSideAnswerAsync(string id, string? markdown, string? error)
    {
        return ExecuteOrQueueAsync(
            $"setSideAnswer({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(markdown)}, {JsonSerializer.Serialize(error)})");
    }

    public Task ClearAllAsync()
    {
        return ExecuteOrQueueAsync("clearAll()");
    }

    /// <summary>
    /// Closes the folded run of steps the chat is currently collecting into.
    /// Called when the turn ends, so a run the model finished on stops
    /// presenting itself as still in flight.
    /// </summary>
    public Task EndActivityAsync()
    {
        return ExecuteOrQueueAsync("endActivity()");
    }

    public Task LoadMessagesAsync(IEnumerable<ChatMessageData> messages)
    {
        // Restoring a session normally wins the race against WebView2 startup,
        // so this is the call that would have gone out inline. The list is taken
        // now, the images are written when the script runs.
        var snapshot = messages.ToList();
        return ExecuteOrQueueAsync(() =>
            $"loadMessages({JsonSerializer.Serialize(snapshot.Select(MaterializeImages))})");
    }

    /// <summary>
    /// Opens the find bar over the chat and gives it the keyboard focus. The
    /// page opens it on its own when Ctrl+F is pressed inside it; this is for
    /// the key pressed anywhere else in the window.
    /// </summary>
    public Task OpenFindAsync()
    {
        WebView.Focus();
        return ExecuteOrQueueAsync("openFind()");
    }

    /// <summary>
    /// Moves to the next match (+1) or the previous one (-1), or opens the find
    /// bar when it is closed. For F3 and Shift+F3 pressed outside the page.
    /// </summary>
    public Task FindNextAsync(int direction)
    {
        WebView.Focus();
        return ExecuteOrQueueAsync($"findNext({(direction < 0 ? -1 : 1)})");
    }

    /// <summary>
    /// Scrolls to a message, opens what folds it away and marks its last
    /// paragraph for a moment. For "Show in chat" on the pinned question.
    /// </summary>
    public Task RevealMessageAsync(string id)
    {
        return ExecuteOrQueueAsync(
            $"revealMessage({JsonSerializer.Serialize(id)})");
    }

    public Task SetThemeColorsAsync(Dictionary<string, string> colors)
    {
        var json = JsonSerializer.Serialize(colors);
        return ExecuteOrQueueAsync($"setThemeColors({json})");
    }

    private Task ExecuteOrQueueAsync(string script) => ExecuteOrQueueAsync(() => script);

    /// <summary>
    /// Runs the script now, or builds and runs it once the page is up. The
    /// factory is called at that later point, so anything the script needs from
    /// the initialized WebView — the image host folder above all — is in place
    /// by the time it is read.
    /// </summary>
    private Task ExecuteOrQueueAsync(Func<string> script)
    {
        if (_isWebViewReady)
        {
            return ExecuteScriptSafeAsync(script());
        }

        var tcs = new TaskCompletionSource<bool>();
        _pendingOps.Enqueue(async () =>
        {
            // The caller awaits this task, and building the script can now throw
            // where before it could not, so completion is in a finally.
            try { await ExecuteScriptSafeAsync(script()); }
            finally { tcs.TrySetResult(true); }
        });
        return tcs.Task;
    }

    /// <summary>Marks the reply that is being read aloud, or none (null).</summary>
    public Task SetReadingAsync(string? id, bool paused) =>
        ExecuteScriptSafeAsync($"setReading({JsonSerializer.Serialize(id)}, {JsonSerializer.Serialize(paused)})");

    private async Task ExecuteScriptSafeAsync(string script)
    {
        try
        {
            await WebView.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "[ChatWebView] Script execution failed: {Script}", script);
        }
    }
}
