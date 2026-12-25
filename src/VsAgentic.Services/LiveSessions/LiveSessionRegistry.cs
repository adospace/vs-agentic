using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VsAgentic.Services.LiveSessions;

/// <summary>
/// The folder where each Visual Studio instance publishes the state of its
/// open sessions, one file per process, so the other instances can show them.
/// </summary>
/// <remarks>
/// There is no server: every instance writes only its own file and reads the
/// others. An instance that closes deletes its file; the file of one that
/// crashed is deleted by the next reader that finds its process gone.
/// </remarks>
public sealed class LiveSessionRegistry
{
    private const string Extension = ".json";
    private const string TempExtension = ".tmp";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly Func<int, DateTime, bool> _isRunning;
    private readonly object _writeLock = new();

    public LiveSessionRegistry()
        : this(DefaultFolder, IsProcessRunning)
    {
    }

    /// <param name="folder">The folder the files go to.</param>
    /// <param name="isRunning">
    /// Tells whether the process with the given ID and start time still runs.
    /// Replaceable for tests.
    /// </param>
    public LiveSessionRegistry(string folder, Func<int, DateTime, bool> isRunning)
    {
        Folder = folder;
        _isRunning = isRunning;
    }

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VsAgentic", "live");

    public string Folder { get; }

    public string GetPath(int processId) => Path.Combine(Folder, processId + Extension);

    /// <summary>
    /// Writes the state of one instance. The file is written beside the old
    /// one and then swapped in, so a reader sees either the old state or the
    /// new one, never part of one.
    /// </summary>
    public void Write(LiveInstanceState state)
    {
        var path = GetPath(state.ProcessId);
        var temp = path + TempExtension;
        var json = JsonSerializer.Serialize(state, JsonOptions);

        lock (_writeLock)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(temp, json);

            try
            {
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }
    }

    /// <summary>Removes the file of one instance, if it is there.</summary>
    public void Delete(int processId)
    {
        lock (_writeLock)
        {
            TryDelete(GetPath(processId));
            TryDelete(GetPath(processId) + TempExtension);
        }
    }

    /// <summary>
    /// Reads the other instances with the same root suffix. A file whose
    /// process no longer runs is deleted. A file that cannot be read, for
    /// example one being replaced at that moment, is skipped; the change that
    /// replaced it brings another read.
    /// </summary>
    public IReadOnlyList<LiveInstanceState> ReadOthers(int ownProcessId, string rootSuffix)
    {
        var result = new List<LiveInstanceState>();
        if (!Directory.Exists(Folder)) return result;

        string[] files;
        try
        {
            files = Directory.GetFiles(Folder, "*" + Extension);
        }
        catch (IOException) { return result; }
        catch (UnauthorizedAccessException) { return result; }

        foreach (var file in files)
        {
            // Keeps out the temporary file of a write in progress, should the
            // pattern ever match it through a short file name.
            if (!file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) continue;

            var state = TryRead(file);
            if (state is null || state.ProcessId == ownProcessId) continue;

            if (!_isRunning(state.ProcessId, state.ProcessStartUtc))
            {
                DeleteIfUnchanged(file, state);
                continue;
            }

            if (!string.Equals(state.RootSuffix ?? string.Empty, rootSuffix ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                continue;

            result.Add(state);
        }

        return result;
    }

    private static LiveInstanceState? TryRead(string file)
    {
        try
        {
            using var stream = new FileStream(
                file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var state = JsonSerializer.Deserialize<LiveInstanceState>(stream, JsonOptions);

            // A file from another version can leave out or null the list.
            if (state is not null)
                state.Sessions = state.Sessions?.Where(s => s is not null).ToList() ?? new List<LiveSessionState>();
            return state;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Deletes the file of a process that no longer runs, unless it was
    /// written again since it was read. A new process can get the same ID and
    /// write its file in between; deleting that file would hide a live instance.
    /// </summary>
    private static void DeleteIfUnchanged(string file, LiveInstanceState read)
    {
        var now = TryRead(file);
        if (now is null) return;
        if (now.ProcessStartUtc != read.ProcessStartUtc || now.UpdatedUtc != read.UpdatedUtc) return;
        TryDelete(file);
    }

    private static void TryDelete(string file)
    {
        try
        {
            if (File.Exists(file)) File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// True when a process with the ID runs and started at the given time.
    /// The start time is compared to the second, because the value goes
    /// through a file. A process the caller may not inspect counts as running:
    /// deleting the file of a live instance would hide its sessions.
    /// </summary>
    public static bool IsProcessRunning(int processId, DateTime startUtc)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited) return false;
            return Math.Abs((process.StartTime.ToUniversalTime() - startUtc).TotalSeconds) < 2;
        }
        catch (ArgumentException)
        {
            // No process with this ID.
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return true;
        }
    }
}
