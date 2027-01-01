using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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

    // An older VsAgentic in another Visual Studio writes into the file itself. Until it is done,
    // the file is empty or ends somewhere in the middle.
    [Theory]
    [InlineData(0)]
    [InlineData(0.5)]
    public async Task A_save_waits_for_the_rest_of_a_file_that_is_being_written(double part)
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        await _store.AppendMessageAsync(Folder, id, Message(1));
        var path = Path.Combine(SessionDir(id), "messages.json");
        var json = File.ReadAllText(path);
        var written = (int)(json.Length * part);

        Task save;
        using (var older = new StreamWriter(path, false, Encoding.UTF8))
        {
            older.Write(json.Substring(0, written));
            older.Flush();
            save = _store.AppendMessageAsync(Folder, id, Message(2));
            await Task.WhenAny(save, Task.Delay(300));
            Assert.False(save.IsCompleted);
            older.Write(json.Substring(written));
        }
        await save;

        Assert.Equal(new[] { "message 1", "message 2" }, await ContentsAsync(id));
    }

    // Two stores, as two Visual Studios have.
    [Fact]
    public async Task Two_that_save_at_once_do_not_undo_what_the_other_saves()
    {
        const int saves = 100;
        var other = new JsonSessionStore(_root);
        var id = (await _store.CreateSessionAsync(Folder, "chat 0")).Id;

        async Task SaveAsync(JsonSessionStore store, int first)
        {
            for (var i = first; i <= saves; i += 2)
            {
                await store.AppendMessageAsync(Folder, id, Message(i));
                await store.CreateSessionAsync(Folder, $"chat {i}");
            }
        }
        await Task.WhenAll(Task.Run(() => SaveAsync(_store, 1)), Task.Run(() => SaveAsync(other, 2)));

        Assert.Equal(Enumerable.Range(1, saves).Select(i => $"message {i}").OrderBy(text => text), (await ContentsAsync(id)).OrderBy(text => text));
        var index = await _store.GetSessionIndexAsync(Folder);
        Assert.Equal(Enumerable.Range(0, saves + 1).Select(i => $"chat {i}").OrderBy(title => title), index.Select(s => s.Title).OrderBy(title => title));
        Assert.Equal(index.Count, index.Select(s => s.Id).Distinct().Count());
        Assert.Equal(new[] { "messages.json", "session.json" }, FilesOf(id));
    }

    // Each finds that the list of chats is not there yet, and one is a moment later in making it.
    [Fact]
    public async Task Two_that_open_a_new_folder_at_once_both_keep_their_first_chat()
    {
        var other = new JsonSessionStore(_root);
        var folders = Enumerable.Range(1, 50).Select(i => Folder + i).ToArray();
        await Task.WhenAll(folders.SelectMany(folder => new[]
        {
            Task.Run(() => _store.CreateSessionAsync(folder, "one")),
            Task.Run(() => other.CreateSessionAsync(folder, "two")),
        }));

        foreach (var folder in folders)
            Assert.Equal(new[] { "one", "two" }, (await _store.GetSessionIndexAsync(folder)).Select(s => s.Title).OrderBy(title => title));
    }

    [Fact]
    public async Task A_busy_Visual_Studio_does_not_hold_up_another_one()
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        var busy = new BusyThread();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(busy);
        var save = _store.AppendMessageAsync(Folder, id, Message(1));
        SynchronizationContext.SetSynchronizationContext(before);

        var other = new JsonSessionStore(_root).AppendMessageAsync(Folder, id, Message(2));
        Assert.Same(other, await Task.WhenAny(other, Task.Delay(5000)));
        await other;
        Assert.False(save.IsCompleted);

        for (; !save.IsCompleted; await Task.Delay(1)) busy.Continue();
        Assert.Equal(new[] { "message 1", "message 2" }, (await ContentsAsync(id)).OrderBy(text => text));
    }

    // Stands for a UI thread: what is to go on there waits until the thread has time.
    private sealed class BusyThread : SynchronizationContext
    {
        private readonly ConcurrentQueue<Action> _waiting = new();

        public override void Post(SendOrPostCallback callback, object? state) => _waiting.Enqueue(() => callback(state));

        public void Continue()
        {
            while (_waiting.TryDequeue(out var next)) next();
        }
    }

    // The program that holds the file lets others write to it. So while a save waits to replace
    // it, an older version in another Visual Studio can save to the same chat or list.
    [Fact]
    public async Task A_save_that_waits_does_not_undo_what_others_save_meanwhile()
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        await _store.AppendMessageAsync(Folder, id, Message(1));
        var path = Path.Combine(SessionDir(id), "messages.json");

        await WhileOneWaitsAsync(path, () => _store.AppendMessageAsync(Folder, id, Message(3)), () => _store.AppendMessageAsync(Folder, id, Message(2)));

        Assert.Equal(new[] { "message 1", "message 2", "message 3" }, await ContentsAsync(id));
    }

    [Fact]
    public async Task A_new_session_that_waits_does_not_take_the_place_of_another_one()
    {
        await _store.CreateSessionAsync(Folder, "first");
        var path = Path.Combine(_root, _store.GetWorkspaceId(Folder), "sessions-index.json");

        await WhileOneWaitsAsync(path, () => _store.CreateSessionAsync(Folder, "third"), () => _store.CreateSessionAsync(Folder, "second"));

        var index = await _store.GetSessionIndexAsync(Folder);
        Assert.Equal(new[] { "first", "second", "third" }, index.Select(s => s.Title));
        Assert.Equal(3, index.Select(s => s.Id).Distinct().Count());
    }

    // An older version gives up at once when the file is open and not shared with it.
    [Fact]
    public async Task Reading_does_not_keep_an_older_version_from_saving()
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        await _store.AppendMessageAsync(Folder, id, Message(1));
        var path = Path.Combine(SessionDir(id), "messages.json");
        var text = File.ReadAllText(path);

        using var saved = new CancellationTokenSource();
        var reads = Task.Run(async () =>
        {
            while (!saved.IsCancellationRequested) await _store.GetMessagesAsync(Folder, id);
        });
        try
        {
            for (var i = 0; i < 300; i++) File.WriteAllText(path, text);
        }
        finally
        {
            saved.Cancel();
        }
        await reads;
    }

    [Fact]
    public async Task A_save_that_waits_does_not_hold_up_the_other_chats()
    {
        var id = (await _store.CreateSessionAsync(Folder, "held")).Id;
        var other = (await _store.CreateSessionAsync(Folder, "other")).Id;

        Task save;
        using (new FileStream(Path.Combine(SessionDir(id), "messages.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            save = _store.AppendMessageAsync(Folder, id, Message(1));
            var others = Task.WhenAll(_store.AppendMessageAsync(Folder, other, Message(2)), _store.CreateSessionAsync(Folder, "new"));
            Assert.Same(others, await Task.WhenAny(others, Task.Delay(5000)));
            await others;
            Assert.False(save.IsCompleted);
        }
        await save;
        Assert.Equal(new[] { "message 1" }, await ContentsAsync(id));
    }

    [Fact]
    public async Task The_newer_one_of_two_histories_that_wait_stays()
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        await _store.SaveConversationHistoryAsync(Folder, id, "first");
        for (var i = 1; i <= 10; i++)
        {
            Task older, newer;
            using (new FileStream(Path.Combine(SessionDir(id), "history.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                older = _store.SaveConversationHistoryAsync(Folder, id, $"older {i}");
                await Task.Delay(15);
                newer = _store.SaveConversationHistoryAsync(Folder, id, $"newer {i}");
                await Task.Delay(50);
            }
            await Task.WhenAll(older, newer);
            Assert.Equal($"newer {i}", await _store.GetConversationHistoryAsync(Folder, id));
        }
    }

    // Another Visual Studio can save to a session as soon as it finds it in the list.
    [Fact]
    public async Task A_new_session_is_listed_only_when_its_files_are_there()
    {
        Directory.CreateDirectory(SessionDir(1));
        Task<SessionEntry> create;
        using (new FileStream(Path.Combine(SessionDir(1), "session.json"), FileMode.Create, FileAccess.ReadWrite, FileShare.Read))
        {
            create = _store.CreateSessionAsync(Folder, "Chat");
            await Task.WhenAny(create, Task.Delay(300));
            Assert.False(create.IsCompleted);
            Assert.Empty(await _store.GetSessionIndexAsync(Folder));
        }
        Assert.Equal(1, (await create).Id);
        Assert.Single(await _store.GetSessionIndexAsync(Folder));
        Assert.Equal(new[] { "messages.json", "session.json" }, FilesOf(1));
    }

    [Fact]
    public async Task A_new_session_does_not_get_the_id_of_one_that_is_still_being_deleted()
    {
        var id = (await _store.CreateSessionAsync(Folder, "old")).Id;
        Task save, delete;
        SessionEntry created;
        using (new FileStream(Path.Combine(SessionDir(id), "messages.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            save = _store.AppendMessageAsync(Folder, id, Message(1));
            delete = _store.DeleteSessionAsync(Folder, id);
            created = await new JsonSessionStore(_root).CreateSessionAsync(Folder, "new");
            Assert.False(delete.IsCompleted);
        }
        await Task.WhenAll(save, delete);

        Assert.Equal(new[] { "new" }, (await _store.GetSessionIndexAsync(Folder)).Select(s => s.Title));
        Assert.Equal(new[] { "messages.json", "session.json" }, FilesOf(created.Id));
    }

    [Fact]
    public async Task Deleting_a_session_waits_for_a_save_in_another_Visual_Studio()
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        // Of an earlier one that was cut off.
        Directory.CreateDirectory(SessionDir(id) + ".1.deleted");
        Task delete;
        // Held by every save, from before it reads the messages until they are replaced.
        using (new FileStream(Path.Combine(SessionDir(id), "messages.json.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            delete = _store.DeleteSessionAsync(Folder, id);
            await Task.WhenAny(delete, Task.Delay(300));
            Assert.False(delete.IsCompleted);
            Assert.Single(await _store.GetSessionIndexAsync(Folder));
            Assert.Equal(new[] { "messages.json", "messages.json.lock", "session.json" }, FilesOf(id));
        }
        await delete;
        Assert.Empty(await _store.GetSessionIndexAsync(Folder));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(SessionDir(id))!));
    }

    // That happens now and then while a save replaces it.
    [Fact]
    public async Task A_file_that_is_gone_for_a_moment_is_not_taken_for_missing()
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        await _store.AppendMessageAsync(Folder, id, Message(1));
        await _store.SaveConversationHistoryAsync(Folder, id, "history");

        Assert.Single(await WhileItIsGoneAsync(Path.Combine(SessionDir(id), "messages.json"), () => _store.GetMessagesAsync(Folder, id)));
        Assert.Equal("history", await WhileItIsGoneAsync(Path.Combine(SessionDir(id), "history.json"), () => _store.GetConversationHistoryAsync(Folder, id)));
        var index = Path.Combine(_root, _store.GetWorkspaceId(Folder), "sessions-index.json");
        Assert.Single(await WhileItIsGoneAsync(index, () => _store.GetSessionIndexAsync(Folder)));
    }

    private static async Task<T> WhileItIsGoneAsync<T>(string path, Func<Task<T>> read)
    {
        File.Move(path, path + ".away");
        var reading = read();
        File.Move(path + ".away", path);
        return await reading;
    }

    [Fact]
    public async Task What_a_crash_left_behind_is_removed_by_the_next_save()
    {
        var id = (await _store.CreateSessionAsync(Folder, "Chat")).Id;
        var left = Path.Combine(SessionDir(id), "messages.json.1.tmp");
        File.WriteAllText(left, "[");
        File.SetLastWriteTimeUtc(left, DateTime.UtcNow.AddHours(-2));
        // Of a save that is still at work in another Visual Studio.
        File.WriteAllText(Path.Combine(SessionDir(id), "messages.json.2.tmp"), "[");

        await _store.AppendMessageAsync(Folder, id, Message(1));
        Assert.Equal(new[] { "messages.json", "messages.json.2.tmp", "session.json" }, FilesOf(id));
    }

    private static async Task WhileOneWaitsAsync(string path, Func<Task> waiting, Func<Task> meanwhile)
    {
        // What the file holds once the other one has saved, written into it as an older version does.
        var before = File.ReadAllText(path);
        await meanwhile();
        var after = File.ReadAllText(path);
        File.WriteAllText(path, before);

        Task save;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            save = waiting();
            await Task.WhenAny(save, Task.Delay(300));
            Assert.False(save.IsCompleted);
            File.WriteAllText(path, after);
            // Time for the save to notice, as it would replace the file the moment that is free.
            await Task.Delay(200);
        }
        await save;
    }

    private string?[] FilesOf(int id) => Directory.GetFiles(SessionDir(id)).Select(Path.GetFileName).OrderBy(name => name).ToArray();
}
