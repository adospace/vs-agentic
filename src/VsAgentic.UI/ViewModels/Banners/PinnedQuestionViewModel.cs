using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.ClaudeCli.Questions;

namespace VsAgentic.UI.ViewModels.Banners;

/// <summary>
/// The question Claude asked last and the user has not answered yet, pinned
/// above the input box. The user can answer with a normal message, and
/// sending one takes the notice away. When Claude offered answers, the notice
/// lists them the way the AskUserQuestion card does: one to pick, or Other
/// with a text of one's own, then Send.
/// </summary>
public sealed partial class PinnedQuestionViewModel : ObservableObject
{
    private readonly Func<string, Task>? _send;

    public PinnedQuestionViewModel(
        string messageId, string text, string paragraph, int count,
        IReadOnlyList<string>? answers = null, Func<string, Task>? send = null)
    {
        MessageId = messageId;
        Text = text;
        Paragraph = paragraph;
        Count = count;
        _send = send;

        if (answers is { Count: > 0 })
        {
            // The card's own question, so the list looks and works the same:
            // numbers, Alt+N, the Other row with its text box.
            Choice = new QuestionViewModel(new UserQuestion
            {
                Question = text,
                Options = answers.Select(a => new UserQuestionOption { Label = a }).ToList()
            });
            Choice.AnsweredChanged += (_, _) => SendAnswerCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>The id of the answer that asks the question, in the chat.</summary>
    public string MessageId { get; }

    /// <summary>The question as shown on the notice.</summary>
    public string Text { get; }

    /// <summary>The whole paragraph, for the tooltip.</summary>
    public string Paragraph { get; }

    /// <summary>How many answers since the user's last message asked a question.</summary>
    public int Count { get; }

    /// <summary>The answers Claude offered, or null when it offered none.</summary>
    public QuestionViewModel? Choice { get; }

    public bool HasAnswers => Choice is not null;

    public string Header => Count > 1
        ? $"Waiting for your answer · {Count} questions"
        : "Waiting for your answer";

    /// <summary>The keys, as on the card. The run ends at Other, one past the
    /// answers, and Alt+N reaches nine.</summary>
    public string ShortcutHint => Choice is null
        ? ""
        : $"Alt+1–{Math.Min(Choice.OtherOrdinal, 9)} to choose, Ctrl+Enter to send";

    /// <summary>What a screen reader says when the notice comes up.</summary>
    public string AutomationName => Choice is null
        ? Header + ": " + Text
        : $"{Header}: {Text} {Choice.Options.Count} answers to choose from.";

    private bool CanSendAnswer() => Choice?.IsAnswered == true && _send is not null;

    /// <summary>Sends the picked answer, or the typed one, as the user's message.</summary>
    [RelayCommand(CanExecute = nameof(CanSendAnswer))]
    private Task SendAnswerAsync()
    {
        var answer = Choice?.GetAnswer().Trim() ?? "";
        return answer.Length == 0 || _send is null ? Task.CompletedTask : _send(answer);
    }
}
