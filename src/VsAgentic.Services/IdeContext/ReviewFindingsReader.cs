using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace VsAgentic.Services.IdeContext;

/// <summary>How serious a reported review finding is.</summary>
public enum ReviewSeverity
{
    Error,
    Warning,
    Message,
}

/// <summary>One finding from <see cref="ReviewTool"/>, with its file found on disk.</summary>
public sealed class ReportedFinding
{
    public ReportedFinding(string path, int line, int column, ReviewSeverity severity, string message, string? category)
    {
        Path = path;
        Line = line;
        Column = column;
        Severity = severity;
        Message = message;
        Category = category;
    }

    /// <summary>The full path of an existing file.</summary>
    public string Path { get; }

    /// <summary>0-based line.</summary>
    public int Line { get; }

    /// <summary>0-based column.</summary>
    public int Column { get; }

    public ReviewSeverity Severity { get; }
    public string Message { get; }
    public string? Category { get; }
}

/// <summary>The findings of one <see cref="ReviewTool"/> call and what was left out.</summary>
public sealed class ReviewReport
{
    public ReviewReport(IReadOnlyList<ReportedFinding> findings, IReadOnlyList<string> notFound, int invalid, bool truncated)
    {
        Findings = findings;
        NotFound = notFound;
        Invalid = invalid;
        Truncated = truncated;
    }

    public IReadOnlyList<ReportedFinding> Findings { get; }

    /// <summary>The paths, as sent, of the findings whose file was not found.</summary>
    public IReadOnlyList<string> NotFound { get; }

    /// <summary>Findings without a file or a message, or that are not objects.</summary>
    public int Invalid { get; }

    /// <summary>True when findings past <see cref="ReviewFindingsReader.MaxFindings"/> were dropped.</summary>
    public bool Truncated { get; }
}

/// <summary>Reads the arguments of a <see cref="ReviewTool"/> call.</summary>
public static class ReviewFindingsReader
{
    public const int MaxFindings = 200;

    /// <summary>
    /// The report, or null when <c>findings</c> is missing or not an array.
    /// </summary>
    /// <param name="arguments">The tool's arguments.</param>
    /// <param name="resolve">The full path of an existing file, or null.</param>
    public static ReviewReport? Read(JsonElement arguments, Func<string, string?> resolve)
    {
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty("findings", out var list)
            || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var findings = new List<ReportedFinding>();
        var notFound = new List<string>();
        var invalid = 0;
        foreach (var item in list.EnumerateArray())
        {
            if (findings.Count == MaxFindings) break;

            var file = GetString(item, "file");
            var message = GetString(item, "message");
            if (file is null || message is null)
            {
                invalid++;
                continue;
            }

            var path = resolve(file);
            if (path is null)
            {
                notFound.Add(file);
                continue;
            }

            findings.Add(new ReportedFinding(
                path,
                Math.Max(1, GetInt(item, "line") ?? 1) - 1,
                Math.Max(1, GetInt(item, "column") ?? 1) - 1,
                GetString(item, "severity") switch
                {
                    "error" => ReviewSeverity.Error,
                    "message" => ReviewSeverity.Message,
                    _ => ReviewSeverity.Warning,
                },
                message,
                GetString(item, "category")));
        }

        var truncated = list.GetArrayLength() > findings.Count + notFound.Count + invalid;
        return new ReviewReport(findings, notFound, invalid, truncated);
    }

    private static string? GetString(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    private static int? GetInt(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)
            ? n
            : null;
}

/// <summary>
/// Finds the file a review finding is about. Claude usually takes paths from
/// git, relative to the repository root, which can sit above the solution
/// folder (a solution kept in src\). So a relative path is tried against the
/// solution folder and each parent up to the repository root. Without a
/// repository only the solution folder is tried, so that "README.md" does not
/// match an unrelated file in a parent folder.
/// </summary>
public sealed class ReviewPathResolver
{
    private readonly string? _workingDirectory;

    public ReviewPathResolver(string? workingDirectory) => _workingDirectory = workingDirectory;

    /// <summary>The full path of an existing file, or null.</summary>
    public string? Resolve(string path)
    {
        try
        {
            path = path.Replace('/', '\\');
            // The path comes from the model; a UNC path would make the
            // existence check connect to any host.
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;

            if (Path.IsPathRooted(path))
                return File.Exists(path) ? Path.GetFullPath(path) : null;

            if (string.IsNullOrEmpty(_workingDirectory)) return null;

            var start = new DirectoryInfo(_workingDirectory);
            var root = FindRepositoryRoot(start);
            for (var dir = start; dir is not null; dir = dir.Parent)
            {
                var candidate = Path.GetFullPath(Path.Combine(dir.FullName, path));
                if (File.Exists(candidate)) return candidate;
                if (root is null || IsSameFolder(dir, root)) break;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            // Not a valid path.
        }
        return null;
    }

    private static DirectoryInfo? FindRepositoryRoot(DirectoryInfo start)
    {
        for (var dir = start; dir is not null; dir = dir.Parent)
        {
            // .git is a file, not a folder, in a worktree or a submodule.
            var gitPath = Path.Combine(dir.FullName, ".git");
            if (File.Exists(gitPath) || Directory.Exists(gitPath)) return dir;
        }
        return null;
    }

    private static bool IsSameFolder(DirectoryInfo a, DirectoryInfo b) =>
        string.Equals(
            a.FullName.TrimEnd('\\'),
            b.FullName.TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);
}
