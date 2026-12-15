using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using VsAgentic.Services.Mail;
using IDataObject = System.Windows.IDataObject;
using IComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace VsAgentic.UI.Controls;

/// <summary>
/// What a drag or a copy out of Outlook carries, read while the data object
/// is still valid: files saved to disk, and the emails new Outlook named.
///
/// Classic Outlook offers emails and attachments as virtual files
/// (FileGroupDescriptorW with one FileContents per item); an email comes as
/// a compound file, which is saved as .msg. New Outlook is a web app: its
/// drag carries JSON naming the emails, and an attachment as a file that only
/// exists once the drop asks for it (IDataObjectAsyncCapability). The file it
/// offers for an email is a copy of the web page, not the email, so emails
/// are named here and read from its cache later.
/// </summary>
public sealed class OutlookTransfer
{
    private const string FileGroupDescriptor = "FileGroupDescriptorW";
    private const string FileContents = "FileContents";
    private const string ChromiumCustomData = "Chromium Web Custom MIME Data Format";
    private const string WebCustomFormatMap = "Web Custom Format Map";

    /// <summary>Files saved from the data object, in order.</summary>
    public List<string> Files { get; } = new();

    /// <summary>The new Outlook mailbox the emails belong to.</summary>
    public string? MailboxId { get; private set; }

    /// <summary>Emails new Outlook named, by id, with their subjects for messages.</summary>
    public List<(string Id, string Subject)> Emails { get; } = new();

    public bool IsEmpty => Files.Count == 0 && Emails.Count == 0;

    /// <summary>The source failed while it was read; what was saved before is in <see cref="Files"/>.</summary>
    public bool Failed { get; private set; }

    /// <summary>
    /// Cheap check for a drag in progress: whether the data looks like
    /// something this class reads. Reads no file contents.
    /// </summary>
    public static bool CanRead(IDataObject data)
    {
        try
        {
            if (HasVirtualFiles(data)) return true;
            return (data.GetDataPresent(ChromiumCustomData) || data.GetDataPresent(WebCustomFormatMap))
                && ReadOutlookJson(data).Count > 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The source process owns the data and can fail on any call.
            return false;
        }
    }

