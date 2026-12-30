using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Reads an .eml file (RFC 5322 with MIME). Enough for what mail programs
/// save: headers with encoded words, multipart bodies, base64 and
/// quoted-printable parts, file names in either RFC 2047 or RFC 2231 form,
/// and attached emails.
/// </summary>
public static class MimeFile
{
    public static MailDocument Read(string path) => Read(File.ReadAllBytes(path));

    /// <summary>
    /// True when the file is not an email at all but a web page, which is
    /// what new Outlook writes when an email is dragged out of it.
    /// </summary>
    public static bool IsWebPage(string path)
    {
        using var stream = File.OpenRead(path);
        var head = new byte[512];
        var n = stream.Read(head, 0, head.Length);
        var text = Encoding.ASCII.GetString(head, 0, n).TrimStart('﻿', ' ', '\r', '\n', '\t');
        return text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
    }

    public static MailDocument Read(byte[] data, int depth = 0)
    {
        var root = Part.Parse(data, 0, data.Length);
        var doc = new MailDocument
        {
            Subject = DecodeHeader(root.Header("Subject")),
            From = DecodeHeader(root.Header("From")),
            To = DecodeHeader(root.Header("To")),
            Cc = DecodeHeader(root.Header("Cc")),
        };
        if (TryParseDate(root.Header("Date"), out var date)) doc.Date = date;

        string? text = null;
        string? html = null;
        var files = new List<Part>();
        Collect(root, ref text, ref html, files);

        doc.Body = !string.IsNullOrWhiteSpace(text) ? text! : html is null ? "" : HtmlText.ToPlainText(html);
        var signature = MailDocument.SignaturePictures(html, doc.From);

        foreach (var part in files)
        {
            var contentId = part.Header("Content-ID").Trim().Trim('<', '>');
            var inBody = !part.IsAttachmentDisposition && contentId.Length > 0
                && html?.IndexOf("cid:" + contentId, StringComparison.OrdinalIgnoreCase) >= 0;

            var name = part.FileName;
            if (part.MediaType == "message/rfc822" && depth < 3)
            {
                var inner = Read(part.DecodedBody(), depth + 1);
                var title = !string.IsNullOrWhiteSpace(inner.Subject) ? inner.Subject : name ?? "attached email";
                doc.Attachments.Add(new MailAttachmentFile(title + ".md", Encoding.UTF8.GetBytes(inner.ToMarkdown())));
                continue;
            }
            var content = part.DecodedBody();
            if (!inBody || (!signature.Contains(contentId) && MailDocument.KeepsBodyPicture(content)))
                doc.Attachments.Add(new MailAttachmentFile(name ?? DefaultName(part.MediaType), content));
        }

        return doc;
    }

    /// <summary>
    /// Walks the part tree. The first plain-text and the first HTML part that
    /// are not attachments are the body; a multipart/alternative offers both.
    /// Everything else that has content is a file.
    /// </summary>
    private static void Collect(Part part, ref string? text, ref string? html, List<Part> files)
    {
        if (part.MediaType.StartsWith("multipart/", StringComparison.Ordinal))
        {
            foreach (var child in part.Children) Collect(child, ref text, ref html, files);
            return;
        }

        var isBody = !part.IsAttachmentDisposition && part.FileName is null;
        if (isBody && part.MediaType == "text/plain" && text is null) { text = part.DecodedText(); return; }
        if (isBody && part.MediaType == "text/html" && html is null) { html = part.DecodedText(); return; }
        if (part.MediaType == "message/rfc822" || part.FileName is not null || part.IsAttachmentDisposition
            || !part.MediaType.StartsWith("text/", StringComparison.Ordinal))
            files.Add(part);
    }

    private static string DefaultName(string mediaType) => mediaType switch
    {
        "image/png" => "image.png",
        "image/jpeg" => "image.jpg",
        "image/gif" => "image.gif",
        "application/pdf" => "document.pdf",
        _ => "attachment.bin",
    };

