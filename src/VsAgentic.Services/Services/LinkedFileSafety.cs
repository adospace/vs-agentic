using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VsAgentic.Services.Services;

/// <summary>What "Open with default app" may do with a file a chat link names.</summary>
public enum DefaultAppDecision
{
    /// <summary>A plain document: open it.</summary>
    Open,

    /// <summary>Not plainly a document: ask first, with the path and the program.</summary>
    Confirm,

    /// <summary>A program, a script or another type that runs code: never open it.</summary>
    Refuse,
}

/// <summary>
/// Checks for file links in the chat. The links come from Claude's replies,
/// and what Claude writes can be steered by what it reads (a cloned
/// repository, a fetched page), so a link alone must not be enough to run
/// anything or to read a file from elsewhere on the machine.
/// </summary>
public static class LinkedFileSafety
{
    /// <summary>
    /// Types that open as a document in the usual program: text, data,
    /// images, PDF, Office files without macros, media. Anything else is
    /// confirmed first, or refused.
    /// </summary>
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".toml",
        ".diff", ".patch",
        ".pdf", ".rtf", ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff",
        ".mp3", ".wav", ".mp4", ".mov", ".mkv", ".avi",
    };

    /// <summary>
    /// Types that Windows, or a program Windows hands them to, runs rather
    /// than shows: programs, scripts, shortcuts, installers, disk images,
    /// project files whose build runs targets, and add-ins. PATHEXT adds
    /// whatever else this machine runs.
    /// </summary>
    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".psc1", ".pssc", ".cdxml",
        ".vbs", ".vbe", ".vb", ".js", ".jse", ".wsf", ".wsh", ".ws", ".hta", ".msc", ".cpl", ".scr", ".pif",
        ".lnk", ".url", ".website", ".scf", ".shb", ".shs",
        ".msi", ".msp", ".mst", ".reg", ".inf", ".ins", ".isp", ".job",
        ".jar", ".application", ".appref-ms", ".xbap", ".vsto", ".gadget", ".diagcab",
        ".settingcontent-ms", ".library-ms", ".search-ms", ".search-connector-ms",
        ".appx", ".appxbundle", ".msix", ".msixbundle", ".appinstaller", ".vsix",
        ".py", ".pyw", ".pyc", ".pyo", ".pyz", ".pyzw",
        ".sh", ".bash", ".zsh",
        ".chm", ".xll", ".xla", ".xlam", ".ppam",
        ".sln", ".slnx", ".csproj", ".vbproj", ".fsproj", ".vcxproj", ".proj", ".props", ".targets",
        ".rdp", ".theme", ".themepack", ".deskthemepack", ".wsb",
        ".iso", ".img", ".vhd", ".vhdx",
    };

    /// <summary>Decides what "Open with default app" does with <paramref name="path"/>.</summary>
    public static DefaultAppDecision Classify(string path)
    {
        var extension = Path.GetExtension(path);
        // Windows asks which program to use; there is no document to open.
        if (string.IsNullOrEmpty(extension)) return DefaultAppDecision.Refuse;
        if (ProgramExtensions.Contains(extension)) return DefaultAppDecision.Refuse;
        var pathExt = Environment.GetEnvironmentVariable("PATHEXT") ?? "";
        if (pathExt.Split(';').Any(e => string.Equals(e.Trim(), extension, StringComparison.OrdinalIgnoreCase)))
            return DefaultAppDecision.Refuse;
        return DocumentExtensions.Contains(extension) ? DefaultAppDecision.Open : DefaultAppDecision.Confirm;
    }

    /// <summary>
    /// True when <paramref name="path"/> exists and is <paramref name="root"/>
    /// or lies under it. Both are compared as the paths they finally lead to,
    /// so a junction or a symbolic link inside the root that points out of it
    /// counts as outside, and a mapped drive matches the folder behind it.
    /// </summary>
    public static bool IsInside(string root, string path)
    {
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return false;
        if (!File.Exists(path) && !Directory.Exists(path)) return false;

        var finalRoot = FinalPath(root).TrimEnd('\\');
        var finalPath = FinalPath(path).TrimEnd('\\');
        return string.Equals(finalPath, finalRoot, StringComparison.OrdinalIgnoreCase)
            || finalPath.StartsWith(finalRoot + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The name of the program Windows opens <paramref name="path"/> with, and
    /// its executable, or null when no program is registered for the type.
    /// </summary>
    public static (string Name, string? Executable)? AssociatedProgram(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension)) return null;

        var executable = QueryAssociation(AssocStr.Executable, extension);
        var name = QueryAssociation(AssocStr.FriendlyAppName, extension);
        if (string.IsNullOrEmpty(executable) && string.IsNullOrEmpty(name)) return null;
        return (string.IsNullOrEmpty(name) ? Path.GetFileName(executable!) : name!, executable);
    }

    /// <summary>
    /// The path the file system finally resolves <paramref name="path"/> to:
    /// links followed, the drive letter of a mapped or substituted drive
    /// replaced. The full path when it cannot be resolved.
    /// </summary>
    public static string FinalPath(string path)
    {
        var full = Path.GetFullPath(path);
        var handle = CreateFileW(full, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle == InvalidHandle) return full;
        try
        {
            var buffer = new StringBuilder(1024);
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity) return full;
            var final = buffer.ToString();
            if (final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + final.Substring(8);
            if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) return final.Substring(4);
            return final;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string? QueryAssociation(AssocStr what, string extension)
    {
        uint length = 0;
        // S_FALSE with the length needed.
        if (AssocQueryStringW(AssocFInitIgnoreUnknown, what, extension, null, null, ref length) != 1 || length == 0)
            return null;
        var buffer = new StringBuilder((int)length);
        if (AssocQueryStringW(AssocFInitIgnoreUnknown, what, extension, null, buffer, ref length) != 0)
            return null;
        return buffer.ToString();
    }

    private enum AssocStr
    {
        Executable = 2,
        FriendlyAppName = 4,
    }

    private const int AssocFInitIgnoreUnknown = 0x400;
    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryStringW(int flags, AssocStr str, string pszAssoc, string? pszExtra, StringBuilder? pszOut, ref uint pcchOut);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
