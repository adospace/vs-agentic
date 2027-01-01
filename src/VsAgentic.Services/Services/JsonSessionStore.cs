using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Models;

namespace VsAgentic.Services.Services;

public class JsonSessionStore : ISessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _basePath;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public JsonSessionStore()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _basePath = Path.Combine(appData, "VsAgentic", "workspaces");
    }

    public JsonSessionStore(string basePath)
    {
        _basePath = basePath;
    }

    // --- Workspace ---

    public string GetWorkspaceId(string folderPath)
    {
        var normalized = NormalizePath(folderPath);
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
        return BitConverter.ToString(hash).Replace("-", "").Substring(0, 16).ToLowerInvariant();
    }

    public async Task<bool> WorkspaceExistsAsync(string folderPath)
    {
        var wsPath = GetWorkspacePath(folderPath);
        var infoPath = Path.Combine(wsPath, "workspace.json");
        return File.Exists(infoPath);
    }

    public async Task EnsureWorkspaceAsync(string folderPath)
    {
        var wsPath = GetWorkspacePath(folderPath);
        var infoPath = Path.Combine(wsPath, "workspace.json");

        if (File.Exists(infoPath))
            return;

        Directory.CreateDirectory(wsPath);
        Directory.CreateDirectory(Path.Combine(wsPath, "sessions"));

        var info = new WorkspaceInfo
        {
            FolderPath = folderPath,
            CreatedUtc = DateTime.UtcNow
        };
        await WriteJsonAsync(infoPath, info);

        // Not when another Visual Studio has just made it: there can be a session in it.
        var indexPath = Path.Combine(wsPath, "sessions-index.json");
        await ChangeListAsync<SessionEntry>(indexPath, _ => !File.Exists(indexPath));
    }

    // --- Session Index ---

    public async Task<IReadOnlyList<SessionEntry>> GetSessionIndexAsync(string folderPath)
    {
        var indexPath = GetSessionIndexPath(folderPath);
        return await ReadJsonAsync<List<SessionEntry>>(indexPath) ?? new List<SessionEntry>();
    }

    public async Task<SessionEntry> CreateSessionAsync(string folderPath, string title)
    {
        var semaphore = GetLock(folderPath);
        await semaphore.WaitAsync();
        try
        {
            await EnsureWorkspaceAsync(folderPath);

            var entry = new SessionEntry
            {
                Title = title,
                CreatedUtc = DateTime.UtcNow,
                LastActivityUtc = DateTime.UtcNow
            };
            await ChangeListAsync<SessionEntry>(GetSessionIndexPath(folderPath), index =>
            {
                entry.Id = index.Count > 0 ? index.Max(s => s.Id) + 1 : 1;
                entry.Ordinal = index.Count;
                index.Add(entry);
                return true;
            }, beforeSaving: async () =>
            {
                // Create session folder and files. Before the list is saved: whoever
                // finds the session there can save messages to it.
                var sessionDir = GetSessionDir(folderPath, entry.Id);
                Directory.CreateDirectory(sessionDir);

                await WriteJsonAsync(Path.Combine(sessionDir, "session.json"), entry).ConfigureAwait(false);
                await WriteJsonAsync(Path.Combine(sessionDir, "messages.json"), new List<PersistedMessage>()).ConfigureAwait(false);
            });

            return entry;
        }
        finally
        {
            semaphore.Release();
        }
    }

    public async Task UpdateSessionAsync(string folderPath, SessionEntry entry)
    {
        var semaphore = GetLock(folderPath);
        await semaphore.WaitAsync();
        try
        {
            await ChangeListAsync<SessionEntry>(GetSessionIndexPath(folderPath), index =>
            {
                var existing = index.FindIndex(s => s.Id == entry.Id);
                if (existing < 0) return false;
                index[existing] = entry;
                return true;
            });

            var sessionPath = Path.Combine(GetSessionDir(folderPath, entry.Id), "session.json");
            if (File.Exists(sessionPath))
                await WriteJsonAsync(sessionPath, entry);
        }
        finally
        {
            semaphore.Release();
        }
    }

    public async Task DeleteSessionAsync(string folderPath, int sessionId)
    {
        var semaphore = GetLock(folderPath);
        await semaphore.WaitAsync();
        try
        {
            var sessionDir = GetSessionDir(folderPath, sessionId);
            _searchCache.TryRemove(Path.Combine(sessionDir, "messages.json"), out _);

            // Not while a save to the chat is still at work.
            var chatSemaphore = GetLock(folderPath, sessionId);
            await chatSemaphore.WaitAsync();
            try
            {
                await DeleteDirectoryAsync(sessionDir);
            }
            finally
            {
                chatSemaphore.Release();
            }

            // After its files: once it is not in the list, a new session can get its id.
            await ChangeListAsync<SessionEntry>(GetSessionIndexPath(folderPath), index => index.RemoveAll(s => s.Id == sessionId) > 0);
        }
        finally
        {
            semaphore.Release();
        }
    }

    public async Task SetSessionArchivedAsync(string folderPath, int sessionId, bool archived)
    {
        var semaphore = GetLock(folderPath);
        await semaphore.WaitAsync();
        try
        {
            SessionEntry? entry = null;
            await ChangeListAsync<SessionEntry>(GetSessionIndexPath(folderPath), index =>
            {
                entry = index.Find(s => s.Id == sessionId);
                if (entry is null) return false;

                entry.ArchivedUtc = archived ? DateTime.UtcNow : null;

                // A restore counts as activity. Without it a session the clean-up
                // archived is still past the cutoff, and the next startup archives
                // it again.
                if (!archived)
                    entry.LastActivityUtc = DateTime.UtcNow;
                return true;
            });
            if (entry is null) return;

            // session.json is the copy a session folder carries for itself; it
            // is rewritten so the two do not disagree after a restore.
            var sessionPath = Path.Combine(GetSessionDir(folderPath, sessionId), "session.json");
            if (File.Exists(sessionPath))
                await WriteJsonAsync(sessionPath, entry);
        }
        finally
        {
            semaphore.Release();
        }
    }

    public async Task PurgeOldSessionsAsync(string folderPath, int days)
    {
        if (days <= 0) return;

        var cutoffUtc = DateTime.UtcNow.AddDays(-days);

        // The index is read once and iterated over a copy, because both calls
        // below rewrite it.
        var index = await GetSessionIndexAsync(folderPath);

        foreach (var entry in index)
        {
            if (entry.ArchivedUtc is DateTime archivedUtc)
            {
                // Stage two: archived long enough, so now it really goes.
                if (archivedUtc < cutoffUtc)
                    await DeleteSessionAsync(folderPath, entry.Id);
            }
            else if (entry.LastActivityUtc < cutoffUtc)
            {
                // Stage one: idle long enough. This used to delete the session
                // outright; it now archives it, so the next startup is what
                // removes it and the user has until then to restore it.
                await SetSessionArchivedAsync(folderPath, entry.Id, archived: true);
            }
        }
    }

    // --- Messages ---

    public async Task<IReadOnlyList<PersistedMessage>> GetMessagesAsync(string folderPath, int sessionId)
    {
        var messagesPath = Path.Combine(GetSessionDir(folderPath, sessionId), "messages.json");
        return await ReadJsonAsync<List<PersistedMessage>>(messagesPath) ?? new List<PersistedMessage>();
    }

    public async Task SaveMessagesAsync(string folderPath, int sessionId, IReadOnlyList<PersistedMessage> messages)
    {
        var sessionDir = GetSessionDir(folderPath, sessionId);
        Directory.CreateDirectory(sessionDir);

        var messagesPath = Path.Combine(sessionDir, "messages.json");
        await WriteJsonAsync(messagesPath, messages);
    }

    public async Task AppendMessageAsync(string folderPath, int sessionId, PersistedMessage message)
    {
        var semaphore = GetLock(folderPath, sessionId);
        await semaphore.WaitAsync();
        try
        {
            var sessionDir = GetSessionDir(folderPath, sessionId);
            Directory.CreateDirectory(sessionDir);

            await ChangeListAsync<PersistedMessage>(Path.Combine(sessionDir, "messages.json"), messages =>
            {
                message.Ordinal = messages.Count;
                messages.Add(message);
                return true;
            });
        }
        finally
        {
            semaphore.Release();
        }
    }

    public async Task SetStepFileChangeAsync(string folderPath, int sessionId, string stepId, FileChange change)
    {
        var semaphore = GetLock(folderPath, sessionId);
        await semaphore.WaitAsync();
        try
        {
            var sessionDir = GetSessionDir(folderPath, sessionId);
            if (!Directory.Exists(sessionDir)) return;

            await ChangeListAsync<PersistedMessage>(Path.Combine(sessionDir, "messages.json"), messages =>
            {
                if (messages.FindLast(m => m.StepId == stepId) is not { } step) return false;
                step.FileChange = change;
                return true;
            });
        }
        finally
        {
            semaphore.Release();
        }
    }

    // --- Search ---

    // Characters of context kept on each side of a match in a search hit.
    private const int HitContextBefore = 30;
    private const int HitContextAfter = 80;

    private static readonly string[] SearchedItemTypes = { "User", "Assistant" };

    /// <summary>
    /// The searchable text of each messages.json, keyed by path and tagged with
    /// the file's size and write time. A search runs on every pause in typing
    /// and reads every session, and a messages.json also carries full tool
    /// output, so parsing them all again each time would cost far more than
    /// the text it yields.
    /// </summary>
    private readonly ConcurrentDictionary<string, SearchableMessages> _searchCache = new();

    private sealed class SearchableMessages
    {
        public DateTime LastWriteUtc { get; init; }
        public long Length { get; init; }
        public IReadOnlyList<string> Texts { get; init; } = Array.Empty<string>();
    }

    public Task<IReadOnlyList<SessionSearchHit>> SearchMessagesAsync(
        string folderPath, string query, CancellationToken cancellationToken = default)
    {
        // Parsing is synchronous and can run to megabytes, so keep it off the
        // caller's thread, which is the UI thread.
        return Task.Run(async () =>
        {
            var hits = new List<SessionSearchHit>();
            if (string.IsNullOrWhiteSpace(query)) return (IReadOnlyList<SessionSearchHit>)hits;

            var index = await GetSessionIndexAsync(folderPath).ConfigureAwait(false);
            foreach (var entry in index)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var path = Path.Combine(GetSessionDir(folderPath, entry.Id), "messages.json");
                var texts = ReadSearchableTexts(path);
                foreach (var text in texts)
                {
                    var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                    if (at < 0) continue;

                    hits.Add(CreateHit(entry.Id, text, at, query.Length));
                    break;
                }
            }

            return (IReadOnlyList<SessionSearchHit>)hits;
        }, cancellationToken);
    }

    private IReadOnlyList<string> ReadSearchableTexts(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                _searchCache.TryRemove(path, out _);
                return Array.Empty<string>();
            }

            if (_searchCache.TryGetValue(path, out var cached)
                && cached.LastWriteUtc == file.LastWriteTimeUtc
                && cached.Length == file.Length)
            {
                return cached.Texts;
            }

            string json;
            using (var reader = OpenToRead(path))
                json = reader.ReadToEnd();
            var messages = JsonSerializer.Deserialize<List<PersistedMessage>>(json, JsonOptions) ?? new List<PersistedMessage>();

            var texts = messages
                .Where(m => SearchedItemTypes.Contains(m.ItemType) && !string.IsNullOrEmpty(m.Content))
                .Select(m => m.Content)
                .ToList();

            _searchCache[path] = new SearchableMessages
            {
                LastWriteUtc = file.LastWriteTimeUtc,
                Length = file.Length,
                Texts = texts
            };
            return texts;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A session another program holds, or an older VsAgentic is writing
            // to right now. Search what was read last time; the next search
            // reads it again.
            return _searchCache.TryGetValue(path, out var cached) ? cached.Texts : Array.Empty<string>();
        }
    }

    private static SessionSearchHit CreateHit(int sessionId, string text, int at, int length)
    {
        var start = Math.Max(0, at - HitContextBefore);
        var end = Math.Min(text.Length, at + length + HitContextAfter);

        // Start and end on a word, so the line does not open on half of one.
        if (start > 0)
        {
            var space = text.IndexOf(' ', start, at - start);
            if (space >= 0) start = space + 1;
        }
        if (end < text.Length)
        {
            var space = text.LastIndexOf(' ', end - 1, end - (at + length));
            if (space >= 0) end = space;
        }

        return new SessionSearchHit
        {
            SessionId = sessionId,
            Before = (start > 0 ? "…" : "") + CollapseWhitespace(text.Substring(start, at - start)),
            Match = CollapseWhitespace(text.Substring(at, length)),
            After = CollapseWhitespace(text.Substring(at + length, end - at - length)) + (end < text.Length ? "…" : "")
        };
    }

    // The hit shows on a single line, so line breaks and runs of spaces in the
    // message would only push the match out of view.
    private static string CollapseWhitespace(string text)
        => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    // --- AI Conversation History ---

    public async Task<string> SaveImageAsync(string folderPath, int sessionId, ChatImageAttachment image)
    {
        var imagesDir = Path.Combine(GetSessionDir(folderPath, sessionId), "images");
        Directory.CreateDirectory(imagesDir);

        var fileName = $"{Guid.NewGuid():N}{image.Extension}";
        using (var stream = new FileStream(
                   Path.Combine(imagesDir, fileName),
                   FileMode.CreateNew, FileAccess.Write, FileShare.None,
                   bufferSize: 64 * 1024, useAsync: true))
        {
            await stream.WriteAsync(image.Data, 0, image.Data.Length);
        }

        image.FileName = fileName;
        return fileName;
    }

    public async Task<ChatImageAttachment?> GetImageAsync(string folderPath, int sessionId, string fileName)
    {
        // Guard against a crafted or corrupted messages.json walking out of the
        // session folder.
        if (fileName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || fileName.Contains(".."))
            return null;

        var path = Path.Combine(GetSessionDir(folderPath, sessionId), "images", fileName);
        if (!File.Exists(path))
            return null;

        byte[] data;
        using (var stream = new FileStream(
                   path, FileMode.Open, FileAccess.Read, FileShare.Read,
                   bufferSize: 64 * 1024, useAsync: true))
        {
            data = new byte[stream.Length];
            var read = 0;
            while (read < data.Length)
            {
                var chunk = await stream.ReadAsync(data, read, data.Length - read);
                if (chunk == 0) break;
                read += chunk;
            }
        }

        return new ChatImageAttachment(data, MediaTypeFromExtension(Path.GetExtension(fileName)))
        {
            FileName = fileName
        };
    }

    private static string MediaTypeFromExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "application/octet-stream",
    };

    public async Task<string?> GetConversationHistoryAsync(string folderPath, int sessionId)
    {
        var historyPath = Path.Combine(GetSessionDir(folderPath, sessionId), "history.json");
        return await ReadTextAsync(historyPath);
    }

    public async Task SaveConversationHistoryAsync(string folderPath, int sessionId, string historyJson)
    {
        // One after the other, or one that had to wait could replace a newer one.
        var semaphore = GetLock(folderPath, sessionId);
        await semaphore.WaitAsync();
        try
        {
            var sessionDir = GetSessionDir(folderPath, sessionId);
            Directory.CreateDirectory(sessionDir);

            var historyPath = Path.Combine(sessionDir, "history.json");
            await WriteTextAsync(historyPath, historyJson);
        }
        finally
        {
            semaphore.Release();
        }
    }

    // --- Helpers ---

    private string GetWorkspacePath(string folderPath)
        => Path.Combine(_basePath, GetWorkspaceId(folderPath));

    private string GetSessionIndexPath(string folderPath)
        => Path.Combine(GetWorkspacePath(folderPath), "sessions-index.json");

    private string GetSessionDir(string folderPath, int sessionId)
        => Path.Combine(GetWorkspacePath(folderPath), "sessions", sessionId.ToString());

    // One for a folder's list of sessions, and one for the files of each chat. A save
    // can wait for its file for seconds, and that must not hold up the other chats.
    private SemaphoreSlim GetLock(string folderPath, int? sessionId = null)
        => _locks.GetOrAdd($"{GetWorkspaceId(folderPath)}/{sessionId}", _ => new SemaphoreSlim(1, 1));

    private static string NormalizePath(string path)
        => path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    private static async Task<T?> ReadJsonAsync<T>(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            var json = await ReadTextAsync(path).ConfigureAwait(false);
            if (json is null) return default;
            try
            {
                return JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
            catch (JsonException) when (attempt < HalfWrittenAttempts)
            {
                // Half of a file that an older VsAgentic in another Visual Studio
                // is writing: that one writes into the file itself. It is done in
                // a moment.
                await Task.Delay(RetryInterval).ConfigureAwait(false);
            }
        }
    }

    // Takes a second or two. No longer, as a file that is broken stays broken.
    private const int HalfWrittenAttempts = 50;

    /// <summary>
    /// Changes the list that a file holds: reads it, has it changed, and replaces the
    /// file. Another Visual Studio can be about to change the same list. Each waits for
    /// its turn, or it would undo what the other one saves meanwhile.
    /// </summary>
    /// <param name="path">The file. One that is not there counts as an empty list.</param>
    /// <param name="change">
    /// Changes the list. Called again with the new list when that changed before the
    /// file was replaced. False when there is nothing to save.
    /// </param>
    /// <param name="beforeSaving">Awaited after each change, before others can see it.</param>
    private static async Task ChangeListAsync<T>(string path, Func<List<T>, bool> change, Func<Task>? beforeSaving = null)
    {
        // The other one waits as long as this takes. So nothing in here goes back to
        // the UI thread, which can be busy for a while.
        using var turn = await TakeTurnAsync(path).ConfigureAwait(false);
        var waiting = Stopwatch.StartNew();
        do
        {
            // An older VsAgentic takes no turns. It can save while this one waits for
            // the file, and then this begins anew with what that one saved.
            var version = VersionOf(path);
            var list = await ReadJsonAsync<List<T>>(path).ConfigureAwait(false) ?? new List<T>();
            if (!change(list)) return;
            if (beforeSaving is not null) await beforeSaving().ConfigureAwait(false);
            var json = JsonSerializer.Serialize(list, JsonOptions);
            if (await WriteTextAsync(path, json, isCurrent: () => VersionOf(path) == version).ConfigureAwait(false)) return;
        }
        while (waiting.Elapsed < RetryTimeout);

        throw new IOException($"Could not save '{path}': another program writes it all the time.");
    }

    /// <summary>
    /// Waits until no other Visual Studio changes the file. The others then wait until
    /// the result is disposed.
    /// </summary>
    private static async Task<IDisposable> TakeTurnAsync(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var waiting = Stopwatch.StartNew();
        var denied = 0;
        while (true)
        {
            try
            {
                // Only one can have it open. Windows deletes it when it is closed, also after a crash.
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException ex) when (IsInUse(ex) && waiting.Elapsed < TurnTimeout) { }
            // While the one before is still being deleted.
            catch (UnauthorizedAccessException) when (++denied < 50) { }
            await Task.Delay(RetryInterval).ConfigureAwait(false);
        }
    }

    // Longer than the one whose turn it is waits for the file itself.
    private static readonly TimeSpan TurnTimeout = TimeSpan.FromSeconds(60);

    // Another one after every save. Null when there is no file.
    private static (DateTime Written, long Length)? VersionOf(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
    }

    private static async Task WriteJsonAsync<T>(string path, T value)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        await WriteTextAsync(path, json).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a file, and waits for it while another program keeps everybody out.
    /// A new message is added to the ones already saved, so a save that could
    /// not read those would lose it. Null when there is no file.
    /// </summary>
    private static async Task<string?> ReadTextAsync(string path)
    {
        var waiting = Stopwatch.StartNew();
        var missing = 0;
        while (true)
        {
            try
            {
                using var reader = OpenToRead(path);
                return await reader.ReadToEndAsync().ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException) { return null; }
            // Look again before believing it: see WriteTextAsync.
            catch (FileNotFoundException) { if (++missing == MissingAttempts) return null; }
            catch (UnauthorizedAccessException) when (++missing < MissingAttempts) { }
            catch (IOException ex) when (IsInUse(ex) && waiting.Elapsed < RetryTimeout) { }
            await Task.Delay(RetryInterval).ConfigureAwait(false);
        }
    }

    // Takes a tenth of a second.
    private const int MissingAttempts = 5;

    // ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION.
    private static bool IsInUse(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    // Shares the file with whoever writes it. An older VsAgentic in another
    // Visual Studio writes into the file itself, and would lose the message.
    private static StreamReader OpenToRead(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);

    // The file cannot be replaced while somebody reads it. Our own readers are
    // done in a moment. A virus scanner or a backup can take longer, and the
    // save waits for it. Do not write into the file instead, even if that
    // program allows it: a reader could find half of the text, and a write that
    // breaks off would damage what was saved before.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan RetryTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Writes a file next to the old one and then puts it in its place in one
    /// step, so a reader finds the old text or the new one and never half of it.
    /// </summary>
    /// <remarks>
    /// Rarely, there is no file for some milliseconds: once in about 10,000 saves
    /// (measured on Windows 10). Readers must not take that for an empty chat or an
    /// empty list of sessions. With File.Replace it happens at almost every save.
    /// </remarks>
    /// <param name="path">The file.</param>
    /// <param name="content">Its new text.</param>
    /// <param name="isCurrent">
    /// Whether the text still is the one to write. Asked right before the file is
    /// replaced, each time that is tried.
    /// </param>
    /// <returns>False when it was not, and the file was left alone.</returns>
    private static async Task<bool> WriteTextAsync(string path, string content, Func<bool>? isCurrent = null)
    {
        var dir = Path.GetDirectoryName(path);
        if (dir is not null)
            Directory.CreateDirectory(dir);
        DeleteLeftovers(path);

        // A name of its own, so two Visual Studio instances saving at once do
        // not write into the same temporary file.
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(temp, false, Encoding.UTF8))
                await writer.WriteAsync(content).ConfigureAwait(false);

            var waiting = Stopwatch.StartNew();
            while (true)
            {
                if (isCurrent is not null && !isCurrent()) return false;
                if (MoveFileEx(temp, path, MoveFileReplaceExisting)) return true;
                var error = new Win32Exception();
                if (waiting.Elapsed >= RetryTimeout) throw new IOException($"Could not save '{path}': {error.Message}", error);
                await Task.Delay(RetryInterval).ConfigureAwait(false);
            }
        }
        finally
        {
            // Still there when the file was not replaced.
            try { File.Delete(temp); } catch (Exception) { }
        }
    }

    /// <summary>
    /// Deletes a directory, all of it or nothing. Another Visual Studio can have a file
    /// in it open for a moment, to save or to search. This waits for that.
    /// </summary>
    private static async Task DeleteDirectoryAsync(string path)
    {
        var waiting = Stopwatch.StartNew();
        while (Directory.Exists(path))
        {
            try
            {
                // Windows refuses this while a file in it is open. Deleting it would stop
                // halfway then.
                Directory.Move(path, path + "." + Guid.NewGuid().ToString("N") + ".deleted");
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && waiting.Elapsed < DeleteTimeout)
            {
                await Task.Delay(RetryInterval).ConfigureAwait(false);
            }
        }

        // What cannot be deleted now goes with the next one.
        var parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent)) return;
        foreach (var deleted in Directory.GetDirectories(parent, "*.deleted"))
        {
            try { Directory.Delete(deleted, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // Shorter than for a save. Nothing is lost: the session stays as it was.
    private static readonly TimeSpan DeleteTimeout = TimeSpan.FromSeconds(2);

    // Temporary files of saves that were cut off when Visual Studio ended. A save
    // that is still at work is much younger.
    private static void DeleteLeftovers(string path)
    {
        try
        {
            foreach (var temp in new FileInfo(path).Directory!.EnumerateFiles(Path.GetFileName(path) + ".*.tmp"))
                if (temp.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)) temp.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private const int MoveFileReplaceExisting = 0x1;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);
}
