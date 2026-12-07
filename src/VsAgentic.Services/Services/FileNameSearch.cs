using System.Diagnostics;
using System.IO;

namespace VsAgentic.Services.Services;

/// <summary>
/// Finds files by their name alone under a folder. The chat uses it for a file
/// name the model writes without a folder (`PREDLOG_047.sql`): the name then
/// becomes a link to the file, if there is one.
/// </summary>
public static class FileNameSearch
{
    /// <summary>
    /// Build output, package caches and tool folders. Their files are copies,
    /// or they are not what the model talks about, and in a large repository
    /// they hold most of the files.
    /// </summary>
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "packages", "TestResults", "__pycache__",
    };

    /// <summary>
    /// True for a plain file name: no folder, no "..", nothing Windows forbids
    /// in a name. Anything else is refused before the search starts.
    /// </summary>
    public static bool IsPlainFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name!.Length > 255) return false;
        if (name.Trim() != name) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (name == "." || name == "..") return false;
        return true;
    }

    /// <summary>
    /// Searches <paramref name="root"/> and its subfolders for each name, and
    /// returns the full path found for it. Names compare without case. When a
    /// name occurs more than once, the most recently changed file wins: the
    /// model usually names a file it has just written. Names that are not
    /// found, or not plain file names, are missing from the result.
    /// </summary>
    /// <param name="maxFolders">Stops the search after this many folders.</param>
    /// <param name="timeLimit">Stops the search after this much time.</param>
    public static IReadOnlyDictionary<string, string> Find(
        IEnumerable<string> names,
        string root,
        int maxFolders = 20_000,
        TimeSpan? timeLimit = null,
        CancellationToken cancellationToken = default)
    {
        var wanted = new HashSet<string>(names.Where(IsPlainFileName), StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, (string Path, DateTime Written)>(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0 || !Directory.Exists(root))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var limit = timeLimit ?? TimeSpan.FromSeconds(3);
        var clock = Stopwatch.StartNew();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        var folders = 0;

        while (pending.Count > 0)
        {
            if (++folders > maxFolders || clock.Elapsed > limit || cancellationToken.IsCancellationRequested)
                break;

            var dir = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos().ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo sub)
                {
                    if (ShouldDescend(sub)) pending.Push(sub);
                    continue;
                }

                if (!wanted.Contains(entry.Name)) continue;
                DateTime written;
                try { written = entry.LastWriteTimeUtc; }
                catch (IOException) { continue; }
                if (!found.TryGetValue(entry.Name, out var best) || written > best.Written)
                    found[entry.Name] = (entry.FullName, written);
            }
        }

        // Keyed by the name as asked, not as found on disk, so the caller can
        // look its own spelling up.
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in wanted)
        {
            if (found.TryGetValue(name, out var hit))
                result[name] = hit.Path;
        }
        return result;
    }

    private static bool ShouldDescend(DirectoryInfo dir)
    {
        // Hidden folders (.git, .vs, .idea) are tool state, not project files.
        if (dir.Name.StartsWith(".", StringComparison.Ordinal)) return false;
        if (SkippedFolders.Contains(dir.Name)) return false;
        try
        {
            var attributes = dir.Attributes;
            if ((attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                return false;
            // A junction or a symbolic link can lead out of the repository, or
            // back into it in a loop. Other reparse points are ordinary
            // folders: a Dropbox or OneDrive folder is one in every subfolder.
            if ((attributes & FileAttributes.ReparsePoint) != 0 && IsLink(dir.FullName))
                return false;
        }
        catch (IOException)
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// True when the reparse point names another location (a junction, a
    /// symbolic link): its tag has the name surrogate bit. The tag is read
    /// with FindFirstFile, the one call that returns it without opening the
    /// folder. When it cannot be read, the folder counts as a link.
    /// </summary>
    private static bool IsLink(string path)
    {
        const uint NameSurrogateBit = 0x20000000;
        var handle = FindFirstFileW(path.TrimEnd('\\'), out var data);
        if (handle == InvalidHandle) return true;
        FindClose(handle);
        return (data.dwReserved0 & NameSurrogateBit) != 0;
    }

    private static readonly IntPtr InvalidHandle = new(-1);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct Win32FindData
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string lpFileName, out Win32FindData lpFindFileData);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr hFindFile);
}
