using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VsAgentic.Services.Services;

namespace VsAgentic.Services.IdeContext;

/// <summary>
/// The folder of the solution Visual Studio has open. The IDE tools describe
/// that solution, whatever folder the agent works in.
/// </summary>
public interface IOpenSolutionSource
{
    /// <summary>The solution's folder, or null when none is open.</summary>
    string? OpenSolutionDirectory { get; }
}

/// <summary>What is known about a folder's git repository.</summary>
public enum GitState
{
    /// <summary>Git answered: the folder is in no repository.</summary>
    NotGit,

    /// <summary>Git did not answer (missing, too slow, folder not there). Says nothing about the folder.</summary>
    Unknown,

    /// <summary>The folder is in a working tree of a repository.</summary>
    Known,
}

/// <summary>The git working tree and repository of a folder.</summary>
public sealed class GitPlace
{
    private GitPlace(GitState state, string? topLevel, string? commonDir)
    {
        State = state;
        TopLevel = topLevel;
        CommonDir = commonDir;
    }

    public GitState State { get; }

    /// <summary>The root of the working tree (<c>git rev-parse --show-toplevel</c>); set when known.</summary>
    public string? TopLevel { get; }

    /// <summary>
    /// The repository's own folder (<c>--git-common-dir</c>). Worktrees of one
    /// repository share it; a submodule or a separate clone has its own.
    /// </summary>
    public string? CommonDir { get; }

    public static GitPlace NotGit { get; } = new(GitState.NotGit, null, null);
    public static GitPlace Unknown { get; } = new(GitState.Unknown, null, null);

    public static GitPlace Known(string topLevel, string commonDir)
        => new(GitState.Known, OpenSolutionCopy.Normalize(topLevel), OpenSolutionCopy.Normalize(commonDir));
}

/// <summary>
/// Tells whether the agent works in the same copy of the code that Visual
/// Studio has open. Two git worktrees of one repository are two copies; a
/// submodule or a clone inside the open folder is part of the open copy.
/// </summary>
public static class OpenSolutionCopy
{
    /// <summary>
    /// The note to put before a tool result, or null when the path is in the
    /// open solution's copy.
    /// </summary>
    /// <param name="solutionDirectory">The open solution's folder.</param>
    /// <param name="solutionGit">What is known of its repository.</param>
    /// <param name="path">The folder the agent works in, or a file it asked about.</param>
    /// <param name="pathGit">What is known of its repository.</param>
    public static string? Compare(string solutionDirectory, GitPlace solutionGit, string path, GitPlace pathGit)
    {
        var solution = Normalize(solutionDirectory);
        var other = Normalize(path);
        if (solution.Length == 0 || other.Length == 0) return null;

        var solutionName = solutionGit.State == GitState.Known ? solutionGit.TopLevel! : solution;
        var otherName = pathGit.State == GitState.Known ? pathGit.TopLevel! : other;

        if (solutionGit.State == GitState.Known && pathGit.State == GitState.Known)
        {
            if (Same(solutionGit.TopLevel, pathGit.TopLevel)) return null;

            // Another working tree of the repository: another copy, even one
            // inside the open folder (a worktree under .claude\worktrees).
            if (Same(solutionGit.CommonDir, pathGit.CommonDir)) return Note(solutionName, otherName);

            // A separate repository: a submodule or a clone under the open
            // folder belongs to the open copy, one elsewhere does not.
            return IsSameOrUnder(other, solution) ? null : Note(solutionName, otherName);
        }

        // Git did not answer for one of them: only folders that have nothing
        // to do with each other are surely different copies.
        if (solutionGit.State == GitState.Unknown || pathGit.State == GitState.Unknown)
        {
            return IsSameOrUnder(other, solution) || IsSameOrUnder(solution, other)
                ? null
                : Note(solutionName, otherName);
        }

        // Without git on one side only the folders are left.
        return IsSameOrUnder(other, solution) ? null : Note(solutionName, otherName);
    }

    /// <summary>
    /// The folder of the open solution, or null when none is open: the folder
    /// is empty or is the placeholder the package uses while no solution is open.
    /// </summary>
    public static string? OpenFolderOrNull(string? folder, string noSolutionPlaceholder)
    {
        var normalized = Normalize(folder);
        if (normalized.Length == 0) return null;
        return string.Equals(normalized, Normalize(noSolutionPlaceholder), StringComparison.OrdinalIgnoreCase)
            ? null
            : folder;
    }

    public static string Note(string openCopy, string otherCopy)
        => $"Visual Studio has {openCopy} open; these results describe that copy, not {otherCopy}.";

