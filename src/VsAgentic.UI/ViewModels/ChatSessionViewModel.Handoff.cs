using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.Diagnostics;
using VsAgentic.Services.Services;

namespace VsAgentic.UI.ViewModels;

/// <summary>What the new chat of a handoff starts with.</summary>
/// <param name="FirstMessage">The note with the line that names the old chat.</param>
/// <param name="ModelAlias">The model of the old chat; empty for the default.</param>
/// <param name="Effort">The reasoning effort of the old chat.</param>
/// <param name="Title">The title of the new chat.</param>
public sealed record HandoffChatRequest(string FirstMessage, string ModelAlias, ClaudeEffort Effort, string Title);

// ── Continue in new chat, /handoff (D127) ─────────────────────────────────
// The agent writes a handoff note as a side question, so the request joins
// neither the conversation nor the context that is already large. The user
// edits the note in a dialog the host shows. Start opens a new chat in the
// same folder, with the same model, whose first message is the note. Cancel
// changes nothing. The old chat stays in the session list.

public partial class ChatSessionViewModel
{
    // The row that says what is going on; it is not part of the conversation.
    private const string HandoffLabel = "VSAGENTIC \u00B7 HANDOFF";

    private CancellationTokenSource? _handoffCts;
    private bool _handoffRunning;

    /// <summary>
    /// Shows the note for editing and returns the edited note, or null when the
    /// user cancels. Arguments: the note and the title of this chat. Set by
    /// <see cref="EnableHandoff"/>; the host owns the dialog.
    /// </summary>
    public Func<string, string, Task<string?>>? EditHandoffNote { get; private set; }

    /// <summary>
    /// Opens a new chat in this chat's folder and sends the request as its
    /// first message. Completes when the message has gone out and throws when
    /// it has not. Set by <see cref="EnableHandoff"/>; the host owns the windows.
    /// </summary>
    public Func<HandoffChatRequest, Task>? OpenHandoffChat { get; private set; }

    /// <summary>Lets the host offer the handoff: the dialog for the note and the way to open the new chat.</summary>
    public void EnableHandoff(Func<string, string, Task<string?>> editNote, Func<HandoffChatRequest, Task> openChat)
    {
        EditHandoffNote = editNote;
        OpenHandoffChat = openChat;
        RebuildSlashCommands();
        OnPropertyChanged(nameof(CanStartHandoff));
    }

    /// <summary>
    /// Whether a handoff is offered, in the menu and as typed text alike: the
    /// host can show the note and open a chat, the agent can answer on the
    /// side, and the CLI has no command or skill of its own named "handoff"
    /// (that one keeps the name). False once the agent has refused.
    /// </summary>
    public bool CanStartHandoff =>
        EditHandoffNote is not null && OpenHandoffChat is not null && CanAskSideQuestions && !CliHasHandoffCommand();

