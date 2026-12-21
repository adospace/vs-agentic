using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The text left unsent in the input box. It is saved with the session, so a
/// chat closed by mistake opens again with the text still in the box.
/// </summary>
public partial class ChatSessionViewModel
{
    // How long typing has to pause before the draft is written. Short enough
    // that little is lost if Visual Studio ends, long enough that a write does
    // not follow every key.
    private static readonly TimeSpan DraftSaveDelay = TimeSpan.FromMilliseconds(500);

    // How long closing the chat waits for its draft to reach the disk, in case
    // Visual Studio is closing too.
    private static readonly TimeSpan DraftFlushTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Raised with the saved draft when the chat opens, for the view to put it
    /// in the input box with the caret at its end. Without a handler the text
    /// goes straight into <see cref="InputText"/>.
    /// </summary>
    public event Action<string>? DraftRestored;

    private DispatcherTimer? _draftTimer;

    // The text last saved or restored, so the same text is not written again.
    private string _savedDraft = "";

    partial void OnInputTextChanged(string value)
    {
        if (ActiveStore is null || ActiveFolder is null || !ActiveSessionId.HasValue) return;

        if (_draftTimer is null)
        {
            _draftTimer = new DispatcherTimer { Interval = DraftSaveDelay };
            _draftTimer.Tick += (_, _) =>
            {
                _draftTimer?.Stop();
                PersistDraft();
            };
        }

        // Restart, so the write waits for a pause in typing.
        _draftTimer.Stop();
        _draftTimer.Start();
    }

    // Queues a write of the text in the box, when it differs from the saved
    // one. Returns true when a write was queued.
    private bool PersistDraft()
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return false;

        var text = InputText ?? "";
        if (string.IsNullOrWhiteSpace(text)) text = "";
        if (text == _savedDraft) return false;
        _savedDraft = text;

        // The message queue, so two writes keep their order.
        EnqueueMessageWrite(() => store.SaveDraftAsync(folder, sessionId.Value, text));
        return true;
    }

    // On close: the write the timer would have made, made now.
    private void FlushDraft()
    {
        _draftTimer?.Stop();
        _draftTimer = null;

        if (!PersistDraft()) return;

        Task pending;
        lock (_messageWriteLock) pending = _messageWriteTail;
        // The queue runs on the thread pool, so waiting here cannot block it.
        pending.Wait(DraftFlushTimeout);
    }

    private async Task RestoreDraftAsync()
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return;

        try
        {
            var draft = await store.GetDraftAsync(folder, sessionId.Value);
            if (draft is null) return;

            // Text already in the box (put there while the chat opened) wins,
            // and replaces the saved draft on the next write.
            if (!string.IsNullOrEmpty(InputText)) return;

            _savedDraft = draft;
            if (DraftRestored is { } restored)
                restored(draft);
            else
                InputText = draft;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[VM] Could not restore the unsent text");
        }
    }
}
