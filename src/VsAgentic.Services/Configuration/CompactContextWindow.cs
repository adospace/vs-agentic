namespace VsAgentic.Services.Configuration;

/// <summary>Where the value of <c>CLAUDE_CODE_AUTO_COMPACT_WINDOW</c> for a CLI process comes from.</summary>
public enum CompactContextSource
{
    /// <summary>Not set by VsAgentic and not inherited: the CLI default (about 367k on 1M-window models).</summary>
    CliDefault,

    /// <summary>The Compact context at option.</summary>
    Option,

    /// <summary>The environment Visual Studio started with; the option is empty or invalid.</summary>
    Environment,
}

/// <summary>
/// The auto-compact window of the CLI and of the subagents it starts:
/// <c>CLAUDE_CODE_AUTO_COMPACT_WINDOW</c>. The CLI compacts somewhat below the
/// window (170000 is expected to compact at about 140-155k). A smaller window
/// means a smaller context to re-read at every step.
///
/// Measured with CLI 2.1.353: the variable works for the main process and for
/// subagents. The documented minimum is 100000; the main process accepts less,
/// subagents treat less as 100000. The compaction point is not proportional
/// (window 100000: a subagent compacts at about 81k). With too low a value the
/// CLI stops a turn after three quick context refills. The other variable,
/// <c>CLAUDE_AUTOCOMPACT_PCT_OVERRIDE</c>, raises the window to 1M on 1M models
/// and is not used.
/// </summary>
public static class CompactContextWindow
{
    public const string Variable = "CLAUDE_CODE_AUTO_COMPACT_WINDOW";

    public const int Minimum = 100_000;
    public const int Maximum = 1_000_000;

    /// <summary>
    /// What to put into the CLI process environment. <see cref="Value"/> is
    /// null when the variable is left as the process inherited it.
    /// <see cref="Warning"/> is set when the option has a value out of range.
    /// </summary>
    public readonly struct Result
    {
        public Result(string? value, CompactContextSource source, string? warning)
        {
            Value = value;
            Source = source;
            Warning = warning;
        }

        public string? Value { get; }
        public CompactContextSource Source { get; }
        public string? Warning { get; }
    }

    /// <param name="option">The option; 0 (or less) is empty.</param>
    /// <param name="inherited">The variable in the environment Visual Studio started with.</param>
    public static Result Resolve(int option, string? inherited)
    {
        string? warning = null;
        if (option != 0)
        {
            if (option >= Minimum && option <= Maximum)
                return new Result(option.ToString(System.Globalization.CultureInfo.InvariantCulture), CompactContextSource.Option, null);

            warning = $"Compact context at {option} is outside {Minimum}-{Maximum} and is ignored";
        }

        return string.IsNullOrWhiteSpace(inherited)
            ? new Result(null, CompactContextSource.CliDefault, warning)
            : new Result(null, CompactContextSource.Environment, warning);
    }

    /// <summary>
    /// The line for the setup check. It describes chats started from now on:
    /// a chat that is already open keeps the value its CLI process started with.
    /// </summary>
    public static string Describe(int option, string? inherited)
    {
        var r = Resolve(option, inherited);
        var text = r.Source switch
        {
            CompactContextSource.Option => $"New chats: window of {r.Value} tokens, from Compact context at in Tools → Options; Claude Code compacts a little below it.",
            CompactContextSource.Environment => $"New chats: window of {inherited!.Trim()} tokens, inherited from the environment Visual Studio started with (Compact context at does not set one)."
                + (IsUsableWindow(inherited) ? "" : $" This is not a token count of {Minimum} or more, so Claude Code may ignore it or raise it to {Minimum}."),
            _ => "New chats: CLI default (about 367k on models with a 1M window). Set Compact context at in Tools → Options to compact earlier.",
        };
        return r.Warning is null ? text : r.Warning + ". " + text;
    }

    /// <summary>
    /// Whether an inherited value reads as a window the CLI accepts: a whole
    /// number of tokens, optionally with the k or M suffix (CLI 2.1.304 and
    /// later), of at least <see cref="Minimum"/>.
    /// </summary>
    public static bool IsUsableWindow(string? value)
    {
        var text = value?.Trim() ?? "";
        long factor = 1;
        if (text.EndsWith("k", System.StringComparison.OrdinalIgnoreCase)) { factor = 1_000; text = text.Substring(0, text.Length - 1); }
        else if (text.EndsWith("m", System.StringComparison.OrdinalIgnoreCase)) { factor = 1_000_000; text = text.Substring(0, text.Length - 1); }

        return long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
            && n * factor >= Minimum;
    }
}
