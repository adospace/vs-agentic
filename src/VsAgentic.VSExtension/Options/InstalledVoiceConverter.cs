using System.ComponentModel;
using VsAgentic.Services.Speech;

namespace VsAgentic.VSExtension.Options;

/// <summary>Offers the voices installed in Windows, and the empty choice, in the Options grid.</summary>
internal sealed class InstalledVoiceConverter : StringConverter
{
    public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => true;

    // A voice can be removed from Windows after it was chosen; the setting still loads.
    public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => false;

    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context) =>
        new(new[] { "" }.Concat(SpeechVoice.Names(WindowsSpeaker.InstalledVoices())).ToList());
}