    private bool CliHasHandoffCommand() =>
        ClaudeCommandCatalog.Reported(WorkingDirectory)?.Any(
            c => string.Equals(c.Name, ChatHandoff.CommandName, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>The row for /handoff in the menu under "/", or null when it is not offered.</summary>
    private SlashCommandOption? HandoffMenuRow() =>
        CanStartHandoff
            ? new SlashCommandOption(new ClaudeCommandInfo(
                ChatHandoff.CommandName, ChatHandoff.CommandDescription, null, IsBuiltin: true))
            : null;

    /// <summary>"/handoff" typed alone. False for any other text, or when no handoff is offered.</summary>
    private bool TryStartHandoff(string message)
    {
        if (!ChatHandoff.IsCommand(message) || !CanStartHandoff) return false;
        _ = StartHandoffAsync();
        return true;
    }

    /// <summary>
    /// Asks the agent for the note, lets the user edit it, and opens the new
    /// chat. One handoff at a time, and only while the chat is idle: the note
    /// is about a finished state. Must run on the UI thread.
    /// </summary>
    public async Task StartHandoffAsync()
    {
        if (_handoffRunning) return;

        if (IsBusy || _inUnsolicitedTurn)
        {
            AddNotice("_Claude is still working in this chat. Wait for the step to finish, then try again._", "handoff", HandoffLabel);
            return;
        }

        _handoffRunning = true;
        LargeContextBanner = null;

        var (id, item) = AddNotice("_Claude is writing the handoff note\u2026_", "handoff", HandoffLabel);
        void Say(string text)
        {
            item.Content = text;
            MessageContentUpdated?.Invoke(id, text);
            RequestScroll();
        }

        var cts = new CancellationTokenSource();
        _handoffCts = cts;
        var started = false;
        try
        {
            if (_chatService is not ISideQuestions side || !CanStartHandoff)
            {
                Say("_This version of Claude Code cannot write a handoff note. Update Claude Code, or use Compact._");
                return;
            }

            SideAnswer answer;
            try
            {
                answer = await side.AskSideQuestionAsync(ChatHandoff.BuildPrompt(), cts.Token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                answer = SideAnswer.Failed(ex.Message);
            }

            if (answer.Unsupported)
            {
                RebuildSlashCommands();
                OnPropertyChanged(nameof(CanAskSideQuestions));
                OnPropertyChanged(nameof(CanStartHandoff));
                Say("_This version of Claude Code cannot write a handoff note. Update Claude Code, or use Compact._");
                return;
            }

            var note = answer.Error is null ? ChatHandoff.NormalizeNote(answer.Text) : null;
            if (note is null)
            {
                Say(answer.Error is { } error
                    ? $"_Claude could not write the handoff note: {MarkdownText.Escape(error)}_"
                    : "_Claude wrote an empty handoff note. Try again._");
                return;
            }

            Say("_The handoff note is ready. Edit it, then choose Start._");

            string? edited;
            try
            {
                edited = await EditHandoffNote!(note, SessionTitle);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[VM] The handoff note dialog failed");
                Say($"_The handoff note could not be shown: {MarkdownText.Escape(ex.Message)}_");
                return;
            }

            // The chat may have been closed while the dialog was open.
            cts.Token.ThrowIfCancellationRequested();

            if (ChatHandoff.NormalizeNote(edited) is not { } finalNote)
            {
                Say("_Handoff cancelled. This chat is unchanged._");
                return;
            }

            var request = new HandoffChatRequest(
                ChatHandoff.FirstMessage(finalNote, SessionTitle),
                SelectedModel?.Alias ?? "",
                SelectedEffort,
                ChatHandoff.ContinuedTitle(SessionTitle));

            try
            {
                await OpenHandoffChat!(request);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[VM] Could not open the new chat of a handoff");
                Say($"_The new chat could not be started: {MarkdownText.Escape(ex.Message)}_");
                return;
            }

            started = true;
            Say("_The handoff note went to a new chat. This chat stays in the session list._");
        }
        catch (OperationCanceledException)
        {
            // The chat is closing.
        }
        finally
        {
            _handoffRunning = false;
            if (ReferenceEquals(_handoffCts, cts)) _handoffCts = null;
            cts.Dispose();

            // Nothing happened to this chat: the strip that offered the handoff comes back.
            if (!started && !_disposedForHandoff) EvaluateLargeContext();
        }
    }

    private bool _disposedForHandoff;

    /// <summary>
    /// The new chat of a handoff: takes the old chat's model and effort, names
    /// itself, shows the note as the first message and sends it. Called by the
    /// host once the window is up. Completes once the turn has started; throws
    /// when the message cannot be sent, so the old chat can say so.
    /// </summary>
    public async Task StartFromHandoffAsync(HandoffChatRequest request)
    {
        if (_chatService is null)
            throw new InvalidOperationException("The new chat has no connection to Claude.");
        if (IsBusy || _inUnsolicitedTurn)
            throw new InvalidOperationException("The new chat is busy.");

        // The old chat's model and effort for this chat only. The pickers'
        // own path would also write them to the Model and Effort options,
        // which belong to every new chat.
        _suppressModelEffortApply = true;
        try
        {
            SelectedModel = OptionFor(request.ModelAlias);
            SelectedEffort = request.Effort;
        }
        finally
        {
            _suppressModelEffortApply = false;
        }
        try
        {
            _chatService.ApplyModelAndEffort(SelectedModel?.Alias ?? "", SelectedEffort);
        }
        catch (Exception ex)
        {
            // The chat then starts on the model it has, which works.
            _logger.LogWarning(ex, "[VM] Could not apply the model of a handoff");
        }
        RefreshModelPreview();

        // Named before the first message, so the long note does not name it.
        HasCustomTitle = true;
        SessionTitle = request.Title;
        PersistTitleUpdateFireAndForget(request.Title);

        await ShowUserMessageAsync(request.FirstMessage, sentImages: null);
        _ = RunTurnAsync(request.FirstMessage, sentImages: null, queued: null);
    }

    private void DisposeHandoff()
    {
        _disposedForHandoff = true;
        try { _handoffCts?.Cancel(); } catch { }
    }
}