    /// <summary>A full path with backslashes and no trailing separator; empty when it is no path.</summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var full = Path.GetFullPath(path!.Trim().Replace('/', '\\'));
            var root = Path.GetPathRoot(full) ?? "";
            return full.Length > root.Length ? full.TrimEnd('\\', '/') : full;
        }
        catch (ArgumentException)
        {
            return "";
        }
        catch (NotSupportedException)
        {
            return "";
        }
    }

    private static bool Same(string? a, string? b)
        => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsSameOrUnder(string path, string folder)
    {
        if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = folder.EndsWith("\\", StringComparison.Ordinal) ? folder : folder + "\\";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Finds the git working tree and repository of a folder. Asking git takes a
/// process start, so answers are kept; a failure only for a short time, since
/// it may be a slow moment and says nothing about the folder. One lookup runs
/// at a time per folder, however many calls ask.
/// </summary>
public sealed class GitPlaceCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailureLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(5);

    private sealed class Entry
    {
        public Task<GitPlace> Task = null!;
        public DateTime ExpiresAt = DateTime.MaxValue;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>
    /// The place of a folder, or of the folder of a file. The caller's token
    /// ends the wait only; the lookup goes on for the next caller.
    /// </summary>
    public async Task<GitPlace> GetAsync(string path, CancellationToken ct)
    {
        var key = OpenSolutionCopy.Normalize(path);
        if (key.Length == 0) return GitPlace.Unknown;
        if (!Directory.Exists(key))
            key = Path.GetDirectoryName(key) is { Length: > 0 } parent ? parent : key;

        Task<GitPlace> task;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (!_entries.TryGetValue(key, out var entry) || entry.ExpiresAt <= now)
            {
                foreach (var stale in _entries.Where(e => e.Value.ExpiresAt <= now).Select(e => e.Key).ToList())
                    _entries.Remove(stale);

                var created = new Entry();
                var folder = key;
                created.Task = Task.Run(() => LookUpAsync(folder));
                _ = created.Task.ContinueWith(t =>
                {
                    var place = t.Status == TaskStatus.RanToCompletion ? t.Result : GitPlace.Unknown;
                    lock (_lock)
                        created.ExpiresAt = DateTime.UtcNow + (place.State == GitState.Unknown ? FailureLifetime : Lifetime);
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                _entries[key] = created;
                entry = created;
            }
            task = entry.Task;
        }

        return await WithCancellation(task, ct).ConfigureAwait(false);
    }

    private static async Task<GitPlace> LookUpAsync(string folder)
    {
        try
        {
            var run = await GitReferences.RunDetailedAsync(
                "git", folder, GitTimeout, CancellationToken.None,
                "rev-parse", "--show-toplevel", "--git-common-dir").ConfigureAwait(false);

            if (!run.Completed) return GitPlace.Unknown;
            if (run.ExitCode == GitReferences.NotARepositoryExitCode) return GitPlace.NotGit;
            if (run.ExitCode != 0) return GitPlace.Unknown;

            var lines = run.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2) return GitPlace.Unknown;

            // The common dir comes relative to the folder git ran in.
            return GitPlace.Known(lines[0], Path.Combine(folder, lines[1].Replace('/', '\\')));
        }
        catch (Exception)
        {
            return GitPlace.Unknown;
        }
    }

    private static async Task<T> WithCancellation<T>(Task<T> task, CancellationToken ct)
    {
        if (task.IsCompleted || !ct.CanBeCanceled) return await task.ConfigureAwait(false);

        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (ct.Register(() => cancelled.TrySetResult(true)))
        {
            if (await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false) != task)
                throw new OperationCanceledException(ct);
        }
        return await task.ConfigureAwait(false);
    }
}

/// <summary>
/// The note for one tool call: compares the open solution's copy with the
/// folders the call is about.
/// </summary>
internal sealed class OpenSolutionCopyChecker
{
    private readonly IOpenSolutionSource _source;
    private readonly GitPlaceCache _git = new();

    public OpenSolutionCopyChecker(IOpenSolutionSource source) => _source = source;

    /// <param name="paths">The agent's working folder, then any file the call named; empty entries are skipped.</param>
    public async Task<string?> GetNoteAsync(IEnumerable<string?> paths, CancellationToken ct)
    {
        if (_source.OpenSolutionDirectory is not { Length: > 0 } solution) return null;

        var candidates = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).ToList();
        if (candidates.Count == 0) return null;

        var solutionTask = _git.GetAsync(solution, ct);
        foreach (var path in candidates)
        {
            var place = await _git.GetAsync(path, ct).ConfigureAwait(false);
            var solutionPlace = await solutionTask.ConfigureAwait(false);
            if (OpenSolutionCopy.Compare(solution, solutionPlace, path, place) is { } note)
                return note;
        }
        return null;
    }
}
