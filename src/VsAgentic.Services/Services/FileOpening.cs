using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VsAgentic.Services.Services;

/// <summary>
/// What the file link menu needs to know about a file outside Visual Studio:
/// which program Windows opens it with, whether opening it would run it, and
/// its text for "Copy file contents".
/// </summary>
public static class FileOpening
{
    /// <summary>The largest file "Copy file contents" copies.</summary>
    public const int MaxTextBytes = 1024 * 1024;

    /// <summary>
    /// File types that Windows runs rather than opens: programs, scripts,
    /// shortcuts and installers. PATHEXT adds whatever else the machine runs.
    /// </summary>
    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse",
        ".wsf", ".wsh", ".hta", ".msc", ".cpl", ".scr", ".pif", ".lnk", ".url", ".scf",
        ".msi", ".msp", ".reg", ".jar", ".application", ".appref-ms", ".settingcontent-ms",
        ".library-ms", ".search-ms", ".appx", ".msix", ".appinstaller", ".vsix", ".py", ".pyw",
    };

    /// <summary>
    /// True when opening the file would run it. A file without an extension
    /// counts too: Windows only asks what to do with it.
    /// </summary>
    public static bool IsProgram(string path, string? pathExt = null)
    {
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension)) return true;
        if (ProgramExtensions.Contains(extension)) return true;
        pathExt ??= Environment.GetEnvironmentVariable("PATHEXT") ?? "";
        return pathExt.Split(';').Any(e => string.Equals(e.Trim(), extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The program Windows opens files with this extension in: its display
    /// name ("SQL Server Management Studio") and, when there is one, its
    /// executable. Null when Windows has no program for the type.
    /// </summary>
    public static (string Name, string? Executable)? DefaultApp(string extension)
    {
        if (string.IsNullOrEmpty(extension) || extension[0] != '.') return null;

        // Asked by extension, Windows can name another program than the one
        // that opens the file: on a machine with SQL Server Management Studio
        // and VS Code it said VS Code for .sql, while ShellExecute opened SSMS.
        // So ask about the ProgID ShellExecute itself takes, and the extension
        // only when there is none.
        var assoc = OpeningProgId(extension) ?? extension;
        var name = Query(AssocStr.FriendlyAppName, assoc);
        if (string.IsNullOrWhiteSpace(name) && assoc != extension)
        {
            assoc = extension;
            name = Query(AssocStr.FriendlyAppName, assoc);
        }
        if (string.IsNullOrWhiteSpace(name)) return null;
        var executable = Query(AssocStr.Executable, assoc);
        // A store app answers with no file, or with a path that is not one.
        if (executable is not null && !File.Exists(executable)) executable = null;
        return (name!.Trim(), executable);
    }

    /// <summary>
    /// True when the file is small enough and looks like text: no NUL byte in
    /// its first 8 KB, unless a Unicode byte order mark says why.
    /// </summary>
    public static bool IsText(string path) => TextProblem(path) is null;

    /// <summary>
    /// Why "Copy file contents" cannot copy the file, in words for the menu
    /// ("binary file", "larger than 1 MB"), or null when it can.
    /// </summary>
    public static string? TextProblem(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return "file not found";
            if (info.Length > MaxTextBytes) return "larger than 1 MB";
            using var stream = info.OpenRead();
            var head = new byte[Math.Min(8192, (int)info.Length)];
            var read = stream.Read(head, 0, head.Length);
            return LooksLikeText(head, read) ? null : "binary file";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "cannot be read";
        }
    }

    public static bool LooksLikeText(byte[] head, int length)
    {
        if (HasUnicodeBom(head, length)) return true;
        for (var i = 0; i < length; i++)
            if (head[i] == 0) return false;
        return true;
    }

    private static bool HasUnicodeBom(byte[] b, int n) =>
        (n >= 2 && b[0] == 0xFF && b[1] == 0xFE)
        || (n >= 2 && b[0] == 0xFE && b[1] == 0xFF)
        || (n >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF);

    /// <summary>
    /// Reads a text file for the clipboard, or returns null when it is not
    /// text (<see cref="IsText"/>). A byte order mark decides the encoding.
    /// Without one the file is read as UTF-8, and when that fails, in the
    /// system code page: SQL scripts saved by older tools are often ANSI.
    /// </summary>
    public static string? ReadText(string path)
    {
        if (!IsText(path)) return null;
        var bytes = File.ReadAllBytes(path);
        return DecodeText(bytes);
    }

    public static string DecodeText(byte[] bytes)
    {
        if (HasUnicodeBom(bytes, bytes.Length))
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Default.GetString(bytes);
        }
    }

    /// <summary>
    /// The ProgID that opens files with this extension: the user's own choice
    /// from "Open with" first, then the class registered for the extension.
    /// </summary>
    private static string? OpeningProgId(string extension)
    {
        try
        {
            const string fileExts = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\";
            foreach (var choice in new[] { "UserChoiceLatest", "UserChoice" })
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(fileExts + extension + "\\" + choice);
                if (key?.GetValue("ProgId") is string progId && progId.Length > 0) return progId;
            }
            using var classKey = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(extension);
            return classKey?.GetValue(null) is string registered && registered.Length > 0 ? registered : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private enum AssocStr
    {
        Executable = 2,
        FriendlyAppName = 4,
    }

    private const int AssocFNoTruncate = 0x20;
    private const int AssocFInitIgnoreUnknown = 0x400;

    private static string? Query(AssocStr what, string extension)
    {
        uint size = 0;
        var flags = AssocFNoTruncate | AssocFInitIgnoreUnknown;
        // S_FALSE (1) with the size first, then the string.
        var hr = AssocQueryString(flags, what, extension, "open", null, ref size);
        if (hr != 1 || size == 0) return null;
        var sb = new StringBuilder((int)size);
        hr = AssocQueryString(flags, what, extension, "open", sb, ref size);
        return hr == 0 ? sb.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(
        int flags, AssocStr str, string pszAssoc, string? pszExtra, StringBuilder? pszOut, ref uint pcchOut);
}
