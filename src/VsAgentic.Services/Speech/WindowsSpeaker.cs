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

    private readonly Action<string, Exception?> _log;
    private readonly object _gate = new();
    private Task _work = Task.CompletedTask;
    private bool _disposed;

    // Used only by the queued work, one piece at a time.
    private dynamic? _voice;
    private string? _defaultVoiceId;
    private string? _currentVoiceId;
    private readonly List<SpeechVoice> _voices = new();
    private readonly Dictionary<string, object> _tokens = new();

    public WindowsSpeaker(Action<string, Exception?> log) => _log = log;

    /// <summary>
    /// Says the text after anything still being said, with a voice for the
    /// language. Without such a voice, the Windows default voice says it.
    /// </summary>
    public void Say(string text, string language)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        Enqueue("Could not speak", () =>
        {
            var voice = EnsureVoice();
            var id = SpeechVoice.ForLanguage(_voices, language, _defaultVoiceId)?.Id;
            if (id is not null && id != _currentVoiceId)
            {
                voice.Voice = (dynamic)_tokens[id];
                _currentVoiceId = id;
            }
            voice.Speak(text, SpeakAsync | IsNotXml);
        });
    }

    /// <summary>Stops at once and drops what was still to be said.</summary>
    public void Stop() => Enqueue("Could not stop speaking", StopNow);

    private void StopNow() => _voice?.Speak("", SpeakAsync | PurgeBeforeSpeak | IsNotXml);

    private void Enqueue(string failure, Action action)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _work = _work.ContinueWith(_ => Run(failure, action), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private void Run(string failure, Action action)
    {
        try { action(); }
        catch (Exception ex) { _log(failure, ex); }
    }

    private dynamic EnsureVoice()
    {
        if (_voice is not null) return _voice;

        dynamic voice = Create("SAPI.SpVoice");
        _defaultVoiceId = _currentVoiceId = (string?)voice.Voice?.Id;
        foreach (var category in VoiceCategories)
        {
            // Either key may be missing; the voices of the other one still count.
            Run("Could not list the voices in " + category, () => AddVoices(category));
        }
        _voice = voice;
        return voice;
    }

    private void AddVoices(string categoryId)
    {
        dynamic category = Create("SAPI.SpObjectTokenCategory");
        category.SetId(categoryId, false);
        dynamic tokens = category.EnumerateTokens("", "");
        for (var i = 0; i < (int)tokens.Count; i++)
        {
            dynamic token = tokens.Item(i);
            var id = (string)token.Id;
            if (_tokens.ContainsKey(id)) continue;
            _tokens[id] = token;
            _voices.Add(new SpeechVoice(id, (string)token.GetAttribute("Name"),
                SpeechVoice.ParseLanguage((string)token.GetAttribute("Language"))));
        }
    }

    private static object Create(string progId) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(progId, throwOnError: true)!)!;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Enqueue("Could not stop speaking", StopNow);
            _disposed = true;
        }
    }
}
