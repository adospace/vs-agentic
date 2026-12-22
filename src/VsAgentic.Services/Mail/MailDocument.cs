using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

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
    /// read stays when it is at least 10 KB. Pictures in the sender's
    /// signature go whatever their size (<see cref="SignaturePictures"/>).
    /// </summary>
    public static bool KeepsBodyPicture(byte[] content, long? totalBytes = null)
    {
        if (ImageSize.TryRead(content, out var width, out var height))
            return width >= 300 && height >= 200;
        return (totalBytes ?? content.Length) >= 10 * 1024;
    }

    private static readonly Regex ContentIdReference = new(@"cid:([^""'\s>)\\}]+)", RegexOptions.IgnoreCase);
    private static readonly Regex EmailAddress = new(@"[^\s<>""']+@[^\s<>""']+");

    /// <summary>
    /// Text that starts the quoted part of a reply or a forward, in the HTML
    /// of Outlook, Gmail and others, and in the header lines Outlook writes
    /// above the quote in English and Slovenian.
    /// </summary>
    private static readonly Regex QuoteStart = new(
        @"divRplyFwdMsg|gmail_quote|<blockquote|-----Original|(?<!\p{L})(?:From|Od|Sent|Poslano):",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// The content ids of pictures that appear only in the sender's signature:
    /// a logo, a banner, a holiday greeting. A picture's size does not tell a
    /// banner from a screenshot, but its place does. The signature is taken
    /// to start where the body first gives the sender's own address and to
    /// end where the quoted part of a reply starts. Empty when the body does
    /// not give the address.
    /// </summary>
    /// <param name="markup">The body as HTML, or as RTF with the HTML inside.</param>
    /// <param name="sender">The sender, as "Name &lt;address&gt;" or an address.</param>
    public static HashSet<string> SignaturePictures(string? markup, string? sender)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var address = sender is null ? null : EmailAddress.Match(sender);
        if (string.IsNullOrEmpty(markup) || address is not { Success: true }) return result;

        var start = markup!.IndexOf(address.Value.Trim('<', '>'), StringComparison.OrdinalIgnoreCase);
        if (start < 0) return result;
        var quote = QuoteStart.Match(markup, start);
        var end = quote.Success ? quote.Index : markup.Length;

        var outside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in ContentIdReference.Matches(markup))
        {
            var id = match.Groups[1].Value;
            if (match.Index >= start && match.Index < end) result.Add(id);
            else outside.Add(id);
        }
        // A picture also shown outside the signature is content.
        result.ExceptWith(outside);
        return result;
    }

    /// <summary>
    /// The email as Markdown: subject, headers, the attachment names, then the
    /// body. The body is plain text, so it goes in as written.
    /// </summary>
    /// <param name="attachmentNames">
    /// The names the attachments were saved under, when they differ from
    /// their own (two attachments called image.png). Null when they were not
    /// saved, as for an email attached to another.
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
            AppendHeader(sb, "Attachments", string.Join(", ", names) + (attachmentNames is null ? " (not saved)" : " (files in the same folder as this one)"));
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
