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
        ".sln", ".slnx", ".csproj", ".vbproj", ".fsproj", ".vcxproj", ".vcproj", ".proj", ".props", ".targets",
        ".sqlproj", ".wixproj", ".esproj", ".pyproj", ".njsproj", ".shproj", ".msbuildproj",
        ".rdp", ".theme", ".themepack", ".deskthemepack", ".wsb",
        ".iso", ".img", ".vhd", ".vhdx",
        ".msu", ".jnlp",
    };

    /// <summary>Decides what "Open with default app" does with <paramref name="path"/>.</summary>
    /// <param name="pathExt">PATHEXT to use; the process's own when null.</param>
    public static DefaultAppDecision Classify(string path, string? pathExt = null)
    {
        var extension = Path.GetExtension(path);
        // Windows asks which program to use; there is no document to open.
        if (string.IsNullOrEmpty(extension)) return DefaultAppDecision.Refuse;
        if (ProgramExtensions.Contains(extension)) return DefaultAppDecision.Refuse;
        pathExt ??= Environment.GetEnvironmentVariable("PATHEXT") ?? "";
        if (pathExt.Split(';').Any(e => string.Equals(e.Trim(), extension, StringComparison.OrdinalIgnoreCase)))
            return DefaultAppDecision.Refuse;
        return DocumentExtensions.Contains(extension) ? DefaultAppDecision.Open : DefaultAppDecision.Confirm;
    }

    /// <summary>
    /// True for a web page (.html, .htm). It can run scripts in the browser,
    /// so it is confirmed first, but it is the one confirmed type the user can
    /// choose to open without the question.
    /// </summary>
    public static bool IsWebPage(string path) =>
        Path.GetExtension(path) is { } extension
        && (string.Equals(extension, ".html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".htm", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The folder links in a chat may act on beyond opening in the editor:
    /// the repository <paramref name="solutionDirectory"/> sits in, or that
    /// folder itself outside a repository. Null when that folder would hold
    /// the user's own files as well: it is <paramref name="userProfile"/>,
    /// contains it, or is a drive root. A repository found above the solution
    /// can be one of those (dotfiles kept in git in the profile); then there
    /// is no boundary at all, and links open only in the editor.
    /// </summary>
    public static string? Boundary(string? solutionDirectory, string userProfile)
    {
        if (string.IsNullOrEmpty(solutionDirectory) || !Directory.Exists(solutionDirectory)) return null;
        var start = new DirectoryInfo(solutionDirectory);
        var root = RepositoryRoot(start) ?? start;
        return IsUserWide(root.FullName, userProfile) ? null : root.FullName;
    }

    /// <summary>
    /// True when <paramref name="folder"/> is a drive root, is
    /// <paramref name="userProfile"/>, or contains it.
    /// </summary>
    public static bool IsUserWide(string folder, string userProfile)
    {
        var full = Path.GetFullPath(folder).TrimEnd('\\');

        // A folder that cannot be resolved is compared as written; both are
        // tried, so a junction to the profile counts too.
        var profile = Path.GetFullPath(userProfile).TrimEnd('\\');
        foreach (var f in new[] { full, TryFinalPath(full) ?? full })
        foreach (var p in new[] { profile, TryFinalPath(profile) ?? profile })
        {
            var a = f.TrimEnd('\\');
            var b = p.TrimEnd('\\');
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
                || b.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, Path.GetPathRoot(a)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static DirectoryInfo? RepositoryRoot(DirectoryInfo start)
    {
        for (var dir = start; dir is not null; dir = dir.Parent)
        {
            // .git is a file, not a folder, in a worktree or a submodule
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return dir;
        }
        return null;
    }

    /// <summary>
    /// True when <paramref name="path"/> exists and is <paramref name="root"/>
    /// or lies under it, and not in a <c>.git</c> folder (its config can hold a
    /// token in a remote's URL). Both are compared as the paths they finally
    /// lead to, so a junction or a symbolic link inside the root that points
    /// out of it counts as outside, and a mapped drive matches the folder
    /// behind it. A path that cannot be resolved counts as outside.
    /// </summary>
    public static bool IsInside(string root, string path)
    {
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return false;
        if (!File.Exists(path) && !Directory.Exists(path)) return false;

        if (TryFinalPath(root) is not { } finalRoot || TryFinalPath(path) is not { } finalPath) return false;
        finalRoot = finalRoot.TrimEnd('\\');
        finalPath = finalPath.TrimEnd('\\');
        if (string.Equals(finalPath, finalRoot, StringComparison.OrdinalIgnoreCase)) return true;
        if (!finalPath.StartsWith(finalRoot + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        return !finalPath.Substring(finalRoot.Length + 1).Split('\\')
            .Any(part => string.Equals(part, ".git", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// True when <paramref name="path"/> is inside <paramref name="root"/>, or
    /// inside another worktree of the same repository (the main one included).
    /// Claude often works in a worktree next to the open solution. The rules
    /// of <see cref="IsInside"/> apply there too, and a worktree that is or
    /// contains <paramref name="userProfile"/> does not count.
    /// </summary>
    public static bool IsInsideRepository(string root, string path, string userProfile)
    {
        if (IsInside(root, path)) return true;
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return false;
        if (TryFinalPath(path) is not { } finalPath || GitCommonFolder(root) is not { } common) return false;

        for (var dir = new DirectoryInfo(finalPath); dir is not null; dir = dir.Parent)
        {
            if (GitCommonFolder(dir.FullName) is { } other
                && string.Equals(other, common, StringComparison.OrdinalIgnoreCase))
                return !IsUserWide(dir.FullName, userProfile) && IsInside(dir.FullName, path);
        }
        return false;
    }

    /// <summary>
    /// The .git folder that <paramref name="folder"/>, the top of a worktree,
    /// shares with the other worktrees of its repository. Null when it is not
    /// the top of one. A linked worktree has a .git file that names its entry
    /// in the repository's .git\worktrees. A folder can hold any such file, so
    /// it counts only when the entry is really there and names the folder back.
    /// </summary>
    private static string? GitCommonFolder(string folder)
    {
        try
        {
            var git = Path.Combine(folder, ".git");
            if (Directory.Exists(git)) return TryFinalPath(git);
            if (!File.Exists(git)) return null;

            const string prefix = "gitdir:";
            var line = FirstLine(git);
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
            if (ResolvePointer(folder, line.Substring(prefix.Length)) is not { } entry) return null;

            // A submodule has a .git file too, but no commondir.
            var commonFile = Path.Combine(entry, "commondir");
            var backFile = Path.Combine(entry, "gitdir");
            if (!File.Exists(commonFile) || !File.Exists(backFile)) return null;

            if (ResolvePointer(entry, FirstLine(commonFile)) is not { } common) return null;
            if (!string.Equals(Path.GetDirectoryName(entry), Path.Combine(common, "worktrees"), StringComparison.OrdinalIgnoreCase))
                return null;

            return ResolvePointer(entry, FirstLine(backFile)) is { } back
                && string.Equals(back, TryFinalPath(git), StringComparison.OrdinalIgnoreCase)
                    ? common
                    : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string FirstLine(string file)
    {
        using var reader = new StreamReader(file);
        return reader.ReadLine() ?? "";
    }

    /// <summary>
    /// The final path of what a git file names, relative to
    /// <paramref name="folder"/> or absolute. Null when it does not exist, and
    /// for a network path: looking it up would connect to that host.
    /// </summary>
    private static string? ResolvePointer(string folder, string target)
    {
        target = target.Trim().Replace('/', '\\');
        if (target.Length == 0 || target.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        return TryFinalPath(Path.Combine(folder, target));
    }

    /// <summary>
    /// The path the file system finally resolves <paramref name="path"/> to:
    /// links followed, the drive letter of a mapped or substituted drive
    /// replaced. Null when it cannot be resolved.
    /// </summary>
    public static string? TryFinalPath(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
        // The \\?\ form opens paths of any length.
        var open = full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
        var handle = CreateFileW(open, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle == InvalidHandle) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length >= buffer.Capacity)
            {
                // Too small: the answer is the size needed, with the null.
                buffer = new StringBuilder((int)length + 1);
                length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
                if (length >= buffer.Capacity) return null;
            }
            if (length == 0) return null;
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

    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
