using System.Text.Json;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.ClaudeCli;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// Remote control events as CLI 2.1.332 sent them (measured 1. 12. 2026, a
/// message sent from the Claude app on a phone).
/// </summary>
public class RemoteControlEventsTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Message_from_the_phone_is_read()
    {
        var evt = Parse("""
            {"type":"user","message":{"role":"user","content":"Run this exact command with the Bash tool and show me the output: git push --dry-run nowhere-remote"},"session_id":"df83c089-943e-4a0e-b604-35cf2b039107","parent_tool_use_id":null,"uuid":"41e1cdb8-75f2-4807-af1e-8fd2f4a0d381","timestamp":"2026-12-01T05:14:19.360Z","isReplay":true,"origin":{"kind":"human"}}
            """);

        Assert.True(RemoteControlEvents.TryReadTypedMessage(evt, out var uuid, out var text));
        Assert.Equal("41e1cdb8-75f2-4807-af1e-8fd2f4a0d381", uuid);
        Assert.Equal("Run this exact command with the Bash tool and show me the output: git push --dry-run nowhere-remote", text);
    }

    [Fact]
    public void Echo_of_our_own_message_has_no_origin_and_is_skipped()
    {
        var evt = Parse("""
            {"type":"user","message":{"role":"user","content":"Reply with the single word: one"},"session_id":"4b6883ac","parent_tool_use_id":null,"uuid":"6171e171-d7a5-447f-b83e-4b0524f8a450","timestamp":"2026-12-01T07:34:23.743Z","isReplay":true}
            """);

        Assert.False(RemoteControlEvents.TryReadTypedMessage(evt, out _, out _));
    }

    [Fact]
    public void Reminders_are_left_out_and_images_counted()
    {
        var evt = Parse("""
            {"type":"user","isReplay":true,"origin":{"kind":"human"},"uuid":"u1","parent_tool_use_id":null,
             "message":{"role":"user","content":[
               {"type":"text","text":"<system-reminder>host note</system-reminder>"},
               {"type":"image","source":{"type":"base64","media_type":"image/png","data":"AA=="}},
               {"type":"text","text":"What is on this screenshot?"}]}}
            """);

        Assert.True(RemoteControlEvents.TryReadTypedMessage(evt, out _, out var text));
        Assert.Equal("What is on this screenshot?\n\n[1 image]", text);
    }

    [Theory]
    [InlineData("""{"type":"user","message":{"role":"user","content":"hi"},"uuid":"u1","origin":{"kind":"human"}}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":"hi"},"uuid":"u1","isReplay":true,"origin":{"kind":"task-notification"}}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":"hi"},"uuid":"u1","isReplay":true,"origin":{"kind":"human"},"parent_tool_use_id":"toolu_1"}""")]
    [InlineData("""{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":"x"}]},"isReplay":true,"origin":{"kind":"human"}}""")]
    public void Other_user_events_are_not_typed_messages(string json) =>
        Assert.False(RemoteControlEvents.TryReadTypedMessage(Parse(json), out _, out _));

    [Theory]
    [InlineData("""{"type":"system","subtype":"bridge_state","state":"ready"}""", RemoteControlState.Ready)]
    [InlineData("""{"type":"system","subtype":"bridge_state","state":"connected","bridge_epoch":1}""", RemoteControlState.Connected)]
    public void Bridge_states_are_read(string json, RemoteControlState expected) =>
        Assert.Equal(expected, RemoteControlEvents.ReadBridgeState(Parse(json), out _));

    [Fact]
    public void Unknown_bridge_state_is_null_with_the_raw_text()
    {
        Assert.Null(RemoteControlEvents.ReadBridgeState(Parse("""{"state":"reconnecting"}"""), out var raw));
        Assert.Equal("reconnecting", raw);
    }

    [Fact]
    public void Enable_answer_gives_the_address_and_session()
    {
        var body = Parse("""
            {"session_url":"https://claude.ai/code/session_01H1GUamWVn1H64jTK2GxPYq","connect_url":"https://claude.ai/code?environment=","environment_id":"","bridge_epoch":1,"bridge_session_id":"cse_01H1GUamWVn1H64jTK2GxPYq"}
            """);

        var (url, id) = RemoteControlEvents.ReadEnableAnswer(body);
        Assert.Equal("https://claude.ai/code/session_01H1GUamWVn1H64jTK2GxPYq", url);
        Assert.Equal("cse_01H1GUamWVn1H64jTK2GxPYq", id);
        Assert.Equal((null, null), RemoteControlEvents.ReadEnableAnswer(null));
    }
}
