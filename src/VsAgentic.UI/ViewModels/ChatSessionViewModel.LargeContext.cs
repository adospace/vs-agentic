using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;
using VsAgentic.UI.ViewModels.Banners;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The warning that the chat's context has grown large (D183). The decision is
/// <see cref="LargeContextWarning"/>; this part feeds it the context reading
/// and the state of the chat, shows the strip above the input box, and keeps
/// what the user answered.
/// </summary>
public partial class ChatSessionViewModel
{
    private readonly LargeContextWarning _largeContext = new();

    /// <summary>
    /// The strip that says the chat is large. Shown beside
    /// <see cref="ActiveBanner"/>, not in its place: it does not wait for an
    /// answer. Null when not shown.
    /// </summary>
    [ObservableProperty]
    private LargeContextBannerViewModel? _largeContextBanner;

    /// <summary>
    /// Raised when the user chose "Don't ask again: Never". The host sets the
    /// option to 0 for every chat.
    /// </summary>
    public event Action? LargeContextWarningTurnedOff;

    /// <summary>
    /// True while the context is at or above the threshold. Turns the Context
    /// reading amber, and stays so after the strip is closed.
    /// </summary>
    public bool IsContextLarge => _largeContext.IsLarge(Usage.ContextTokens);

    /// <summary>Sets the threshold from the option; 0 turns the warning off.</summary>
    public void ApplyLargeContextThreshold(long tokens)
    {
        _largeContext.Threshold = tokens;
        NotifyContextLargeChanged();
        // A subagent's reading on screen takes the new threshold too.
        foreach (var reading in _subagentContext)
            MessageContextSet?.Invoke(reading.Key, UsagePanelText.Tokens(reading.Value), _largeContext.IsLarge(reading.Value));
        // A lowered threshold may put an idle chat above it: look once now
        // rather than at the next turn end.
        EvaluateLargeContext();
    }

    // The context reading changes after the turn that caused it ends (the CLI
    // reports the size after a compaction late, and /clear resets it), so the
    // strip goes as soon as the context is no longer large. Hiding is always
    // safe; showing happens only in EvaluateLargeContext.
    partial void OnUsageChanged(SessionUsage value)
    {
        _largeContext.NoteContext(value.ContextTokens);
        if (LargeContextBanner is not null && !IsContextLarge) LargeContextBanner = null;
    }

    // A compaction ran in the running turn. The context shrinks after the
    // turn ends, so the turn's own end must not show the strip on the old size.
    private bool _compactedInTurn;

    /// <summary>The turn starts: the strip goes and does not stay up through it.</summary>
    private void OnLargeContextTurnStarted()
    {
        _compactedInTurn = false;
        LargeContextBanner = null;
    }

    private void NotifyContextLargeChanged()
    {
        OnPropertyChanged(nameof(IsContextLarge));
        OnPropertyChanged(nameof(ContextLevel));
        OnPropertyChanged(nameof(ContextRow));
    }

    /// <summary>
    /// Decides whether the strip shows. Called when a turn ends and when a
    /// prompt closes, never while a turn runs. Must run on the UI thread.
    /// </summary>
    private void EvaluateLargeContext()
    {
        // Never while a turn runs.
        if (IsBusy || _inUnsolicitedTurn)
        {
            LargeContextBanner = null;
            return;
        }

        var context = Usage.ContextTokens;

        // This turn compacted: the reading still shows the size before. The
        // next turn end looks at the real one.
        if (_compactedInTurn)
        {
            _compactedInTurn = false;
            LargeContextBanner = null;
            return;
        }

        RecordFirstTurnContext(context);

        var promptOpen = ActiveBanner is PermissionBannerViewModel or QuestionCardViewModel
            || _waitingPrompts.Count > 0;
        var show = _largeContext.ShouldShow(context, IsBusy || _inUnsolicitedTurn, DenyPermissionPrompts, promptOpen);
        if (!show)
        {
            LargeContextBanner = null;
            return;
        }

        // Already showing: keep the strip, only the numbers may have moved.
        LargeContextBanner = new LargeContextBannerViewModel(
            _largeContext.Message(context),
            onCompact: () => _ = CompactFromLargeContextAsync(),
            onNotNow: () =>
            {
                _largeContext.Dismiss(Usage.ContextTokens);
                LargeContextBanner = null;
            },
            onNeverInChat: () =>
            {
                _largeContext.DisabledForChat = true;
                LargeContextBanner = null;
                PersistLargeContextState();
            },
            onNever: () =>
            {
                _largeContext.Threshold = 0;
                LargeContextBanner = null;
                NotifyContextLargeChanged();
                LargeContextWarningTurnedOff?.Invoke();
            });
    }

    // The context after the chat's first turn is what "N times more" compares
    // with. Only the first turn counts: a reopened chat that was never
    // measured would otherwise take its current size for its start.
    private void RecordFirstTurnContext(long context)
    {
        if (_largeContext.FirstTurnContext is not null || context <= 0) return;
        if (!_measureNextTurn && Items.Count(i => i.Type == ChatItemType.User) != 1) return;

        _measureNextTurn = false;
        _largeContext.FirstTurnContext = context;
        PersistLargeContextState();
    }

    // After /clear the conversation starts over, so the next turn is the new
    // first one.
    private bool _measureNextTurn;

    private void ResetLargeContextStart()
    {
        _largeContext.Reset();
        _measureNextTurn = true;
        LargeContextBanner = null;
        PersistLargeContextState();
    }

    /// <summary>
    /// "Compact": sends <c>/compact</c> the way a typed slash command goes, so
    /// the chat shows it and the CLI answers with its usual notice.
    /// </summary>
    private async Task CompactFromLargeContextAsync()
    {
        LargeContextBanner = null;
        if (_chatService is null || IsBusy || _inUnsolicitedTurn) return;

        const string command = "/compact";
        await ShowUserMessageAsync(command, sentImages: null);
        await RunTurnAsync(command, sentImages: null, queued: null);
    }

    private void PersistLargeContextState()
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return;

        var off = _largeContext.DisabledForChat;
        var first = _largeContext.FirstTurnContext;
        _ = Task.Run(async () =>
        {
            try
            {
                // Changes only its own fields, under the store's lock: the
                // history and title writers run at the same time.
                await store.ModifySessionAsync(folder, sessionId.Value, entry =>
                {
                    entry.LargeContextWarningOff = off;
                    entry.FirstTurnContextTokens = first;
                });
            }
            catch { /* best effort */ }
        });
    }

    private async Task RestoreLargeContextStateAsync()
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return;

        try
        {
            var index = await store.GetSessionIndexAsync(folder);
            var entry = index.FirstOrDefault(e => e.Id == sessionId.Value);
            if (entry is null) return;
            _largeContext.DisabledForChat = entry.LargeContextWarningOff;
            _largeContext.FirstTurnContext = entry.FirstTurnContextTokens;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[VM] Could not restore the large context warning state");
        }
    }
}
