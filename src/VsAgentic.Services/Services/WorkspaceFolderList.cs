using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VsAgentic.Services.Services;

/// <summary>
/// Turns the folders of a workspace's projects into the short list of folders
/// the agent needs besides its working directory.
/// </summary>
public static class WorkspaceFolderList
{
    /// <summary>
    /// Folders directly in the user profile that hold keys, tokens or the
    /// credentials of other tools. A project folder that is one of them, or
    /// lies in one, is never added.
    /// </summary>
    private static readonly string[] SecretFolders =
    {
        ".ssh", ".aws", ".azure", ".gnupg", ".kube", ".docker", ".config",
        ".claude", ".codex", ".nuget", ".m2", ".gradle", ".terraform.d",
        ".password-store", ".pki", "AppData",
    };

    /// <summary>
    /// The folders in <paramref name="folders"/> that lie outside
    /// <paramref name="root"/>, without duplicates and without a folder that
    /// another folder in the list already contains.
    /// </summary>
    /// <remarks>
    /// Left out: folders that do not exist; network paths, which the Claude
    /// CLI ignores (measured with 2.1.319); drive roots, so that a project
    /// file at <c>C:\</c> does not open the whole drive; and, by
    /// <paramref name="userProfile"/>, the profile itself, a folder that holds
    /// it, and its secret folders such as <c>.ssh</c>. A junction or link is
    /// judged by where it leads as well.
    /// </remarks>
    public static IReadOnlyList<string> OutsideRoot(string root, IEnumerable<string?> folders, string? userProfile)
    {
        var normalizedRoot = Normalize(root);
        var profiles = ProfilePaths(userProfile);

        var candidates = new List<string>();
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;

            var path = Normalize(folder!);
            if (path is null) continue;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            if (IsDriveRoot(path)) continue;
            if (normalizedRoot is not null && IsSameOrInside(path, normalizedRoot)) continue;
            if (!Directory.Exists(path)) continue;
            if (IsProtected(path, profiles)) continue;

            var final = FinalPath(path);
            if (final is null) continue;
            if (!string.Equals(final, path, StringComparison.OrdinalIgnoreCase)
                && (final.StartsWith(@"\\", StringComparison.Ordinal) || IsDriveRoot(final) || IsProtected(final, profiles)))
                continue;

            candidates.Add(path);
        }

        // Shortest first, so a parent is kept before any folder inside it.
        var result = new List<string>();
        foreach (var path in candidates.OrderBy(p => p.Length))
        {
            if (result.Any(kept => IsSameOrInside(path, kept))) continue;
            result.Add(path);
        }

        return result;
    }

    /// <summary>
    /// True for the profile, a folder that holds it (<c>C:\Users</c>), and a
    /// secret folder in it or anything inside one.
    /// </summary>
    private static bool IsProtected(string path, IReadOnlyList<string> profiles)
    {
        foreach (var profile in profiles)
        {
            if (IsSameOrInside(profile, path)) return true;
            foreach (var secret in SecretFolders)
                if (IsSameOrInside(path, Path.Combine(profile, secret))) return true;
        }
        return false;
    }

    /// <summary>The profile as given, and where it leads if that differs.</summary>
    private static IReadOnlyList<string> ProfilePaths(string? userProfile)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(userProfile)) return list;

        var given = Normalize(userProfile!);
        if (given is null) return list;
        list.Add(given);

        var final = Directory.Exists(given) ? FinalPath(given) : null;
        if (final is not null && !string.Equals(final, given, StringComparison.OrdinalIgnoreCase))
            list.Add(final);
        return list;
    }

    private static bool IsDriveRoot(string path) =>
        string.Equals(Path.GetPathRoot(path), path, StringComparison.OrdinalIgnoreCase);

    private static string? Normalize(string path)
    {
        try
        {
            var full = Path.GetFullPath(path.Trim());
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // "C:\" trims to "C:", which GetFullPath would read as the current
            // folder on that drive.
            return trimmed.EndsWith(":", StringComparison.Ordinal) ? full : trimmed;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) return true;

        var prefix = folder.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            ? folder
            : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Where a folder leads once junctions and links are followed, or null
    /// when that cannot be found out.
    /// </summary>
    internal static string? FinalPath(string folder)
    {
        var name = folder.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + folder.Substring(2)
            : @"\\?\" + folder;
        using var handle = CreateFileW(name, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        var buffer = new StringBuilder(512);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)length + 1);
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (length == 0 || length >= buffer.Capacity) return null;

        var final = buffer.ToString();
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) final = @"\\" + final.Substring(8);
        else if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) final = final.Substring(4);
        return Normalize(final);
    }

    private const uint FileFlagBackupSemantics = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
}
