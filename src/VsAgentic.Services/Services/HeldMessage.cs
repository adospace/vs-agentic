using VsAgentic.Services.Models;

namespace VsAgentic.Services.Services;

/// <summary>
/// A message that is saved only after other items are saved, so that a
/// reopened session shows it after them. The card of a turn's file changes
/// waits for the turn's answer this way: the answer is saved when its item
/// completes, and that can come after the turn has ended.
/// </summary>
/// <remarks>
/// Not thread-safe: the chat view model calls it on the UI thread only.
/// </remarks>
public sealed class HeldMessage
{
    private readonly Action<PersistedMessage> _save;
    private readonly HashSet<string> _waitsFor = new(StringComparer.Ordinal);
    private PersistedMessage? _held;

    /// <param name="save">Saves the message; called once per held message.</param>
    public HeldMessage(Action<PersistedMessage> save) => _save = save;

    public bool IsHolding => _held is not null;

    /// <summary>
    /// Holds <paramref name="message"/> until every item in
    /// <paramref name="waitFor"/> is saved. A message already held is saved
    /// first, so the two keep their order. With nothing to wait for, the
    /// message is saved at once.
    /// </summary>
    public void Hold(PersistedMessage message, IEnumerable<string> waitFor)
    {
        Flush();
        _held = message;
        foreach (var id in waitFor) _waitsFor.Add(id);
        if (_waitsFor.Count == 0) Flush();
    }

    /// <summary>An item was saved. The last one the message waited for saves it.</summary>
    public void ItemSaved(string id)
    {
        if (_held is null || !_waitsFor.Remove(id)) return;
        if (_waitsFor.Count == 0) Flush();
    }

    /// <summary>
    /// Saves the held message now, without waiting. Called before anything
    /// that must come after it is saved, and when the chat closes.
    /// </summary>
    public void Flush()
    {
        if (_held is not { } message) return;
        _held = null;
        _waitsFor.Clear();
        message.CreatedUtc = DateTime.UtcNow;
        _save(message);
    }

    /// <summary>Drops the held message without saving it (the chat was cleared).</summary>
    public void Discard()
    {
        _held = null;
        _waitsFor.Clear();
    }
}
