using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Reads an Outlook .msg file: a compound file whose streams hold the MAPI
/// properties of the message, its recipients and its attachments
/// ([MS-OXMSG]). Windows opens compound files itself (StgOpenStorage), so no
/// library is needed.
/// </summary>
public static class MsgFile
{
    // Property ids. A stream is named __substg1.0_ + id + type, in hex.
    private const int Subject = 0x0037;
    private const int SentRepresentingName = 0x0042;
    private const int SenderName = 0x0C1A;
    private const int SenderEmail = 0x0C1F;
    private const int SenderSmtp = 0x5D01;
    private const int SentRepresentingSmtp = 0x5D02;
    private const int DisplayTo = 0x0E04;
    private const int DisplayCc = 0x0E03;
    private const int Body = 0x1000;
    private const int Html = 0x1013;
    private const int RtfCompressed = 0x1009;
    private const int ClientSubmitTime = 0x0039;
    private const int DeliveryTime = 0x0E06;
    private const int RecipientType = 0x0C15;
    private const int DisplayName = 0x3001;
    private const int EmailAddress = 0x3003;
    private const int SmtpAddress = 0x39FE;
    private const int AttachData = 0x3701;
    private const int AttachFileName = 0x3704;
    private const int AttachLongFileName = 0x3707;
    private const int AttachContentId = 0x3712;
    private const int AttachmentHidden = 0x7FFE;

    private const uint StgmRead = 0x0;
    private const uint StgmShareDenyWrite = 0x20;
    private const uint StgmShareExclusive = 0x10;

    public static MailDocument Read(string path)
    {
        var hr = StgOpenStorage(path, null, StgmRead | StgmShareDenyWrite, IntPtr.Zero, 0, out var storage);
        if (hr != 0 || storage is null)
            throw new InvalidDataException($"Not an Outlook message file (0x{hr:X8}).");
        try { return Read(storage, topLevel: true, depth: 0); }
        finally { Marshal.ReleaseComObject(storage); }
    }

