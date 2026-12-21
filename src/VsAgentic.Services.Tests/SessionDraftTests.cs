using System;
using System.IO;
using System.Threading.Tasks;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The text left unsent in a chat's input box, saved with its session so it
/// survives closing the chat.
/// </summary>
public sealed class SessionDraftTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vsagentic-draft-" + Guid.NewGuid().ToString("N"));
    private const string Folder = @"C:\src\project";

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (Exception) { }
    }

    [Fact]
    public async Task Saved_draft_comes_back_in_a_new_store()
    {
        var store = new JsonSessionStore(_dir);
        var session = await store.CreateSessionAsync(Folder, "Chat");

        await store.SaveDraftAsync(Folder, session.Id, "Find every TODO\nand list them");

        Assert.Equal("Find every TODO\nand list them", await new JsonSessionStore(_dir).GetDraftAsync(Folder, session.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \r\n ")]
    public async Task Blank_draft_removes_the_saved_one(string? text)
    {
        var store = new JsonSessionStore(_dir);
        var session = await store.CreateSessionAsync(Folder, "Chat");
        await store.SaveDraftAsync(Folder, session.Id, "abcd");

        await store.SaveDraftAsync(Folder, session.Id, text);

        Assert.Null(await store.GetDraftAsync(Folder, session.Id));
    }

    [Fact]
    public async Task Session_without_a_draft_has_none()
    {
        var store = new JsonSessionStore(_dir);
        var session = await store.CreateSessionAsync(Folder, "Chat");

        Assert.Null(await store.GetDraftAsync(Folder, session.Id));
    }

    [Fact]
    public async Task Draft_of_a_deleted_session_does_not_bring_it_back()
    {
        var store = new JsonSessionStore(_dir);
        var session = await store.CreateSessionAsync(Folder, "Chat");
        await store.DeleteSessionAsync(Folder, session.Id);

        await store.SaveDraftAsync(Folder, session.Id, "abcd");

        Assert.Null(await store.GetDraftAsync(Folder, session.Id));
        Assert.Empty(await store.GetSessionIndexAsync(Folder));
        Assert.False(Directory.Exists(Path.Combine(_dir, store.GetWorkspaceId(Folder), "sessions", session.Id.ToString())));
    }
}
