using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VsAgentic.Services.InterruptedWork;

/// <summary>The message that asks the agent to go on with work that stopped.</summary>
public static class ResumeMessage
{
    // A background command without a description is named by its full text,
    // which can be a whole script.
    private const int MaxDescriptionLength = 200;

    public static string Build(InterruptedWorkRecord work)
    {
        var text = new StringBuilder();
        text.Append("Visual Studio closed while you were working, and the work stopped with it.");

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
