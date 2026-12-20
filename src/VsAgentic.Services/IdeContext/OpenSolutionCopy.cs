using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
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

/// <summary>
/// Tells whether the agent works in the same copy of the code that Visual
/// Studio has open. Two git worktrees of one repository are two copies, so
/// the comparison is by git top-level, not by repository.
/// </summary>
public static class OpenSolutionCopy
{
    /// <summary>
    /// The note to put before a tool result, or null when the path is in the
    /// open solution's copy.
    /// </summary>
    /// <param name="solutionDirectory">The open solution's folder.</param>
    /// <param name="solutionTopLevel">Its git top-level, or null outside git.</param>
    /// <param name="path">The folder the agent works in, or a file it asked about.</param>
    /// <param name="pathTopLevel">Its git top-level, or null outside git.</param>
    public static string? Compare(
        string solutionDirectory, string? solutionTopLevel, string path, string? pathTopLevel)
    {
        var solution = Normalize(solutionDirectory);
        var other = Normalize(path);
        if (solution.Length == 0 || other.Length == 0) return null;

        if (solutionTopLevel is { Length: > 0 } && pathTopLevel is { Length: > 0 })
        {
            var a = Normalize(solutionTopLevel);
            var b = Normalize(pathTopLevel);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? null : Note(a, b);
        }

        // Without git on one side only the folders are left. A worktree can
        // sit inside the main copy, so this is the fallback, not the first test.
        if (IsSameOrUnder(other, solution)) return null;
        return Note(solutionTopLevel is { Length: > 0 } ? Normalize(solutionTopLevel) : solution,
                    pathTopLevel is { Length: > 0 } ? Normalize(pathTopLevel) : other);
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

    private static bool IsSameOrUnder(string path, string folder)
    {
        if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = folder.EndsWith("\\", StringComparison.Ordinal) ? folder : folder + "\\";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Finds the git top-level of a folder. Asking git takes a process start, so
/// the answers are kept for a while.
/// </summary>
public sealed class GitTopLevelCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, (string? TopLevel, DateTime At)> _cache
        = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The top-level of the repository or worktree holding the path, or null outside git.</summary>
    public async Task<string?> GetAsync(string path, CancellationToken ct)
    {
        var key = OpenSolutionCopy.Normalize(path);
        if (key.Length == 0) return null;
        if (_cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < Lifetime)
            return hit.TopLevel;

        // A file: ask from its folder.
        var folder = key;
        if (!Directory.Exists(folder))
            folder = Path.GetDirectoryName(key) ?? key;

        var output = await GitReferences.RunAsync(
            "git", folder, GitTimeout, ct, "rev-parse", "--show-toplevel").ConfigureAwait(false);
        var top = output?.Trim();
        if (string.IsNullOrEmpty(top)) top = null;

        // A cancelled lookup says nothing about the folder.
        if (!ct.IsCancellationRequested)
            _cache[key] = (top, DateTime.UtcNow);
        return top;
    }
}

/// <summary>
/// The note for one tool call: compares the open solution's copy with the
/// folders the call is about.
/// </summary>
internal sealed class OpenSolutionCopyChecker
{
    private readonly IOpenSolutionSource _source;
    private readonly GitTopLevelCache _git = new();

    public OpenSolutionCopyChecker(IOpenSolutionSource source) => _source = source;

    /// <param name="paths">The agent's working folder, then any file the call named; empty entries are skipped.</param>
    public async Task<string?> GetNoteAsync(IEnumerable<string?> paths, CancellationToken ct)
    {
        if (_source.OpenSolutionDirectory is not { Length: > 0 } solution) return null;

        string? solutionTop = null;
        var solutionAsked = false;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!solutionAsked)
            {
                solutionTop = await _git.GetAsync(solution, ct).ConfigureAwait(false);
                solutionAsked = true;
            }
            var top = await _git.GetAsync(path!, ct).ConfigureAwait(false);
            if (OpenSolutionCopy.Compare(solution, solutionTop, path!, top) is { } note)
                return note;
        }
        return null;
    }
}
