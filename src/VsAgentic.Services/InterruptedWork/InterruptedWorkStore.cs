using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace VsAgentic.Services.InterruptedWork;

/// <summary>
/// Keeps one small file per open chat with the work it has in progress. A file
/// whose Visual Studio is gone names work that stopped with it.
/// </summary>
/// <remarks>
/// Several Visual Studio processes use the same files. Each process writes only
/// the files of its own open chats. The files a process left behind go to
/// whichever process claims them first.
/// </remarks>
public sealed class InterruptedWorkStore
{
    private readonly string _basePath;
    private readonly Func<string, string> _getWorkspaceId;
    private readonly Func<int, DateTime, bool> _isRunning;
    private readonly int _ownProcessId;
    private readonly DateTime _ownStartedUtc;

    /// <param name="getWorkspaceId">Maps a folder to the id the session store uses for it.</param>
    public InterruptedWorkStore(Func<string, string> getWorkspaceId)
        : this(DefaultBasePath(), getWorkspaceId, IsProcessRunning, OwnProcess())
    {
    }

    internal InterruptedWorkStore(
        string basePath,
        Func<string, string> getWorkspaceId,
        Func<int, DateTime, bool> isRunning,
        (int Id, DateTime StartedUtc) ownProcess)
    {
        _basePath = basePath;
        _getWorkspaceId = getWorkspaceId;
        _isRunning = isRunning;
        (_ownProcessId, _ownStartedUtc) = ownProcess;
    }

    /// <summary>
    /// Saves the state of an open chat. <paramref name="key"/> identifies the
    /// chat window, so a chat that is opened again does not overwrite the file
    /// its previous window left.
    /// </summary>
    /// <param name="released">
    /// True when this Visual Studio closes the chat, and the work with it.
    /// </param>
    public void Save(string folderPath, string key, InterruptedWorkRecord record, bool released = false)
    {
        record.OwnerProcessId = released ? 0 : _ownProcessId;
        record.OwnerStartedUtc = released ? default : _ownStartedUtc;
        record.SavedUtc = DateTime.UtcNow;

        var folder = FolderOf(folderPath);
        Directory.CreateDirectory(folder);

        // Written next to the file and moved over it: a crash in the middle
        // must not leave half a file.
        var path = PathOf(folderPath, record.SessionId, key);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(record));
        if (File.Exists(path))
            File.Replace(temp, path, null);
        else
            File.Move(temp, path);
    }

    /// <summary>Removes the file of a chat window.</summary>
    public void Delete(string folderPath, int sessionId, string key) =>
        TryDelete(PathOf(folderPath, sessionId, key));

    /// <summary>
    /// The chats of a folder whose work stopped with their Visual Studio,
    /// newest first. A chat that is open in a running Visual Studio, this one
    /// included, is left out.
    /// </summary>
    public IReadOnlyList<InterruptedWorkRecord> List(string folderPath)
    {
        var result = new List<InterruptedWorkRecord>();
        foreach (var chat in Read(folderPath).GroupBy(f => f.Record.SessionId))
        {
            var stopped = new List<InterruptedWorkRecord>();
            var isOpen = false;
            foreach (var (path, record) in chat)
            {
                if (IsOwnerRunning(record)) isOpen = true;
                else if (record.HasWork()) stopped.Add(record);
                // The chat was open and idle when its Visual Studio crashed.
                else TryDelete(path);
            }

            if (!isOpen && stopped.Count > 0)
                result.Add(stopped.OrderByDescending(r => r.SavedUtc).First());
        }

        return result.OrderByDescending(r => r.SavedUtc).ToList();
    }

    /// <summary>
    /// The newest stopped work of one chat, which stays in the store. Null when
    /// there is none, or when another Visual Studio has the chat open.
    /// </summary>
    public InterruptedWorkRecord? FindStopped(string folderPath, int sessionId)
    {
        var records = Read(folderPath)
            .Select(f => f.Record)
            .Where(r => r.SessionId == sessionId)
            .ToList();
        if (records.Any(r => IsOwnerRunning(r) && !IsOwn(r)))
            return null;

        return records
            .Where(r => !IsOwnerRunning(r) && r.HasWork())
            .OrderByDescending(r => r.SavedUtc)
            .FirstOrDefault();
    }

    /// <summary>
    /// Takes the stopped work of a chat out of the store. False when another
    /// Visual Studio took it first, or has the chat open: it must not be
    /// resumed here then.
    /// </summary>
    public bool TryClaim(string folderPath, int sessionId)
    {
        var files = Read(folderPath).Where(f => f.Record.SessionId == sessionId).ToList();
        if (files.Any(f => IsOwnerRunning(f.Record) && !IsOwn(f.Record)))
            return false;

        var claimed = false;
        foreach (var (path, record) in files)
        {
            if (IsOwnerRunning(record)) continue;

            // Only one process can move the file; a delete would succeed in both.
            var taken = path + "." + Guid.NewGuid().ToString("N") + ".claimed";
            try
            {
                File.Move(path, taken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            claimed |= record.HasWork();
            TryDelete(taken);
        }

        return claimed;
    }

    /// <summary>Drops the stopped work of a chat for good.</summary>
    public void Forget(string folderPath, int sessionId)
    {
        foreach (var (path, record) in Read(folderPath))
        {
            if (record.SessionId == sessionId && !IsOwnerRunning(record))
                TryDelete(path);
        }
    }

    private List<(string Path, InterruptedWorkRecord Record)> Read(string folderPath)
    {
        var result = new List<(string, InterruptedWorkRecord)>();
        string[] paths;
        try
        {
            var folder = FolderOf(folderPath);
            if (!Directory.Exists(folder)) return result;
            paths = Directory.GetFiles(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        foreach (var path in paths)
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                var record = JsonSerializer.Deserialize<InterruptedWorkRecord>(File.ReadAllText(path));
                if (record is null) continue;
                record.BackgroundWork ??= new List<string>();
                result.Add((path, record));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Deleted or replaced by another Visual Studio just now, or
                // damaged. The other chats are still worth showing.
            }
        }

        return result;
    }

    private bool IsOwn(InterruptedWorkRecord record) =>
        record.OwnerProcessId == _ownProcessId && record.OwnerStartedUtc == _ownStartedUtc;

    private bool IsOwnerRunning(InterruptedWorkRecord record) =>
        record.OwnerProcessId != 0
        && (IsOwn(record) || _isRunning(record.OwnerProcessId, record.OwnerStartedUtc));

    private string FolderOf(string folderPath) => Path.Combine(_basePath, _getWorkspaceId(folderPath));

    private string PathOf(string folderPath, int sessionId, string key) =>
        Path.Combine(FolderOf(folderPath), $"{sessionId}-{key}.json");

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string DefaultBasePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VsAgentic", "interrupted");

    private static (int, DateTime) OwnProcess()
    {
        using var process = Process.GetCurrentProcess();
        return (process.Id, process.StartTime.ToUniversalTime());
    }

    private static bool IsProcessRunning(int processId, DateTime startedUtc)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return Math.Abs((process.StartTime.ToUniversalTime() - startedUtc).TotalSeconds) < 2;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            // It runs, but Windows does not let us ask when it started: an
            // elevated Visual Studio. Offering its chats would be worse than
            // not offering them.
            return true;
        }
    }
}
