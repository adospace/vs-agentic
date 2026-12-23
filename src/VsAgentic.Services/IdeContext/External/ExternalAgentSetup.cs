using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.ClaudeCli;

namespace VsAgentic.Services.IdeContext.External;

/// <summary>Where the files for other agents are, under <c>%LOCALAPPDATA%\VsAgentic</c>.</summary>
public static class ExternalAgentPaths
{
    private static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VsAgentic");

    /// <summary>One file for each open Visual Studio that other agents can use.</summary>
    public static string InstancesDirectory => Path.Combine(Root, "instances");

    /// <summary>The copy of the MCP helper that other agents start.</summary>
    public static string HelperDirectory => Path.Combine(Root, "mcp");

    /// <summary>
    /// The path the user gives to another agent. It stays the same when
    /// VsAgentic is updated, unlike the helper the chats use.
    /// </summary>
    public static string HelperPath => Path.Combine(HelperDirectory, HelperName + ".exe");

    internal const string HelperName = "vsagentic-mcp";
}

/// <summary>The command or configuration that adds the server to one agent.</summary>
public sealed class ExternalAgentCommand
{
    public string Agent { get; }

    /// <summary>What to do with the text.</summary>
    public string Hint { get; }

    /// <summary>What the user copies.</summary>
    public string Text { get; }

    public ExternalAgentCommand(string agent, string hint, string text)
    {
        Agent = agent;
        Hint = hint;
        Text = text;
    }
}

/// <summary>
/// Installs the MCP helper at its fixed path and says how to add it to other agents.
/// </summary>
public static class ExternalAgentSetup
{
    private const string BuiltHelperName = "vsagentic-mcp-permissions";
    private const string MarkerFileName = ".installed";
    private const string OldFileMark = ".old-";

    public static IReadOnlyList<ExternalAgentCommand> BuildCommands(string helperPath)
    {
        var path = JsonSerializer.Serialize(helperPath, new JsonSerializerOptions
        {
            // Only the path of a file: keep letters such as č readable.
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

        return new[]
        {
            // "--" in quotes: PowerShell removes a bare one before the claude.ps1 script gets it.
            new ExternalAgentCommand(
                "Claude Code",
                "Run in a terminal:",
                $"claude mcp add --scope user vsagentic \"--\" \"{helperPath}\" --connect"),
            new ExternalAgentCommand(
                "Codex",
                "Run in a terminal:",
                $"codex mcp add vsagentic \"--\" \"{helperPath}\" --connect"),
            new ExternalAgentCommand(
                "VS Code",
                "Add to the file that the command \"MCP: Open User Configuration\" opens:",
                "{\n" +
                "  \"servers\": {\n" +
                "    \"vsagentic\": {\n" +
                "      \"type\": \"stdio\",\n" +
                $"      \"command\": {path},\n" +
                "      \"args\": [\"--connect\", \"--folder\", \"${workspaceFolder}\"]\n" +
                "    }\n" +
                "  }\n" +
                "}"),
        };
    }

    /// <summary>
    /// Copies the helper to its fixed path and writes the list of tools next
    /// to it. The helper answers <c>tools/list</c> from that file, so an agent
    /// that starts before Visual Studio still knows the tools.
    /// </summary>
    public static string Install(IdeContextRegistry registry, ILogger logger)
        => Install(
            Path.GetDirectoryName(ClaudeCliProcessHost.ResolveHelperExePath(logger))!,
            ExternalAgentPaths.HelperDirectory,
            registry.BuildToolsJson(),
            logger);

    internal static string Install(string sourceDirectory, string targetDirectory, string toolsJson, ILogger logger)
    {
        // Two Visual Studio windows may start at the same time.
        using var mutex = new Mutex(false, @"Local\VsAgentic.InstallMcpHelper");
        var owned = false;
        try
        {
            try
            {
                owned = mutex.WaitOne(TimeSpan.FromSeconds(30));
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }
            if (!owned) throw new IOException("Another Visual Studio is still installing the MCP helper.");

            Directory.CreateDirectory(targetDirectory);
            RemoveOldFiles(targetDirectory);

            // The source folder is named after the hash of its content.
            var version = Path.GetFileName(sourceDirectory);
            var marker = Path.Combine(targetDirectory, MarkerFileName);
            var helper = Path.Combine(targetDirectory, ExternalAgentPaths.HelperName + ".exe");
            if (!File.Exists(helper) || !File.Exists(marker) || File.ReadAllText(marker) != version)
            {
                foreach (var source in Directory.GetFiles(sourceDirectory))
                {
                    var name = Path.GetFileName(source);
                    if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                    if (name.StartsWith(BuiltHelperName + ".", StringComparison.OrdinalIgnoreCase))
                        name = ExternalAgentPaths.HelperName + name.Substring(BuiltHelperName.Length);
                    Replace(Path.Combine(targetDirectory, name), temp => File.Copy(source, temp));
                }
                File.WriteAllText(marker, version);
                logger.LogInformation("[ExternalTools] Installed the MCP helper {Version} in {Directory}",
                    version, targetDirectory);
            }

            var tools = Path.Combine(targetDirectory, "tools.json");
            if (!File.Exists(tools) || File.ReadAllText(tools) != toolsJson)
                Replace(tools, temp => File.WriteAllText(temp, toolsJson, new UTF8Encoding(false)));
            return helper;
        }
        finally
        {
            if (owned) mutex.ReleaseMutex();
        }
    }

    // An agent may be running the helper. Windows does not let such a file be
    // overwritten, but it can be renamed; the running helper keeps the old one.
    private static void Replace(string path, Action<string> write)
    {
        var temp = path + ".new";
        File.Delete(temp);
        write(temp);
        string? old = null;
        if (File.Exists(path))
        {
            old = path + OldFileMark + Guid.NewGuid().ToString("N");
            File.Move(path, old);
        }
        try
        {
            File.Move(temp, path);
        }
        catch when (old is not null)
        {
            File.Move(old, path);
            throw;
        }
    }

    private static void RemoveOldFiles(string directory)
    {
        foreach (var file in Directory.GetFiles(directory, "*" + OldFileMark + "*"))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still in use; removed at a later start.
            }
        }
    }
}
