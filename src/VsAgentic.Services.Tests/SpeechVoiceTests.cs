using VsAgentic.Services.Speech;
using Xunit;

namespace VsAgentic.Services.Tests;

public class SpeechVoiceTests
{
    private static readonly SpeechVoice Lado = new("lado", "Microsoft Lado", "sl-SI");
    private static readonly SpeechVoice David = new("david", "Microsoft David", "en-US");
    private static readonly SpeechVoice Hazel = new("hazel", "Microsoft Hazel", "en-GB");
    private static readonly SpeechVoice Unknown = new("unknown", "Other", "");

    [Fact]
    public void The_preferred_voice_is_used_when_it_speaks_the_language()
        => Assert.Same(Hazel, SpeechVoice.ForLanguage(new[] { Lado, David, Hazel }, "en", "hazel"));

    [Fact]
    public void Another_voice_is_used_when_the_preferred_one_speaks_another_language()
        => Assert.Same(David, SpeechVoice.ForLanguage(new[] { Lado, David, Hazel }, "en-AU", "lado"));

    [Fact]
    public void No_voice_for_the_language_gives_none()
        => Assert.Null(SpeechVoice.ForLanguage(new[] { Lado, Unknown }, "en", "lado"));

    [Theory]
    [InlineData("Microsoft Lado", "en-US", "lado")]
    [InlineData(" microsoft lado ", "en-US", "lado")]
    [InlineData("", "sl-SI", "lado")]
    [InlineData("Not installed", "en-US", "david")]
    public void A_reply_is_read_by_the_named_voice_or_one_for_the_language(string name, string language, string expected)
        => Assert.Equal(expected, SpeechVoice.ForReading(new[] { Lado, David, Hazel }, name, language, null)!.Id);

    [Fact]
    public void The_older_copy_of_a_voice_is_not_offered()
    {
        var voices = new[] { David, new SpeechVoice("d2", "Microsoft David Desktop", "en-US"), new SpeechVoice("h2", "Microsoft Helena Desktop", "es-ES"), Lado };
        Assert.Equal(new[] { "Microsoft David", "Microsoft Helena Desktop", "Microsoft Lado" }, SpeechVoice.Names(voices));
    }

    [Theory]
    [InlineData("409", "en-US")]
    [InlineData("424", "sl-SI")]
    [InlineData("809;9", "en-GB")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("English", "")]
    [InlineData("0", "")]
    public void The_language_attribute_is_read(string? attribute, string expected)
        => Assert.Equal(expected, SpeechVoice.ParseLanguage(attribute));
}
