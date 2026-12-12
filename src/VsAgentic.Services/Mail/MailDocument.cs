using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace VsAgentic.Services.Mail;

/// <summary>An email as it goes to the chat: headers, body text and attachments.</summary>
public sealed class MailDocument
{
    public string Subject { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Cc { get; set; } = "";
    public DateTimeOffset? Date { get; set; }

    /// <summary>The body as plain text.</summary>
    public string Body { get; set; } = "";

    public List<MailAttachmentFile> Attachments { get; } = new();

    /// <summary>
    /// Attachments the email has but that could not be read, by name: not in
    /// new Outlook's local cache, or an attached email or a cloud link.
    /// </summary>
    public List<string> MissingAttachments { get; } = new();

    /// <summary>
    /// Whether a picture in the body of an email is worth attaching. A
    /// screenshot pasted into an email is often what the email is about, so
    /// it stays; logos, signature icons, banners and tracking pixels go, since
    /// each picture costs the model as much as a screenshot. The test is the
    /// size in pixels: at least 300 by 200. A picture whose size cannot be
    /// read stays when it is at least 10 KB.
    /// </summary>
    public static bool KeepsBodyPicture(byte[] content, long? totalBytes = null)
    {
        if (ImageSize.TryRead(content, out var width, out var height))
            return width >= 300 && height >= 200;
        return (totalBytes ?? content.Length) >= 10 * 1024;
    }

    /// <summary>
    /// The email as Markdown: subject, headers, the attachment names, then the
    /// body. The body is plain text, so it goes in as written.
    /// </summary>
    /// <param name="attachmentNames">
    /// The names the attachments were saved under, when they differ from
    /// their own (two attachments called image.png).
    /// </param>
    public string ToMarkdown(IReadOnlyList<string>? attachmentNames = null)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(string.IsNullOrWhiteSpace(Subject) ? "(no subject)" : Subject.Trim());
        sb.AppendLine();
        AppendHeader(sb, "From", From);
        AppendHeader(sb, "To", To);
        AppendHeader(sb, "Cc", Cc);
        if (Date is { } date)
            AppendHeader(sb, "Date", date.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture));
        var names = attachmentNames ?? Attachments.Select(a => a.FileName).ToList();
        if (names.Count > 0)
            AppendHeader(sb, "Attachments", string.Join(", ", names) + " (attached as separate files)");
        if (MissingAttachments.Count > 0)
            AppendHeader(sb, "Not included", string.Join(", ", MissingAttachments));
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine(Body.Trim());
        return sb.ToString();
    }

    private static void AppendHeader(StringBuilder sb, string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        sb.Append("**").Append(name).Append(":** ").Append(value.Trim()).AppendLine("  ");
    }
}

/// <summary>An attachment of an email: either its bytes, or a file it already is on disk.</summary>
public sealed class MailAttachmentFile
{
    public MailAttachmentFile(string fileName, byte[]? content, string? existingPath = null)
    {
        FileName = fileName;
        Content = content;
        ExistingPath = existingPath;
    }

    public string FileName { get; }
    public byte[]? Content { get; }

    /// <summary>Set when the attachment is a file already, as in new Outlook's cache.</summary>
    public string? ExistingPath { get; }
}
