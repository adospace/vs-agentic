using System.Collections.Concurrent;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>
/// The version of the Claude Code CLI behind a path, for start-up flags an
/// older CLI does not know: an unknown flag stops it from starting at all.
/// Asked with <c>--version</c> once per path, and updated from the version
/// every started process reports, so a <c>claude update</c> is seen at the
/// next start.
/// </summary>
public static class CliVersion
{
    /// <summary>The first CLI with <c>--permission-prompts none</c> (CHANGELOG, 2.1.259).</summary>
    public static readonly Version PermissionPromptsFlag = new Version(2, 1, 259);

    // A null value: asked, and no version came back. Not asked again; such a
    // CLI gets every flag, as before this check.
    private static readonly ConcurrentDictionary<string, Version?> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The version of the CLI at <paramref name="cliPath"/>, or null when it
    /// cannot be told.
    /// </summary>
    public static async Task<Version?> GetAsync(string cliPath, CancellationToken ct)
    {
        // A version too old for a flag is asked again: the user may have
        // updated since, and the running process still reports the old one.
        if (Known.TryGetValue(cliPath, out var known) && HasPermissionPromptsFlag(known)) return known;

        Version? version = null;
        try
        {
            var result = await ClaudeSetupCheck.RunAsync(cliPath, "--version", ct).ConfigureAwait(false);
            if (result.StartError is null) version = ClaudeSetupCheck.ParseVersion(result.Stdout);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Not told; the start reports a missing CLI in its own words.
        }

        Known[cliPath] = version;
        return version;
    }

    /// <summary>The version a started CLI reported (<c>claude_code_version</c>).</summary>
    public static void Report(string cliPath, string? version)
    {
        if (ClaudeSetupCheck.ParseVersion(version) is { } parsed) Known[cliPath] = parsed;
    }

    /// <summary>Whether a CLI of <paramref name="version"/> takes <c>--permission-prompts none</c>; true when unknown.</summary>
    public static bool HasPermissionPromptsFlag(Version? version) =>
        version is null || version >= PermissionPromptsFlag;

    /// <summary>Forgets what is known. For tests.</summary>
    public static void Forget() => Known.Clear();
}
