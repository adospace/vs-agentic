namespace VsAgentic.UI.Controls;

/// <summary>
/// What the user asked to do with a file path link in the chat: a plain click
/// opens it, the right-click menu offers the rest.
/// </summary>
public enum FileLinkAction
{
    Open,

    /// <summary>Open in the program Windows uses for the file type.</summary>
    OpenWithDefaultApp,
    CopyPath,

    /// <summary>Copy the text of the file to the clipboard.</summary>
    CopyContents,
    ShowInExplorer,
}

/// <summary>
/// What the file link menu shows for one file, asked for when the menu opens.
/// </summary>
/// <param name="Found">False when the link points at nothing on disk.</param>
/// <param name="AppName">The program "Open in …" names; null for the plain label.</param>
/// <param name="AppIcon">That program's icon as a PNG data URI, or null.</param>
/// <param name="IsProgram">Opening the file would run it, so the item is disabled.</param>
/// <param name="TextProblem">
/// Why "Copy file contents" cannot copy the file ("binary file", "larger than
/// 1 MB"), shown next to the disabled item; null when it can.
/// </param>
/// <param name="OutsideWorkspace">
/// The file is outside the repository (or the solution folder), so it is not
/// opened in its app or copied; nothing else about it is filled in.
/// </param>
public sealed record FileLinkInfo(
    bool Found, string? AppName, string? AppIcon, bool IsProgram, string? TextProblem, bool OutsideWorkspace = false);
