using System.Globalization;

namespace VsAgentic.Services.Speech;

/// <summary>
/// Speaks text with a voice installed in Windows. Runs on this computer: no
/// key, no network.
/// </summary>
/// <remarks>
/// Uses the SAPI COM objects rather than System.Speech, which sees only the
/// older voices. Windows keeps the newer ones in a second registry key, and
/// for many languages, Slovenian among them, they are the only ones.
///
/// The members return at once. The work runs in order on the thread pool, so
/// loading a voice or opening the sound device never holds the caller.
/// Failures go to the log: missing sound must never break a session.
/// </remarks>
public sealed class WindowsSpeaker : IDisposable
{
    private static readonly string[] VoiceCategories =
    {
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices",
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices",
    };

    // SpeechVoiceSpeakFlags
    private const int SpeakAsync = 1;
    private const int PurgeBeforeSpeak = 2;
    private const int IsNotXml = 16;

    // SpeechVoicePriority: SVPAlert speaks over a normal voice, which then goes on.
    private const int AlertPriority = 1;

    private readonly Action<string, Exception?> _log;
    private readonly bool _interruptsReading;
    private readonly object _gate = new();
    private Task _work = Task.CompletedTask;
    private bool _disposed;
    private int _reading;

    // Used only by the queued work, one piece at a time.
    private dynamic? _voice;
    private string? _defaultVoiceId;
    private string? _currentVoiceId;
    private string? _currentOutputId;
    private bool _paused;
    private readonly List<SpeechVoice> _voices = new();
    private readonly Dictionary<string, object> _tokens = new();

    /// <param name="interruptsReading">
    /// True for short announcements: they are said over a speaker that reads a
    /// longer text, which waits and then goes on. Otherwise Windows holds them
    /// back until the reading ends.
    /// </param>
    public WindowsSpeaker(Action<string, Exception?> log, bool interruptsReading = false)
    {
        _log = log;
        _interruptsReading = interruptsReading;
    }

    /// <summary>The voices installed in Windows. Blocks while Windows lists them.</summary>
    public static IReadOnlyList<SpeechVoice> InstalledVoices() =>
        ListVoices((_, _) => { }).Select(v => v.Voice).ToList();

    /// <summary>The names of the speakers connected to this computer. Blocks while Windows lists them.</summary>
    public static IReadOnlyList<string> Outputs() =>
        ListOutputs(Create("SAPI.SpVoice")).Select(o => o.Name).Distinct().ToList();

