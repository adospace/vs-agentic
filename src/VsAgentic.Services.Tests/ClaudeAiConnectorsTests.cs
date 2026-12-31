using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using VsAgentic.Services.ClaudeCli;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// claude.ai connectors: read from the CLI's mcp_status, kept with the
/// user's choice, and passed to a strict-MCP chat as claudeai-proxy entries.
/// </summary>
public sealed class ClaudeAiConnectorsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vsagentic-connectors-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // The shape of mcp_status on CLI 2.1.351, with a user server and a pending connector.
    private const string Status = @"{""mcpServers"":[
        {""name"":""trello"",""status"":""connected"",""source"":""user"",""config"":{""type"":""stdio"",""command"":""cmd""}},
        {""name"":""claude.ai Gmail"",""status"":""connected"",""source"":""claudeai"",""scope"":""claudeai"",
         ""config"":{""type"":""claudeai-proxy"",""url"":""https://api.anthropic.com/v1/gmail/mcp"",""id"":""mcpsrv_A""}},
        {""name"":""claude.ai Drive"",""status"":""needs-auth"",""source"":""claudeai"",
         ""config"":{""type"":""claudeai-proxy"",""url"":""https://api.anthropic.com/v1/drive/mcp"",""id"":""mcpsrv_B""}},
        {""name"":""broken"",""status"":""failed"",""source"":""claudeai"",""config"":{""type"":""http"",""url"":""x""}}
    ]}";

    [Fact]
    public void Only_claude_ai_proxy_servers_are_read_from_mcp_status()
    {
        using var doc = JsonDocument.Parse(Status);
        var connectors = ClaudeAiConnectors.ParseMcpStatus(doc.RootElement);

        Assert.Equal(new[] { "claude.ai Gmail", "claude.ai Drive" }, connectors.Select(c => c.Name).ToArray());
        Assert.Equal("mcpsrv_A", connectors[0].Id);
        Assert.Equal("needs-auth", connectors[1].Status);
        Assert.All(connectors, c => Assert.False(c.Enabled));
    }

    [Fact]
    public void Config_entry_is_a_claudeai_proxy()
    {
        var entry = new ClaudeAiConnector("claude.ai Gmail", "https://api.anthropic.com/v1/gmail/mcp", "mcpsrv_A", "connected", true).ConfigJson();
        using var doc = JsonDocument.Parse(entry);
        Assert.Equal("claudeai-proxy", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal("https://api.anthropic.com/v1/gmail/mcp", doc.RootElement.GetProperty("url").GetString());
        Assert.Equal("mcpsrv_A", doc.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public void Saved_choices_survive_a_refresh_and_a_removed_connector_is_dropped()
    {
        var saved = new[]
        {
            new ClaudeAiConnector("claude.ai Gmail", "u", "mcpsrv_A", "connected", true),
            new ClaudeAiConnector("claude.ai Old", "u", "mcpsrv_OLD", "connected", true),
        };
        using var doc = JsonDocument.Parse(Status);

        var merged = ClaudeAiConnectors.Merge(ClaudeAiConnectors.ParseMcpStatus(doc.RootElement), saved);

        Assert.Equal(new[] { "mcpsrv_A", "mcpsrv_B" }, merged.Select(c => c.Id).ToArray());
        Assert.True(merged[0].Enabled);
        Assert.False(merged[1].Enabled);
    }

    [Fact]
    public void Only_connectors_turned_on_are_loaded_for_a_chat()
    {
        ClaudeAiConnectors.Save(_dir, new[]
        {
            new ClaudeAiConnector("claude.ai Gmail", "u1", "mcpsrv_A", "connected", true),
            new ClaudeAiConnector("claude.ai Drive", "u2", "mcpsrv_B", "needs-auth", false),
        });

        Assert.Equal(2, ClaudeAiConnectors.Load(_dir).Count);
        var on = Assert.Single(ClaudeAiConnectors.LoadEnabled(_dir));
        Assert.Equal("claude.ai Gmail", on.Name);
        Assert.Equal("u1", on.Url);
    }

    [Fact]
    public void A_missing_or_broken_file_turns_every_connector_off()
    {
        Assert.Empty(ClaudeAiConnectors.LoadEnabled(_dir));
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, ".connectors.json"), "{ not json");
        Assert.Empty(ClaudeAiConnectors.LoadEnabled(_dir));
    }
}
