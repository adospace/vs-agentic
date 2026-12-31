using Microsoft.VisualStudio.Shell;
using VsAgentic.Services.Speech;

namespace VsAgentic.VSExtension.ToolWindows;

/// <summary>
/// Reads replies aloud, one at a time across all chat windows: starting a
/// reply stops the one before it, in whichever chat that was. All members run
/// on the UI thread.
/// </summary>
internal static class ReplyReader
{
    private static readonly WindowsSpeaker Speaker =
        new((message, ex) => Serilog.Log.Warning(ex, "[ReadAloud] {Message}", message));

    private static Reading? _current;

    /// <summary>Reads the reply, or stops it if it is the one being read.</summary>
    public static async Task ToggleAsync(ChatSessionControl chat, string messageId, string text)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

        var same = _current is { } c && c.Chat == chat && c.MessageId == messageId;
        StopCurrent();
        if (same) return;

        var (voice, speed, output) = VsAgenticPackage.GetReadingVoice();
        var reading = new Reading(chat, messageId);
        _current = reading;
        chat.ShowReading(messageId);
        Serilog.Log.Information("[ReadAloud] Reading with voice {Voice} on speaker {Speaker}", voice, output);

        Exception? failure = null;
        try { await Speaker.ReadAsync(text, voice, speed, output); }
        catch (Exception ex) { failure = ex; }

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (_current == reading)
        {
            _current = null;
            chat.ShowReading(null);
        }
        if (failure is not null)
        {
            Serilog.Log.Warning(failure, "[ReadAloud] Could not read a reply");
            chat.ShowReadingError("Windows could not read the reply aloud: " + failure.Message);
        }
    }

    /// <summary>Pauses the reading of this chat, or lets it go on from the same place.</summary>
    public static void TogglePause(ChatSessionControl chat)
    {
        if (_current is not { } reading || reading.Chat != chat) return;
        reading.Paused = !reading.Paused;
        if (reading.Paused) Speaker.Pause();
        else Speaker.Resume();
        chat.ShowReading(reading.MessageId, reading.Paused);
    }

    /// <summary>Stops the reading if it belongs to this chat, whose window closes.</summary>
    public static void Stop(ChatSessionControl chat)
    {
        if (_current?.Chat == chat) StopCurrent();
    }

    /// <summary>Stops any reading; for the end of Visual Studio.</summary>
    public static void StopCurrent()
    {
        if (_current is not { } reading) return;
        _current = null;
        Speaker.Stop();
        reading.Chat.ShowReading(null);
    }

    private sealed class Reading
    {
        public Reading(ChatSessionControl chat, string messageId)
        {
            Chat = chat;
            MessageId = messageId;
        }

        public ChatSessionControl Chat { get; }
        public string MessageId { get; }
        public bool Paused { get; set; }
    }
}