    /// <summary>
    /// Says the text after anything still being said, with a voice for the
    /// language. Without such a voice, the Windows default voice says it.
    /// </summary>
    /// <param name="output">
    /// Name of the speaker to use. Empty, or a speaker that is not connected,
    /// uses the Windows default.
    /// </param>
    public void Say(string text, string language, string output)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        LogFailure("Could not speak", Enqueue(() =>
        {
            var voice = EnsureVoice();
            UseOutput(voice, output);
            UseVoice(voice, SpeechVoice.ForLanguage(_voices, language, _defaultVoiceId));
            voice.Speak(text, SpeakAsync | IsNotXml);
        }));
    }

    /// <summary>
    /// Reads a text, in place of anything still being said. The task ends when
    /// the text has been read, stopped or replaced; it fails when Windows
    /// cannot speak.
    /// </summary>
    /// <param name="voiceName">
    /// Name of the voice. Empty, or a voice that is not installed, uses one for
    /// the language Windows is shown in.
    /// </param>
    /// <param name="speed">-10 (slowest) to 10 (fastest).</param>
    /// <param name="output">Name of the speaker to use; see <see cref="Say"/>.</param>
    public async Task ReadAsync(string text, string voiceName, int speed, string output)
    {
        var reading = Interlocked.Increment(ref _reading);

        await Enqueue(() =>
        {
            // Stopped or replaced before it began.
            if (reading != Volatile.Read(ref _reading)) return;

            var voice = EnsureVoice();
            StopNow();
            // The speaker is only chosen again once the old text has ended.
            voice.WaitUntilDone(1000);
            UseOutput(voice, output);
            UseVoice(voice, SpeechVoice.ForReading(_voices, voiceName, CultureInfo.CurrentUICulture.Name, _defaultVoiceId));
            voice.Rate = Math.Max(-10, Math.Min(10, speed));
            voice.Speak(text, SpeakAsync | IsNotXml);
        }).ConfigureAwait(false);

        var start = 0;
        var done = false;
        while (!done && reading == Volatile.Read(ref _reading))
        {
            await Task.Delay(200).ConfigureAwait(false);
            // Nothing runs after Dispose, so this must not wait for it.
            done = true;
            await Enqueue(() =>
            {
                done = (bool)_voice!.WaitUntilDone(0);
                if (!done && reading == Volatile.Read(ref _reading) && OutputMoved(_voice))
                    start = ReadOn(_voice, text, start);
            }).ConfigureAwait(false);
        }
    }

    /// <summary>Stops at once and drops what was still to be said.</summary>
    public void Stop()
    {
        Interlocked.Increment(ref _reading);
        LogFailure("Could not stop speaking", Enqueue(StopNow));
    }

    /// <summary>Holds the speech until <see cref="Resume"/>. A stop or a new reading ends the pause.</summary>
    public void Pause() => LogFailure("Could not pause", Enqueue(() =>
    {
        // Windows counts the pauses, so there must never be two.
        if (_paused || _voice is null) return;
        _voice.Pause();
        _paused = true;
    }));

    /// <summary>Goes on from where <see cref="Pause"/> stopped.</summary>
    public void Resume() => LogFailure("Could not go on after a pause", Enqueue(ResumeNow));

    private void ResumeNow()
    {
        if (!_paused) return;
        _voice!.Resume();
        _paused = false;
    }

    private void StopNow()
    {
        _voice?.Speak("", SpeakAsync | PurgeBeforeSpeak | IsNotXml);
        ResumeNow();
    }

    private void UseVoice(dynamic voice, SpeechVoice? chosen)
    {
        if (chosen is null || chosen.Id == _currentVoiceId) return;
        voice.Voice = (dynamic)_tokens[chosen.Id];
        _currentVoiceId = chosen.Id;
    }

    /// <summary>Looks the speaker up each time: it can be connected or removed at any moment.</summary>
    private void UseOutput(dynamic voice, string name)
    {
        // The default needs no list, unless another speaker is in use.
        if (name.Length == 0 && _currentOutputId is null) return;

        var chosen = ListOutputs((object)voice).FirstOrDefault(o => o.Name == name);

        // Windows turns the choice into a number in its list of speakers, and
        // the numbers move when one is connected or removed. So choose again
        // even when the name is the same, but not while speaking: that would
        // cut the speech off.
        if (chosen.Id == _currentOutputId && !(bool)voice.WaitUntilDone(0)) return;

        // Null is the Windows default.
        voice.AudioOutput = (dynamic?)chosen.Token;
        _currentOutputId = chosen.Id;
    }

    /// <summary>
    /// Whether the speaker in use has another number now. Windows closes it
    /// during a pause or an announcement and opens it again by the old number,
    /// which can belong to another speaker by then.
    /// </summary>
    private bool OutputMoved(dynamic voice)
    {
        if (_currentOutputId is null) return false;

        var token = ListOutputs((object)voice).FirstOrDefault(o => o.Id == _currentOutputId).Token;
        if (token is null) return false;
        return (int)((dynamic)token).CreateInstance().DeviceId != (int)voice.AudioOutputStream.DeviceId;
    }

    /// <summary>
    /// Chooses the speaker in use again and goes on from the current word.
    /// Returns where in the text that is.
    /// </summary>
    private int ReadOn(dynamic voice, string text, int start)
    {
        start = Math.Min(text.Length, start + (int)voice.Status.InputWordPosition);
        var paused = _paused;
        StopNow();
        voice.WaitUntilDone(1000);

        voice.AudioOutput = (dynamic?)ListOutputs((object)voice).FirstOrDefault(o => o.Id == _currentOutputId).Token;
        if (paused)
        {
            voice.Pause();
            _paused = true;
        }
        voice.Speak(text.Substring(start), SpeakAsync | IsNotXml);
        return start;
    }

    private static List<(string Name, string Id, object Token)> ListOutputs(object voice)
    {
        var found = new List<(string, string, object)>();
        dynamic tokens = ((dynamic)voice).GetAudioOutputs("", "");
        for (var i = 0; i < (int)tokens.Count; i++)
        {
            dynamic token = tokens.Item(i);
            found.Add(((string)token.GetDescription(0), (string)token.Id, (object)token));
        }
        return found;
    }

    /// <summary>Runs the action after the ones before it, whether or not they failed.</summary>
    private Task Enqueue(Action action)
    {
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            return _work = _work.ContinueWith(_ => action(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private async void LogFailure(string failure, Task work)
    {
        try { await work.ConfigureAwait(false); }
        catch (Exception ex) { _log(failure, ex); }
    }

    private dynamic EnsureVoice()
    {
        if (_voice is not null) return _voice;

        dynamic voice = Create("SAPI.SpVoice");
        _defaultVoiceId = _currentVoiceId = (string?)voice.Voice?.Id;
        if (_interruptsReading) voice.Priority = AlertPriority;
        foreach (var (installed, token) in ListVoices(_log))
        {
            _voices.Add(installed);
            _tokens[installed.Id] = token;
        }
        _voice = voice;
        return voice;
    }

    private static List<(SpeechVoice Voice, object Token)> ListVoices(Action<string, Exception?> log)
    {
        var found = new List<(SpeechVoice, object)>();
        foreach (var category in VoiceCategories)
        {
            // Either key may be missing; the voices of the other one still count.
            try { AddVoices(category, found); }
            catch (Exception ex) { log("Could not list the voices in " + category, ex); }
        }
        return found;
    }

    private static void AddVoices(string categoryId, List<(SpeechVoice, object)> found)
    {
        dynamic category = Create("SAPI.SpObjectTokenCategory");
        category.SetId(categoryId, false);
        dynamic tokens = category.EnumerateTokens("", "");
        for (var i = 0; i < (int)tokens.Count; i++)
        {
            dynamic token = tokens.Item(i);
            var voice = new SpeechVoice((string)token.Id, (string)token.GetAttribute("Name"),
                SpeechVoice.ParseLanguage((string)token.GetAttribute("Language")));
            found.Add((voice, (object)token));
        }
    }

    private static object Create(string progId) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(progId, throwOnError: true)!)!;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Stop();
            _disposed = true;
        }
    }
}
