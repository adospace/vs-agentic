using System.IO;
using System.Text;
using System.Text.Json;

namespace VsAgentic.Services.Plugins;

/// <summary>
/// One plugin folder under <see cref="PluginCatalog.DefaultRoot"/>.
/// </summary>
public sealed class InstalledPlugin
{
    public InstalledPlugin(string name, string folder)
    {
        Name = name;
        Folder = folder;
    }

    /// <summary>The <c>name</c> from <c>.claude-plugin/plugin.json</c>, or the folder name.</summary>
    public string Name { get; }

    public string Folder { get; }
    public string? Version { get; internal set; }
    public string? Description { get; internal set; }
    public string? Author { get; internal set; }

    /// <summary>Turned on by the user. A plugin copied into the folder by hand starts off.</summary>
    public bool Enabled { get; internal set; }

    /// <summary>The plugin's MCP servers, ready for <c>--mcp-config</c>.</summary>
    public IReadOnlyList<PluginMcpServer> McpServers { get; internal set; } = Array.Empty<PluginMcpServer>();

    /// <summary>The plugin has a <c>skills</c>, <c>commands</c> or <c>agents</c> folder.</summary>
    public bool HasSkills { get; internal set; }

    /// <summary>Why the plugin cannot be used; null when it can.</summary>
    public string? Error { get; internal set; }

    /// <summary>Buttons the Plugins page shows, such as Sign in; from <c>vsagentic.json</c>.</summary>
    public IReadOnlyList<PluginCommand> Actions { get; internal set; } = Array.Empty<PluginCommand>();

    /// <summary>Command whose last output line the Plugins page shows, such as the signed-in account.</summary>
    public PluginCommand? Status { get; internal set; }

    /// <summary>Folder for the plugin's own data (sign-in tokens, settings). Kept when the plugin is removed or updated.</summary>
    public string DataFolder => PluginCatalog.DataFolderFor(Name);
}

/// <summary>
/// A program of the plugin that the Plugins page runs: a button, or the status
/// line. Runs with <c>CLAUDE_PLUGIN_ROOT</c> and <c>CLAUDE_PLUGIN_DATA</c> set,
/// the same as the plugin's MCP server.
/// </summary>
public sealed class PluginCommand
{
    public PluginCommand(string label, string command, IReadOnlyList<string> args, bool revokesAccess = false)
    {
        Label = label;
        Command = command;
        Args = args;
        RevokesAccess = revokesAccess;
    }

    public string Label { get; }
    public string Command { get; }
    public IReadOnlyList<string> Args { get; }

    /// <summary>
    /// The action ends the plugin's access, such as Sign out. Turning a plugin
    /// off only hides its tools from the chat: its program and its stored
    /// sign-in stay usable by anything running as the user, including the
    /// chat's own shell. The Plugins page offers this action when the plugin is
    /// turned off. <c>"revokesAccess": true</c> in <c>vsagentic.json</c>.
    /// </summary>
    public bool RevokesAccess { get; }
}

/// <summary>An MCP server a plugin brings, under the name it gets in our config.</summary>
public sealed class PluginMcpServer
{
    public PluginMcpServer(string configName, string serverName, string json)
    {
        ConfigName = configName;
        ServerName = serverName;
        Json = json;
    }

    /// <summary>
    /// Key in <c>--mcp-config</c>: <c>plugin_&lt;plugin&gt;_&lt;server&gt;</c>, so the
    /// tools are named <c>mcp__plugin_gmail_gmail__search</c>, the same as when
    /// the CLI loads the plugin itself.
    /// </summary>
    public string ConfigName { get; }

    /// <summary>Key in the plugin's own <c>.mcp.json</c>.</summary>
    public string ServerName { get; }

    /// <summary>The server's JSON with <c>${CLAUDE_PLUGIN_ROOT}</c> and <c>${CLAUDE_PLUGIN_DATA}</c> replaced.</summary>
    public string Json { get; }
}

