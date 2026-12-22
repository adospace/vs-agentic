using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VsAgentic.Services.Abstractions;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Turns an email into one attachment for the chat: the email as Markdown, and
/// each of its attachments as the file it is. They go into a fresh folder under
/// <c>%TEMP%\VsAgentic\mail</c>, so the CLI can read them like any other file.
/// Folders older than a week are removed when Visual Studio starts and when
/// an email is exported.
/// </summary>
public static class MailExport
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);

    public static string DefaultRoot => Path.Combine(Path.GetTempPath(), "VsAgentic", "mail");

    /// <summary>True for the file types this class converts.</summary>
    public static bool IsMailFile(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".msg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".eml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads an .msg or .eml file and writes it out. Throws
    /// <see cref="InvalidDataException"/> when the file is not an email,
    /// including the web page new Outlook writes when an email is dragged out
    /// of it.
    /// </summary>
    public static ChatMailAttachment FromFile(string path, string? root = null)
    {
        MailDocument doc;
        if (Path.GetExtension(path).Equals(".msg", StringComparison.OrdinalIgnoreCase))
        {
            doc = MsgFile.Read(path);
        }
        else
        {
            if (MimeFile.IsWebPage(path))
                throw new InvalidDataException("The file is a web page, not an email.");
            doc = MimeFile.Read(path);
        }
        return Write(doc, root);
    }

    /// <summary>Writes the email and its attachments into one new folder.</summary>
    public static ChatMailAttachment Write(MailDocument doc, string? root = null)
    {
        var folder = NewFolder(root);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var title = string.IsNullOrWhiteSpace(doc.Subject) ? "email" : doc.Subject;
        var mailPath = UniquePath(folder, SafeName(title, "email") + ".md", used);

        var files = new List<string>();
        foreach (var attachment in doc.Attachments)
        {
            var target = UniquePath(folder, SafeName(attachment.FileName, "attachment"), used);
            if (attachment.Content is not null) File.WriteAllBytes(target, attachment.Content);
            else if (attachment.ExistingPath is not null) File.Copy(attachment.ExistingPath, target, overwrite: false);
            else continue;
            files.Add(target);
        }

        File.WriteAllText(mailPath, doc.ToMarkdown(files.Select(Path.GetFileName).ToList()), new UTF8Encoding(false));
        return new ChatMailAttachment(doc.Subject, doc.From, doc.Date, mailPath, files);
    }

    /// <summary>
    /// A new empty folder under <paramref name="root"/>, removed with the
    /// rest after a week. Also used for files dropped out of Outlook; those
    /// pass <paramref name="create"/> false and create it once they have a
    /// file to save, so a drop that saves nothing leaves no folder.
    /// </summary>
    public static string NewFolder(string? root = null, bool create = true)
    {
        root ??= DefaultRoot;
        CleanUpInBackground(root);
        var folder = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        if (create) Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>A file name Windows accepts, short enough for the path.</summary>
    public static string SafeName(string name, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (clean.Length == 0) clean = fallback;
        if (clean.Length > 80)
        {
            var extension = Path.GetExtension(clean);
            if (extension.Length > 10) extension = "";
            clean = clean.Substring(0, 80 - extension.Length).TrimEnd(' ', '.') + extension;
        }
        return clean;
    }

    private static string UniquePath(string folder, string name, HashSet<string> used)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        var candidate = name;
        for (var i = 2; !used.Add(candidate); i++) candidate = $"{stem} ({i}){extension}";
        return Path.Combine(folder, candidate);
    }

    private static long _lastCleanUpTicks;

    /// <summary>
    /// Removes folders older than a week, off the caller's thread: a drop
    /// calls <see cref="NewFolder"/> on the UI thread, and a recursive delete
    /// can take a while. Runs at most once an hour. The host also calls it
    /// once at start, so old mail does not wait for the next export.
    /// </summary>
    public static void CleanUpInBackground(string? root = null)
    {
        root ??= DefaultRoot;
        var now = DateTime.UtcNow.Ticks;
        var last = Interlocked.Read(ref _lastCleanUpTicks);
        if (now - last < TimeSpan.TicksPerHour) return;
        if (Interlocked.CompareExchange(ref _lastCleanUpTicks, now, last) != last) return;
        _ = Task.Run(() => RemoveOld(root));
    }

    private static void RemoveOld(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
            {
                if (DateTime.UtcNow - dir.CreationTimeUtc < KeepFor) continue;
                try { dir.Delete(recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
