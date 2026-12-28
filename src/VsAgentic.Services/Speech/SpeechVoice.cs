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
    /// The voice to read a text with: the one with the name, else one for the
    /// language, else null (the Windows default).
    /// </summary>
    public static SpeechVoice? ForReading(IReadOnlyList<SpeechVoice> voices, string? name, string language, string? defaultId)
    {
        name = (name ?? "").Trim();
        return (name.Length > 0 ? voices.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) : null)
            ?? ForLanguage(voices, language, defaultId);
    }

    /// <summary>
    /// The names to choose from. Windows lists some voices twice, the older one
    /// as "Microsoft Zira Desktop"; that one is left out next to "Microsoft Zira".
    /// </summary>
    public static IReadOnlyList<string> Names(IReadOnlyList<SpeechVoice> voices)
    {
        const string older = " Desktop";
        var names = voices.Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names
            .Where(n => !n.EndsWith(older, StringComparison.OrdinalIgnoreCase)
                || !names.Contains(n.Substring(0, n.Length - older.Length), StringComparer.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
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