    private static MailDocument Read(IMsgStorage storage, bool topLevel, int depth)
    {
        var elements = Elements(storage);
        var fixedProps = ReadFixedProperties(storage, elements, topLevel ? 32 : 24);

        var doc = new MailDocument { Subject = String(storage, elements, Subject) ?? "" };

        var fromName = String(storage, elements, SentRepresentingName) ?? String(storage, elements, SenderName) ?? "";
        var fromEmail = String(storage, elements, SentRepresentingSmtp) ?? String(storage, elements, SenderSmtp)
            ?? SmtpOnly(String(storage, elements, SenderEmail)) ?? "";
        doc.From = NameAndAddress(fromName, fromEmail);

        var to = new List<string>();
        var cc = new List<string>();
        foreach (var name in elements.Where(e => e.StartsWith("__recip_version1.0_", StringComparison.OrdinalIgnoreCase)))
        {
            var recipient = OpenStorage(storage, name);
            if (recipient is null) continue;
            try
            {
                var re = Elements(recipient);
                var props = ReadFixedProperties(recipient, re, 8);
                var address = NameAndAddress(String(recipient, re, DisplayName) ?? "",
                    String(recipient, re, SmtpAddress) ?? SmtpOnly(String(recipient, re, EmailAddress)) ?? "");
                if (address.Length == 0) continue;
                var type = props.TryGetValue(RecipientType, out var t) ? BitConverter.ToInt32(t, 0) : 1;
                if (type == 1) to.Add(address);
                else if (type == 2) cc.Add(address);
            }
            finally { Marshal.ReleaseComObject(recipient); }
        }
        doc.To = to.Count > 0 ? string.Join(", ", to) : String(storage, elements, DisplayTo) ?? "";
        doc.Cc = cc.Count > 0 ? string.Join(", ", cc) : String(storage, elements, DisplayCc) ?? "";

        var time = fixedProps.TryGetValue(ClientSubmitTime, out var submit) ? submit
            : fixedProps.TryGetValue(DeliveryTime, out var delivery) ? delivery : null;
        if (time is not null)
        {
            var fileTime = BitConverter.ToInt64(time, 0);
            if (fileTime > 0) doc.Date = new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)).ToLocalTime();
        }

        var html = HtmlBody(storage, elements);
        var text = String(storage, elements, Body);
        doc.Body = !string.IsNullOrWhiteSpace(text) ? text! : html is null ? "" : HtmlText.ToPlainText(html);

        // Where the pictures sit: in the HTML, or in the RTF that wraps it
        // when Outlook kept only that.
        var signature = MailDocument.SignaturePictures(html ?? RtfBody(storage, elements), fromEmail);

        foreach (var name in elements.Where(e => e.StartsWith("__attach_version1.0_", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e, StringComparer.Ordinal))
        {
            var attachment = OpenStorage(storage, name);
            if (attachment is null) continue;
            try { ReadAttachment(attachment, doc, depth, signature); }
            finally { Marshal.ReleaseComObject(attachment); }
        }

        return doc;
    }

    private static void ReadAttachment(IMsgStorage attachment, MailDocument doc, int depth, HashSet<string> signature)
    {
        var elements = Elements(attachment);
        var props = ReadFixedProperties(attachment, elements, 8);
        var fileName = String(attachment, elements, AttachLongFileName)
            ?? String(attachment, elements, AttachFileName)
            ?? String(attachment, elements, DisplayName)
            ?? "attachment";

        // A picture in the body has a content id, and is often hidden. The
        // id alone counts, as the HTML that would show it is not always kept.
        var hidden = props.TryGetValue(AttachmentHidden, out var flag) && flag[0] != 0;
        var contentId = String(attachment, elements, AttachContentId) ?? "";
        var inBody = hidden || contentId.Length > 0;

        var data = Binary(attachment, elements, AttachData);
        if (data is not null)
        {
            var keep = !inBody || (!signature.Contains(contentId) && MailDocument.KeepsBodyPicture(data));
            if (keep) doc.Attachments.Add(new MailAttachmentFile(fileName, data));
            return;
        }

        // An attached email is a storage of its own.
        var embeddedName = StreamName(AttachData, 0x000D);
        if (depth < 3 && elements.Contains(embeddedName))
        {
            var embedded = OpenStorage(attachment, embeddedName);
            if (embedded is not null)
            {
                try
                {
                    var inner = Read(embedded, topLevel: false, depth + 1);
                    var title = string.IsNullOrWhiteSpace(inner.Subject) ? fileName : inner.Subject;
                    doc.Attachments.Add(new MailAttachmentFile(title + ".md", Encoding.UTF8.GetBytes(inner.ToMarkdown())));
                    return;
                }
                finally { Marshal.ReleaseComObject(embedded); }
            }
        }

        doc.MissingAttachments.Add(fileName);
    }

    private static string? HtmlBody(IMsgStorage storage, HashSet<string> elements)
    {
        var bytes = Binary(storage, elements, Html);
        if (bytes is not null) return DecodeHtml(bytes);
        return String(storage, elements, Html);
    }

    /// <summary>
    /// The compressed RTF body as text. Only searched for addresses and
    /// content ids, which are ASCII, so the code page does not matter.
    /// </summary>
    private static string? RtfBody(IMsgStorage storage, HashSet<string> elements)
    {
        var bytes = Binary(storage, elements, RtfCompressed);
        if (bytes is null) return null;
        try
        {
            var rtf = CompressedRtf.Decompress(bytes);
            return Encoding.GetEncoding(28591).GetString(rtf);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>HTML bodies are bytes in the charset the HTML declares; UTF-8 when it says nothing.</summary>
    internal static string DecodeHtml(byte[] bytes)
    {
        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
        var match = System.Text.RegularExpressions.Regex.Match(head, @"charset\s*=\s*[""']?([\w\-]+)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var encoding = Encoding.UTF8;
        if (match.Success)
        {
            try { encoding = Encoding.GetEncoding(match.Groups[1].Value); }
            catch (ArgumentException) { }
        }
        return encoding.GetString(bytes);
    }

    private static string NameAndAddress(string name, string email)
    {
        name = name.Trim();
        email = email.Trim();
        if (name.Length == 0 || string.Equals(name, email, StringComparison.OrdinalIgnoreCase)) return email;
        return email.Length == 0 ? name : $"{name} <{email}>";
    }

    /// <summary>Exchange addresses (/O=...) mean nothing outside the organization.</summary>
    private static string? SmtpOnly(string? address) =>
        address is not null && address.Contains("@") && !address.StartsWith("/", StringComparison.Ordinal) ? address : null;

    private static string StreamName(int id, int type) => $"__substg1.0_{id:X4}{type:X4}";

    private static string? String(IMsgStorage storage, HashSet<string> elements, int id)
    {
        var unicode = StreamName(id, 0x001F);
        if (elements.Contains(unicode))
        {
            var bytes = ReadStream(storage, unicode);
            return bytes is null ? null : Encoding.Unicode.GetString(bytes).TrimEnd('\0');
        }
        var ansi = StreamName(id, 0x001E);
        if (elements.Contains(ansi))
        {
            var bytes = ReadStream(storage, ansi);
            return bytes is null ? null : Encoding.Default.GetString(bytes).TrimEnd('\0');
        }
        return null;
    }

    private static byte[]? Binary(IMsgStorage storage, HashSet<string> elements, int id)
    {
        var name = StreamName(id, 0x0102);
        return elements.Contains(name) ? ReadStream(storage, name) : null;
    }

    /// <summary>
    /// Fixed-size properties (numbers, booleans, times) share one stream:
    /// a header, then 16 bytes each: the tag, flags, and eight bytes of value.
    /// </summary>
    private static Dictionary<int, byte[]> ReadFixedProperties(IMsgStorage storage, HashSet<string> elements, int headerSize)
    {
        var result = new Dictionary<int, byte[]>();
        const string name = "__properties_version1.0";
        if (!elements.Contains(name)) return result;
        var data = ReadStream(storage, name);
        if (data is null) return result;
        for (var pos = headerSize; pos + 16 <= data.Length; pos += 16)
        {
            var tag = BitConverter.ToUInt32(data, pos);
            var value = new byte[8];
            Buffer.BlockCopy(data, pos + 8, value, 0, 8);
            result[(int)(tag >> 16)] = value;
        }
        return result;
    }

    private static HashSet<string> Elements(IMsgStorage storage)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (storage.EnumElements(0, IntPtr.Zero, 0, out var enumerator) != 0 || enumerator is null) return names;
        try
        {
            var item = new System.Runtime.InteropServices.ComTypes.STATSTG[1];
            while (enumerator.Next(1, item, out var fetched) == 0 && fetched == 1)
            {
                if (item[0].pwcsName is { } n) names.Add(n);
            }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
        return names;
    }

    private static IMsgStorage? OpenStorage(IMsgStorage parent, string name) =>
        parent.OpenStorage(name, null, StgmRead | StgmShareExclusive, IntPtr.Zero, 0, out var child) == 0 ? child : null;

    private static byte[]? ReadStream(IMsgStorage storage, string name)
    {
        if (storage.OpenStream(name, IntPtr.Zero, StgmRead | StgmShareExclusive, 0, out var stream) != 0 || stream is null)
            return null;
        try
        {
            stream.Stat(out var stat, 1); // STATFLAG_NONAME
            var size = (int)Math.Min(stat.cbSize, 512L * 1024 * 1024);
            var data = new byte[size];
            var readPtr = Marshal.AllocHGlobal(4);
            try
            {
                var total = 0;
                while (total < size)
                {
                    var chunk = new byte[Math.Min(65536, size - total)];
                    stream.Read(chunk, chunk.Length, readPtr);
                    var n = Marshal.ReadInt32(readPtr);
                    if (n <= 0) break;
                    Buffer.BlockCopy(chunk, 0, data, total, n);
                    total += n;
                }
                if (total == size) return data;
                var shorter = new byte[total];
                Buffer.BlockCopy(data, 0, shorter, 0, total);
                return shorter;
            }
            finally { Marshal.FreeHGlobal(readPtr); }
        }
        finally { Marshal.ReleaseComObject(stream); }
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int StgOpenStorage(string pwcsName, IMsgStorage? pstgPriority, uint grfMode,
        IntPtr snbExclude, uint reserved, out IMsgStorage? ppstgOpen);

    [ComImport, Guid("0000000B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMsgStorage
    {
        [PreserveSig] int CreateStream();
        [PreserveSig] int OpenStream([MarshalAs(UnmanagedType.LPWStr)] string pwcsName, IntPtr reserved1, uint grfMode, uint reserved2, out IStream? ppstm);
        [PreserveSig] int CreateStorage();
        [PreserveSig] int OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string pwcsName, IMsgStorage? pstgPriority, uint grfMode, IntPtr snbExclude, uint reserved, out IMsgStorage? ppstg);
        [PreserveSig] int CopyTo();
        [PreserveSig] int MoveElementTo();
        [PreserveSig] int Commit();
        [PreserveSig] int Revert();
        [PreserveSig] int EnumElements(uint reserved1, IntPtr reserved2, uint reserved3, out IEnumStatStg? ppenum);
    }

    [ComImport, Guid("0000000D-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumStatStg
    {
        [PreserveSig] int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] System.Runtime.InteropServices.ComTypes.STATSTG[] rgelt, out uint pceltFetched);
    }
}