/// <summary>
/// The plugins VsAgentic loads into a chat.
///
/// A plugin is a Claude Code plugin folder: <c>.claude-plugin/plugin.json</c>,
/// and any of <c>.mcp.json</c>, <c>skills/</c>, <c>commands/</c>, <c>agents/</c>.
/// The same folder therefore also works with <c>claude --plugin-dir</c>.
///
/// Plugins live in <c>%APPDATA%\VsAgentic\plugins\&lt;name&gt;</c>, apart from the
/// CLI's own plugins, because the chat runs with <c>--strict-mcp-config</c> and
/// never loads those. Which plugins are on is kept in <c>.state.json</c> in the
/// same folder. Nothing in a repository can add or turn on a plugin.
///
/// Nothing here is tied to the Claude CLI: the MCP servers are plain stdio
/// server entries any agent can start. The CLI host adds the folders with
/// <c>--plugin-dir</c> for the skills, and the servers to <c>--mcp-config</c>,
/// because the CLI skips a plugin's servers under <c>--strict-mcp-config</c>
/// (measured on 2.1.351).
/// </summary>
public static class PluginCatalog
{
    private const string ManifestPath = ".claude-plugin\\plugin.json";
    private const string StateFileName = ".state.json";

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VsAgentic", "plugins");

    /// <summary>Root of the plugins' data folders; see <see cref="InstalledPlugin.DataFolder"/>.</summary>
    public static string DataRoot { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VsAgentic", "plugin-data");

    public static string DataFolderFor(string pluginName) => Path.Combine(DataRoot, pluginName);

    /// <summary>Every plugin folder under <paramref name="root"/>, turned on or not, by name.</summary>
    public static IReadOnlyList<InstalledPlugin> Load(string root)
    {
        var result = new List<InstalledPlugin>();
        if (!Directory.Exists(root)) return result;

        var enabled = ReadEnabled(root);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Directory.GetDirectories(root).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (Path.GetFileName(folder).StartsWith(".", StringComparison.Ordinal)) continue;
            var plugin = Read(folder);
            if (!seen.Add(plugin.Name))
            {
                plugin.Error = $"Another folder already has a plugin named {plugin.Name}.";
            }
            plugin.Enabled = plugin.Error is null && enabled.Contains(plugin.Name);
            result.Add(plugin);
        }
        return result;
    }

    /// <summary>The plugins that are on and can be loaded.</summary>
    public static IReadOnlyList<InstalledPlugin> LoadEnabled(string root) =>
        Load(root).Where(p => p.Enabled).ToList();

    /// <summary>Reads one plugin folder. A broken plugin comes back with <see cref="InstalledPlugin.Error"/> set.</summary>
    public static InstalledPlugin Read(string folder)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\', '/');
        var manifest = Path.Combine(folder, ManifestPath);
        var plugin = new InstalledPlugin(Path.GetFileName(folder), folder);

        if (!File.Exists(manifest))
        {
            plugin.Error = "The folder has no .claude-plugin\\plugin.json.";
            return plugin;
        }

