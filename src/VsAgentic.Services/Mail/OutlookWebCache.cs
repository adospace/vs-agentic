using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Reads emails out of new Outlook's local cache, so an email dragged out of
/// new Outlook can be attached without a sign-in. New Outlook is the Outlook
/// web app in WebView2; it keeps recent emails in IndexedDB under
/// <c>%LOCALAPPDATA%\Microsoft\Olk</c>, and the attachments it has fetched as
/// plain files next to it.
///
/// This is Outlook's internal format, not a documented one. The names used
/// here (databases <c>owa-offline-data-{mailbox}</c> and
/// <c>owa-attachment-data-{mailbox}</c>, stores <c>messageBodies</c> and
/// <c>attachments</c>, the fields of an Exchange <c>Message</c>) were found by
/// reading the cache. When Outlook changes them, emails stop being found and
/// the caller falls back to asking the user to save the email.
/// </summary>
public static class OutlookWebCache
{
    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Olk");

    /// <summary>
    /// Reads the emails with the given ids from the mailbox
    /// <paramref name="mailboxId"/> (the <c>sourceId</c> new Outlook puts in a
    /// drag). An email that is not in the cache comes back as null in its place.
    /// </summary>
    public static IReadOnlyList<MailDocument?> Read(string mailboxId, IReadOnlyList<string> itemIds, string? root = null,
        bool fullScan = false)
    {
        root ??= DefaultRoot;
        var indexedDb = Path.Combine(root, "EBWebView", "Default", "IndexedDB");
        var levelDb = Path.Combine(indexedDb, "https_outlook.office.com_0.indexeddb.leveldb");
        var blobs = Path.Combine(indexedDb, "https_outlook.office.com_0.indexeddb.blob");
        if (!Directory.Exists(levelDb)) return itemIds.Select(_ => (MailDocument?)null).ToList();

        var messages = ("owa-offline-data-" + mailboxId, "messageBodies");
        var attachments = ("owa-attachment-data-" + mailboxId, "attachments");

        // An attachment's id starts with the id of its email, so one scan
        // finds the emails and their attachments together.
        var db = ChromiumIndexedDb.Load(levelDb, Directory.Exists(blobs) ? blobs : null,
            new[] { messages, attachments }, itemIds.ToList(), fullScan);
        var attachmentFolder = Path.Combine(root, "Attachments", "ooa-" + mailboxId);

        var result = new List<MailDocument?>();
        foreach (var id in itemIds)
        {
            if (db.Get(messages.Item1, messages.Item2, id) is not Dictionary<string, object?> message)
            {
                result.Add(null);
                continue;
            }
            result.Add(ToDocument(message, attachmentId =>
            {
                if (db.Get(attachments.Item1, attachments.Item2, attachmentId) is not Dictionary<string, object?> cached)
                    return null;
                return FindAttachmentFile(attachmentFolder, Text(cached, "fileName"), Number(cached, "fileSize"));
            }));
        }
        return result;
    }

