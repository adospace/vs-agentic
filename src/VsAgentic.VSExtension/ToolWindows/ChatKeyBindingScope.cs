namespace VsAgentic.VSExtension.ToolWindows;

/// <summary>
/// The key binding scope of the chat window, "VsAgentic Chat" in Tools ›
/// Options › Environment › Keyboard. A shortcut bound in it works only while
/// a chat has the focus, as the Git window's Alt+Up and Alt+Down do. The
/// package registers the scope (ProvideKeyBindingTable) and each chat window
/// takes its bindings (VSFPROPID_InheritKeyBindings).
/// </summary>
internal static class ChatKeyBindingScope
{
    public const string GuidString = "0774e57f-a2c5-4b99-bc38-01389b252701";

    public static readonly Guid Guid = new(GuidString);

    /// <summary>The scope's name, string 110 in VSPackage.resx.</summary>
    public const short NameResourceId = 110;
}
