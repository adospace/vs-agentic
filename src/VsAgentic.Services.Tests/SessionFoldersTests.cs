using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using VsAgentic.Services.ClaudeCli;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The folder a relative file link belongs to, read from the CLI transcript.
/// </summary>
public sealed class SessionFoldersTests : IDisposable
{
    private const string Session = "11111111-2222-3333-4444-555555555555";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-session-folders-" + Guid.NewGuid().ToString("N"));

    private string Transcript => Path.Combine(_root, "C--Work", Session + ".jsonl");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    private static string Line(string type, string cwd, string text) => JsonSerializer.Serialize(new
    {
        type,
        cwd,
        message = new { role = type, content = new[] { new { type = "text", text } } },
    });

    private void Write(params string[] lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Transcript)!);
        // Another project folder, which has no such session.
        Directory.CreateDirectory(Path.Combine(_root, "A--Other"));
        File.WriteAllLines(Transcript, lines);
    }

    private string[] Find(string path) => SessionFolders.ForLink(Session, path, _root).ToArray();

    [Fact]
    public void Gives_the_folder_of_the_reply_with_the_link()
    {
        Write(
            Line("assistant", @"C:\Work", "I will look at the project."),
            Line("assistant", @"C:\Work\site", "See [the page](pages/rules.html)."),
            Line("assistant", @"C:\Work\temp", "Done."));

        Assert.Equal(new[] { @"C:\Work\site" }, Find(@"pages\rules.html"));
    }

    [Fact]
    public void Gives_the_newest_folder_first_and_each_once()
    {
        Write(
            Line("assistant", @"C:\Work\a", "pages/rules.html"),
            Line("assistant", @"C:\Work\b", "pages/rules.html"),
            Line("assistant", @"c:\work\A", "pages/rules.html"));

        Assert.Equal(new[] { @"c:\work\A", @"C:\Work\b" }, Find(@"pages\rules.html"));
    }

    [Theory]
    [InlineData("[x](my%20pages/rules.html)")]
    [InlineData(@"`my pages\rules.html`")]
    [InlineData("my pages/rules.html:12")]
    public void Finds_a_path_in_any_form(string text)
    {
        Write(Line("assistant", @"C:\Work\site", text));

        Assert.Equal(new[] { @"C:\Work\site" }, Find(@"my pages\rules.html"));
    }

    [Fact]
    public void Ignores_what_the_user_wrote()
    {
        Write(Line("user", @"C:\Work\site", "pages/rules.html \"assistant\""));

        Assert.Empty(Find(@"pages\rules.html"));
    }

    [Fact]
    public void Skips_a_torn_last_line()
    {
        var line = Line("assistant", @"C:\Work\site", "pages/rules.html");
        Write(line, line.Substring(0, line.Length - 4));

        Assert.Equal(new[] { @"C:\Work\site" }, Find(@"pages\rules.html"));
    }

    [Fact]
    public void Reads_a_transcript_the_CLI_is_writing()
    {
        Write(Line("assistant", @"C:\Work\site", "pages/rules.html"));
        using var writer = new FileStream(Transcript, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);

        Assert.Equal(new[] { @"C:\Work\site" }, Find(@"pages\rules.html"));
    }

    [Fact]
    public void Is_empty_without_a_session_a_transcript_or_a_relative_path()
    {
        Assert.Empty(SessionFolders.ForLink(null, @"pages\rules.html", _root));
        Assert.Empty(Find(@"pages\rules.html"));

        Write(Line("assistant", @"C:\Work\site", "C:/pages/rules.html"));
        Assert.Empty(Find(@"C:\pages\rules.html"));
    }
}
