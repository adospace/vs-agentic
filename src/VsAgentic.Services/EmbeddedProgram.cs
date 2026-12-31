using System.IO.Compression;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;

namespace VsAgentic.Services;

/// <summary>
/// A helper program that ships inside an assembly as a zip of its bin folder,
/// so VSIX packaging cannot lose any of it.
/// </summary>
public static class EmbeddedProgram
{
    private const string MarkerFileName = ".extracted";

    /// <summary>
    /// Path of the program, extracted on first use.
    /// </summary>
    /// <remarks>
    /// Each content goes to its own folder under %LOCALAPPDATA%\VsAgentic\helpers,
    /// so two instances with different extension versions do not fight over the
    /// same files (a running program locks them), and a running program does not
    /// block an update of the extension. A marker file confirms a complete
    /// extraction.
    /// </remarks>
    public static string Extract(Assembly assembly, string resourceName, string programFileName, ILogger? logger)
    {
        var helpersRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VsAgentic", "helpers");

        byte[] zipBytes;
        using (var src = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{resourceName}' not found in {assembly.FullName}"))
        using (var ms = new MemoryStream())
        {
            src.CopyTo(ms);
            zipBytes = ms.ToArray();
        }

        string expectedHash;
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var bytes = sha.ComputeHash(zipBytes);
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            expectedHash = sb.ToString();
        }

        var directory = Path.Combine(helpersRoot, expectedHash.Substring(0, 16));
        var programPath = Path.Combine(directory, programFileName);
        var markerPath = Path.Combine(directory, MarkerFileName);

        if (File.Exists(markerPath) && File.Exists(programPath))
            return programPath;

        Directory.CreateDirectory(directory);
        using (var zipStream = new MemoryStream(zipBytes, writable: false))
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // skip directory entries
                var destPath = Path.Combine(directory, entry.FullName);
                var destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                using var entryStream = entry.Open();
                using var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
                entryStream.CopyTo(fs);
            }
        }
        File.WriteAllText(markerPath, expectedHash);
        logger?.LogInformation("Extracted {Program} to {Path} (hash {Hash})",
            programFileName, programPath, expectedHash.Substring(0, 12));

        return programPath;
    }
}
