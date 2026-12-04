namespace VsAgentic.UI.ViewModels.Banners;

/// <summary>
/// The question Claude asked last and the user has not answered yet, pinned
/// above the input box. It does not wait for a click: the user answers with a
/// normal message, and sending one takes the notice away.
/// </summary>
public sealed class PinnedQuestionViewModel
{
    public PinnedQuestionViewModel(string messageId, string text, string paragraph, int count)
    {
        MessageId = messageId;
        Text = text;
        Paragraph = paragraph;
        Count = count;
    }

    /// <summary>The id of the answer that asks the question, in the chat.</summary>
    public string MessageId { get; }

    /// <summary>The question as shown on the notice.</summary>
    public string Text { get; }

    /// <summary>The whole paragraph, for the tooltip.</summary>
    public string Paragraph { get; }

    /// <summary>How many answers since the user's last message asked a question.</summary>
    public int Count { get; }

    public string Header => Count > 1
        ? $"Waiting for your answer · {Count} questions"
        : "Waiting for your answer";

    /// <summary>What a screen reader says when the notice comes up.</summary>
    public string AutomationName => Header + ": " + Text;
}
