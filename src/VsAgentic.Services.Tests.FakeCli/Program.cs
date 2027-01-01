using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;

namespace VsAgentic.Services.Tests.FakeCli;

/// <summary>
/// Plays the claude CLI for the tests that need a process to start and stop.
/// It speaks as much of stream-json as they use, and a message says what it
/// does: "start-task" starts a background command, "end-task" ends it, "crash"
/// exits in the middle of the turn ("crash-leaving-a-child" with a program it
/// started still running). Like the CLI it exits when its input ends.
/// </summary>
internal static class Program
{
    private const string Command = "npm run dev";

    // Every process has ids of its own, as with the CLI.
    private static readonly string Id = Process.GetCurrentProcess().Id.ToString();

    private static int Main(string[] args)
    {
        var takesLong = false;
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            if (line.Contains("\"control_request\""))
            {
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
            else if (line.Contains("take-long-to-end"))
            {
                takesLong = true;
                Init();
                Result();
            }
            else if (line.Contains("tell-resumed"))
            {
                Init();
                var text = Array.IndexOf(args, "--resume") < 0 ? "new conversation" : "resumed";
                Send($$$"""{"type":"assistant","message":{"id":"m1","role":"assistant","content":[{"type":"text","text":"{{{text}}}"}]}}""");
                Result();
            }
            else if (line.Contains("crash"))
            {
                // A child gets the output as well, and keeps it open for a while.
                if (line.Contains("crash-leaving-a-child"))
                    Process.Start(new ProcessStartInfo("ping", "-n 8 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
                return 3;
            }
        }
        if (takesLong)
        {
            Init();
            Thread.Sleep(1500);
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
