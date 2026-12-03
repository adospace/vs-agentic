using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.Services;
using VsAgentic.UI.ViewModels.Banners;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The question Claude ended a turn with, pinned above the input box until the
/// user sends a message. A background task that ends can start a new turn on
/// its own, and that turn's answer pushes the question up the chat; the notice
/// keeps it in view. See <see cref="OpenQuestion.Find"/> for what counts as a
/// question.
/// </summary>
public partial class ChatSessionViewModel
{
    /// <summary>The open question, or null.</summary>
    [ObservableProperty]
    private PinnedQuestionViewModel? _pinnedQuestion;

    /// <summary>
    /// Raised to show a message in the chat: scroll to it, open what folds it
    /// away, and mark it for a moment. The argument is the message id.
    /// </summary>
    public event Action<string>? MessageRevealRequested;

    // The last answer of the main conversation, not of a subagent. A turn
    // ends on its last answer, so this is the one to check when it ends.
    private string? _lastAnswerId;
    private ChatItemViewModel? _lastAnswer;

    // The answer checked last, so a turn that ends without a new answer (a
    // stop, an error) does not count the same question twice.
    private string? _checkedAnswerId;

    private void NoteAnswerStarted(string id, string? parentId, ChatItemViewModel item)
    {
        if (parentId is not null) return;
        _lastAnswerId = id;
        _lastAnswer = item;
    }

    /// <summary>Called when a turn ends, before the view hears of it.</summary>
    private void PinQuestionOfLastAnswer()
    {
        if (_lastAnswerId is null || _lastAnswer is null || _lastAnswerId == _checkedAnswerId) return;
        _checkedAnswerId = _lastAnswerId;

        var question = OpenQuestion.Find(_lastAnswer.Content);
        if (question is null) return;

        PinnedQuestion = new PinnedQuestionViewModel(
            _lastAnswerId, question.Text, question.Paragraph, (PinnedQuestion?.Count ?? 0) + 1, question.Options);
    }

    /// <summary>The user wrote: whatever they say is the answer.</summary>
    private void UnpinQuestion() => PinnedQuestion = null;

    /// <summary>
    /// For a reopened session: the questions that ended a turn after the
    /// user's last message. An answer ends a turn when, past any notices, the
    /// next message of the main conversation is the user's, the mark of a turn
    /// the CLI started on its own, or nothing.
    /// </summary>
    private void PinQuestionOfRestored(IReadOnlyList<ChatMessageData> messages)
    {
        PinnedQuestionViewModel? pinned = null;
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            if (message.Type == nameof(ChatItemType.User))
            {
                pinned = null;
                continue;
            }
            if (message.Type != nameof(ChatItemType.Assistant) || message.ParentId is not null || !EndsTurn(messages, i))
                continue;

            var question = OpenQuestion.Find(message.Content);
            if (question is not null)
                pinned = new PinnedQuestionViewModel(message.Id, question.Text, question.Paragraph, (pinned?.Count ?? 0) + 1, question.Options);
        }
        PinnedQuestion = pinned;
    }

    private static bool EndsTurn(IReadOnlyList<ChatMessageData> messages, int index)
    {
        for (var i = index + 1; i < messages.Count; i++)
        {
            var next = messages[i];
            if (next.ParentId is not null) continue;
            if (next.Type == nameof(ChatItemType.User)) return true;
            if (next.Type != nameof(ChatItemType.Notice)) return false;

            // Other notices, such as the end of a background command, can
            // come between a turn and the mark of the next one.
            if (next.ToolName == ScheduledCheckTool || next.ToolName == BackgroundUpdateTool) return true;
        }
        return true;
    }

    [RelayCommand]
    private void ShowPinnedQuestion()
    {
        if (PinnedQuestion is { } pinned)
            MessageRevealRequested?.Invoke(pinned.MessageId);
    }

    [RelayCommand]
    private void DismissPinnedQuestion() => UnpinQuestion();

    // As for Send: while a turn runs the answer waits in the queue strip.
    // Checked on the click rather than as CanExecute, which would have to be
    // raised on every change of the busy state.
    private bool CanAnswerPinnedQuestion(PinnedAnswerViewModel? answer) =>
        answer is not null && (!IsBusy || (_chatService?.CanQueueMessages == true && !IsStopPending));

    /// <summary>
    /// Sends an answer Claude offered as the user's message. What the user
    /// was typing, and the files pasted for it, stay in the input box: the
    /// send path takes the box as it is, so they step aside while it reads.
    /// An answer is never a slash command (<see cref="OpenQuestion.Find"/>
    /// leaves those out).
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task AnswerPinnedQuestionAsync(PinnedAnswerViewModel? answer)
    {
        if (answer is null || !CanAnswerPinnedQuestion(answer)) return;

        var draft = InputText;
        var attachments = PendingAttachments.ToList();
        PendingAttachments.Clear();
        InputText = answer.Text;

        // The send path reads and clears the box before its first await, so
        // the draft can come back as soon as the call returns its task.
        var sending = SendCommand.ExecuteAsync(null);
        InputText = draft;
        foreach (var attachment in attachments)
            Attach(attachment);

        await sending;
    }
}
