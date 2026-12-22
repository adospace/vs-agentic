using System.Linq;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// The message that brings a side question and its answer into a
/// conversation, as Markdown quotes.
/// </summary>
public static class SideQuestionQuote
{
    /// <summary>
    /// The question and the answer quoted, then an empty line, then
    /// <paramref name="draft"/>. Ends where the user goes on typing.
    /// </summary>
    public static string Build(string question, string answer, string? draft) =>
        Build("I asked you on the side:", question, "You answered:", answer, draft);

    /// <summary>
    /// The same for a new chat, where Claude knows nothing of the chat the
    /// question was asked in.
    /// </summary>
    public static string BuildForNewChat(string question, string answer) =>
        Build("I asked Claude in another chat:", question, "Claude answered:", answer, draft: null);

    private static string Build(string asked, string question, string answered, string answer, string? draft)
    {
        var text = asked + "\n\n" + Quote(question)
            + "\n\n" + answered + "\n\n" + Quote(answer) + "\n\n"
            + (string.IsNullOrWhiteSpace(draft) ? "" : draft!.Trim());
        // The message box writes its own line breaks this way.
        return text.Replace("\r\n", "\n").Replace("\n", "\r\n");
    }

    // Every line, also the empty ones, so a list or a code block in the
    // answer stays in one quote.
    private static string Quote(string text) =>
        string.Join("\n", text.Replace("\r\n", "\n").Trim('\n', ' ').Split('\n')
            .Select(line => line.Length == 0 ? ">" : "> " + line));
}