        JsonElement inlineServers = default;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                plugin.Error = "plugin.json is not a JSON object.";
                return plugin;
            }

            if (String(root, "name") is { } name)
            {
                if (!IsValidName(name))
                {
                    plugin.Error = $"The plugin name \"{name}\" may only have letters, digits, '-' and '_'.";
                    return plugin;
                }
                plugin = new InstalledPlugin(name, folder);
            }
            plugin.Version = String(root, "version");
            plugin.Description = String(root, "description");
            plugin.Author = root.TryGetProperty("author", out var author)
                ? author.ValueKind == JsonValueKind.Object ? String(author, "name") : author.ValueKind == JsonValueKind.String ? author.GetString() : null
                : null;
            if (root.TryGetProperty("mcpServers", out var ms)) inlineServers = ms.Clone();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            plugin.Error = "plugin.json could not be read: " + ex.Message;
            return plugin;
        }

        if (!IsValidName(plugin.Name))
        {
            plugin.Error = $"The folder name \"{plugin.Name}\" may only have letters, digits, '-' and '_'.";
            return plugin;
        }

        plugin.HasSkills = new[] { "skills", "commands", "agents" }
            .Any(d => Directory.Exists(Path.Combine(folder, d)));

        try
        {
            plugin.McpServers = ReadServers(plugin, inlineServers);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            plugin.Error = "The MCP servers could not be read: " + ex.Message;
            return plugin;
        }

        try
        {
            ReadHostFile(plugin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            plugin.Error = "vsagentic.json could not be read: " + ex.Message;
        }
        return plugin;
    }

    /// <summary>
    /// <c>vsagentic.json</c> in the plugin folder: what VsAgentic adds to the
    /// Claude Code format. Kept out of plugin.json because the CLI checks that
    /// file against its own schema.
    /// <code>
    /// { "status":  { "command": "${CLAUDE_PLUGIN_ROOT}/bin/x.exe", "args": ["status"] },
    ///   "actions": [ { "label": "Sign in", "command": "…", "args": ["sign-in"] } ] }
    /// </code>
    /// </summary>
    private static void ReadHostFile(InstalledPlugin plugin)
    {
        var path = Path.Combine(plugin.Folder, "vsagentic.json");
        if (!File.Exists(path)) return;

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return;

        if (root.TryGetProperty("status", out var status) && Command(status, plugin, "Status") is { } s)
            plugin.Status = s;
        if (root.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array)
        {
            plugin.Actions = actions.EnumerateArray()
                .Select(a => Command(a, plugin, null))
                .Where(a => a is not null)
                .Select(a => a!)
                .ToList();
        }
    }

    private static PluginCommand? Command(JsonElement e, InstalledPlugin plugin, string? defaultLabel)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var label = String(e, "label") ?? defaultLabel;
        var command = String(e, "command");
        if (label is null || command is null) return null;
        var args = e.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => ExpandText(x.GetString()!, plugin)).ToList()
            : new List<string>();
        var revokes = e.TryGetProperty("revokesAccess", out var r) && r.ValueKind == JsonValueKind.True;
        return new PluginCommand(label, ExpandText(command, plugin), args, revokes);
    }

    private static string ExpandText(string s, InstalledPlugin plugin) => s
        .Replace("${CLAUDE_PLUGIN_ROOT}", plugin.Folder)
        .Replace("${CLAUDE_PLUGIN_DATA}", plugin.DataFolder);

    /// <summary>
    /// Copies a plugin folder into <paramref name="root"/> and turns it on.
    /// A plugin with the same name is replaced; its data folder stays.
    /// </summary>
    public static InstalledPlugin Install(string root, string sourceFolder)
    {
        var source = Read(sourceFolder);
        if (source.Error is not null) throw new InvalidOperationException(source.Error);

        var target = Path.Combine(root, source.Name);
        if (string.Equals(Path.GetFullPath(target).TrimEnd('\\'), source.Folder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The folder is already the installed copy.");

        Directory.CreateDirectory(root);
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        CopyFolder(source.Folder, target);
        SetEnabled(root, source.Name, true);

        var installed = Read(target);
        installed.Enabled = true;
        return installed;
    }

    /// <summary>Deletes the plugin's folder and forgets it was on. The data folder stays, so signing in is not lost.</summary>
    public static void Remove(string root, string name)
    {
        var target = Path.Combine(root, name);
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        SetEnabled(root, name, false);
    }

    public static void SetEnabled(string root, string name, bool enabled)
    {
        var names = ReadEnabled(root);
        if (enabled ? !names.Add(name) : !names.Remove(name)) return;

        Directory.CreateDirectory(root);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteStartArray("enabled");
            foreach (var n in names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)) w.WriteStringValue(n);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        File.WriteAllBytes(Path.Combine(root, StateFileName), ms.ToArray());
    }

    private static HashSet<string> ReadEnabled(string root)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(root, StateFileName);
        try
        {
            if (!File.Exists(path)) return names;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("enabled", out var list)
                && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var n in list.EnumerateArray())
                    if (n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 } s) names.Add(s);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken state file turns every plugin off rather than on.
        }
        return names;
    }

    /// <summary>
    /// The servers from <c>.mcp.json</c>, or from <c>mcpServers</c> in
    /// plugin.json (an object, or the path of a file). Both the
    /// <c>{"mcpServers":{…}}</c> form and a bare map of servers are read, as
    /// the CLI does.
    /// </summary>
    private static IReadOnlyList<PluginMcpServer> ReadServers(InstalledPlugin plugin, JsonElement inline)
    {
        string? json = null;
        if (inline.ValueKind == JsonValueKind.Object)
            json = inline.GetRawText();
        else if (inline.ValueKind == JsonValueKind.String)
            json = File.ReadAllText(ResolveInside(plugin.Folder, inline.GetString()!));
        else if (File.Exists(Path.Combine(plugin.Folder, ".mcp.json")))
            json = File.ReadAllText(Path.Combine(plugin.Folder, ".mcp.json"));
        if (json is null) return Array.Empty<PluginMcpServer>();

        using var doc = JsonDocument.Parse(json);
        var map = doc.RootElement;
        if (map.ValueKind == JsonValueKind.Object && map.TryGetProperty("mcpServers", out var wrapped)) map = wrapped;
        if (map.ValueKind != JsonValueKind.Object) throw new FormatException("mcpServers is not a JSON object.");

        var servers = new List<PluginMcpServer>();
        foreach (var server in map.EnumerateObject())
        {
            if (server.Value.ValueKind != JsonValueKind.Object) continue;
            var configName = Sanitize("plugin_" + plugin.Name + "_" + server.Name);
            servers.Add(new PluginMcpServer(configName, server.Name, Expand(server.Value, plugin)));
        }
        return servers;
    }

    /// <summary>
    /// Rewrites the server entry with the plugin's folders in place of
    /// <c>${CLAUDE_PLUGIN_ROOT}</c> and <c>${CLAUDE_PLUGIN_DATA}</c>, and adds
    /// both as environment variables of a stdio server, as the CLI does for a
    /// plugin's server.
    /// </summary>
    internal static string Expand(JsonElement server, InstalledPlugin plugin)
    {
        var dataFolder = plugin.DataFolder;
        string Replace(string s) => ExpandText(s, plugin);

        var isStdio = server.TryGetProperty("command", out _);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            var wroteEnv = false;
            foreach (var p in server.EnumerateObject())
            {
                if (p.NameEquals("env") && p.Value.ValueKind == JsonValueKind.Object && isStdio)
                {
                    w.WritePropertyName("env");
                    w.WriteStartObject();
                    foreach (var e in p.Value.EnumerateObject())
                    {
                        if (e.NameEquals("CLAUDE_PLUGIN_ROOT") || e.NameEquals("CLAUDE_PLUGIN_DATA")) continue;
                        w.WritePropertyName(e.Name);
                        WriteReplaced(w, e.Value, Replace);
                    }
                    w.WriteString("CLAUDE_PLUGIN_ROOT", plugin.Folder);
                    w.WriteString("CLAUDE_PLUGIN_DATA", dataFolder);
                    w.WriteEndObject();
                    wroteEnv = true;
                    continue;
                }
                w.WritePropertyName(p.Name);
                WriteReplaced(w, p.Value, Replace);
            }
            if (isStdio && !wroteEnv)
            {
                w.WritePropertyName("env");
                w.WriteStartObject();
                w.WriteString("CLAUDE_PLUGIN_ROOT", plugin.Folder);
                w.WriteString("CLAUDE_PLUGIN_DATA", dataFolder);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteReplaced(Utf8JsonWriter w, JsonElement value, Func<string, string> replace)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                w.WriteStringValue(replace(value.GetString()!));
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var item in value.EnumerateArray()) WriteReplaced(w, item, replace);
                w.WriteEndArray();
                break;
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var p in value.EnumerateObject())
                {
                    w.WritePropertyName(p.Name);
                    WriteReplaced(w, p.Value, replace);
                }
                w.WriteEndObject();
                break;
            default:
                value.WriteTo(w);
                break;
        }
    }

    private static string ResolveInside(string folder, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(folder, relative));
        if (!full.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"{relative} is outside the plugin folder.");
        return full;
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(from))
            CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    private static string? String(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    internal static bool IsValidName(string name) =>
        name.Length is > 0 and <= 64 && name.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_');

    private static string Sanitize(string name) =>
        new string(name.Select(c => char.IsLetterOrDigit(c) && c < 128 || c is '-' or '_' ? c : '_').ToArray());
}
