using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using VsAgentic.Services.Plugins;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The plugins folder: what a Claude Code plugin folder brings into a chat,
/// and that only the user turns a plugin on.
/// </summary>
public sealed class PluginCatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vsagentic-plugins-" + Guid.NewGuid().ToString("N"));
    private readonly string _savedDataRoot = PluginCatalog.DataRoot;

    private string Root => Path.Combine(_dir, "plugins");

    public PluginCatalogTests()
    {
        Directory.CreateDirectory(_dir);
        PluginCatalog.DataRoot = Path.Combine(_dir, "data");
    }

    public void Dispose()
    {
        PluginCatalog.DataRoot = _savedDataRoot;
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string MakePlugin(string parent, string folder, string manifest, string? mcp = null, string? host = null, bool skills = false)
    {
        var path = Path.Combine(parent, folder);
        Directory.CreateDirectory(Path.Combine(path, ".claude-plugin"));
        File.WriteAllText(Path.Combine(path, ".claude-plugin", "plugin.json"), manifest);
        if (mcp is not null) File.WriteAllText(Path.Combine(path, ".mcp.json"), mcp);
        if (host is not null) File.WriteAllText(Path.Combine(path, "vsagentic.json"), host);
        if (skills) Directory.CreateDirectory(Path.Combine(path, "skills", "x"));
        return path;
    }

    private const string GmailMcp =
        "{\"mcpServers\":{\"gmail\":{\"command\":\"${CLAUDE_PLUGIN_ROOT}/bin/g.exe\",\"args\":[\"serve\",\"${CLAUDE_PLUGIN_DATA}\"],\"env\":{\"X\":\"1\"}}}}";

    [Fact]
    public void A_plugin_copied_in_by_hand_starts_off()
    {
        MakePlugin(Root, "gmail", "{\"name\":\"gmail\",\"version\":\"0.1.0\"}", GmailMcp);

        var plugin = Assert.Single(PluginCatalog.Load(Root));
        Assert.Equal("gmail", plugin.Name);
        Assert.Equal("0.1.0", plugin.Version);
        Assert.False(plugin.Enabled);
        Assert.Empty(PluginCatalog.LoadEnabled(Root));
    }

    [Fact]
    public void Turning_a_plugin_on_is_kept_in_the_folder()
    {
        MakePlugin(Root, "gmail", "{\"name\":\"gmail\"}", GmailMcp);

        PluginCatalog.SetEnabled(Root, "gmail", true);
        Assert.True(Assert.Single(PluginCatalog.LoadEnabled(Root)).Enabled);

        PluginCatalog.SetEnabled(Root, "gmail", false);
        Assert.Empty(PluginCatalog.LoadEnabled(Root));
    }

    [Fact]
    public void Server_gets_the_plugin_folders_in_its_command_args_and_env()
    {
        var folder = MakePlugin(Root, "gmail", "{\"name\":\"gmail\"}", GmailMcp);

        var server = Assert.Single(PluginCatalog.Read(folder).McpServers);
        Assert.Equal("plugin_gmail_gmail", server.ConfigName);
        Assert.Equal("gmail", server.ServerName);

        using var doc = JsonDocument.Parse(server.Json);
        var s = doc.RootElement;
        var data = Path.Combine(PluginCatalog.DataRoot, "gmail");
        Assert.Equal(folder + "/bin/g.exe", s.GetProperty("command").GetString());
        Assert.Equal(data, s.GetProperty("args")[1].GetString());
        var env = s.GetProperty("env");
        Assert.Equal("1", env.GetProperty("X").GetString());
        Assert.Equal(folder, env.GetProperty("CLAUDE_PLUGIN_ROOT").GetString());
        Assert.Equal(data, env.GetProperty("CLAUDE_PLUGIN_DATA").GetString());
    }

    [Fact]
    public void A_bare_map_of_servers_and_a_remote_server_are_read()
    {
        var folder = MakePlugin(Root, "p", "{\"name\":\"p\"}",
            "{\"docs\":{\"type\":\"http\",\"url\":\"https://example.com/mcp\"}}");

        var server = Assert.Single(PluginCatalog.Read(folder).McpServers);
        using var doc = JsonDocument.Parse(server.Json);
        Assert.Equal("https://example.com/mcp", doc.RootElement.GetProperty("url").GetString());
        // Only a stdio server has an environment.
        Assert.False(doc.RootElement.TryGetProperty("env", out _));
    }

    [Fact]
    public void Servers_in_plugin_json_are_read_and_may_not_point_outside_the_folder()
    {
        var inline = MakePlugin(Root, "a", "{\"name\":\"a\",\"mcpServers\":{\"s\":{\"command\":\"x\"}}}");
        Assert.Equal("plugin_a_s", Assert.Single(PluginCatalog.Read(inline).McpServers).ConfigName);

        var outside = MakePlugin(Root, "b", "{\"name\":\"b\",\"mcpServers\":\"..\\\\a\\\\x.json\"}");
        Assert.Contains("outside the plugin folder", PluginCatalog.Read(outside).Error);
    }

    [Fact]
    public void A_name_with_other_characters_is_refused()
    {
        var folder = MakePlugin(Root, "x", "{\"name\":\"../evil\"}");
        var plugin = PluginCatalog.Read(folder);
        Assert.NotNull(plugin.Error);

        PluginCatalog.SetEnabled(Root, "x", true);
        Assert.Empty(PluginCatalog.LoadEnabled(Root));
    }

    [Fact]
    public void A_folder_without_a_manifest_is_listed_with_an_error()
    {
        Directory.CreateDirectory(Path.Combine(Root, "junk"));
        var plugin = Assert.Single(PluginCatalog.Load(Root));
        Assert.Contains("plugin.json", plugin.Error);
        Assert.False(plugin.Enabled);
    }

    [Fact]
    public void Install_copies_the_folder_turns_it_on_and_replaces_an_older_copy()
    {
        var source = MakePlugin(Path.Combine(_dir, "src"), "build-output", "{\"name\":\"gmail\",\"version\":\"0.1.0\"}", GmailMcp, skills: true);

        var installed = PluginCatalog.Install(Root, source);
        Assert.Equal(Path.Combine(Root, "gmail"), installed.Folder);
        Assert.True(installed.HasSkills);
        Assert.True(Assert.Single(PluginCatalog.LoadEnabled(Root)).Enabled);

        File.WriteAllText(Path.Combine(source, ".claude-plugin", "plugin.json"), "{\"name\":\"gmail\",\"version\":\"0.2.0\"}");
        Assert.Equal("0.2.0", PluginCatalog.Install(Root, source).Version);
        Assert.Single(PluginCatalog.Load(Root));
    }

    [Fact]
    public void Remove_deletes_the_folder_and_keeps_the_data()
    {
        var source = MakePlugin(Path.Combine(_dir, "src"), "g", "{\"name\":\"gmail\"}", GmailMcp);
        var installed = PluginCatalog.Install(Root, source);
        Directory.CreateDirectory(installed.DataFolder);
        File.WriteAllText(Path.Combine(installed.DataFolder, "token.dat"), "x");

        PluginCatalog.Remove(Root, "gmail");

        Assert.Empty(PluginCatalog.Load(Root));
        Assert.True(File.Exists(Path.Combine(installed.DataFolder, "token.dat")));
    }

    [Fact]
    public void Buttons_and_status_come_from_vsagentic_json()
    {
        var folder = MakePlugin(Root, "gmail", "{\"name\":\"gmail\"}", GmailMcp,
            "{\"status\":{\"command\":\"${CLAUDE_PLUGIN_ROOT}/bin/g.exe\",\"args\":[\"status\"]}," +
            "\"actions\":[{\"label\":\"Sign in\",\"command\":\"${CLAUDE_PLUGIN_ROOT}/bin/g.exe\",\"args\":[\"sign-in\"]},{\"label\":\"no command\"}," +
            "{\"label\":\"Sign out\",\"command\":\"g.exe\",\"args\":[\"sign-out\"],\"revokesAccess\":true}]}");

        var plugin = PluginCatalog.Read(folder);
        Assert.Null(plugin.Error);
        Assert.Equal(folder + "/bin/g.exe", plugin.Status!.Command);
        Assert.Equal(2, plugin.Actions.Count);
        var signIn = plugin.Actions[0];
        Assert.Equal("Sign in", signIn.Label);
        Assert.Equal(new[] { "sign-in" }, signIn.Args.ToArray());
        Assert.False(signIn.RevokesAccess);
        Assert.True(plugin.Actions[1].RevokesAccess);
    }

    [Theory]
    [InlineData("status", "status")]
    [InlineData("a b", "\"a b\"")]
    [InlineData("C:\\x y\\", "\"C:\\x y\\\\\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData("", "\"\"")]
    public void Arguments_are_quoted_for_the_command_line(string arg, string expected)
    {
        Assert.Equal(expected, PluginCommandRunner.Quote(arg));
    }
}
