using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace VsAgentic.Services.Mail;

/// <summary>One version of one key, as a LevelDB file holds it.</summary>
public sealed class LevelDbEntry
{
    public LevelDbEntry(byte[] key, ulong sequence, bool deleted, byte[] value)
    {
        Key = key;
        Sequence = sequence;
        Deleted = deleted;
        Value = value;
    }

    /// <summary>The user key, without LevelDB's sequence trailer.</summary>
    public byte[] Key { get; }

    /// <summary>Higher is newer. The newest version of a key is its value.</summary>
    public ulong Sequence { get; }

    /// <summary>A deletion marker: the key has no value from this version on.</summary>
    public bool Deleted { get; }

    public byte[] Value { get; }
}

/// <summary>
/// Reads a LevelDB directory without opening it as a database: every table
/// (.ldb, .sst) and every write-ahead log (.log), read only, shared with the
/// process that owns them. Nothing is locked or written, so the owner can go
/// on writing while this reads.
///
/// Keys come in no particular order and in every version still on disk.
/// The caller keeps the newest (<see cref="Newest"/>). The format is
/// https://github.com/google/leveldb/blob/main/doc/table_format.md and
/// https://github.com/google/leveldb/blob/main/doc/log_format.md.
/// </summary>
public static class LevelDbReader
{
    private const ulong TableMagic = 0xdb4775248b80fb57;
    private const int FooterSize = 48;
    private const int BlockTrailerSize = 5;
    private const int LogBlockSize = 32768;
    private const int LogHeaderSize = 7;

