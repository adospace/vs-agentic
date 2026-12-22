using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// An email travelling with a user message. The email is a Markdown file, and
/// its attachments and pictures are files in the same folder. All of it is one
/// attachment: an email thread can carry seventy pictures, which would bury the
/// input box as chips of their own. The message names only the email. The
/// email lists its files, and the CLI opens the ones it needs.
/// </summary>
public sealed class ChatMailAttachment : IChatAttachment
{
    private const int MaxListedFiles = 15;

    public ChatMailAttachment(string subject, string from, string path, IReadOnlyList<string> files)
    {
        DisplayName = string.IsNullOrWhiteSpace(subject) ? "(no subject)" : subject.Trim();
        From = from.Trim();
        SourcePath = path;
        Files = files;
    }

    /// <summary>The subject.</summary>
    public string DisplayName { get; }

    public string From { get; }

    /// <summary>The email as Markdown.</summary>
    public string SourcePath { get; }

    /// <summary>Full paths of the files saved with the email.</summary>
    public IReadOnlyList<string> Files { get; }

    /// <summary>How many files came with the email, for the chip. Empty when none did.</summary>
    public string FileCount => Files.Count switch
    {
        0 => "",
        1 => "1 file",
        _ => $"{Files.Count} files",
    };

    /// <summary>What the message says after the path of the email.</summary>
    public string PromptNote => Files.Count == 0 ? " (email)" : $" (email, {FileCount} in the same folder)";

    /// <summary>The subject, the sender and the files, for the tooltip.</summary>
    public string Details
    {
        get
        {
            var lines = new List<string> { DisplayName };
            if (From.Length > 0) lines.Add("From: " + From);
            if (Files.Count > 0) lines.Add("");
            lines.AddRange(Files.Take(MaxListedFiles).Select(f => Path.GetFileName(f)));
            if (Files.Count > MaxListedFiles) lines.Add($"and {Files.Count - MaxListedFiles} more");
            return string.Join(Environment.NewLine, lines);
        }
    }
}
