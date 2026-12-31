using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using VsAgentic.Services.Mail;
using Xunit;

namespace VsAgentic.Services.Tests;

public class MailTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "VsAgentic.Tests", "mail-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    // ---- Snappy and V8 ------------------------------------------------------

    [Fact]
    public void Snappy_expands_literals_and_copies()
    {
        // "abc" as a literal, then a copy of six bytes from three back.
        var compressed = new byte[] { 9, 0x08, (byte)'a', (byte)'b', (byte)'c', 0x09, 0x03 };
        Assert.Equal("abcabcabc", Encoding.ASCII.GetString(Snappy.Decompress(compressed)));
    }

    [Fact]
    public void Snappy_rejects_a_copy_before_the_start()
    {
        var compressed = new byte[] { 9, 0x08, (byte)'a', (byte)'b', (byte)'c', 0x09, 0x09 };
        Assert.Throws<InvalidDataException>(() => Snappy.Decompress(compressed));
    }

    [Fact]
    public void V8_reads_objects_arrays_strings_and_numbers()
    {
        var data = new V8Writer()
            .BeginObject()
            .Key("name").Str("Žan")
            .Key("size").Int(42)
            .Key("list").BeginArray(2).Str("a").Bool(true).EndArray(2)
            .EndObject(3)
            .ToArray();

        var value = Assert.IsType<Dictionary<string, object?>>(V8ValueReader.Read(data));
        Assert.Equal("Žan", value["name"]);
        Assert.Equal(42d, value["size"]);
        var list = Assert.IsType<List<object?>>(value["list"]);
        Assert.Equal(new object?[] { "a", true }, list);
    }

    // ---- new Outlook's cache ------------------------------------------------

    private const string Mailbox = "00000000-1111-2222-3333-444444444444";
    private const string ItemId = "AAkALgAAAAAAtestitem";

    [Fact]
    public void Outlook_cache_reads_an_email_and_finds_its_attachment()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4 test");
        WriteCache(pdf.Length);
        var attachmentFolder = Path.Combine(_root, "Attachments", "ooa-" + Mailbox, "somehash");
        Directory.CreateDirectory(attachmentFolder);
        File.WriteAllBytes(Path.Combine(attachmentFolder, "report.pdf"), pdf);

        var docs = OutlookWebCache.Read(Mailbox, new[] { ItemId, "missing" }, _root);

        Assert.Equal(2, docs.Count);
        Assert.Null(docs[1]);
        var doc = Assert.IsType<MailDocument>(docs[0]);
        Assert.Equal("Quarterly report", doc.Subject);
        Assert.Equal("Ana Novak <ana@example.com>", doc.From);
        Assert.Equal("bob@example.com", doc.To);
        Assert.Contains("Hello Bob", doc.Body);
        Assert.Equal("report.pdf", Assert.Single(doc.Attachments).FileName);
        Assert.Equal(new[] { "notes.txt" }, doc.MissingAttachments);

        var mail = MailExport.Write(doc, Path.Combine(_root, "out"));
        Assert.EndsWith("Quarterly report.md", mail.SourcePath);
        Assert.Equal(pdf, File.ReadAllBytes(Assert.Single(mail.Files)));
        var markdown = File.ReadAllText(mail.SourcePath);
        Assert.Contains("# Quarterly report", markdown);
        Assert.Contains("report.pdf", markdown);
        Assert.Contains("notes.txt", markdown);
    }

    [Theory]
    [InlineData("%PDF-1.4 abcd", true)]
    [InlineData("%PDF-1.4 wxyz", false)]
    public void Outlook_cache_takes_no_attachment_when_two_files_match_with_different_contents(string other, bool taken)
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4 abcd");
        WriteCache(pdf.Length);
        foreach (var (hash, bytes) in new[] { ("first", pdf), ("second", Encoding.ASCII.GetBytes(other)) })
        {
            var folder = Path.Combine(_root, "Attachments", "ooa-" + Mailbox, hash);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "report.pdf"), bytes);
        }

        var doc = Assert.IsType<MailDocument>(Assert.Single(OutlookWebCache.Read(Mailbox, new[] { ItemId }, _root)));

        if (taken)
            Assert.Equal("report.pdf", Assert.Single(doc.Attachments).FileName);
        else
        {
            Assert.Empty(doc.Attachments);
            Assert.Contains("report.pdf", doc.MissingAttachments);
        }
    }

    [Fact]
    public void Outlook_cache_missing_folder_gives_nulls()
    {
        var docs = OutlookWebCache.Read(Mailbox, new[] { ItemId }, Path.Combine(_root, "none"));
        Assert.Null(Assert.Single(docs));
    }

    /// <summary>
    /// Writes a LevelDB log holding what new Outlook would: the database and
    /// store names, one email and the cache record of one attachment.
    /// </summary>
    private void WriteCache(int pdfSize)
    {
        var levelDb = Path.Combine(_root, "EBWebView", "Default", "IndexedDB", "https_outlook.office.com_0.indexeddb.leveldb");
        Directory.CreateDirectory(levelDb);

        var email = new V8Writer()
            .BeginObject()
            .Key("Subject").Str("Quarterly report")
            .Key("From").BeginObject().Key("Mailbox").BeginObject()
                .Key("Name").Str("Ana Novak").Key("EmailAddress").Str("ana@example.com").EndObject(2).EndObject(1)
            .Key("ToRecipients").BeginArray(1).BeginObject()
                .Key("Name").Str("bob@example.com").Key("EmailAddress").Str("bob@example.com").EndObject(2).EndArray(1)
            .Key("DateTimeSent").Str("2026-12-01T10:00:00+01:00")
            .Key("NormalizedBody").BeginObject()
                .Key("BodyType").Str("HTML").Key("Value").Str("<html><body><p>Hello Bob,</p><p>see the report.</p></body></html>").EndObject(2)
            .Key("Attachments").BeginArray(2)
                .BeginObject().Key("__type").Str("FileAttachment:#Exchange").Key("Name").Str("report.pdf")
                    .Key("AttachmentId").BeginObject().Key("Id").Str(ItemId + "att1").EndObject(1).EndObject(3)
                .BeginObject().Key("__type").Str("FileAttachment:#Exchange").Key("Name").Str("notes.txt")
                    .Key("AttachmentId").BeginObject().Key("Id").Str(ItemId + "att2").EndObject(1).EndObject(3)
            .EndArray(2)
            .EndObject(6)
            .ToArray();

        var attachment = new V8Writer()
            .BeginObject().Key("fileName").Str("report.pdf").Key("fileSize").Int(pdfSize).EndObject(2)
            .ToArray();

        var entries = new List<(byte[] Key, byte[] Value)>
        {
            (DatabaseNameKey("owa-offline-data-" + Mailbox), new byte[] { 1 }),
            (DatabaseNameKey("owa-attachment-data-" + Mailbox), new byte[] { 2 }),
            (StoreNameKey(1, 1), Encoding.BigEndianUnicode.GetBytes("messageBodies")),
            (StoreNameKey(2, 1), Encoding.BigEndianUnicode.GetBytes("attachments")),
            (DataKey(1, 1, ItemId), Record(email)),
            (DataKey(2, 1, ItemId + "att1"), Record(attachment)),
        };

        var batch = new List<byte>();
        batch.AddRange(BitConverter.GetBytes(1UL));
        batch.AddRange(BitConverter.GetBytes((uint)entries.Count));
        foreach (var (key, value) in entries)
        {
            batch.Add(1);
            batch.AddRange(Varint(key.Length));
            batch.AddRange(key);
            batch.AddRange(Varint(value.Length));
            batch.AddRange(value);
        }

        var log = new List<byte> { 0, 0, 0, 0 }; // checksum, not checked
        log.AddRange(BitConverter.GetBytes((ushort)batch.Count));
        log.Add(1); // full record
        log.AddRange(batch);
        File.WriteAllBytes(Path.Combine(levelDb, "000003.log"), log.ToArray());
    }

    private static byte[] DatabaseNameKey(string name)
    {
        var key = new List<byte> { 0, 0, 0, 0, 201 };
        const string origin = "https_outlook.office.com_0@1";
        key.AddRange(Varint(origin.Length));
        key.AddRange(Encoding.BigEndianUnicode.GetBytes(origin));
        key.AddRange(Varint(name.Length));
        key.AddRange(Encoding.BigEndianUnicode.GetBytes(name));
        return key.ToArray();
    }

    private static byte[] StoreNameKey(byte db, byte store) => new byte[] { 0, db, 0, 0, 50, store, 0 };

    private static byte[] DataKey(byte db, byte store, string key) =>
        new byte[] { 0, db, store, 1 }.Concat(ChromiumIndexedDb.EncodeStringKey(key)).ToArray();

    /// <summary>Record version, then Blink's envelope (version 20: no trailer), then V8's data.</summary>
    private static byte[] Record(byte[] v8) => new byte[] { 1, 0xFF, 20 }.Concat(v8).ToArray();

    private static byte[] Varint(int value)
    {
        var bytes = new List<byte>();
        var v = (uint)value;
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            bytes.Add(b);
        } while (v != 0);
        return bytes.ToArray();
    }

    private sealed class V8Writer
    {
        private readonly List<byte> _data = new() { 0xFF, 15 };

        public V8Writer BeginObject() { _data.Add((byte)'o'); return this; }
        public V8Writer EndObject(int count) { _data.Add((byte)'{'); _data.AddRange(Varint(count)); return this; }
        public V8Writer BeginArray(int length) { _data.Add((byte)'A'); _data.AddRange(Varint(length)); return this; }
        public V8Writer EndArray(int length) { _data.Add((byte)'$'); _data.AddRange(Varint(0)); _data.AddRange(Varint(length)); return this; }
        public V8Writer Key(string name) => Str(name);
        public V8Writer Bool(bool value) { _data.Add(value ? (byte)'T' : (byte)'F'); return this; }

        public V8Writer Int(int value)
        {
            _data.Add((byte)'I');
            _data.AddRange(Varint((value << 1) ^ (value >> 31)));
            return this;
        }

        public V8Writer Str(string value)
        {
            if (value.All(c => c < 256))
            {
                _data.Add((byte)'"');
                _data.AddRange(Varint(value.Length));
                _data.AddRange(value.Select(c => (byte)c));
            }
            else
            {
                _data.Add((byte)'c');
                _data.AddRange(Varint(value.Length * 2));
                _data.AddRange(Encoding.Unicode.GetBytes(value));
            }
            return this;
        }

        public byte[] ToArray() => _data.ToArray();
    }

    // ---- .eml ---------------------------------------------------------------

    [Fact]
    public void Mime_reads_headers_body_and_attachment()
    {
        var eml = string.Join("\r\n",
            "From: =?UTF-8?B?xb1hbiBLb3ZhxI0=?= <zan@example.com>",
            "To: bob@example.com",
            "Subject: =?UTF-8?Q?Pon=C3=BAdba?=",
            "Date: Mon, 01 Dec 2026 10:00:00 +0100",
            "MIME-Version: 1.0",
            "Content-Type: multipart/mixed; boundary=\"b1\"",
            "",
            "--b1",
            "Content-Type: text/plain; charset=utf-8",
            "Content-Transfer-Encoding: quoted-printable",
            "",
            "Pozdravljeni, =C4=8Dakam odgovor.",
            "--b1",
            "Content-Type: application/pdf; name=\"offer.pdf\"",
            "Content-Disposition: attachment; filename=\"offer.pdf\"",
            "Content-Transfer-Encoding: base64",
            "",
            Convert.ToBase64String(Encoding.ASCII.GetBytes("%PDF-1.4 offer")),
            "--b1--",
            "");

        var doc = MimeFile.Read(Encoding.ASCII.GetBytes(eml));

        Assert.Equal("Ponúdba", doc.Subject);
        Assert.Equal("Žan Kovač <zan@example.com>", doc.From);
        Assert.Equal("bob@example.com", doc.To);
        Assert.Contains("čakam odgovor", doc.Body);
        var attachment = Assert.Single(doc.Attachments);
        Assert.Equal("offer.pdf", attachment.FileName);
        Assert.Equal("%PDF-1.4 offer", Encoding.ASCII.GetString(attachment.Content!));
    }

    [Fact]
    public void A_web_page_saved_as_eml_is_refused()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "page.eml");
        File.WriteAllText(path, "<!doctype html><html><body>Outlook</body></html>");

        Assert.True(MimeFile.IsWebPage(path));
        Assert.Throws<InvalidDataException>(() => MailExport.FromFile(path, Path.Combine(_root, "out")));
    }

    // ---- helpers ------------------------------------------------------------

    [Fact]
    public void Html_becomes_readable_text()
    {
        var text = HtmlText.ToPlainText(
            "<html><head><style>p{}</style></head><body><p>Hello&nbsp;<b>world</b></p>" +
            "<ul><li>one</li><li>two</li></ul><a href=\"https://example.com\">site</a></body></html>");

        Assert.Contains("Hello world", text);
        Assert.Contains("- one", text);
        Assert.Contains("site (https://example.com)", text);
        Assert.DoesNotContain("p{}", text);
    }

    [Theory]
    [InlineData(400, 300, true)]
    [InlineData(120, 60, false)]
    public void Body_pictures_are_kept_by_size(int width, int height, bool kept)
    {
        var png = Png(width, height);
        Assert.True(ImageSize.TryRead(png, out var w, out var h));
        Assert.Equal((width, height), (w, h));
        Assert.Equal(kept, MailDocument.KeepsBodyPicture(png));
    }

    [Fact]
    public void Pictures_after_the_senders_address_are_the_signature()
    {
        const string html =
            "<p>See the screens:</p><img src=\"cid:shot1\"><img src=\"cid:shared\">" +
            "<p>Regards,<br>Ana<br>e: ana@example.com</p><img src=\"cid:logo\"><img src=\"cid:banner\"><img src=\"cid:shared\">" +
            "<div id=\"divRplyFwdMsg\"><b>From:</b> Bob</div><img src=\"cid:quoted\">";

        var signature = MailDocument.SignaturePictures(html, "Ana Novak <ana@example.com>");

        Assert.Equal(new[] { "banner", "logo" }, signature.OrderBy(s => s));
    }

    [Fact]
    public void Without_the_senders_address_no_picture_is_the_signature()
    {
        Assert.Empty(MailDocument.SignaturePictures("<img src=\"cid:logo\">", "ana@example.com"));
        Assert.Empty(MailDocument.SignaturePictures("<p>ana@example.com</p><img src=\"cid:logo\">", "Ana"));
    }

    [Fact]
    public void Compressed_rtf_expands_references_into_the_preamble()
    {
        // One reference (five bytes from the start of the preamble: "{\rtf"),
        // then seven literals.
        var body = new List<byte> { 0x01, 0x00, 0x03 };
        body.AddRange(Encoding.ASCII.GetBytes("abcdefg"));
        var data = new List<byte>();
        data.AddRange(BitConverter.GetBytes((uint)(body.Count + 12)));
        data.AddRange(BitConverter.GetBytes(12u));
        data.AddRange(BitConverter.GetBytes(0x75465A4Cu));
        data.AddRange(BitConverter.GetBytes(0u));
        data.AddRange(body);

        Assert.Equal("{\\rtfabcdefg", Encoding.ASCII.GetString(CompressedRtf.Decompress(data.ToArray())));
    }

    [Fact]
    public void Export_gives_attachments_with_the_same_name_distinct_files()
    {
        var doc = new MailDocument { Subject = "Re: plan/v2?" };
        doc.Attachments.Add(new MailAttachmentFile("image.png", new byte[] { 1 }));
        doc.Attachments.Add(new MailAttachmentFile("image.png", new byte[] { 2 }));

        var mail = MailExport.Write(doc, Path.Combine(_root, "out"));

        Assert.Equal("Re_ plan_v2_.md", Path.GetFileName(mail.SourcePath));
        Assert.Equal(new[] { "image.png", "image (2).png" }, mail.Files.Select(Path.GetFileName));
        Assert.Contains("image (2).png", File.ReadAllText(mail.SourcePath));
    }

    [Fact]
    public void An_email_with_many_pictures_is_one_attachment()
    {
        var doc = new MailDocument { Subject = "RE: labels", From = "Ana <ana@example.com>" };
        for (var i = 1; i <= 70; i++)
            doc.Attachments.Add(new MailAttachmentFile($"image{i:000}.png", new byte[] { (byte)i }));

        var mail = MailExport.Write(doc, Path.Combine(_root, "out"));

        Assert.Equal("RE: labels", mail.DisplayName);
        Assert.Equal("70 files", mail.FileCount);
        Assert.Equal(" (email, 70 files in the same folder)", mail.PromptNote);
        Assert.All(mail.Files, f => Assert.Equal(Path.GetDirectoryName(mail.SourcePath), Path.GetDirectoryName(f)));
        Assert.Contains("image070.png (files in the same folder as this one)", File.ReadAllText(mail.SourcePath));
        Assert.Contains("image015.png", mail.Details);
        Assert.DoesNotContain("image016.png", mail.Details);
        Assert.EndsWith("and 55 more", mail.Details);
    }

    [Fact]
    public void Two_replies_of_one_thread_show_different_times()
    {
        var local = new DateTime(2026, 12, 22, 11, 16, 0, DateTimeKind.Local);
        var first = new MailDocument { Subject = "RE: labels", Date = new DateTimeOffset(local) };
        var second = new MailDocument { Subject = "RE: labels", Date = new DateTimeOffset(local.AddMinutes(2)) };
        second.Attachments.Add(new MailAttachmentFile("image.png", new byte[] { 1 }));

        Assert.Equal("22 Dec 11:16", MailExport.Write(first, Path.Combine(_root, "out")).Summary);
        var mail = MailExport.Write(second, Path.Combine(_root, "out"));
        Assert.Equal("22 Dec 11:18 · 1 file", mail.Summary);
        Assert.Contains("Date: 2026-12-22 11:18", mail.Details);
    }

    [Fact]
    public void An_email_without_files_shows_no_count()
    {
        var mail = MailExport.Write(new MailDocument(), Path.Combine(_root, "out"));

        Assert.Equal("(no subject)", mail.DisplayName);
        Assert.Equal("", mail.FileCount);
        Assert.Equal("", mail.Summary);
        Assert.Equal(" (email)", mail.PromptNote);
        Assert.Equal("(no subject)", mail.Details);
    }

    private static byte[] Png(int width, int height)
    {
        var data = new List<byte> { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        data.AddRange(Encoding.ASCII.GetBytes("IHDR"));
        data.AddRange(Enumerable.Reverse(BitConverter.GetBytes(width)));
        data.AddRange(Enumerable.Reverse(BitConverter.GetBytes(height)));
        data.AddRange(new byte[] { 8, 6, 0, 0, 0, 0, 0, 0, 0 });
        return data.ToArray();
    }
}
