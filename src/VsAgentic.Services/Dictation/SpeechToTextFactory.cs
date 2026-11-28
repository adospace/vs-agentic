using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace VsAgentic.Services.Dictation;

public static class SpeechToTextFactory
{
    // One client for all requests, as HttpClient intends. Recordings are short;
    // the timeout only stops a dead server from holding the button forever.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>Returns null while no provider is chosen or its required fields are empty.</summary>
    public static ISpeechToText? Create(SpeechSettings s) => s.Provider switch
    {
        SpeechProvider.OpenAI when s.ApiKey.Length > 0
            => new OpenAiTranscriber(Http, "https://api.openai.com/v1", s.ApiKey,
                s.Model.Length > 0 ? s.Model : "gpt-4o-transcribe", EffectivePrompt(s)),
        SpeechProvider.OpenAICompatible when s.Endpoint.Length > 0
            => new OpenAiTranscriber(Http, s.Endpoint, s.ApiKey,
                s.Model.Length > 0 ? s.Model : "whisper-1", EffectivePrompt(s)),
        SpeechProvider.AzureSpeech when s.ApiKey.Length > 0 && s.Region.Length > 0
            => new AzureTranscriber(Http, s.Region, s.ApiKey),
        SpeechProvider.WindowsSpeech => new WindowsSpeechTranscriber(),
        _ => null,
    };

    /// <summary>
    /// A short Slovenian sentence with diacritics. Sent as the prompt, it keeps the
    /// OpenAI models in Slovenian and Latin script; without it they sometimes
    /// answer a Slovenian recording in Cyrillic, as if it were Serbian or Bulgarian.
    /// </summary>
    public const string SlovenianPrompt = "Preglej kodo in poišči napake v projektu. Popravi težavo, dodaj preizkus in ustvari pull request.";

    /// <summary>What is sent as the prompt: the user's text, else the Slovenian sample for sl, else nothing.</summary>
    public static string EffectivePrompt(SpeechSettings s)
    {
        var own = (s.Prompt ?? "").Trim();
        if (own.Length > 0) return own;
        var code = (s.Language ?? "").Split('-')[0].Trim();
        return string.Equals(code, "sl", StringComparison.OrdinalIgnoreCase) ? SlovenianPrompt : "";
    }

    // Azure's short-audio API takes a locale. Many languages do not repeat
    // their code in the region (ja-JP, sv-SE, cs-CZ), so a guess such as
    // "ja-JA" is rejected; these are the locales Azure lists for each code.
    private static readonly Dictionary<string, string> AzureLocales = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ar"] = "ar-SA", ["bg"] = "bg-BG", ["ca"] = "ca-ES", ["cs"] = "cs-CZ", ["cy"] = "cy-GB",
        ["da"] = "da-DK", ["de"] = "de-DE", ["el"] = "el-GR", ["en"] = "en-US", ["es"] = "es-ES",
        ["et"] = "et-EE", ["eu"] = "eu-ES", ["fa"] = "fa-IR", ["fi"] = "fi-FI", ["fr"] = "fr-FR",
        ["ga"] = "ga-IE", ["gl"] = "gl-ES", ["he"] = "he-IL", ["hi"] = "hi-IN", ["hr"] = "hr-HR",
        ["hu"] = "hu-HU", ["hy"] = "hy-AM", ["id"] = "id-ID", ["is"] = "is-IS", ["it"] = "it-IT",
        ["ja"] = "ja-JP", ["ka"] = "ka-GE", ["kk"] = "kk-KZ", ["ko"] = "ko-KR", ["lt"] = "lt-LT",
        ["lv"] = "lv-LV", ["mk"] = "mk-MK", ["ms"] = "ms-MY", ["mt"] = "mt-MT", ["nb"] = "nb-NO",
        ["no"] = "nb-NO", ["nl"] = "nl-NL", ["pl"] = "pl-PL", ["pt"] = "pt-BR", ["ro"] = "ro-RO",
        ["ru"] = "ru-RU", ["sk"] = "sk-SK", ["sl"] = "sl-SI", ["sq"] = "sq-AL", ["sr"] = "sr-RS",
        ["sv"] = "sv-SE", ["sw"] = "sw-KE", ["ta"] = "ta-IN", ["th"] = "th-TH", ["tr"] = "tr-TR",
        ["uk"] = "uk-UA", ["ur"] = "ur-IN", ["uz"] = "uz-UZ", ["vi"] = "vi-VN", ["zh"] = "zh-CN",
    };

    /// <summary>
    /// The Azure locale for a language: "sl" becomes "sl-SI", "ja" "ja-JP"; a full
    /// locale stays as it is. Null for a bare code that is not in the table.
    /// </summary>
    public static string? AzureLocale(string language)
    {
        language = (language ?? "").Trim();
        if (language.IndexOf('-') >= 0) return language;
        return AzureLocales.TryGetValue(language, out var locale) ? locale : null;
    }

    /// <summary>The first line of a failed response, so the user sees why instead of a status code.</summary>
    internal static async Task<string> DescribeFailureAsync(HttpResponseMessage response)
    {
        string body;
        try { body = await response.Content.ReadAsStringAsync().ConfigureAwait(false); }
        catch { body = ""; }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String) return err.GetString() ?? "";
                if (err.TryGetProperty("message", out var m)) return m.GetString() ?? "";
            }
        }
        catch (JsonException) { }

        var line = body.Trim();
        var cut = line.IndexOfAny(new[] { '\r', '\n' });
        if (cut >= 0) line = line.Substring(0, cut);
        if (line.Length > 200) line = line.Substring(0, 200);
        return line.Length > 0 ? line : response.ReasonPhrase ?? "";
    }
}

