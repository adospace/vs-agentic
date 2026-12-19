using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.Shell;
using VsAgentic.Services.ClaudeCli;
using VsAgentic.Services.Plugins;

namespace VsAgentic.VSExtension.Options;

/// <summary>
/// Tools › Options › VsAgentic › Plugins: the plugins loaded into a chat.
///
/// The page stores nothing in the registry. Turning a plugin on or off is
/// written to the plugins folder on OK or Apply; Add, Remove and the plugin's
/// own buttons act at once and say so.
/// </summary>
[ComVisible(true)]
[Guid("3b8f6a1e-52c4-4d07-9f3e-8a1d2c6b7e94")]
public sealed class PluginsOptionsPage : UIElementDialogPage
{
    private PluginsOptionsControl? _control;

    protected override UIElement Child => _control ??= new PluginsOptionsControl();

    private bool _loaded;

    protected override void OnActivate(CancelEventArgs e)
    {
        base.OnActivate(e);
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_loaded) return;
        ((PluginsOptionsControl)Child).Reload(keepPending: false);
        _loaded = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _loaded = false;
        base.OnClosed(e);
    }

    protected override void OnApply(PageApplyEventArgs e)
    {
        if (e.ApplyBehavior == ApplyKind.Apply && _control is not null && !_control.Apply(out var error))
        {
            e.ApplyBehavior = ApplyKind.CancelNoNavigate;
            MessageBox.Show(error, "VsAgentic", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        base.OnApply(e);
    }

    public override void SaveSettingsToStorage() { }
    public override void LoadSettingsFromStorage() { }
}

/// <summary>The content of <see cref="PluginsOptionsPage"/>.</summary>
internal sealed class PluginsOptionsControl : ScrollViewer
{
    // Signing in waits for the browser.
    private static readonly TimeSpan ActionTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(20);

    private readonly StackPanel _list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly List<PluginRow> _rows = new List<PluginRow>();

    // The picker opens where it was last left, for as long as Visual Studio runs.
    private static string? _lastFolder;

    // The same folder VsAgenticOptions.PluginsFolder defaults to; nothing sets another.
    private static string Root => PluginCatalog.DefaultRoot;

    public PluginsOptionsControl()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

        var panel = new StackPanel { Margin = new Thickness(4) };
        panel.Children.Add(Heading("Plugins"));
        panel.Children.Add(Note(
            "A plugin gives Claude more tools (an MCP server) and skills. It is a Claude Code plugin folder. " +
            "A plugin runs its own programs on this computer with your rights, so add only plugins you trust. " +
            "A change applies to chats started after it."));
        panel.Children.Add(Note(
            "Turning a plugin off hides its tools from the chat. It does not end its access: its program and its " +
            "sign-in stay on this computer, and Claude can still run them with its shell tools. Sign out removes the access."));
        panel.Children.Add(_list);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var add = Button("Add from folder…", "Copies a plugin folder into the plugins folder and turns it on. Acts at once.");
        add.Click += (_, _) => AddFromFolder();
        var open = Button("Open plugins folder", Root);
        open.Click += (_, _) => OpenFolder(Root);
        buttons.Children.Add(add);
        buttons.Children.Add(open);
        panel.Children.Add(buttons);
        panel.Children.Add(_status);

        panel.Children.Add(Heading("claude.ai connectors"));
        panel.Children.Add(Note(
            "Connectors you added on claude.ai, such as Gmail or Google Drive, for the account the Claude CLI is signed in to. " +
            "Turn on the ones a chat may use. Turning one off hides its tools; disconnecting it on claude.ai " +
            "(Settings › Connectors) ends its access. With an API key there are no connectors."));
        panel.Children.Add(_connectorList);
        _refreshConnectors.HorizontalAlignment = HorizontalAlignment.Left;
        _refreshConnectors.Margin = new Thickness(0, 6, 0, 0);
        _refreshConnectors.Click +=(_, _) => ThreadHelper.JoinableTaskFactory.RunAsync(RefreshConnectorsAsync).FileAndForget("VsAgentic/ConnectorsRefresh");
        panel.Children.Add(_refreshConnectors);
        panel.Children.Add(_connectorStatus);

        Content = panel;
    }

    private readonly StackPanel _connectorList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _refreshConnectors = Button("Refresh from claude.ai",
        "Starts the Claude CLI for a moment, without a model turn, and reads the connectors of the signed-in account. " +
        "Your own MCP servers from ~/.claude.json start for that moment too.");
    private readonly TextBlock _connectorStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private List<ClaudeAiConnector> _connectors = new List<ClaudeAiConnector>();
    private readonly Dictionary<string, CheckBox> _connectorBoxes = new Dictionary<string, CheckBox>(StringComparer.Ordinal);

    private void ShowConnectors()
    {
        _connectorList.Children.Clear();
        _connectorBoxes.Clear();
        foreach (var c in _connectors)
        {
            var display = c.Name.StartsWith("claude.ai ", StringComparison.Ordinal) ? c.Name.Substring("claude.ai ".Length) : c.Name;
            var box = new CheckBox
            {
                Content = new TextBlock { Text = display, FontWeight = FontWeights.SemiBold },
                IsChecked = c.Enabled,
                ToolTip = c.Url,
                Margin = new Thickness(0, 4, 0, 0),
            };
            _connectorBoxes[c.Id] = box;
            _connectorList.Children.Add(box);
            var status = c.Status switch
            {
                "connected" => "Connected",
                "needs-auth" => "Needs sign-in on claude.ai",
                "" => "",
                _ => c.Status,
            };
            if (status.Length > 0)
            {
                var note = Note(status);
                note.Margin = new Thickness(20, 0, 0, 2);
                _connectorList.Children.Add(note);
            }
        }
        if (_connectors.Count == 0)
            _connectorList.Children.Add(Note("None listed yet. Refresh from claude.ai reads them."));
    }

    private async Task RefreshConnectorsAsync()
    {
        _refreshConnectors.IsEnabled = false;
        _connectorStatus.Text = "Reading the connectors…";
        try
        {
            // Unsaved choices on the page are kept.
            var current = _connectors.Select(c => new ClaudeAiConnector(c.Name, c.Url, c.Id, c.Status, IsConnectorOn(c))).ToList();
            var fresh = await ClaudeAiConnectors.FetchAsync(VsAgenticPackage.ClaudeCliPathSetting, TimeSpan.FromSeconds(60));
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _connectors = ClaudeAiConnectors.Merge(fresh, current).ToList();
            ClaudeAiConnectors.Save(Root, _connectors.Select(c => new ClaudeAiConnector(c.Name, c.Url, c.Id, c.Status,
                ClaudeAiConnectors.Load(Root).Any(s => s.Id == c.Id && s.Enabled))));
            ShowConnectors();
            _connectorStatus.Text = fresh.Count == 0
                ? "The account has no connectors, or the CLI is signed in with an API key."
                : $"Found {fresh.Count} connector{(fresh.Count == 1 ? "" : "s")}. Turn one on and click OK, then start a new chat.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            _connectorStatus.Text = ex.Message;
        }
        finally
        {
            _refreshConnectors.IsEnabled = true;
        }
    }

    private bool IsConnectorOn(ClaudeAiConnector c) =>
        _connectorBoxes.TryGetValue(c.Id, out var box) ? box.IsChecked == true : c.Enabled;

    public void Reload(bool keepPending)
    {
        var pending = keepPending
            ? _rows.Where(r => r.IsChanged).ToDictionary(r => r.Plugin.Name, r => r.IsOn, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<InstalledPlugin> plugins;
        try
        {
            plugins = PluginCatalog.Load(Root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            plugins = Array.Empty<InstalledPlugin>();
            _status.Text = "The plugins could not be read: " + ex.Message;
        }

        _rows.Clear();
        _list.Children.Clear();
        foreach (var plugin in plugins)
        {
            var row = new PluginRow(plugin, this);
            if (pending.TryGetValue(plugin.Name, out var on)) row.IsOn = on;
            _rows.Add(row);
            _list.Children.Add(row.Element);
            _ = row.RefreshStatusAsync();
        }
        if (plugins.Count == 0)
            _list.Children.Add(Note("No plugins yet. Add from folder… copies one in."));

        if (!keepPending)
        {
            _connectors = ClaudeAiConnectors.Load(Root).ToList();
            _connectorStatus.Text = "";
            ShowConnectors();
        }
    }

    public bool Apply(out string error)
    {
        error = "";
        var failed = new List<string>();
        foreach (var row in _rows.Where(r => r.IsChanged))
        {
            try
            {
                PluginCatalog.SetEnabled(Root, row.Plugin.Name, row.IsOn);
                row.MarkSaved();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add($"{row.Plugin.Name}: {ex.Message}");
            }
        }

        if (_connectors.Any(c => IsConnectorOn(c) != c.Enabled))
        {
            try
            {
                _connectors = _connectors.Select(c => new ClaudeAiConnector(c.Name, c.Url, c.Id, c.Status, IsConnectorOn(c))).ToList();
                ClaudeAiConnectors.Save(Root, _connectors);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add("claude.ai connectors: " + ex.Message);
            }
        }
        if (failed.Count == 0) return true;
        error = "Some plugins could not be turned on or off:\n\n" + string.Join("\n", failed);
        return false;
    }

    private void AddFromFolder()
    {
        var owner = PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source ? source.Handle : IntPtr.Zero;
        var folder = FolderPicker.Pick(owner, "Pick the plugin folder (the one with .claude-plugin\\plugin.json)", _lastFolder);
        if (folder is null) return;
        _lastFolder = folder;

        // A folder one level up, such as bin\Release, is taken when it holds exactly one plugin.
        if (!File.Exists(Path.Combine(folder, ".claude-plugin", "plugin.json")))
        {
            var inside = Directory.GetDirectories(folder)
                .Where(d => File.Exists(Path.Combine(d, ".claude-plugin", "plugin.json")))
                .ToList();
            if (inside.Count == 1) folder = inside[0];
        }

        try
        {
            var plugin = PluginCatalog.Install(Root, folder);
            Reload(keepPending: true);
            _status.Text = $"Added {plugin.Name} {plugin.Version} and turned it on. Start a new chat to use it.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _status.Text = "The plugin could not be added: " + ex.Message +
                (ex is IOException or UnauthorizedAccessException ? " A chat that uses it may hold its files: close the chat and try again." : "");
        }
    }

    private async Task RemoveAsync(PluginRow row)
    {
        var plugin = row.Plugin;
        if (row.RevokeAction is { } revoke)
        {
            // The sign-in outlives the folder, and a copy of the program elsewhere could still use it.
            var answer = MessageBox.Show(
                $"Remove the plugin {plugin.Name}? Its folder is deleted.\n\n" +
                $"{revoke.Label} first? Yes ends its access now. No keeps its sign-in in {plugin.DataFolder}, for when you add it again.",
                "VsAgentic", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.Yes) await row.RevokeAsync();
        }
        else if (MessageBox.Show($"Remove the plugin {plugin.Name}? Its folder is deleted. Its data (such as a sign-in) stays in {plugin.DataFolder}.",
                "VsAgentic", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        try
        {
            PluginCatalog.Remove(Root, plugin.Name);
            Reload(keepPending: true);
            _status.Text = $"Removed {plugin.Name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"{plugin.Name} could not be removed: {ex.Message} A chat that uses it may hold its files: close the chat and try again.";
        }
    }

    internal static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }
        catch { }
    }

    internal static TextBlock Heading(string text) =>
        new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) };

    internal static TextBlock Note(string text) =>
        new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 2, 0, 2) };

    internal static Button Button(string text, string? tooltip = null) =>
        new Button { Content = text, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0), ToolTip = tooltip };

    /// <summary>One plugin: on/off, what it brings, its buttons and status line.</summary>
    private sealed class PluginRow
    {
        private readonly CheckBox _on;
        private readonly TextBlock _statusLine;
        private readonly List<Button> _actionButtons = new List<Button>();
        private bool _saved;

        public PluginRow(InstalledPlugin plugin, PluginsOptionsControl owner)
        {
            Plugin = plugin;
            _saved = plugin.Enabled;

            var title = plugin.Name + (plugin.Version is null ? "" : " " + plugin.Version);
            _on = new CheckBox
            {
                Content = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold },
                IsChecked = plugin.Enabled,
                IsEnabled = plugin.Error is null,
                ToolTip = plugin.Folder,
            };

            _on.Unchecked += (_, _) => OfferToRevoke();

            var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
            panel.Children.Add(_on);

            var details = new StackPanel { Margin = new Thickness(20, 0, 0, 0) };
            if (plugin.Description is not null) details.Children.Add(Note(plugin.Description));
            details.Children.Add(Note(Brings(plugin)));
            if (plugin.Error is not null)
                details.Children.Add(new TextBlock { Text = plugin.Error, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });

            _statusLine = Note("");
            _statusLine.Visibility = Visibility.Collapsed;
            details.Children.Add(_statusLine);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            foreach (var action in plugin.Error is null ? plugin.Actions : Array.Empty<PluginCommand>())
            {
                var b = Button(action.Label, "Runs " + Path.GetFileName(action.Command) + " " + string.Join(" ", action.Args) + ". Acts at once.");
                b.Click += (_, _) => ThreadHelper.JoinableTaskFactory.RunAsync(() => RunActionAsync(action)).FileAndForget("VsAgentic/PluginAction");
                _actionButtons.Add(b);
                buttons.Children.Add(b);
            }
            var open = Button("Open folder", plugin.Folder);
            open.Click += (_, _) => OpenFolder(plugin.Folder);
            var remove = Button("Remove", "Deletes the plugin's folder. Acts at once.");
            remove.Click += (_, _) => ThreadHelper.JoinableTaskFactory.RunAsync(() => owner.RemoveAsync(this)).FileAndForget("VsAgentic/PluginRemove");
            buttons.Children.Add(open);
            buttons.Children.Add(remove);
            details.Children.Add(buttons);

            panel.Children.Add(details);
            Element = panel;
        }

        public InstalledPlugin Plugin { get; }
        public UIElement Element { get; }

        public bool IsOn
        {
            get => _on.IsChecked == true;
            set
            {
                // Restoring a pending choice after Add or Remove is not the user turning it off.
                _restoring = true;
                try { _on.IsChecked = value; }
                finally { _restoring = false; }
            }
        }

        private bool _restoring;

        /// <summary>The action that ends the plugin's access, such as Sign out; null when it has none.</summary>
        public PluginCommand? RevokeAction =>
            Plugin.Error is null ? Plugin.Actions.FirstOrDefault(a => a.RevokesAccess) : null;

        /// <summary>
        /// Turning off only hides the tools, so a plugin that can end its
        /// access is offered to do that at once.
        /// </summary>
        private void OfferToRevoke()
        {
            if (_restoring || RevokeAction is not { } revoke) return;
            var answer = MessageBox.Show(
                $"Also {revoke.Label.ToLowerInvariant()} of {Plugin.Name}?\n\n" +
                "Turning a plugin off only hides its tools from the chat. Its program and its sign-in stay on this " +
                $"computer, and Claude can still run them with its shell tools. {revoke.Label} ends that access now; " +
                "you can sign in again later.",
                "VsAgentic", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (answer == MessageBoxResult.Yes) RunRevoke();
        }

        /// <summary>Runs the revoke action and waits for it. Used before the plugin's folder is deleted.</summary>
        public Task RevokeAsync() => RevokeAction is { } revoke ? RunActionAsync(revoke) : Task.CompletedTask;

        private void RunRevoke() =>
            ThreadHelper.JoinableTaskFactory.RunAsync(RevokeAsync).FileAndForget("VsAgentic/PluginRevoke");

        public bool IsChanged => Plugin.Error is null && IsOn != _saved;
        public void MarkSaved() => _saved = IsOn;

        public async Task RefreshStatusAsync()
        {
            if (Plugin.Status is null || Plugin.Error is not null) return;
            ShowStatus("Checking…");
            try
            {
                var result = await PluginCommandRunner.RunAsync(Plugin, Plugin.Status, StatusTimeout);
                ShowStatus(result.ExitCode is null ? "The status check did not answer." : result.LastLine(fromError: !result.Succeeded));
            }
            catch (Exception ex)
            {
                ShowStatus("The status check could not run: " + ex.Message);
            }
        }

        private async Task RunActionAsync(PluginCommand action)
        {
            foreach (var b in _actionButtons) b.IsEnabled = false;
            ShowStatus(action.Label + "… a browser window may open.");
            var succeeded = false;
            try
            {
                var result = await PluginCommandRunner.RunAsync(Plugin, action, ActionTimeout);
                succeeded = result.Succeeded;
                ShowStatus(result.ExitCode is null
                    ? action.Label + " did not finish in time and was stopped."
                    : result.LastLine(fromError: !result.Succeeded));
            }
            catch (Exception ex)
            {
                ShowStatus(action.Label + " could not run: " + ex.Message);
            }
            finally
            {
                foreach (var b in _actionButtons) b.IsEnabled = true;
            }
            // A failure keeps its own message on screen.
            if (succeeded && Plugin.Status is not null) await RefreshStatusAsync();
        }

        private void ShowStatus(string text)
        {
            _statusLine.Text = text;
            _statusLine.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string Brings(InstalledPlugin plugin)
        {
            var parts = new List<string>();
            if (plugin.McpServers.Count > 0)
                parts.Add("tools from " + string.Join(", ", plugin.McpServers.Select(s => s.ServerName)));
            if (plugin.HasSkills) parts.Add("skills");
            return parts.Count == 0 ? "Brings nothing VsAgentic can load." : "Brings " + string.Join(" and ", parts) + ".";
        }
    }
}
