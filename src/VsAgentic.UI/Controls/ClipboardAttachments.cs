using System.Windows;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Mail;

namespace VsAgentic.UI.Controls;

/// <summary>
/// Decides which of the formats the clipboard is holding becomes an attachment.
/// Reading a path or a bitmap is <see cref="AttachmentReader"/>'s job; this
/// class only knows what the user meant by pressing Ctrl+V.
/// </summary>
public static class ClipboardAttachments
{
    /// <summary>
    /// Reads everything on the clipboard that can travel with a message, in the
    /// order it was copied. Images come back decoded, so they can go inline;
    /// everything else comes back as a path for the CLI to open itself. Empty
    /// when there is nothing to attach.
    ///
    /// Handles a bitmap (a screenshot, or a copy out of an image editor) as well
    /// as anything copied in File Explorer, one file or a whole selection.
    /// </summary>
    /// <summary>
    /// True when the clipboard holds emails: copied out of either Outlook, or
    /// .msg/.eml files copied in File Explorer. They need converting, which
    /// <see cref="MailAttachments"/> does off the UI thread. Classic Outlook's
    /// files are saved here, while the clipboard still holds them.
    /// </summary>
    public static bool TryReadMail(out IReadOnlyList<string> paths, out OutlookTransfer? transfer)
    {
        paths = Array.Empty<string>();
        transfer = null;
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null) return false;

            if (OutlookTransfer.CanRead(data))
            {
                var read = OutlookTransfer.Read(data, MailExport.NewFolder(create: false));
                if (read.IsEmpty) return false;
                transfer = read;
                paths = read.Files;
                return true;
            }

            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                if (MailAttachments.HasMailFile(files))
                {
                    paths = files;
                    return true;
                }
            }
        }
        catch
        {
            // As in TryRead: a clipboard failure means nothing to paste.
        }
        return false;
    }

    public static IReadOnlyList<IChatAttachment> TryRead()
    {
        try
        {
            // Files come first and win over text: copying them in Explorer is
            // deliberate, and the text some apps publish next to them is the
            // path we are attaching anyway.
            if (Clipboard.ContainsFileDropList())
            {
                var attachments = AttachmentReader.FromPaths(Clipboard.GetFileDropList().Cast<string?>());
                if (attachments.Count > 0) return attachments;
            }

            // A bitmap loses to text. Excel, Word and some browsers publish a
            // picture of the selection next to the text they copy, and taking
            // the picture would paste an image of the cells the user meant to
            // paste as text. A screenshot carries no text format, so it still
            // attaches.
            if (!Clipboard.ContainsText() && Clipboard.ContainsImage())
            {
                var source = Clipboard.GetImage();
                if (source is not null)
                    return new IChatAttachment[] { AttachmentReader.FromBitmap(source) };
            }
        }
        catch
        {
            // The clipboard is shared with every other process on the machine and
            // can fail for reasons that have nothing to do with us. Pasting
            // nothing is the right answer.
        }

        return Array.Empty<IChatAttachment>();
    }
}
