using System.Collections.Generic;
using System.Linq;

namespace VsAgentic.UI.ViewModels.Banners;

/// <summary>
/// The question Claude asked last and the user has not answered yet, pinned
/// above the input box. It does not wait for a click: the user answers with a
/// normal message, and sending one takes the notice away. When Claude offered
/// answers, each is a button that sends it as that message.
/// </summary>
public sealed class PinnedQuestionViewModel
{
    public PinnedQuestionViewModel(string messageId, string text, string paragraph, int count, IReadOnlyList<string>? answers = null)
    {
        MessageId = messageId;
        Text = text;
        Paragraph = paragraph;
        Count = count;
        Answers = (answers ?? new string[0]).Select((a, i) => new PinnedAnswerViewModel(i + 1, a)).ToList();
    }

    /// <summary>The id of the answer that asks the question, in the chat.</summary>
    public string MessageId { get; }

    /// <summary>The question as shown on the notice.</summary>
    public string Text { get; }

    /// <summary>The whole paragraph, for the tooltip.</summary>
    public string Paragraph { get; }

    /// <summary>How many answers since the user's last message asked a question.</summary>
    public int Count { get; }

    /// <summary>The answers Claude offered, in order. Empty when it offered none.</summary>
    public IReadOnlyList<PinnedAnswerViewModel> Answers { get; }

    public bool HasAnswers => Answers.Count > 0;

    public string Header => Count > 1
        ? $"Waiting for your answer · {Count} questions"
        : "Waiting for your answer";

    /// <summary>What a screen reader says when the notice comes up.</summary>
    public string AutomationName => HasAnswers
        ? $"{Header}: {Text} {Answers.Count} answers to choose from."
        : Header + ": " + Text;
}

/// <summary>One answer Claude offered for the pinned question.</summary>
public sealed class PinnedAnswerViewModel
{
    public PinnedAnswerViewModel(int number, string text)
    {
        Number = number;
        Text = text;
    }

    /// <summary>1-based, as shown on the button.</summary>
    public int Number { get; }

    /// <summary>The text sent as the user's reply.</summary>
    public string Text { get; }

    public string Label => $"{Number}. {Text}";
}
