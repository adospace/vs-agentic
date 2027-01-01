using System;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace VsAgentic.Services.Tests.FakeCli;

/// <summary>
/// Plays the claude CLI for the tests that need a process to start and stop.
/// It speaks as much of stream-json as they use, and a message says what it
/// does: "start-task" starts a background command, "end-task" ends it, "crash"
/// exits in the middle of the turn. Like the CLI it exits when its input ends.
/// </summary>
internal static class Program
{
    private const string Command = "npm run dev";

    // Every process has ids of its own, as with the CLI.
    private static readonly string Id = Process.GetCurrentProcess().Id.ToString();

    private static int Main()
    {
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            if (line.Contains("\"control_request\""))
            {
                // Claude takes its time over a side question: no answer.
                if (line.Contains("\"side_question\"")) continue;

                var requestId = Regex.Match(line, "\"request_id\"\\s*:\\s*\"([^\"]*)\"").Groups[1].Value;
                Send($$$"""{"type":"control_response","response":{"subtype":"success","request_id":"{{{requestId}}}","response":{} } }""");
                continue;
            }

            if (line.Contains("start-task"))
            {
                Init();
                Send($$$"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"tool_use","id":"step-{{{Id}}}","name":"Bash","input":{"command":"{{{Command}}}","run_in_background":true}}]}}""");
                ListTask();
                Send($$$"""{"type":"system","subtype":"task_started","task_id":"task-{{{Id}}}","tool_use_id":"step-{{{Id}}}","description":"{{{Command}}}","task_type":"local_bash","is_backgrounded":true}""");
                Result();
            }
            else if (line.Contains("end-task"))
            {
                Init();
                ListTask();
                Send($$$"""{"type":"system","subtype":"task_notification","task_id":"task-{{{Id}}}","tool_use_id":"step-{{{Id}}}","status":"completed","summary":"Background command \"{{{Command}}}\" completed (exit code 0)"}""");
                Result();
            }
            else if (line.Contains("crash"))
            {
                return 3;
            }
        }
        return 0;
    }

    // Lists VsAgentic's own server. Without it the chat reports, a moment later
    // and among the steps of whatever turn runs, that its tools are missing.
    private static void Init() =>
        Send("""{"type":"system","subtype":"init","session_id":"s1","tools":[],"mcp_servers":[{"name":"vsagentic","status":"connected"}]}""");

    private static void Result() => Send("""{"type":"result","subtype":"success","is_error":false,"result":"ok","session_id":"s1"}""");

    private static void ListTask() =>
        Send($$$"""{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"task-{{{Id}}}","task_type":"local_bash","description":"{{{Command}}}"}]}""");

    private static void Send(string json)
    {
        Console.Out.WriteLine(json);
        Console.Out.Flush();
    }
}