    private static readonly Regex DataFile = new(@"^\d{6}\.(ldb|sst|log)$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Calls <paramref name="onEntry"/> for every key that <paramref name="wantKey"/>
    /// accepts. The filter sees the key in a reused buffer (bytes
    /// <c>0..length</c>); only accepted entries are copied. Tables are read
    /// oldest first, logs last, but the caller must still compare sequences.
    /// A damaged block or record is skipped, not fatal.
    /// </summary>
    /// <param name="wantBlock">
    /// Optional. Asked for each data block of a table with the bounds of its
    /// keys: every key in the block is above the first argument and at most
    /// the second (both internal keys, trailer included). A block it refuses
    /// is not decompressed. The first block of each table is always read, as
    /// nothing before it gives its lower bound.
    /// </param>
    public static void Scan(string directory, Func<byte[], int, bool> wantKey, Action<LevelDbEntry> onEntry,
        Func<byte[], byte[], bool>? wantBlock = null)
    {
        var files = Directory.EnumerateFiles(directory)
            .Where(f => DataFile.IsMatch(Path.GetFileName(f)))
            .OrderBy(f => Path.GetExtension(f).Equals(".log", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var file in files)
        {
            try
            {
                // Shared with the owner, which may be writing the log or
                // deleting a table it has just compacted.
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
                if (file.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                    ScanLog(ReadRange(stream, 0, (int)stream.Length) ?? Array.Empty<byte>(), wantKey, onEntry);
                else
                    ScanTable(stream, wantKey, onEntry, wantBlock);
            }
            catch (IOException) { } // gone since the listing
            catch (UnauthorizedAccessException) { }
        }
    }

    private static byte[]? ReadRange(FileStream stream, long offset, int count)
    {
        if (offset < 0 || count < 0 || offset + count > stream.Length) return null;
        stream.Position = offset;
        var data = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = stream.Read(data, read, count - read);
            if (n == 0) return null;
            read += n;
        }
        return data;
    }

    /// <summary>Keeps the newest version of each key; drops keys whose newest version is a deletion.</summary>
    public static Dictionary<string, LevelDbEntry> Newest(IEnumerable<LevelDbEntry> entries)
    {
        var newest = new Dictionary<string, LevelDbEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var id = Convert.ToBase64String(entry.Key);
            if (!newest.TryGetValue(id, out var known) || known.Sequence < entry.Sequence)
                newest[id] = entry;
        }
        foreach (var id in newest.Where(p => p.Value.Deleted).Select(p => p.Key).ToList())
            newest.Remove(id);
        return newest;
    }

    // ---- tables -------------------------------------------------------------

    private static void ScanTable(FileStream stream, Func<byte[], int, bool> wantKey, Action<LevelDbEntry> onEntry,
        Func<byte[], byte[], bool>? wantBlock)
    {
        var footer = ReadRange(stream, stream.Length - FooterSize, FooterSize);
        if (footer is null || BitConverter.ToUInt64(footer, FooterSize - 8) != TableMagic) return;

        var pos = 0;
        ReadVarint(footer, ref pos); // metaindex offset
        ReadVarint(footer, ref pos); // metaindex size
        var indexOffset = (long)ReadVarint(footer, ref pos);
        var indexSize = (long)ReadVarint(footer, ref pos);

        byte[]? index;
        try { index = ReadBlock(stream, indexOffset, indexSize); }
        catch (InvalidDataException) { return; }
        if (index is null) return;

        // Each index entry holds a key at or above the last key of its block
        // and below the first key of the next one.
        var handles = new List<(long Offset, long Size, byte[] Upper)>();
        EachBlockEntry(index, (key, keyLength, value, valueOffset, valueLength) =>
        {
            var p = valueOffset;
            var offset = (long)ReadVarint(value, ref p);
            var size = (long)ReadVarint(value, ref p);
            var upper = new byte[keyLength];
            Buffer.BlockCopy(key, 0, upper, 0, keyLength);
            handles.Add((offset, size, upper));
        });

        var keyBuffer = new byte[256];
        byte[]? lower = null;
        for (var b = 0; b < handles.Count; b++)
        {
            var (offset, size, upper) = handles[b];
            var previous = lower;
            lower = upper;
            if (wantBlock is not null && previous is not null && !wantBlock(previous, upper)) continue;

            byte[]? block;
            try { block = ReadBlock(stream, offset, size); }
            catch (InvalidDataException) { continue; }
            if (block is null) continue;

            try
            {
                EachBlockEntry(block, (key, keyLength, value, valueOffset, valueLength) =>
                {
                    // An internal key ends in eight bytes: the sequence number
                    // shifted up by eight, and the kind of entry in the low byte.
                    if (keyLength < 8) return;
                    var userLength = keyLength - 8;
                    if (!wantKey(key, userLength)) return;

                    var trailer = BitConverter.ToUInt64(key, userLength);
                    var userKey = new byte[userLength];
                    Buffer.BlockCopy(key, 0, userKey, 0, userLength);
                    var bytes = new byte[valueLength];
                    Buffer.BlockCopy(value, valueOffset, bytes, 0, valueLength);
                    onEntry(new LevelDbEntry(userKey, trailer >> 8, (trailer & 0xFF) == 0, bytes));
                }, keyBuffer);
            }
            catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException)
            {
                // A damaged block costs its own entries only.
            }
        }
    }

    /// <summary>A block and its trailer: one byte of compression type, then a checksum.</summary>
    private static byte[]? ReadBlock(FileStream stream, long offset, long size)
    {
        if (size < 0 || size > int.MaxValue - BlockTrailerSize) return null;
        var data = ReadRange(stream, offset, (int)size + BlockTrailerSize);
        if (data is null) return null;
        switch (data[size])
        {
            case 0:
                var raw = new byte[size];
                Buffer.BlockCopy(data, 0, raw, 0, (int)size);
                return raw;
            case 1:
                return Snappy.Decompress(data, 0, (int)size);
            default:
                return null; // a compression this reader does not know
        }
    }

    private delegate void BlockEntryHandler(byte[] key, int keyLength, byte[] value, int valueOffset, int valueLength);

    private static void EachBlockEntry(byte[] block, BlockEntryHandler handle, byte[]? keyBuffer = null)
    {
        if (block.Length < 4) return;
        var restarts = BitConverter.ToInt32(block, block.Length - 4);
        var end = block.Length - (restarts + 1) * 4;
        if (end < 0) return;

        var key = keyBuffer ?? new byte[256];
        var keyLength = 0;
        var pos = 0;
        while (pos < end)
        {
            var shared = (int)ReadVarint(block, ref pos);
            var unshared = (int)ReadVarint(block, ref pos);
            var valueLength = (int)ReadVarint(block, ref pos);
            if (shared > keyLength || pos + unshared + valueLength > end)
                throw new InvalidDataException("LevelDB: damaged block entry.");

            if (shared + unshared > key.Length)
            {
                var bigger = new byte[Math.Max(key.Length * 2, shared + unshared)];
                Buffer.BlockCopy(key, 0, bigger, 0, keyLength);
                key = bigger;
            }
            Buffer.BlockCopy(block, pos, key, shared, unshared);
            keyLength = shared + unshared;
            pos += unshared;

            handle(key, keyLength, block, pos, valueLength);
            pos += valueLength;
        }
    }