    private static bool TryParseDate(string value, out DateTimeOffset date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        // "Fri, 11 Dec 2026 13:15:19 +0000 (UTC)": drop the day name and the comment.
        var clean = Regex.Replace(value, @"\([^)]*\)", "").Trim();
        var comma = clean.IndexOf(',');
        if (comma >= 0) clean = clean.Substring(comma + 1).Trim();
        clean = Regex.Replace(clean, @"\s+", " ");
        clean = Regex.Replace(clean, @"([+-]\d\d)(\d\d)$", "$1:$2");
        clean = Regex.Replace(clean, @"\b(GMT|UT|UTC|Z)$", "+00:00");
        string[] formats = { "d MMM yyyy H:mm:ss zzz", "d MMM yyyy H:mm zzz", "d MMM yy H:mm:ss zzz" };
        return DateTimeOffset.TryParseExact(clean, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date)
            || DateTimeOffset.TryParse(clean, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date);
    }

    private static readonly Regex EncodedWord = new(@"=\?([^?]+)\?([bBqQ])\?([^?]*)\?=");

    /// <summary>Decodes RFC 2047 encoded words; whitespace between two of them goes.</summary>
    internal static string DecodeHeader(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        value = Regex.Replace(value, @"(\?=)\s+(=\?)", "$1$2");
        return EncodedWord.Replace(value, m =>
        {
            var encoding = GetEncoding(m.Groups[1].Value);
            var payload = m.Groups[3].Value;
            try
            {
                var bytes = m.Groups[2].Value.Equals("B", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(payload)
                    : QuotedPrintable(Encoding.ASCII.GetBytes(payload.Replace('_', ' ')), header: true);
                return encoding.GetString(bytes);
            }
            catch (FormatException)
            {
                return m.Value;
            }
        });
    }

    internal static Encoding GetEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset)) return Encoding.UTF8;
        var name = charset!.Trim().Trim('"');
        var star = name.IndexOf('*'); // RFC 2231 language suffix
        if (star > 0) name = name.Substring(0, star);
        try { return Encoding.GetEncoding(name); }
        catch (ArgumentException) { return Encoding.UTF8; }
    }

    internal static byte[] QuotedPrintable(byte[] input, bool header = false)
    {
        var output = new List<byte>(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var b = input[i];
            if (b == '=')
            {
                if (i + 2 < input.Length && IsHex(input[i + 1]) && IsHex(input[i + 2]))
                {
                    output.Add((byte)(HexValue(input[i + 1]) * 16 + HexValue(input[i + 2])));
                    i += 2;
                    continue;
                }
                // A soft line break: '=' at the end of a line.
                var j = i + 1;
                while (j < input.Length && (input[j] == ' ' || input[j] == '\t')) j++;
                if (j < input.Length && input[j] == '\r') j++;
                if (j < input.Length && input[j] == '\n') { i = j; continue; }
                if (j >= input.Length) break;
            }
            output.Add(b);
        }
        return output.ToArray();
    }

    private static bool IsHex(byte b) => (b >= '0' && b <= '9') || (b >= 'A' && b <= 'F') || (b >= 'a' && b <= 'f');
    private static int HexValue(byte b) => b <= '9' ? b - '0' : (b | 0x20) - 'a' + 10;

    private sealed class Part
    {
        private readonly List<KeyValuePair<string, string>> _headers = new();
        private byte[] _data = Array.Empty<byte>();
        private int _bodyStart;
        private int _bodyEnd;

        public List<Part> Children { get; } = new();
        public string MediaType { get; private set; } = "text/plain";
        private Dictionary<string, string> _typeParameters = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _dispositionParameters = new(StringComparer.OrdinalIgnoreCase);
        public bool IsAttachmentDisposition { get; private set; }

        public string Header(string name) =>
            _headers.Where(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault() ?? "";

        public string? FileName
        {
            get
            {
                var name = Parameter(_dispositionParameters, "filename") ?? Parameter(_typeParameters, "name");
                return string.IsNullOrWhiteSpace(name) ? null : Path.GetFileName(name!.Trim());
            }
        }

        public static Part Parse(byte[] data, int start, int end, int depth = 0)
        {
            var part = new Part { _data = data };
            var pos = start;
            string? lastName = null;
            var lastValue = new StringBuilder();
            void Flush()
            {
                if (lastName is not null) part._headers.Add(new(lastName, lastValue.ToString().Trim()));
                lastName = null;
                lastValue.Clear();
            }

            while (pos < end)
            {
                var lineEnd = IndexOf(data, (byte)'\n', pos, end);
                var next = lineEnd < 0 ? end : lineEnd + 1;
                var contentEnd = lineEnd < 0 ? end : lineEnd;
                if (contentEnd > pos && data[contentEnd - 1] == '\r') contentEnd--;
                if (contentEnd == pos) { pos = next; break; } // blank line: the body starts

                var line = Encoding.UTF8.GetString(data, pos, contentEnd - pos);
                if ((line[0] == ' ' || line[0] == '\t') && lastName is not null)
                {
                    lastValue.Append(' ').Append(line.Trim());
                }
                else
                {
                    Flush();
                    var colon = line.IndexOf(':');
                    if (colon > 0)
                    {
                        lastName = line.Substring(0, colon).Trim();
                        lastValue.Append(line.Substring(colon + 1));
                    }
                }
                pos = next;
            }
            Flush();
            part._bodyStart = Math.Min(pos, end);
            part._bodyEnd = end;

            var (type, typeParams) = ParseParameters(part.Header("Content-Type"));
            part.MediaType = type.Length > 0 ? type.ToLowerInvariant() : "text/plain";
            part._typeParameters = typeParams;
            var (disposition, dispositionParams) = ParseParameters(part.Header("Content-Disposition"));
            part.IsAttachmentDisposition = disposition.Equals("attachment", StringComparison.OrdinalIgnoreCase);
            part._dispositionParameters = dispositionParams;

            if (part.MediaType.StartsWith("multipart/", StringComparison.Ordinal) && depth < 20
                && typeParams.TryGetValue("boundary", out var boundary) && boundary.Length > 0)
            {
                foreach (var (childStart, childEnd) in SplitParts(data, part._bodyStart, end, boundary))
                    part.Children.Add(Parse(data, childStart, childEnd, depth + 1));
            }
            return part;
        }

        public byte[] DecodedBody()
        {
            var raw = new byte[_bodyEnd - _bodyStart];
            Buffer.BlockCopy(_data, _bodyStart, raw, 0, raw.Length);
            var encoding = Header("Content-Transfer-Encoding").Trim().ToLowerInvariant();
            if (encoding == "base64")
            {
                var text = Encoding.ASCII.GetString(raw);
                var clean = Regex.Replace(text, @"[^A-Za-z0-9+/=]", "");
                clean = clean.TrimEnd('=');
                clean = clean.PadRight(clean.Length + (4 - clean.Length % 4) % 4, '=');
                try { return Convert.FromBase64String(clean); }
                catch (FormatException) { return raw; }
            }
            if (encoding == "quoted-printable") return QuotedPrintable(raw);
            return raw;
        }

        public string DecodedText()
        {
            var charset = Parameter(_typeParameters, "charset");
            var bytes = DecodedBody();
            if (MediaType == "text/html" && charset is null) return MsgFile.DecodeHtml(bytes);
            return GetEncoding(charset).GetString(bytes);
        }

        /// <summary>A parameter, joined from RFC 2231 pieces (name*0*, name*1*) when split.</summary>
        private static string? Parameter(Dictionary<string, string> parameters, string name)
        {
            if (parameters.TryGetValue(name + "*", out var extended)) return Rfc2231(extended);
            if (parameters.TryGetValue(name, out var plain)) return DecodeHeader(plain);

            var pieces = new StringBuilder();
            var encoded = false;
            for (var i = 0; ; i++)
            {
                if (parameters.TryGetValue($"{name}*{i}*", out var e)) { pieces.Append(e); encoded = true; }
                else if (parameters.TryGetValue($"{name}*{i}", out var p)) pieces.Append(p);
                else break;
            }
            if (pieces.Length == 0) return null;
            return encoded ? Rfc2231(pieces.ToString()) : pieces.ToString();
        }

        /// <summary>charset'language'percent-encoded</summary>
        private static string Rfc2231(string value)
        {
            var parts = value.Split(new[] { '\'' }, 3);
            var encoding = parts.Length == 3 ? GetEncoding(parts[0]) : Encoding.UTF8;
            var payload = parts.Length == 3 ? parts[2] : value;
            var bytes = new List<byte>();
            for (var i = 0; i < payload.Length; i++)
            {
                if (payload[i] == '%' && i + 2 < payload.Length
                    && byte.TryParse(payload.Substring(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                {
                    bytes.Add(b);
                    i += 2;
                }
                else bytes.AddRange(Encoding.UTF8.GetBytes(payload[i].ToString()));
            }
            return encoding.GetString(bytes.ToArray());
        }

        private static (string Value, Dictionary<string, string> Parameters) ParseParameters(string header)
        {
            var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var segments = SplitOutsideQuotes(header, ';');
            var value = segments.Count > 0 ? segments[0].Trim() : "";
            foreach (var segment in segments.Skip(1))
            {
                var eq = segment.IndexOf('=');
                if (eq <= 0) continue;
                var key = segment.Substring(0, eq).Trim();
                var v = segment.Substring(eq + 1).Trim();
                if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"') v = v.Substring(1, v.Length - 2).Replace("\\\"", "\"");
                parameters[key] = v;
            }
            return (value, parameters);
        }

        private static List<string> SplitOutsideQuotes(string text, char separator)
        {
            var result = new List<string>();
            var current = new StringBuilder();
            var quoted = false;
            foreach (var c in text)
            {
                if (c == '"') quoted = !quoted;
                if (c == separator && !quoted) { result.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
            }
            result.Add(current.ToString());
            return result;
        }

        private static IEnumerable<(int Start, int End)> SplitParts(byte[] data, int start, int end, string boundary)
        {
            var marker = Encoding.ASCII.GetBytes("--" + boundary);
            var pos = start;
            int? partStart = null;
            while (pos < end)
            {
                var lineEnd = IndexOf(data, (byte)'\n', pos, end);
                var next = lineEnd < 0 ? end : lineEnd + 1;
                if (StartsWith(data, pos, end, marker))
                {
                    var after = pos + marker.Length;
                    var closing = after + 1 < end && data[after] == '-' && data[after + 1] == '-';
                    if (partStart is { } s)
                    {
                        // The line break before the boundary belongs to the boundary.
                        var partEnd = pos;
                        if (partEnd > s && data[partEnd - 1] == '\n') partEnd--;
                        if (partEnd > s && data[partEnd - 1] == '\r') partEnd--;
                        yield return (s, partEnd);
                    }
                    if (closing) yield break;
                    partStart = next;
                }
                pos = next;
            }
            if (partStart is { } last && last < end) yield return (last, end);
        }

        private static bool StartsWith(byte[] data, int pos, int end, byte[] marker)
        {
            if (pos + marker.Length > end) return false;
            for (var i = 0; i < marker.Length; i++) if (data[pos + i] != marker[i]) return false;
            return true;
        }

        private static int IndexOf(byte[] data, byte value, int start, int end)
        {
            var i = Array.IndexOf(data, value, start, end - start);
            return i;
        }
    }
}
