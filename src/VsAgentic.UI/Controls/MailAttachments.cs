using System.IO;
using System.Runtime.InteropServices;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Mail;
using VsAgentic.Services.Services;

namespace VsAgentic.UI.Controls;

/// <summary>
/// Turns emails into files the chat can attach: .msg and .eml files from
/// disk or from classic Outlook, and emails new Outlook named, which are read
/// from its local cache. Everything else passes through unchanged. Runs off
/// the UI thread; reading new Outlook's cache takes about half a second.
/// </summary>
public static class MailAttachments
{
    public sealed class Result
    {
        /// <summary>
        /// Paths to attach, in the order they were given. A converted email is
        /// here with the path of its Markdown file.
        /// </summary>
        public List<string> Paths { get; } = new();

        /// <summary>The converted emails, by the path that stands for them in <see cref="Paths"/>.</summary>
        private readonly Dictionary<string, ChatMailAttachment> _emails = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(ChatMailAttachment email)
        {
            Paths.Add(email.SourcePath);
            _emails[email.SourcePath] = email;
        }

        /// <summary>
        /// What to attach: one attachment per email, whatever it carries, and
        /// the other paths as <see cref="AttachmentReader"/> reads them.
        /// Decodes images, so it reads the files.
        /// </summary>
        public IEnumerable<IChatAttachment> ReadAttachments() =>
            AttachmentReader.FromPaths(Paths).Select(a =>
                a.SourcePath is { } path && _emails.TryGetValue(path, out var email) ? email : a);

        /// <summary>
        /// Short notes for the chat about what could not be attached, in
        /// markdown. Subjects and file names in them are escaped.
        /// </summary>
        public List<string> Notices { get; } = new();
    }

    /// <summary>True when any of the paths is an email file that needs converting.</summary>
    public static bool HasMailFile(IEnumerable<string?> paths) =>
        paths.Any(p => !string.IsNullOrEmpty(p) && MailExport.IsMailFile(p!));

    public static Task<Result> ConvertAsync(IEnumerable<string?> paths, OutlookTransfer? transfer = null)
    {
        var list = paths.Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
        return Task.Run(() => Convert(list, transfer));
    }

    public static Result Convert(IReadOnlyList<string> paths, OutlookTransfer? transfer)
    {
        var result = new Result();
        foreach (var path in paths)
        {
            if (!MailExport.IsMailFile(path))
            {
                result.Paths.Add(path);
                continue;
            }
            try
            {
                result.Add(MailExport.FromFile(path));
            }
            catch (InvalidDataException) when (MimeFile.IsWebPage(path))
            {
                result.Notices.Add($"_{MarkdownText.Escape(Path.GetFileName(path))} is a copy of the Outlook web page, not the email, so it was not attached. "
                    + "Drag the email from new Outlook straight into the chat, or save it there with ⋯ → Save as → Save as EML._");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Not readable as an email: attach the file as it is, and the
                // agent can still try to open it. Any failure counts, since a
                // malformed file can throw anything from the parsers; one bad
                // email must not lose the other files of the same drop.
                result.Paths.Add(path);
            }
        }

        if (transfer is { MailboxId: not null, Emails.Count: > 0 })
            AddCachedEmails(transfer, result);

        return result;
    }

    private static void AddCachedEmails(OutlookTransfer transfer, Result result)
    {
        IReadOnlyList<MailDocument?> docs;
        try
        {
            docs = OutlookWebCache.Read(transfer.MailboxId!, transfer.Emails.Select(e => e.Id).ToList());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The cache format is not documented and can change with an
            // Outlook update, so a read can fail in any way. Then every email
            // counts as missing and the notice says how to save it instead.
            docs = transfer.Emails.Select(_ => (MailDocument?)null).ToList();
        }

        for (var i = 0; i < transfer.Emails.Count; i++)
        {
            var doc = i < docs.Count ? docs[i] : null;
            if (doc is not null)
            {
                try
                {
                    result.Add(MailExport.Write(doc));
                    continue;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
            var subject = transfer.Emails[i].Subject;
            var name = string.IsNullOrWhiteSpace(subject) ? "The email" : $"The email \"{MarkdownText.Escape(subject)}\"";
            result.Notices.Add($"_{name} is not stored on this computer by new Outlook, so it was not attached. "
                + "Save it in Outlook with ⋯ → Save as → Save as EML, then drag the file into the chat._");
        }
    }
}