internal sealed class OpenAiTranscriber : ISpeechToText
{
    private readonly HttpClient _http;
    private readonly string _url;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly string _prompt;

    public OpenAiTranscriber(HttpClient http, string baseUrl, string apiKey, string model, string prompt)
    {
        _http = http;
        _url = baseUrl.TrimEnd('/') + "/audio/transcriptions";
        _apiKey = apiKey;
        _model = model;
        _prompt = prompt;
    }

    public async Task<string> TranscribeAsync(byte[] wav, string language, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "dictation.wav");
        form.Add(new StringContent(_model, Encoding.UTF8), "model");
        form.Add(new StringContent("json", Encoding.UTF8), "response_format");

        // The API wants an ISO-639-1 code: "sl", not "sl-SI".
        var code = language.Split('-')[0].Trim().ToLowerInvariant();
        if (code.Length > 0)
            form.Add(new StringContent(code, Encoding.UTF8), "language");
        if (_prompt.Length > 0)
            form.Add(new StringContent(_prompt, Encoding.UTF8), "prompt");

        using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = form };
        if (_apiKey.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new SpeechToTextException(
                    $"The speech service answered {(int)response.StatusCode}: {await SpeechToTextFactory.DescribeFailureAsync(response).ConfigureAwait(false)}");

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("text", out var t) ? (t.GetString() ?? "").Trim() : "";
        }
        catch (HttpRequestException ex)
        {
            throw new SpeechToTextException("Could not reach the speech service: " + ex.Message, ex);
        }
        catch (JsonException ex)
        {
            throw new SpeechToTextException("The speech service sent an answer that is not JSON.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new SpeechToTextException("The speech service did not answer in time.", ex);
        }
    }
}

internal sealed class AzureTranscriber : ISpeechToText
{
    private readonly HttpClient _http;
    private readonly string _region;
    private readonly string _apiKey;

    public AzureTranscriber(HttpClient http, string region, string apiKey)
    {
        _http = http;
        _region = region.Trim();
        _apiKey = apiKey;
    }

    public async Task<string> TranscribeAsync(byte[] wav, string language, CancellationToken ct)
    {
        // Azure's short-audio REST API takes a locale and no automatic detection;
        // it also stops after 60 seconds of audio.
        var locale = language.Length == 0 ? "en-US" : ToLocale(language);
        var url = $"https://{_region}.stt.speech.microsoft.com/speech/recognition/conversation/cognitiveservices/v1" +
                  $"?language={Uri.EscapeDataString(locale)}&format=simple";

        using var content = new ByteArrayContent(wav);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("audio/wav; codecs=audio/pcm; samplerate=16000");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Add("Ocp-Apim-Subscription-Key", _apiKey);

        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new SpeechToTextException(
                    $"Azure Speech answered {(int)response.StatusCode}: {await SpeechToTextFactory.DescribeFailureAsync(response).ConfigureAwait(false)}");

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var status = doc.RootElement.TryGetProperty("RecognitionStatus", out var s) ? s.GetString() : "";
            if (status == "NoMatch" || status == "InitialSilenceTimeout") return "";
            if (status != "Success")
                throw new SpeechToTextException("Azure Speech could not recognise the recording: " + status);
            return doc.RootElement.TryGetProperty("DisplayText", out var t) ? (t.GetString() ?? "").Trim() : "";
        }
        catch (HttpRequestException ex)
        {
            throw new SpeechToTextException("Could not reach Azure Speech: " + ex.Message, ex);
        }
        catch (JsonException ex)
        {
            throw new SpeechToTextException("Azure Speech sent an answer that is not JSON.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new SpeechToTextException("Azure Speech did not answer in time.", ex);
        }
    }

    private static string ToLocale(string language) =>
        SpeechToTextFactory.AzureLocale(language)
        ?? throw new SpeechToTextException(
            $"Azure Speech needs a full locale for '{language.Trim()}', for example pt-PT or en-GB. " +
            "Write it under Tools > Options > VsAgentic > Dictation > Language.");
}
