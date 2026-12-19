using System.Text.Json;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// The advisor as the CLI reports it: <c>applied.advisor</c> in the answer to
/// <c>get_settings</c>, the full id of the model Claude may consult
/// ("claude-opus-5-5"), or null when the advisor is off.
///
/// Measured on CLI 2.1.332: <c>apply_flag_settings</c> answers success also
/// for an advisor model the CLI does not accept, and the advisor then stays
/// off. Only this read-back shows that.
/// </summary>
public sealed class AdvisorStatus
{
    public static readonly AdvisorStatus Unknown = new AdvisorStatus(known: false, model: null);

    public AdvisorStatus(bool known, string? model)
    {
        Known = known;
        Model = string.IsNullOrEmpty(model) ? null : model;
    }

    /// <summary>False before the CLI has answered, and for a CLI that does not report the advisor.</summary>
    public bool Known { get; }

    /// <summary>The model the CLI uses as advisor; null when it is off or not known.</summary>
    public string? Model { get; }

    public bool IsOn => Model is not null;

    /// <summary>
    /// Reads <c>applied.advisor</c> from a <c>get_settings</c> answer. Unknown
    /// when the answer has no <c>applied</c> object or no <c>advisor</c> field:
    /// a CLI that predates the field has not said the advisor is off.
    /// </summary>
    public static AdvisorStatus Read(JsonElement getSettingsAnswer)
    {
        if (getSettingsAnswer.ValueKind != JsonValueKind.Object
            || !getSettingsAnswer.TryGetProperty("applied", out var applied)
            || applied.ValueKind != JsonValueKind.Object
            || !applied.TryGetProperty("advisor", out var advisor))
            return Unknown;

        return advisor.ValueKind switch
        {
            JsonValueKind.String => new AdvisorStatus(known: true, advisor.GetString()),
            JsonValueKind.Null => new AdvisorStatus(known: true, model: null),
            _ => Unknown,
        };
    }

    public bool SameAs(AdvisorStatus other) => Known == other.Known && Model == other.Model;

    public override string ToString() => !Known ? "(unknown)" : Model ?? "off";
}
