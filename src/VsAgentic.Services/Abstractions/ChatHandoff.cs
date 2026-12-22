using System.Text;
using System.Text.RegularExpressions;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// Handing a large chat over to a new one (D127): the text of the request for a
/// handoff note, the check of the note that comes back, and the first message
/// of the new chat. Pure logic with no UI. The chat that asks, the dialog that
/// lets the user edit the note and the window of the new chat are the host's.
/// </summary>
public static class ChatHandoff
{
    /// <summary>What follows the slash.</summary>
    public const string CommandName = "handoff";

    /// <summary>Shown beside the command in the menu under "/".</summary>
    public const string CommandDescription =
        "Claude writes a handoff note for this chat. You edit it, then it starts a new chat. A new chat starts small, so each step costs less.";

    /// <summary>
    /// The headings of the note, in order. A section with nothing to say holds
    /// "None": an empty one is how a note loses the thing the next chat needs.
    /// </summary>
    public static readonly IReadOnlyList<string> Sections = new[]
    {
        "Goal",
        "Current state",
        "Done and verified",
        "In progress",
        "Next steps",
        "Decisions and constraints",
        "Open questions",
        "How to verify",
        "Git state",
    };

    private static readonly Regex CommandRe = new(
        @"^/" + CommandName + @"\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>True when the message is "/handoff" alone; it is never sent to the agent.</summary>
    public static bool IsCommand(string? message) => message is not null && CommandRe.IsMatch(message.Trim());

    /// <summary>
    /// The request that makes the agent write the note. Asked as a side
    /// question, so it joins neither the conversation nor its cost.
    /// </summary>
    public static string BuildPrompt()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Write a handoff note for this chat. A new chat will continue the work. It sees nothing of this conversation, only the note and the project files.");
        sb.AppendLine();
        sb.AppendLine("Answer with the note only, in Markdown, with no text before or after it. Use no tools. Use exactly these sections as `## ` headings, in this order:");
        sb.AppendLine();
        foreach (var section in Sections)
            sb.AppendLine("## " + section);
        sb.AppendLine();
        sb.AppendLine("Rules:");
        sb.AppendLine("- Be concise. Short bullet points, not prose. The whole note is a page or less.");
        sb.AppendLine("- A section with nothing to say holds `None`. Never leave one empty and never leave one out.");
        sb.AppendLine("- Goal: what the user wants, in the user's words where they matter.");
        sb.AppendLine("- Current state: where the work stands now, in two or three lines.");
        sb.AppendLine("- Done and verified: only what was checked, and how it was checked.");
        sb.AppendLine("- In progress: what is half done, and what is left of it.");
        sb.AppendLine("- Next steps: numbered, in the order to do them.");
        sb.AppendLine("- Decisions and constraints: what was decided and why, and what the user ruled out, so the new chat does not reopen it.");
        sb.AppendLine("- Open questions: what still needs an answer from the user.");
        sb.AppendLine("- How to verify: the exact commands or steps that show the work is right.");
        sb.AppendLine("- Git state: the branch, the last commit and what is not committed, as far as this chat saw it. Do not guess.");
        sb.AppendLine("- Name files by path, and say what matters about each. Do not paste code the new chat can read from the files.");
        sb.AppendLine("- Never include secrets, tokens, passwords or the contents of .env files.");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The agent's answer as the note to edit: trimmed, and without the code
    /// fence some models put around a whole answer. Null when nothing is left.
    /// </summary>
    public static string? NormalizeNote(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer)) return null;

        var text = answer!.Replace("\r\n", "\n").Trim();

        var fence = Regex.Match(text, @"^```[A-Za-z]*\n(?<body>[\s\S]*?)\n```$");
        if (fence.Success && !fence.Groups["body"].Value.Contains("\n```"))
            text = fence.Groups["body"].Value.Trim();

        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// The sections that have no heading in the note, in order. The heading may
    /// be at any level and in bold, with or without a colon.
    /// </summary>
    public static IReadOnlyList<string> MissingSections(string? note)
    {
        var text = note ?? "";
        var missing = new List<string>();
        foreach (var section in Sections)
        {
            var heading = new Regex(
                @"^[ \t]*(?:#{1,6}[ \t]*)?\**[ \t]*" + Regex.Escape(section) + @"[ \t]*:?[ \t]*\**[ \t]*\r?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);
            if (!heading.IsMatch(text)) missing.Add(section);
        }
        return missing;
    }

    /// <summary>
    /// The first message of the new chat: a line that names the chat it
    /// continues, then the note as the user left it.
    /// </summary>
    public static string FirstMessage(string note, string? sourceTitle)
    {
        var name = Quote(sourceTitle);
        return $"This chat continues {name}, which stays in the session list. "
             + "That chat was handed over with the note below. Read it, check the Git state, and carry on with the next steps. Ask if something is unclear.\n\n"
             + note.Trim();
    }

    /// <summary>
    /// The title of the new chat: "Continued: " and the old title as one short
    /// line. Set as the chat's own title, so it is not generated from the long
    /// first message.
    /// </summary>
    public static string ContinuedTitle(string? sourceTitle)
    {
        var line = OneLine(sourceTitle);
        return line.Length == 0 ? "Continued chat" : "Continued: " + line;
    }

    // The title as one short line in quotes; a chat that has none is "the previous chat".
    private static string Quote(string? title)
    {
        var line = OneLine(title);
        return line.Length == 0 ? "the previous chat" : "\"" + line.Replace("\"", "'") + "\"";
    }

    // One line of at most 80 characters, cut with an ellipsis. The cut never
    // falls inside a surrogate pair.
    private static string OneLine(string? text)
    {
        var line = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        if (line.Length <= 80) return line;

        var cut = 79;
        if (char.IsHighSurrogate(line[cut - 1])) cut--;
        return line.Substring(0, cut).TrimEnd() + "\u2026";
    }
}
