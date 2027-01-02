using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VsAgentic.Services.InterruptedWork;

/// <summary>
/// What the agent and the user read about work that stops, or has stopped, with
/// its chat.
/// </summary>
public static class ResumeMessage
{
    // A background command without a description is named by its full text,
    // which can be a whole script.
    private const int MaxDescriptionLength = 200;

    // A message box does not scroll.
    private const int MaxLinesInQuestion = 5;

    /// <summary>The message that asks the agent to go on with the work.</summary>
    public static string Build(InterruptedWorkRecord work)
    {
        var text = new StringBuilder();
        text.Append(work.ClosedByUser ? "The chat was closed" : "Visual Studio closed");
        text.Append(" while you were working, and the work stopped with it.");

        if (work.IsAnswering)
            text.Append(" Your last answer in this chat was not finished.");

        var descriptions = Describe(work);
        if (descriptions.Count > 0)
        {
            text.Append("\n\nThis background work stopped:\n");
            foreach (var description in descriptions)
                text.Append("\n- ").Append(description);
        }

        text.Append("\n\nCheck the current state first. Then continue, and start the stopped work again only if it is still needed.");
        return text.ToString();
    }

    /// <summary>
    /// The note that goes to the agent above the user's own message. Without it
    /// the agent takes the work for still running.
    /// </summary>
    public static string BuildNote(InterruptedWorkRecord work)
    {
        var text = new StringBuilder("[Note from VsAgentic: ");
        text.Append(work.ClosedByUser ? "the chat" : "Visual Studio");
        text.Append(" was closed after your last work here, and that work stopped.");

        if (work.IsAnswering)
            text.Append(" Your last answer was not finished.");

        var descriptions = Describe(work);
        if (descriptions.Count > 0)
        {
            text.Append(" This background work no longer runs:\n");
            foreach (var description in descriptions)
                text.Append("\n- ").Append(description);
            text.Append("\n\n");
        }
        else
        {
            text.Append(' ');
        }

        text.Append("Check the current state before you rely on its results. Start it again only if the message below needs it.]");
        return text.ToString();
    }

    /// <summary>The question before the user closes a chat that works.</summary>
    public static string BuildCloseQuestion(InterruptedWorkRecord work, string agentName) =>
        BuildQuestion(work, agentName, "close")
        + $"\n\nWhen you open the chat again, you can ask {agentName} to continue.";

    /// <summary>
    /// The question before the user archives a chat that works. It promises no
    /// notice later: the saved work of an archived chat is dropped.
    /// </summary>
    public static string BuildArchiveQuestion(InterruptedWorkRecord work, string agentName) =>
        BuildQuestion(work, agentName, "archive");

    private static string BuildQuestion(InterruptedWorkRecord work, string agentName, string verb)
    {
        var lines = Describe(work).ToList();
        if (work.IsAnswering)
            lines.Insert(0, "The answer in progress");

        var text = new StringBuilder();
        text.Append(agentName).Append(" is still working in this chat. This work stops when you ").Append(verb).Append(" it:\n");
        foreach (var line in lines.Take(MaxLinesInQuestion))
            text.Append("\n• ").Append(line);
        if (lines.Count > MaxLinesInQuestion)
            text.Append("\n• and ").Append(lines.Count - MaxLinesInQuestion).Append(" more");

        return text.ToString();
    }

    /// <summary>The stopped background work, one line of text for each.</summary>
    public static IReadOnlyList<string> Describe(InterruptedWorkRecord work) =>
        work.BackgroundWork
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(OneLine)
            .ToList();

    private static string OneLine(string text)
    {
        var line = string.Join(" ", text.Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= MaxDescriptionLength
            ? line
            : line.Substring(0, MaxDescriptionLength - 1).TrimEnd() + "…";
    }
}
