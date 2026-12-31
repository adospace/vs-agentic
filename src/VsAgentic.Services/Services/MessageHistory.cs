using VsAgentic.Services.Models;

namespace VsAgentic.Services.Services;

/// <summary>
/// The messages the user sent in a chat, for the Up and Down keys of the
/// message box. What the box holds is kept at the place left, so neither
/// unsent text nor a change to a message brought back is lost on the way. Not
/// thread-safe: used from the UI thread.
/// </summary>
public sealed class MessageHistory
{
    private readonly List<string> _messages = new();

    // The box's text at each place left since the last message was sent. The
    // place after the newest message is the unsent text's.
    private readonly Dictionary<int, string> _left = new();
    private int _position;

    /// <summary>
    /// What the user typed for each saved message, oldest first. Messages with
    /// attachments have more in their content than that.
    /// </summary>
    public static IEnumerable<string> TypedTexts(IEnumerable<PersistedMessage> messages) =>
        messages.Where(m => m.ItemType == "User").Select(m => m.TypedText ?? m.Content);

    /// <summary>Puts the messages of a reopened chat before any sent since.</summary>
    public void Restore(IEnumerable<string> messages)
    {
        var sent = _messages.ToList();
        _messages.Clear();
        foreach (var message in messages.Concat(sent)) Append(message);
        Reset();
    }

    /// <summary>Adds a sent message. The next step back starts from it.</summary>
    public void Add(string message)
    {
        Append(message);
        Reset();
    }

    /// <summary>
    /// The message before the one in the box, or null at the oldest.
    /// </summary>
    /// <param name="current">What the box holds now.</param>
    public string? Previous(string current)
    {
        // An emptied box starts again from the newest message.
        if (string.IsNullOrEmpty(current)) Reset();
        return Move(-1, current);
    }

    /// <summary>
    /// The message after the one in the box, then the unsent text. Null when
    /// the box does not hold a message brought back.
    /// </summary>
    /// <param name="current">What the box holds now.</param>
    public string? Next(string current) => Move(+1, current);

    private string? Move(int step, string current)
    {
        var target = _position + step;
        if (target < 0 || target > _messages.Count) return null;

        _left[_position] = current;
        _position = target;
        if (_left.TryGetValue(target, out var left)) return left;
        return target < _messages.Count ? _messages[target] : "";
    }

    private void Append(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        // The same message sent twice in a row takes one step.
        if (_messages.Count > 0 && _messages[_messages.Count - 1] == message) return;
        _messages.Add(message);
    }

    private void Reset()
    {
        _left.Clear();
        _position = _messages.Count;
    }
}
