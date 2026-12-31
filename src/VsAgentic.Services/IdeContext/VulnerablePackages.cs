using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VsAgentic.Services.IdeContext;

/// <summary>NuGet Audit's severities, from its codes NU1901 to NU1904.</summary>
public enum VulnerabilitySeverity
{
    Low = 1,
    Moderate = 2,
    High = 3,
    Critical = 4,
}

/// <summary>One advisory for one package in one project, as the last restore reported it.</summary>
public sealed class PackageVulnerability
{
    public string ProjectPath { get; }
    public string PackageId { get; }

    /// <summary>Null when the assets file does not tell which version the project uses.</summary>
    public string? Version { get; }

    public VulnerabilitySeverity Severity { get; }
    public string Code { get; }

    /// <summary>Null when the message has no link.</summary>
    public string? AdvisoryUrl { get; }

    /// <summary>NuGet's message as it is. It may be localized.</summary>
    public string Message { get; }

    /// <summary>True when the project treats the warning as an error.</summary>
    public bool IsError { get; }

    public PackageVulnerability(string projectPath, string packageId, string? version, VulnerabilitySeverity severity,
        string code, string? advisoryUrl, string message, bool isError)
    {
        ProjectPath = projectPath;
        PackageId = packageId;
        Version = version;
        Severity = severity;
        Code = code;
        AdvisoryUrl = advisoryUrl;
        Message = message;
        IsError = isError;
    }

    /// <summary>The same problem "Fix in VsAgentic Chat" gets from the Error List.</summary>
    public Problem ToProblem() =>
        new(IsError ? ProblemSeverity.Error : ProblemSeverity.Warning, Code, Message, ProjectPath, null,
            Path.GetFileNameWithoutExtension(ProjectPath));
}

/// <summary>
/// Reads the packages with known vulnerabilities from the assets files that
/// NuGet restore writes. The Error List is not used: it does not always show
/// NuGet Audit's warnings, while NuGet's own bar does.
/// </summary>
public static class VulnerablePackages
{
    private static readonly Regex s_url = new(@"https?://\S+", RegexOptions.Compiled);

    /// <summary>The severity for a NuGet Audit code, or null for any other code.</summary>
    public static VulnerabilitySeverity? SeverityOf(string? code) => code?.ToUpperInvariant() switch
    {
        "NU1901" => VulnerabilitySeverity.Low,
        "NU1902" => VulnerabilitySeverity.Moderate,
        "NU1903" => VulnerabilitySeverity.High,
        "NU1904" => VulnerabilitySeverity.Critical,
        _ => null,
    };

