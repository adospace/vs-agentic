using System.ComponentModel;
using VsAgentic.Services.Speech;

namespace VsAgentic.VSExtension.Options;

/// <summary>Offers the connected speakers, and the empty choice, in the Options grid.</summary>
internal sealed class SpeechOutputConverter : StringConverter
{
    public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => true;

    // The chosen speaker may be disconnected now; the setting still loads.
    public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => false;

    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context) =>
        new(new[] { "" }.Concat(WindowsSpeaker.Outputs()).ToList());
}