    /// <summary>Builds the document from a <c>messageBodies</c> record.</summary>
    public static MailDocument ToDocument(Dictionary<string, object?> message, Func<string, string?> findAttachment)
    {
        var doc = new MailDocument
        {
            Subject = Text(message, "Subject"),
            From = Address(Get(message, "From", "Mailbox") ?? Get(message, "Sender", "Mailbox")),
            To = Addresses(message, "ToRecipients"),
            Cc = Addresses(message, "CcRecipients"),
            Date = ParseDate(Text(message, "DateTimeSent")) ?? ParseDate(Text(message, "DateTimeReceived")),
        };

        var body = Get(message, "NormalizedBody") as Dictionary<string, object?>
            ?? Get(message, "UniqueBody") as Dictionary<string, object?>
            ?? Get(message, "Body") as Dictionary<string, object?>;
        var html = "";
        if (body is not null)
        {
            var value = Text(body, "Value");
            var isHtml = string.Equals(Text(body, "BodyType"), "HTML", StringComparison.OrdinalIgnoreCase);
            html = isHtml ? value : "";
            doc.Body = isHtml ? HtmlText.ToPlainText(value) : value;
        }

        if (Get(message, "Attachments") is List<object?> attachments)
        {
            var signature = MailDocument.SignaturePictures(html, doc.From);
            foreach (var item in attachments.OfType<Dictionary<string, object?>>())
            {
                var name = Text(item, "Name");
                var type = Text(item, "__type");
                var contentId = Text(item, "ContentId");
                var inBody = Get(item, "IsInline") is true
                    || (contentId.Length > 0 && html.IndexOf("cid:" + contentId, StringComparison.OrdinalIgnoreCase) >= 0);

                if (!type.StartsWith("FileAttachment", StringComparison.OrdinalIgnoreCase))
                {
                    doc.MissingAttachments.Add(name.Length > 0 ? name : "(attachment)");
                    continue;
                }

                var id = Text(Get(item, "AttachmentId") as Dictionary<string, object?>, "Id");
                var path = id.Length > 0 ? findAttachment(id) : null;
                if (inBody)
                {
                    // A picture in the body is kept when it is large enough to
                    // be content. One that is not cached is left out quietly:
                    // most are logos.
                    if (path is null || signature.Contains(contentId) || !MailDocument.KeepsBodyPicture(ReadHead(path))) continue;
                }
                if (path is null) doc.MissingAttachments.Add(name);
                else doc.Attachments.Add(new MailAttachmentFile(name.Length > 0 ? name : Path.GetFileName(path), null, path));
            }
        }

        return doc;
    }

    /// <summary>
    /// New Outlook keeps a fetched attachment as
    /// <c>Attachments\ooa-{mailbox}\{hash}\{file name}</c>. The hash is not
    /// derived from anything the cache records, so the file is found by name
    /// and size. Two emails can have attachments with the same name and size
    /// but different contents; then there is no telling which is this one,
    /// and none is taken: the attachment counts as missing, and the notice
    /// asks the user to save the email. Copies with the same contents are one.
    /// </summary>
    private static string? FindAttachmentFile(string folder, string fileName, long? size)
    {
        if (fileName.Length == 0 || !Directory.Exists(folder)) return null;
        try
        {
            var matches = new DirectoryInfo(folder).EnumerateFiles(fileName, SearchOption.AllDirectories)
                .Where(f => string.Equals(f.Name, fileName, StringComparison.OrdinalIgnoreCase))
                .Where(f => size is null || f.Length == size)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            if (matches.Count == 0) return null;
            if (matches.Count > 1 && matches.Select(f => ContentHash(f.FullName)).Distinct().Count() > 1) return null;
            return matches[0].FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string ContentHash(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return System.Convert.ToBase64String(sha.ComputeHash(stream));
    }

    private static byte[] ReadHead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[Math.Min(stream.Length, 64 * 1024)];
            var read = 0;
            while (read < head.Length)
            {
                var n = stream.Read(head, read, head.Length - read);
                if (n == 0) break;
                read += n;
            }
            return head;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<byte>();
        }
    }

    private static object? Get(Dictionary<string, object?>? map, params string[] path)
    {
        object? current = map;
        foreach (var name in path)
        {
            if (current is not Dictionary<string, object?> m || !m.TryGetValue(name, out current)) return null;
        }
        return current;
    }

    private static string Text(Dictionary<string, object?>? map, string name) =>
        Get(map, name) as string ?? "";

    private static long? Number(Dictionary<string, object?>? map, string name) =>
        Get(map, name) is double d ? (long)d : null;

    private static string Address(object? mailbox)
    {
        if (mailbox is not Dictionary<string, object?> m) return "";
        var name = Text(m, "Name");
        var email = Text(m, "EmailAddress");
        if (name.Length == 0 || string.Equals(name, email, StringComparison.OrdinalIgnoreCase)) return email;
        return email.Length == 0 ? name : $"{name} <{email}>";
    }

    private static string Addresses(Dictionary<string, object?> message, string field) =>
        Get(message, field) is List<object?> list
            ? string.Join(", ", list.Select(Address).Where(a => a.Length > 0))
            : "";

    private static DateTimeOffset? ParseDate(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