    // ---- logs ---------------------------------------------------------------

    private static void ScanLog(byte[] data, Func<byte[], int, bool> wantKey, Action<LevelDbEntry> onEntry)
    {
        foreach (var batch in LogRecords(data))
        {
            try { ScanBatch(batch, wantKey, onEntry); }
            catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException)
            {
                // Entries before the damage stand, as in LevelDB.
            }
        }
    }

    /// <summary>Reassembles the records of a log file from their fragments.</summary>
    private static IEnumerable<byte[]> LogRecords(byte[] data)
    {
        List<byte[]>? fragments = null;
        for (var blockStart = 0; blockStart < data.Length; blockStart += LogBlockSize)
        {
            var blockEnd = Math.Min(blockStart + LogBlockSize, data.Length);
            var pos = blockStart;
            while (blockEnd - pos >= LogHeaderSize)
            {
                var length = data[pos + 4] | (data[pos + 5] << 8);
                var type = data[pos + 6];
                var start = pos + LogHeaderSize;
                if (type == 0 && length == 0) break; // zero padding: rest of the block is empty
                if (start + length > blockEnd) { fragments = null; break; }

                var fragment = new byte[length];
                Buffer.BlockCopy(data, start, fragment, 0, length);
                pos = start + length;

                switch (type)
                {
                    case 1: // full
                        fragments = null;
                        yield return fragment;
                        break;
                    case 2: // first
                        fragments = new List<byte[]> { fragment };
                        break;
                    case 3: // middle
                        fragments?.Add(fragment);
                        break;
                    case 4: // last
                        if (fragments is null) break;
                        fragments.Add(fragment);
                        var whole = new byte[fragments.Sum(f => f.Length)];
                        var at = 0;
                        foreach (var f in fragments) { Buffer.BlockCopy(f, 0, whole, at, f.Length); at += f.Length; }
                        fragments = null;
                        yield return whole;
                        break;
                    default:
                        fragments = null;
                        break;
                }
            }
        }
    }

    private static void ScanBatch(byte[] batch, Func<byte[], int, bool> wantKey, Action<LevelDbEntry> onEntry)
    {
        if (batch.Length < 12) return;
        var sequence = BitConverter.ToUInt64(batch, 0);
        var count = BitConverter.ToUInt32(batch, 8);
        var pos = 12;
        for (uint i = 0; i < count && pos < batch.Length; i++)
        {
            var kind = batch[pos++];
            if (kind > 1) throw new InvalidDataException("LevelDB: damaged batch.");
            var keyLength = (int)ReadVarint(batch, ref pos);
            if (pos + keyLength > batch.Length) throw new InvalidDataException("LevelDB: damaged batch.");
            var keyStart = pos;
            pos += keyLength;

            var valueStart = pos;
            var valueLength = 0;
            if (kind == 1)
            {
                valueLength = (int)ReadVarint(batch, ref pos);
                valueStart = pos;
                if (pos + valueLength > batch.Length) throw new InvalidDataException("LevelDB: damaged batch.");
                pos += valueLength;
            }

            var key = new byte[keyLength];
            Buffer.BlockCopy(batch, keyStart, key, 0, keyLength);
            if (!wantKey(key, keyLength)) continue;

            var value = new byte[valueLength];
            Buffer.BlockCopy(batch, valueStart, value, 0, valueLength);
            onEntry(new LevelDbEntry(key, sequence + i, kind == 0, value));
        }
    }

    internal static ulong ReadVarint(byte[] data, ref int pos)
    {
        ulong result = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (pos >= data.Length) throw new InvalidDataException("LevelDB: varint runs past the end.");
            var b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
        }
        throw new InvalidDataException("LevelDB: bad varint.");
    }
}
