using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The clean-up of old sessions, which must leave the chats alone that are open.
/// </summary>
public sealed class SessionPurgeTests : IDisposable
{
    private const string Folder = @"C:\work\app";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-tests-" + Guid.NewGuid().ToString("N"));
    private readonly JsonSessionStore _store;

    public SessionPurgeTests() => _store = new JsonSessionStore(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private async Task<int> SessionAsync(int idleDays, int? archivedDays = null)
    {
        var entry = await _store.CreateSessionAsync(Folder, "Chat");
        entry.LastActivityUtc = DateTime.UtcNow.AddDays(-idleDays);
        if (archivedDays is int days) entry.ArchivedUtc = DateTime.UtcNow.AddDays(-days);
        await _store.UpdateSessionAsync(Folder, entry);
        return entry.Id;
    }

    [Fact]
    public async Task An_idle_session_is_archived_and_an_archived_one_deleted()
    {
        var idle = await SessionAsync(idleDays: 3);
        var archived = await SessionAsync(idleDays: 6, archivedDays: 3);
        var recent = await SessionAsync(idleDays: 0);

        await _store.PurgeOldSessionsAsync(Folder, 1, Array.Empty<(string, int)>());

        var index = await _store.GetSessionIndexAsync(Folder);
        Assert.NotNull(index.Single(e => e.Id == idle).ArchivedUtc);
        Assert.DoesNotContain(index, e => e.Id == archived);
        Assert.Null(index.Single(e => e.Id == recent).ArchivedUtc);
    }

    // The chat keeps the folder as it was written when it opened.
    [Theory]
    [InlineData(Folder)]
    [InlineData(Folder + @"\")]
    [InlineData(@"c:/Work/App")]
    public async Task An_open_session_is_neither_archived_nor_deleted(string openedAs)
    {
        var idle = await SessionAsync(idleDays: 3);
        var archived = await SessionAsync(idleDays: 6, archivedDays: 3);

        await _store.PurgeOldSessionsAsync(Folder, 1, new[] { (openedAs, idle), (openedAs, archived) });

        var index = await _store.GetSessionIndexAsync(Folder);
        Assert.Null(index.Single(e => e.Id == idle).ArchivedUtc);
        Assert.Contains(index, e => e.Id == archived);
    }

    [Fact]
    public async Task A_session_of_another_folder_with_the_same_id_does_not_count()
    {
        var idle = await SessionAsync(idleDays: 3);

        await _store.PurgeOldSessionsAsync(Folder, 1, new[] { (@"C:\work\other", idle) });

        Assert.NotNull((await _store.GetSessionIndexAsync(Folder)).Single(e => e.Id == idle).ArchivedUtc);
    }
}
