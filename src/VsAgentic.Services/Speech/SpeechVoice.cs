using System.Globalization;

namespace VsAgentic.Services.Speech;

/// <summary>A voice installed in Windows.</summary>
public sealed class SpeechVoice
{
    public SpeechVoice(string id, string name, string language)
    {
        Id = id;
        Name = name;
        Language = language;
    }

    /// <summary>The voice's registry path, which is how Windows names it.</summary>
    public string Id { get; }

    /// <summary>For example "Microsoft Zira".</summary>
    public string Name { get; }

    /// <summary>For example "en-US"; empty when the voice does not say.</summary>
    public string Language { get; }

    /// <summary>
    /// The voice for a language: the preferred one if it speaks the language,
    /// else the first that does, else null.
    /// </summary>
    /// <param name="language">A language code such as "en" or "en-US"; only the language counts, not the region.</param>
    public static SpeechVoice? ForLanguage(IEnumerable<SpeechVoice> voices, string language, string? preferredId)
    {
        var code = LanguageOf(language);
        var speaking = voices.Where(v => string.Equals(LanguageOf(v.Language), code, StringComparison.OrdinalIgnoreCase)).ToList();
        return speaking.FirstOrDefault(v => v.Id == preferredId) ?? speaking.FirstOrDefault();
    }

    /// <summary>
    /// The language of a voice from its "Language" attribute: hexadecimal
    /// Windows language ids, the main one first ("409;9"). Empty when it is not one.
    /// </summary>
    public static string ParseLanguage(string? attribute)
    {
        var first = (attribute ?? "").Split(';')[0].Trim();
        if (!int.TryParse(first, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var lcid) || lcid <= 0)
            return "";
        try { return CultureInfo.GetCultureInfo(lcid).Name; }
        catch (CultureNotFoundException) { return ""; }
    }

    private static string LanguageOf(string language) => language.Split('-')[0];
}
