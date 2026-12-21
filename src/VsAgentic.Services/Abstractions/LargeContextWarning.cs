using System.Globalization;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// Decides when the chat warns that its context has grown large. Every model
/// call re-reads the whole context, so the cost of a step is about the size of
/// the context; the user sees only a number growing in the status bar.
///
/// Pure logic with no UI: the view model feeds it the context reading and the
/// state of the chat, and shows the strip when <see cref="ShouldShow"/> says so.
/// A later "returning to an idle large chat" warning (D183) and the
/// "Continue in new chat" button (D127) hook in here: the former as one more
/// condition next to <see cref="ShouldShow"/>, the latter as one more button
/// on the strip.
/// </summary>
public sealed class LargeContextWarning
{
    /// <summary>How much the context must grow after "Not now" before the strip returns.</summary>
    public const long ReappearStep = 50_000;

    private long? _dismissedAt;

    /// <summary>Context size in tokens from which the chat is large; 0 or less turns the warning off.</summary>
    public long Threshold { get; set; }

    /// <summary>The user chose "Don't ask again: In this chat".</summary>
    public bool DisabledForChat { get; set; }

    /// <summary>Context after the first turn of this chat; null when not known.</summary>
    public long? FirstTurnContext { get; set; }

    /// <summary>True while the context is at or above the threshold. Drives the amber reading.</summary>
    public bool IsLarge(long context) => Threshold > 0 && context >= Threshold;

    /// <summary>
    /// Whether the strip shows now. Call it when a turn ends and when a
    /// prompt closes; <paramref name="turnRunning"/> and the other conditions
    /// only keep it away, they never schedule anything.
    /// </summary>
    public bool ShouldShow(long context, bool turnRunning, bool runUnattended, bool promptOpen)
    {
        NoteContext(context);

        if (!IsLarge(context) || DisabledForChat) return false;
        if (turnRunning || runUnattended || promptOpen) return false;
        return _dismissedAt is not { } at || context >= at + ReappearStep;
    }

    /// <summary>
    /// The conversation starts over (/clear): the first turn's context and an
    /// earlier "Not now" no longer apply. "Don't ask again" stays.
    /// </summary>
    public void Reset()
    {
        FirstTurnContext = null;
        _dismissedAt = null;
    }

    /// <summary>
    /// A new context reading. Back under the threshold (a compaction, a
    /// clear), the next crossing is a new one, so an earlier "Not now" no
    /// longer holds. Call it on every reading, not only when a turn ends: the
    /// turn that compacts skips the check at its end.
    /// </summary>
    public void NoteContext(long context)
    {
        if (!IsLarge(context)) _dismissedAt = null;
    }

    /// <summary>"Not now": hide the strip until the context grows by <see cref="ReappearStep"/>.</summary>
    public void Dismiss(long context) => _dismissedAt = context;

    /// <summary>
    /// How many times more a step costs than at the start of the chat, or null
    /// when the first turn's context is not known or the difference is too
    /// small to mention.
    /// </summary>
    public int? Factor(long context)
    {
        if (FirstTurnContext is not { } first || first <= 0) return null;
        var factor = (int)Math.Round((double)context / first, MidpointRounding.AwayFromZero);
        return factor >= 2 ? factor : null;
    }

    /// <summary>The text of the strip.</summary>
    public string Message(long context)
    {
        var text = $"This chat is large ({UsagePanelText.Tokens(context)}). Every step now re-reads all of it";
        return Factor(context) is { } factor
            ? text + $", so each step costs about {factor.ToString(CultureInfo.InvariantCulture)}\u00D7 more than at the start."
            : text + ".";
    }
}