    /// <summary>
    /// Reads a drop or the clipboard. Files are saved under
    /// <paramref name="folder"/>. Must run on the thread that owns the data
    /// object, while the drop is in progress.
    /// </summary>
    public static OutlookTransfer Read(IDataObject data, string folder)
    {
        var transfer = new OutlookTransfer();
        try
        {
            if (HasVirtualFiles(data))
            {
                transfer.Files.AddRange(SaveVirtualFiles(data, folder));
                if (transfer.Files.Count > 0) return transfer;
            }

            foreach (var json in ReadOutlookJson(data))
            {
                if (json.ItemType == "attachment")
                {
                    transfer.Files.AddRange(SaveAsyncFileDrop(data, folder));
                    break;
                }
                transfer.MailboxId ??= json.MailboxId;
                for (var i = 0; i < json.ItemIds.Count; i++)
                {
                    if (transfer.Emails.Any(e => e.Id == json.ItemIds[i])) continue;
                    transfer.Emails.Add((json.ItemIds[i], i < json.Subjects.Count ? json.Subjects[i] : ""));
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The source process owns the data and can fail on any call, or
            // hand over a medium without the interface asked for (an
            // InvalidCastException from the casts below). This runs inside
            // WPF's drop handling on the UI thread, so nothing may escape.
            // Whatever was saved before the failure is still attached.
            transfer.Failed = true;
        }
        return transfer;
    }

    // ---- new Outlook: JSON naming the emails --------------------------------

    private sealed class OutlookJson
    {
        public string ItemType = "";
        public string? MailboxId;
        public List<string> ItemIds = new();
        public List<string> Subjects = new();
    }

    /// <summary>
    /// A drag carries the JSON in Chromium's custom-data pickle; the
    /// clipboard in a "Web Custom Format" named by the format map.
    /// </summary>
    private static List<OutlookJson> ReadOutlookJson(IDataObject data)
    {
        var texts = new List<string>();
        if (data.GetDataPresent(ChromiumCustomData) && data.GetData(ChromiumCustomData) is MemoryStream pickle)
            texts.AddRange(ChromiumPickle.ReadValues(pickle.ToArray()));

        if (data.GetDataPresent(WebCustomFormatMap) && data.GetData(WebCustomFormatMap) is MemoryStream mapStream)
        {
            try
            {
                using var map = JsonDocument.Parse(Utf8(mapStream));
                foreach (var entry in map.RootElement.EnumerateObject())
                {
                    var format = entry.Value.GetString();
                    if (format is not null && data.GetDataPresent(format) && data.GetData(format) is MemoryStream value)
                        texts.Add(Utf8(value));
                }
            }
            catch (JsonException) { }
        }

        var result = new List<OutlookJson>();
        foreach (var text in texts)
        {
            var parsed = ParseOutlookJson(text);
            if (parsed is not null) result.Add(parsed);
        }
        return result;
    }

    private static OutlookJson? ParseOutlookJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.TrimStart()[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("itemType", out var type)
                || type.ValueKind != JsonValueKind.String)
                return null;

            var json = new OutlookJson { ItemType = type.GetString() ?? "" };
            if (root.TryGetProperty("mailboxInfos", out var boxes) && boxes.ValueKind == JsonValueKind.Array)
            {
                foreach (var box in boxes.EnumerateArray())
                {
                    if (box.ValueKind == JsonValueKind.Object && box.TryGetProperty("sourceId", out var id) && id.ValueKind == JsonValueKind.String)
                    {
                        json.MailboxId = id.GetString();
                        break;
                    }
                }
            }
            json.ItemIds.AddRange(Strings(root, "latestItemIds"));
            json.Subjects.AddRange(Strings(root, "subjects"));

            if (json.ItemType == "attachment") return json;
            return json.ItemIds.Count > 0 && json.MailboxId is not null ? json : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Strings(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) yield break;
        foreach (var item in array.EnumerateArray())
            yield return item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
    }

    private static string Utf8(MemoryStream stream) => Encoding.UTF8.GetString(stream.ToArray()).TrimEnd('\0');

    // ---- classic Outlook: virtual files -------------------------------------

    /// <summary>
    /// Files that exist only in the source. File Explorer offers its files
    /// this way too, next to their paths; then the paths are used, and nothing
    /// is copied. Classic Outlook lists paths on the clipboard as well, but
    /// fails when asked for them, so a path only counts once it is read.
    ///
    /// A link dragged out of a browser (Edge, Chrome, the chat itself) comes
    /// the same way, as a <c>.url</c> shortcut, next to the address. That is
    /// left alone, so the text box inserts the address as it did before.
    /// </summary>
    private static bool HasVirtualFiles(IDataObject data) =>
        data.GetDataPresent(FileGroupDescriptor) && data.GetDataPresent(FileContents)
        && !IsLinkDrag(data) && !HasRealPaths(data);

    private const string UrlFormatW = "UniformResourceLocatorW";
    private const string UrlFormat = "UniformResourceLocator";

    /// <summary>
    /// A link, not files: the data names an address, or every virtual file is
    /// an internet shortcut.
    /// </summary>
    internal static bool IsLinkDrag(IDataObject data)
    {
        if (data.GetDataPresent(UrlFormatW) || data.GetDataPresent(UrlFormat)) return true;
        if (data.GetData(FileGroupDescriptor) is not MemoryStream descriptor) return false;
        var files = ReadDescriptors(descriptor.ToArray());
        return files.Count > 0 && files.All(f => f.Name.EndsWith(".url", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasRealPaths(IDataObject data)
    {
        try
        {
            // A folder counts: File Explorer can offer a selection with folders
            // as virtual files too, and a folder is attached by its path.
            return data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                && data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: > 0 } paths
                && paths.All(p => File.Exists(p) || Directory.Exists(p));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static List<string> SaveVirtualFiles(IDataObject data, string folder)
    {
        var saved = new List<string>();
        if (data.GetData(FileGroupDescriptor) is not MemoryStream descriptor) return saved;
        var files = ReadDescriptors(descriptor.ToArray());
        var com = Native(data) as IComDataObject ?? data as IComDataObject;
        if (com is null) return saved;

        Directory.CreateDirectory(folder);
        var format = (short)System.Windows.DataFormats.GetDataFormat(FileContents).Id;
        for (var i = 0; i < files.Count; i++)
        {
            var path = UniquePath(folder, files[i].Name);
            if (SaveFileContents(com, format, i, path, files[i].Size)) saved.Add(path);
        }
        return saved;
    }

    /// <summary>One FILEDESCRIPTORW: the file name, and its size when the source gives one.</summary>
    internal readonly record struct VirtualFile(string Name, long? Size);

    private const int FdFileSize = 0x40;

    /// <summary>
    /// FILEGROUPDESCRIPTORW: a count, then 592-byte FILEDESCRIPTORW entries:
    /// dwFlags at 0, nFileSizeHigh at 64, nFileSizeLow at 68, the name at 72.
    /// The size counts only with FD_FILESIZE in the flags.
    /// </summary>
    internal static List<VirtualFile> ReadDescriptors(byte[] data)
    {
        var files = new List<VirtualFile>();
        if (data.Length < 4) return files;
        var count = BitConverter.ToInt32(data, 0);
        for (var i = 0; i < count && 4 + (i + 1) * 592 <= data.Length; i++)
        {
            var entry = 4 + i * 592;
            var name = Encoding.Unicode.GetString(data, entry + 72, 520);
            var end = name.IndexOf('\0');
            var flags = BitConverter.ToUInt32(data, entry);
            long? size = (flags & FdFileSize) != 0
                ? ((long)BitConverter.ToUInt32(data, entry + 64) << 32) | BitConverter.ToUInt32(data, entry + 68)
                : null;
            files.Add(new VirtualFile(end >= 0 ? name.Substring(0, end) : name, size));
        }
        return files;
    }

    private static bool SaveFileContents(IComDataObject com, short format, int index, string path, long? size)
    {
        var request = new FORMATETC
        {
            cfFormat = format,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = index,
            ptd = IntPtr.Zero,
            tymed = TYMED.TYMED_HGLOBAL | TYMED.TYMED_ISTREAM | TYMED.TYMED_ISTORAGE,
        };
        com.GetData(ref request, out var medium);
        try
        {
            switch (medium.tymed)
            {
                case TYMED.TYMED_HGLOBAL:
                {
                    // GlobalSize is the size of the block, which can be larger
                    // than the data; the descriptor's size is the file's.
                    var allocated = (long)NativeMethods.GlobalSize(medium.unionmember).ToUInt64();
                    var length = (int)(size is { } known && known <= allocated ? known : allocated);
                    var bytes = new byte[length];
                    var pointer = NativeMethods.GlobalLock(medium.unionmember);
                    try { Marshal.Copy(pointer, bytes, 0, length); }
                    finally { NativeMethods.GlobalUnlock(medium.unionmember); }
                    File.WriteAllBytes(path, bytes);
                    return true;
                }
                case TYMED.TYMED_ISTREAM:
                {
                    var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                    using var file = File.Create(path);
                    var buffer = new byte[65536];
                    var read = Marshal.AllocHGlobal(4);
                    try
                    {
                        while (true)
                        {
                            stream.Read(buffer, buffer.Length, read);
                            var n = Marshal.ReadInt32(read);
                            if (n <= 0) break;
                            file.Write(buffer, 0, n);
                        }
                    }
                    finally { Marshal.FreeHGlobal(read); }
                    return true;
                }
                case TYMED.TYMED_ISTORAGE:
                {
                    // An Outlook email: copy the storage into a new compound file.
                    var source = (NativeMethods.IStorage)Marshal.GetObjectForIUnknown(medium.unionmember);
                    Marshal.ThrowExceptionForHR(NativeMethods.StgCreateDocfile(path,
                        NativeMethods.StgmCreate | NativeMethods.StgmReadWrite | NativeMethods.StgmShareExclusive, 0, out var target));
                    try
                    {
                        Marshal.ThrowExceptionForHR(source.CopyTo(0, IntPtr.Zero, IntPtr.Zero, target));
                        Marshal.ThrowExceptionForHR(target.Commit(0));
                    }
                    finally { Marshal.ReleaseComObject(target); }
                    return true;
                }
                default:
                    return false;
            }
        }
        finally
        {
            NativeMethods.ReleaseStgMedium(ref medium);
        }
    }

    // ---- new Outlook: a file made on request --------------------------------

    /// <summary>
    /// Asks the source to make its files. Chromium writes them to a temporary
    /// folder of its own only after StartOperation, and may remove them once
    /// the operation ends, so they are copied first.
    /// </summary>
    private static List<string> SaveAsyncFileDrop(IDataObject data, string folder)
    {
        var saved = new List<string>();
        var native = Native(data);
        if (native is not NativeMethods.IDataObjectAsyncCapability async || native is not IComDataObject com) return saved;

        if (async.GetAsyncMode(out var isAsync) != 0 || isAsync == 0) return saved;
        if (async.StartOperation(IntPtr.Zero) != 0) return saved;

        var result = unchecked((int)0x80004005); // E_FAIL until the files are saved
        try
        {
            var request = new FORMATETC
            {
                cfFormat = 15, // CF_HDROP
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                ptd = IntPtr.Zero,
                tymed = TYMED.TYMED_HGLOBAL,
            };
            com.GetData(ref request, out var medium);
            try
            {
                Directory.CreateDirectory(folder);
                var count = NativeMethods.DragQueryFile(medium.unionmember, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    var name = new StringBuilder(1024);
                    NativeMethods.DragQueryFile(medium.unionmember, i, name, name.Capacity);
                    var source = name.ToString();
                    if (!File.Exists(source)) continue;
                    var target = UniquePath(folder, Path.GetFileName(source));
                    File.Copy(source, target);
                    saved.Add(target);
                }
            }
            finally { NativeMethods.ReleaseStgMedium(ref medium); }
            result = 0;
        }
        finally
        {
            async.EndOperation(result, IntPtr.Zero, 1); // DROPEFFECT_COPY
        }
        return saved;
    }

    // ---- helpers ------------------------------------------------------------

    /// <summary>
    /// The OLE object behind WPF's DataObject. Only the source's own object
    /// answers for IDataObjectAsyncCapability, and WPF keeps it private, so
    /// it is found by its fields. Null when the data did not come from
    /// another process.
    ///
    /// The WPF of .NET Framework wraps it in an OleConverter, both in a field
    /// called _innerData. The WPF that Visual Studio 2026 carries (the one of
    /// .NET 10, in Common7\IDE\AppLocalWPF) has more layers:
    /// _innerData (Composition), its ManagedDataObject (NativeToManagedAdapter),
    /// whose _nativeDataObject is an AgileComPointer, a cookie in the
    /// process's Global Interface Table. The table gives back WPF's own
    /// RuntimeToNativeAdapter, whose _runtimeDataObject is the source's object.
    /// </summary>
    private static object? Native(object data) => Native(data, 0, new HashSet<object>(ReferenceComparer.Instance));

    private sealed class ReferenceComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceComparer Instance = new();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static readonly string[] WrapperFields = { "innerData", "dataObject" };

    private static object? Native(object? current, int depth, HashSet<object> seen)
    {
        if (current is null || depth > 10 || !seen.Add(current)) return null;
        if (Marshal.IsComObject(current)) return current;
        var type = current.GetType();
        if (type.Name.StartsWith("AgileComPointer", StringComparison.Ordinal))
        {
            // The table can hold a wrapper of WPF's own, which is unwrapped
            // to the managed object; then the search goes on inside it.
            return Native(FromGlobalInterfaceTable(current), depth + 1, seen);
        }

        // The wrappers of either WPF keep what they wrap in one of these.
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (!WrapperFields.Any(w => field.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
            var found = Native(field.GetValue(current), depth + 1, seen);
            if (found is not null) return found;
        }
        return null;
    }

    private static object? FromGlobalInterfaceTable(object agilePointer)
    {
        var cookieField = agilePointer.GetType().GetField("_cookie", BindingFlags.Instance | BindingFlags.NonPublic);
        if (cookieField?.GetValue(agilePointer) is not uint cookie || cookie == 0) return null;

        var table = (NativeMethods.IGlobalInterfaceTable)new NativeMethods.StdGlobalInterfaceTable();
        var unknown = NativeMethods.IUnknownId;
        if (table.GetInterfaceFromGlobal(cookie, ref unknown, out var pointer) != 0 || pointer == IntPtr.Zero) return null;
        try { return Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
    }

    private static string UniquePath(string folder, string name)
    {
        var safe = MailExport.SafeName(name, "item");
        var stem = Path.GetFileNameWithoutExtension(safe);
        var extension = Path.GetExtension(safe);
        var path = Path.Combine(folder, safe);
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{stem} ({i}){extension}");
        return path;
    }

    private static class NativeMethods
    {
        public const uint StgmCreate = 0x1000;
        public const uint StgmReadWrite = 0x2;
        public const uint StgmShareExclusive = 0x10;

        [DllImport("kernel32.dll")] public static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] public static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("kernel32.dll")] public static extern UIntPtr GlobalSize(IntPtr handle);
        [DllImport("ole32.dll")] public static extern void ReleaseStgMedium(ref STGMEDIUM medium);

        [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
        public static extern int StgCreateDocfile(string name, uint mode, uint reserved, out IStorage storage);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? file, int length);

        [ComImport, Guid("0000000B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IStorage
        {
            // Only CopyTo and Commit are called; the rest keep the vtable in order.
            [PreserveSig] int CreateStream();
            [PreserveSig] int OpenStream();
            [PreserveSig] int CreateStorage();
            [PreserveSig] int OpenStorage();
            [PreserveSig] int CopyTo(uint excludeCount, IntPtr exclude, IntPtr snbExclude, IStorage target);
            [PreserveSig] int MoveElementTo();
            [PreserveSig] int Commit(uint flags);
        }

        public static readonly Guid IUnknownId = new("00000000-0000-0000-C000-000000000046");

        [ComImport, Guid("00000146-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IGlobalInterfaceTable
        {
            [PreserveSig] int RegisterInterfaceInGlobal(IntPtr unknown, ref Guid id, out uint cookie);
            [PreserveSig] int RevokeInterfaceFromGlobal(uint cookie);
            [PreserveSig] int GetInterfaceFromGlobal(uint cookie, ref Guid id, out IntPtr pointer);
        }

        [ComImport, Guid("00000323-0000-0000-C000-000000000046")]
        public class StdGlobalInterfaceTable { }

        [ComImport, Guid("3D8B0590-F691-11d2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDataObjectAsyncCapability
        {
            [PreserveSig] int SetAsyncMode(int doOpAsync);
            [PreserveSig] int GetAsyncMode(out int isOpAsync);
            [PreserveSig] int StartOperation(IntPtr bindContext);
            [PreserveSig] int InOperation(out int inAsyncOp);
            [PreserveSig] int EndOperation(int result, IntPtr bindContext, uint effects);
        }
    }
}

/// <summary>
/// Chromium's custom drag data: a base::Pickle of (type, value) string pairs,
/// each a 32-bit length in UTF-16 units and the text, padded to four bytes.
/// </summary>
internal static class ChromiumPickle
{
    public static List<string> ReadValues(byte[] data)
    {
        var values = new List<string>();
        try
        {
            var pos = 4; // payload size
            var count = BitConverter.ToUInt32(data, pos);
            pos += 4;
            for (var i = 0; i < count && pos < data.Length; i++)
            {
                ReadString(data, ref pos); // type
                values.Add(ReadString(data, ref pos));
            }
        }
        catch (ArgumentException) { }
        return values;
    }

    private static string ReadString(byte[] data, ref int pos)
    {
        var length = BitConverter.ToInt32(data, pos) * 2;
        pos += 4;
        if (length < 0 || pos + length > data.Length) throw new ArgumentException("Pickle string runs past the end.");
        var text = Encoding.Unicode.GetString(data, pos, length);
        pos += length + (4 - length % 4) % 4;
        return text;
    }
}