    /// <summary>
    /// The vulnerabilities in the <c>logs</c> section of a <c>project.assets.json</c>.
    /// A warning the project suppresses with NoWarn is not there, so it is not
    /// reported, the same as in NuGet's bar.
    /// </summary>
    public static IReadOnlyList<PackageVulnerability> ReadAssets(string json, string projectPath)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("logs", out var logs)
            || logs.ValueKind != JsonValueKind.Array)
            return [];

        Dictionary<string, List<string>>? versions = null;
        var found = new List<PackageVulnerability>();
        foreach (var entry in logs.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;

            var code = GetString(entry, "code");
            if (SeverityOf(code) is not { } severity) continue;

            var id = GetString(entry, "libraryId");
            if (string.IsNullOrEmpty(id)) continue;

            var message = GetString(entry, "message") ?? "";
            var url = s_url.Match(message) is { Success: true } m ? m.Value.TrimEnd('.', ',', ')') : null;
            var isError = string.Equals(GetString(entry, "level"), "Error", StringComparison.OrdinalIgnoreCase);

            versions ??= ReadPackageVersions(root);
            var version = versions.TryGetValue(id!, out var list) && list.Count == 1 ? list[0] : null;

            found.Add(new PackageVulnerability(projectPath, id!, version, severity, code!.ToUpperInvariant(), url,
                message.Trim(), isError));
        }

        return found;
    }

    /// <summary>
    /// Reads an assets file from disk. Null when it cannot be read now, for
    /// example while restore is writing it, so the caller keeps what it had.
    /// </summary>
    public static IReadOnlyList<PackageVulnerability>? TryReadAssetsFile(string assetsPath, string projectPath)
    {
        try
        {
            if (!File.Exists(assetsPath)) return [];
            return ReadAssets(File.ReadAllText(assetsPath, Encoding.UTF8), projectPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The package versions, from the keys of the <c>libraries</c> section
    /// ("Id/Version"). The message holds the version too, but NuGet localizes it.
    /// </summary>
    private static Dictionary<string, List<string>> ReadPackageVersions(JsonElement root)
    {
        var versions = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object)
            return versions;

        foreach (var library in libraries.EnumerateObject())
        {
            if (library.Value.ValueKind == JsonValueKind.Object
                && GetString(library.Value, "type") is { } type
                && !string.Equals(type, "package", StringComparison.OrdinalIgnoreCase))
                continue;

            var slash = library.Name.LastIndexOf('/');
            if (slash <= 0 || slash == library.Name.Length - 1) continue;

            var id = library.Name.Substring(0, slash);
            var version = library.Name.Substring(slash + 1);
            if (!versions.TryGetValue(id, out var list))
                versions[id] = list = new List<string>();
            if (!list.Contains(version, StringComparer.OrdinalIgnoreCase))
                list.Add(version);
        }

        return versions;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// The bar's text, for example "3 packages have known vulnerabilities (1 critical)."
    /// A package counts once however many projects and advisories it has; the
    /// part in brackets counts the packages at the highest severity.
    /// </summary>
    public static string Summary(IReadOnlyCollection<PackageVulnerability> vulnerabilities)
    {
        var packages = vulnerabilities
            .GroupBy(v => (Id: v.PackageId.ToUpperInvariant(), Version: v.Version?.ToUpperInvariant()))
            .Select(g => g.Max(v => v.Severity))
            .ToList();

        if (packages.Count == 0) return "";

        var top = packages.Max();
        var name = top.ToString().ToLowerInvariant();
        if (packages.Count == 1)
            return $"1 package has a known {name} severity vulnerability.";

        var atTop = packages.Count(s => s == top);
        return $"{packages.Count} packages have known vulnerabilities ({atTop} {name}).";
    }

    /// <summary>
    /// Stands for the set of vulnerable packages. "Don't show for this
    /// solution" keeps it, and the bar comes back when the set changes.
    /// </summary>
    public static string Signature(IEnumerable<PackageVulnerability> vulnerabilities)
    {
        var lines = vulnerabilities
            .Select(v => $"{v.PackageId}/{v.Version}/{v.AdvisoryUrl ?? v.Code}".ToUpperInvariant())
            .Distinct()
            .OrderBy(s => s, StringComparer.Ordinal);

        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
        return string.Concat(hash.Select(b => b.ToString("x2")));
    }

    /// <summary>
    /// The text "Show details" writes: one line per package and advisory,
    /// grouped by project, with the highest severity first.
    /// </summary>
    public static string Details(IReadOnlyCollection<PackageVulnerability> vulnerabilities)
    {
        var text = new StringBuilder();
        text.AppendLine($"NuGet Audit: {Summary(vulnerabilities)}");

        foreach (var project in vulnerabilities
                     .GroupBy(v => v.ProjectPath, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            text.AppendLine();
            text.AppendLine(project.Key);
            foreach (var v in project
                         .OrderByDescending(v => v.Severity)
                         .ThenBy(v => v.PackageId, StringComparer.OrdinalIgnoreCase))
            {
                var version = v.Version is null ? "" : " " + v.Version;
                var link = v.AdvisoryUrl is null ? "" : " " + v.AdvisoryUrl;
                text.AppendLine($"  {v.PackageId}{version}: {v.Severity.ToString().ToLowerInvariant()} ({v.Code}){link}");
            }
        }

        return text.ToString();
    }
}
