using System;
using System.Collections.Generic;
using System.Linq;

namespace VsAgentic.Services.Configuration;

/// <summary>
/// The advisor: a stronger model Claude may consult at key moments of a turn.
/// What the CLI offers for it comes from the CLI, not from a list kept here:
/// which models can advise which changes with each release and each account.
///
/// Measured on CLI 2.1.332 (raw <c>stream-json</c>):
/// <list type="bullet">
/// <item><c>apply_flag_settings {advisorModel:"opus"}</c> turns it on for the
/// process only; the settings files do not change.</item>
/// <item><c>{advisorModel:null}</c> only removes that override. An advisor set
/// in a settings file stays on; <c>"off"</c> turns that one off too.</item>
/// <item>The <c>advisor</c> command is in the <c>initialize</c> answer only when
/// the advisor is available, with the models as its argument hint:
/// <c>[fable|opus|sonnet|off]</c>.</item>
/// </list>
/// </summary>
public static class ClaudeAdvisor
{
    /// <summary>The CLI's command, without the slash.</summary>
    public const string CommandName = "advisor";

    /// <summary>The value that turns the advisor off, an advisor in the settings files included.</summary>
    public const string Off = "off";

    /// <summary>
    /// The models the CLI offers as advisor, from the argument hint of its own
    /// <c>advisor</c> command ("[fable|opus|sonnet|off]" → opus, fable, sonnet
    /// in that order of the hint, without "off"). Null when the CLI does not
    /// offer the command: the advisor is not available for this account or
    /// this CLI. An empty list when the command is there but its hint lists
    /// no model.
    /// </summary>
    public static IReadOnlyList<string>? Choices(IEnumerable<ClaudeCommandInfo>? commands)
    {
        var command = commands?.FirstOrDefault(c =>
            c.IsBuiltin && string.Equals(c.Name, CommandName, StringComparison.OrdinalIgnoreCase));
        if (command is null) return null;

        return (command.ArgumentHint ?? "")
            .Trim()
            .TrimStart('[', '<')
            .TrimEnd(']', '>')
            .Split('|')
            .Select(s => s.Trim())
            .Where(s => s.Length > 0 && !string.Equals(s, Off, StringComparison.OrdinalIgnoreCase))
            .Where(s => s.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '.'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// A name for the status bar and the transcript. Takes the CLI's own name
    /// for an alias or a full id when the model list has it ("opus" or
    /// "claude-opus-5-5" → "Opus 5.5"), and otherwise reads it off the id.
    /// </summary>
    public static string DisplayName(string model, IReadOnlyList<ClaudeModelInfo>? models)
    {
        var listed = models?.FirstOrDefault(m =>
            !m.IsCliDefault
            && (string.Equals(m.Alias, model, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.ResolvedModel, model, StringComparison.OrdinalIgnoreCase)));
        if (listed is not null) return listed.DisplayName;

        // An alias the list does not carry yet: "opus" → "Opus".
        if (model.IndexOf('-') < 0)
            return model.Length == 0 ? model : char.ToUpperInvariant(model[0]) + model.Substring(1);

        return ClaudeModelCatalog.DisplayNameFor(model);
    }
}
