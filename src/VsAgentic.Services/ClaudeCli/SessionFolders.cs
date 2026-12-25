using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>
/// Finds the folder a CLI session worked in when it wrote a file link. Claude
/// can leave the folder it was started in, and then writes paths relative to
/// the new one. Every line of the CLI's transcript carries the folder of that
/// moment in <c>cwd</c>.
/// </summary>
public static class SessionFolders
{
    /// <summary>
    /// The folders of the replies that contain <paramref name="linkPath"/>, the
    /// newest reply first and each folder once. Empty when the session has no
    /// transcript, the path is absolute or no reply contains it. Reads the
    /// whole transcript, so call it off the UI thread.
    /// </summary>
    public static IReadOnlyList<string> ForLink(string? sessionId, string linkPath) =>
        ForLink(sessionId, linkPath, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects"));

    internal static IReadOnlyList<string> ForLink(string? sessionId, string linkPath, string projectsRoot)
    {
        var folders = new List<string>();
        try
        {
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(linkPath)) return folders;
            if (Path.IsPathRooted(linkPath)) return folders;
            if (FindTranscript(sessionId!.Trim(), projectsRoot) is not { } file) return folders;

            var wanted = Normalize(linkPath);

            // The CLI can be writing to the file at this moment.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                // Cheap checks first: most of a transcript is tool output.
                if (line.IndexOf("\"assistant\"", StringComparison.Ordinal) < 0
                    || line.IndexOf("\"text\"", StringComparison.Ordinal) < 0)
                    continue;

                if (FolderOfReply(line, wanted) is not { } folder) continue;

                // Kept in order of the last use, so the newest ends up last.
                folders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
                folders.Add(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Without the transcript the link stays "not found", as before.
        }

        folders.Reverse();
        return folders;
    }

    /// <summary>
    /// Transcripts lie in one folder per start folder, whose name is an encoded
    /// form of the path. The encoding is not documented, so every folder is
    /// tried.
    /// </summary>
    private static string? FindTranscript(string sessionId, string projectsRoot)
    {
        if (!Directory.Exists(projectsRoot)) return null;

        foreach (var folder in Directory.EnumerateDirectories(projectsRoot))
        {
            var file = Path.Combine(folder, sessionId + ".jsonl");
            if (File.Exists(file)) return file;
        }
        return null;
    }

    private static string? FolderOfReply(string line, string wanted)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                || type.GetString() != "assistant"
                || !root.TryGetProperty("cwd", out var cwd) || cwd.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                return null;

            var folder = cwd.GetString();
            if (string.IsNullOrWhiteSpace(folder)) return null;

            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object
                    && block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                    && Normalize(text.GetString()!).IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                    return folder;
            }
        }
        catch (JsonException)
        {
            // A torn last line, when the CLI is in the middle of a write.
        }
        return null;
    }

    /// <summary>
    /// One form for the path of a click and the text of the reply: a link can
    /// be written with either slash and with percent-encoded characters.
    /// </summary>
    private static string Normalize(string text) => Uri.UnescapeDataString(text).Replace('\\', '/');
}
