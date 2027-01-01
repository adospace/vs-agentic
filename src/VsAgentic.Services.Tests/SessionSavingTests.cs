using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VsAgentic.Services.Models;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// Saving a chat while something reads it: a search in the Sessions panel, a
/// virus scanner, another Visual Studio. The save used to fail then, and the
/// message was missing when the session was opened again.
/// </summary>
public sealed class SessionSavingTests : IDisposable
{
    private const string Folder = @"C:\work\app";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-tests-" + Guid.NewGuid().ToString("N"));
    private readonly JsonSessionStore _store;

    public SessionSavingTests() => _store = new JsonSessionStore(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string SessionDir(int id) => Path.Combine(_root, _store.GetWorkspaceId(Folder), "sessions", id.ToString());

    private static PersistedMessage Message(int number) => new() { ItemType = "User", Content = $"message {number}" };

    private async Task<string[]> ContentsAsync(int id) => (await _store.GetMessagesAsync(Folder, id)).Select(m => m.Content).ToArray();

    [Fact]
    public async Task Reading_and_searching_meanwhile_loses_no_message()
    {
        const int messages = 150;
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;

        using var saved = new CancellationTokenSource();
        var seen = new List<int>();
        var reads = Task.Run(async () =>
        {
            while (!saved.IsCancellationRequested) seen.Add((await _store.GetMessagesAsync(Folder, id)).Count);
        });
        var searches = Task.Run(async () =>
        {
            while (!saved.IsCancellationRequested) await _store.SearchMessagesAsync(Folder, "message");
        });

        try
        {
            for (var i = 1; i <= messages; i++) await _store.AppendMessageAsync(Folder, id, Message(i));
        }
        finally
        {
            saved.Cancel();
        }

        // Neither failed: a reader never finds half a file.
        await Task.WhenAll(reads, searches);
        Assert.Equal(seen.OrderBy(count => count), seen);
        Assert.Equal(Enumerable.Range(1, messages).Select(i => $"message {i}"), await ContentsAsync(id));
    }

    // None: the save cannot even read the messages that are there. ReadWrite lets others write to
    // the file, but not replace it; writing into it would let a reader find half a file.
    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.ReadWrite)]
    public async Task A_save_waits_for_a_program_that_does_not_let_go_of_the_file(FileShare share)
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        await _store.AppendMessageAsync(Folder, id, Message(1));

        Task save;
        using (new FileStream(Path.Combine(SessionDir(id), "messages.json"), FileMode.Open, FileAccess.Read, share))
        {
            save = _store.AppendMessageAsync(Folder, id, Message(2));
            await Task.WhenAny(save, Task.Delay(1500));
            Assert.False(save.IsCompleted);
        }
        await save;

        Assert.Equal(new[] { "message 1", "message 2" }, await ContentsAsync(id));
        Assert.Equal(new[] { "messages.json", "session.json" }, FilesOf(id));
    }

    private string?[] FilesOf(int id) => Directory.GetFiles(SessionDir(id)).Select(Path.GetFileName).OrderBy(name => name).ToArray();
}
