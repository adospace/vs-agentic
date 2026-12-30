using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Reads records out of a Chromium IndexedDB folder (the LevelDB directory
/// and its <c>.blob</c> sibling) without a browser. Read only, for records
/// whose key is a string. The layout is described in
/// https://chromium.googlesource.com/chromium/src/+/main/content/browser/indexed_db/docs/leveldb_coding_scheme.md.
///
/// One call scans the whole directory once. It collects the database and
/// object store names, and every record whose string key starts with one of
/// the given prefixes, in any store of any database. The caller then picks
/// records by database name, store name and key.
/// </summary>
public sealed class ChromiumIndexedDb
{
    private const byte DatabaseNameType = 201;
    private const byte ObjectStoreMetaType = 50;
    private const int DataIndex = 1;
    private const int BlobEntryIndex = 3;

    private readonly string? _blobDirectory;
    private readonly Dictionary<long, string> _databaseNames = new();
    private readonly Dictionary<(long Db, long Store), string> _storeNames = new();
    private readonly Dictionary<(long Db, long Store, string Key), LevelDbEntry> _records = new();
    private readonly Dictionary<(long Db, long Store, string Key), LevelDbEntry> _blobEntries = new();

    private ChromiumIndexedDb(string? blobDirectory) => _blobDirectory = blobDirectory;

    /// <summary>
    /// Reads the records of the given object stores whose key starts with
    /// any of <paramref name="keyPrefixes"/>.
    ///
    /// Two passes. The first reads the metadata: the names of the databases
    /// and their object stores. The second reads the stores asked for. Keys
    /// are sorted by database, object store and index first, and each table
    /// block knows the range of its keys, so both passes skip every block that
    /// cannot hold what they look for. Without that, a cache of a few hundred
    /// megabytes takes seconds to decompress.
    /// </summary>
    /// <param name="fullScan">Reads every block; for checking the skipping.</param>
    public static ChromiumIndexedDb Load(string levelDbDirectory, string? blobDirectory,
        IReadOnlyCollection<(string Database, string Store)> stores, IReadOnlyCollection<string> keyPrefixes,
        bool fullScan = false)
    {
        var db = new ChromiumIndexedDb(blobDirectory);

        var meta = new List<LevelDbEntry>();
        LevelDbReader.Scan(levelDbDirectory,
            (key, length) => TryReadPrefix(key, length, out _, out var s, out var i, out _) && s == 0 && i == 0,
            meta.Add,
            fullScan ? null : MayHoldMetadata);
        db.ReadMetadata(LevelDbReader.Newest(meta).Values);

        var targets = new HashSet<(long Db, long Store)>();
        foreach (var (databaseName, storeName) in stores)
        {
            foreach (var store in db._storeNames)
            {
                if (store.Value == storeName && db._databaseNames.TryGetValue(store.Key.Db, out var name) && name == databaseName)
                    targets.Add(store.Key);
            }
        }
        if (targets.Count == 0) return db;

        var prefixTexts = keyPrefixes.Where(p => p.Length > 0).ToArray();
        var prefixes = prefixTexts.Select(p => Encoding.BigEndianUnicode.GetBytes(p)).ToArray();
        var data = new List<LevelDbEntry>();
        LevelDbReader.Scan(levelDbDirectory, (key, length) =>
        {
            if (!TryReadPrefix(key, length, out var dbId, out var storeId, out var indexId, out var at)) return false;
            if (indexId != DataIndex && indexId != BlobEntryIndex) return false;
            return targets.Contains((dbId, storeId)) && StringKeyStartsWith(key, at, length, prefixes);
        }, data.Add, fullScan ? null : (lower, upper) =>
            targets.Any(t => MayHold(lower, upper, t.Db, t.Store)) && MayHoldKey(lower, upper, prefixTexts));

        foreach (var entry in LevelDbReader.Newest(data).Values)
        {
            TryReadPrefix(entry.Key, entry.Key.Length, out var dbId, out var storeId, out var indexId, out var at);
            var key = ReadStringKey(entry.Key, at);
            if (key is null) continue;
            (indexId == DataIndex ? db._records : db._blobEntries)[(dbId, storeId, key)] = entry;
        }

        return db;
    }

    /// <summary>
    /// Whether keys between <paramref name="lower"/> and <paramref name="upper"/>
    /// can include metadata, whose prefix is (database, 0, 0). True when the
    /// range reaches into another database, whose metadata comes first, or
    /// starts inside metadata.
    /// </summary>
    internal static bool MayHoldMetadata(byte[] lower, byte[] upper)
    {
        if (!TryReadPrefix(lower, lower.Length, out var lowDb, out var lowStore, out var lowIndex, out _)
            || !TryReadPrefix(upper, upper.Length, out var highDb, out _, out _, out _))
            return true;
        return lowDb != highDb || (lowStore == 0 && lowIndex == 0);
    }

    /// <summary>
    /// Whether keys between <paramref name="lower"/> and <paramref name="upper"/>
    /// can belong to the records or blob entries of one object store, whose
    /// prefixes run from (database, store, 1) to (database, store, 3).
    /// </summary>
    internal static bool MayHold(byte[] lower, byte[] upper, long dbId, long storeId)
    {
        if (!TryReadPrefix(lower, lower.Length, out var lowDb, out var lowStore, out var lowIndex, out _)
            || !TryReadPrefix(upper, upper.Length, out var highDb, out var highStore, out var highIndex, out _))
            return true;
        var startsAfter = Compare(lowDb, lowStore, lowIndex, dbId, storeId, BlobEntryIndex) > 0;
        var endsBefore = Compare(highDb, highStore, highIndex, dbId, storeId, DataIndex) < 0;
        return !startsAfter && !endsBefore;
    }

    /// <summary>
    /// Inside one store and index, string keys sort by UTF-16 code unit, as
    /// <see cref="string.CompareOrdinal(string, string)"/> does. When both
    /// bounds are string keys of the same store and index, a block between
    /// them can only hold a key starting with a prefix if that prefix's range
    /// overlaps the block's. Any other pair of bounds says yes.
    /// </summary>
    internal static bool MayHoldKey(byte[] lower, byte[] upper, string[] prefixes)
    {
        if (prefixes.Length == 0) return false;
        if (!TryReadPrefix(lower, lower.Length, out var lowDb, out var lowStore, out var lowIndex, out var lowAt)
            || !TryReadPrefix(upper, upper.Length, out var highDb, out var highStore, out var highIndex, out var highAt)
            || lowDb != highDb || lowStore != highStore || lowIndex != highIndex)
            return true;

        string? low, high;
        try
        {
            low = ReadStringKey(lower, lowAt);
            high = ReadStringKey(upper, highAt);
        }
        catch (InvalidDataException)
        {
            return true;
        }
        if (low is null || high is null) return true;

        foreach (var prefix in prefixes)
        {
            var belowBlock = string.CompareOrdinal(prefix, low) < 0 && !low.StartsWith(prefix, StringComparison.Ordinal);
            var aboveBlock = string.CompareOrdinal(prefix, high) > 0;
            if (!belowBlock && !aboveBlock) return true;
        }
        return false;
    }

    private static int Compare(long db1, long store1, long index1, long db2, long store2, long index2)
    {
        if (db1 != db2) return db1.CompareTo(db2);
        if (store1 != store2) return store1.CompareTo(store2);
        return index1.CompareTo(index2);
    }

    /// <summary>The names of every database found, for diagnostics.</summary>
    public IReadOnlyCollection<string> DatabaseNames => _databaseNames.Values;

    /// <summary>The keys of the records read from one store.</summary>
    public IEnumerable<string> KeysOf(string databaseName, string storeName) =>
        _records.Keys
            .Where(k => _storeNames.TryGetValue((k.Db, k.Store), out var s) && s == storeName
                && _databaseNames.TryGetValue(k.Db, out var d) && d == databaseName)
            .Select(k => k.Key);

    /// <summary>
    /// The value stored under <paramref name="key"/>, decoded; null when the
    /// database, the store or the record is missing.
    /// </summary>
    public object? Get(string databaseName, string storeName, string key)
    {
        foreach (var pair in _storeNames)
        {
            var store = pair.Key;
            if (pair.Value != storeName) continue;
            if (!_databaseNames.TryGetValue(store.Db, out var dbName) || dbName != databaseName) continue;
            if (!_records.TryGetValue((store.Db, store.Store, key), out var entry)) continue;
            return DecodeValue(store.Db, store.Store, key, entry.Value);
        }
        return null;
    }

    // ---- keys ---------------------------------------------------------------

    /// <summary>
    /// Every key starts with a prefix of three little-endian numbers: the
    /// database, the object store and the index. The first byte gives their
    /// sizes: three bits, three bits and two bits, each one less than the size.
    /// </summary>
    internal static bool TryReadPrefix(byte[] key, int length, out long dbId, out long storeId, out long indexId, out int next)
    {
        dbId = storeId = indexId = 0;
        next = 0;
        if (length < 1) return false;
        var sizes = key[0];
        var dbSize = ((sizes >> 5) & 7) + 1;
        var storeSize = ((sizes >> 2) & 7) + 1;
        var indexSize = (sizes & 3) + 1;
        if (1 + dbSize + storeSize + indexSize > length) return false;
        var pos = 1;
        dbId = ReadLittleEndian(key, ref pos, dbSize);
        storeId = ReadLittleEndian(key, ref pos, storeSize);
        indexId = ReadLittleEndian(key, ref pos, indexSize);
        next = pos;
        return true;
    }

    private static long ReadLittleEndian(byte[] data, ref int pos, int size)
    {
        long value = 0;
        for (var i = 0; i < size; i++) value |= (long)data[pos + i] << (8 * i);
        pos += size;
        return value;
    }

    /// <summary>A string key: type byte 1, length in characters as a varint, UTF-16 big-endian.</summary>
    internal static bool StringKeyStartsWith(byte[] key, int at, int length, byte[][] prefixes)
    {
        if (at >= length || key[at] != 1) return false;
        var pos = at + 1;
        while (pos < length && (key[pos] & 0x80) != 0) pos++;
        pos++;
        var available = length - pos;
        foreach (var prefix in prefixes)
        {
            if (prefix.Length > available) continue;
            var match = true;
            for (var i = 0; i < prefix.Length; i++)
            {
                if (key[pos + i] != prefix[i]) { match = false; break; }
            }
            if (match) return true;
        }
        return false;
    }

    internal static string? ReadStringKey(byte[] key, int at)
    {
        if (at >= key.Length || key[at] != 1) return null;
        var pos = at + 1;
        var chars = (int)LevelDbReader.ReadVarint(key, ref pos);
        if (chars < 0 || pos + chars * 2 > key.Length) return null;
        return Encoding.BigEndianUnicode.GetString(key, pos, chars * 2);
    }

    /// <summary>Encodes a string key as Chromium does, for tests.</summary>
    public static byte[] EncodeStringKey(string value)
    {
        var bytes = new List<byte> { 1 };
        var length = (ulong)value.Length;
        do
        {
            var b = (byte)(length & 0x7F);
            length >>= 7;
            if (length != 0) b |= 0x80;
            bytes.Add(b);
        } while (length != 0);
        bytes.AddRange(Encoding.BigEndianUnicode.GetBytes(value));
        return bytes.ToArray();
    }

    private void ReadMetadata(IEnumerable<LevelDbEntry> entries)
    {
        foreach (var entry in entries)
        {
            var key = entry.Key;
            if (!TryReadPrefix(key, key.Length, out var dbId, out _, out _, out var pos) || pos >= key.Length) continue;
            try
            {
                if (dbId == 0 && key[pos] == DatabaseNameType)
                {
                    // Origin and name, each a varint length in characters and UTF-16 big-endian.
                    pos++;
                    var originLength = (int)LevelDbReader.ReadVarint(key, ref pos);
                    pos += originLength * 2;
                    var nameLength = (int)LevelDbReader.ReadVarint(key, ref pos);
                    if (pos + nameLength * 2 > key.Length) continue;
                    var name = Encoding.BigEndianUnicode.GetString(key, pos, nameLength * 2);
                    long id = 0;
                    for (var i = 0; i < entry.Value.Length && i < 8; i++) id |= (long)entry.Value[i] << (8 * i);
                    _databaseNames[id] = name;
                }
                else if (dbId != 0 && key[pos] == ObjectStoreMetaType)
                {
                    pos++;
                    var storeId = (long)LevelDbReader.ReadVarint(key, ref pos);
                    if (pos < key.Length && key[pos] == 0) // 0: the store's name
                        _storeNames[(dbId, storeId)] = Encoding.BigEndianUnicode.GetString(entry.Value);
                }
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    // ---- values -------------------------------------------------------------

    private object? DecodeValue(long dbId, long storeId, string key, byte[] value)
    {
        // A varint version of the record, then Blink's envelope.
        var pos = 0;
        LevelDbReader.ReadVarint(value, ref pos);
        return DecodeEnvelope(dbId, storeId, key, value, pos, depth: 0);
    }

    /// <summary>
    /// Blink's envelope: 0xFF and Blink's wire version. Version 17 is a
    /// marker for a value that is wrapped: 1 means it was moved to a blob
    /// file, 2 that it is Snappy-compressed. From version 21 a 13-byte trailer
    /// follows. Then V8's own data starts.
    /// </summary>
    private object? DecodeEnvelope(long dbId, long storeId, string key, byte[] value, int pos, int depth)
    {
        if (depth > 3) throw new InvalidDataException("IndexedDB: value wrapped too deep.");
        if (pos >= value.Length || value[pos] != 0xFF) throw new InvalidDataException("IndexedDB: no Blink envelope.");
        pos++;
        var version = LevelDbReader.ReadVarint(value, ref pos);

        if (version == 17)
        {
            var kind = value[pos++];
            if (kind == 1)
            {
                LevelDbReader.ReadVarint(value, ref pos); // size
                var index = (int)LevelDbReader.ReadVarint(value, ref pos);
                var blob = ReadBlob(dbId, storeId, key, index);
                return blob is null ? null : DecodeEnvelope(dbId, storeId, key, blob, 0, depth + 1);
            }
            if (kind == 2)
            {
                var plain = Snappy.Decompress(value, pos, value.Length - pos);
                return DecodeEnvelope(dbId, storeId, key, plain, 0, depth + 1);
            }
            throw new InvalidDataException("IndexedDB: unknown value wrapping.");
        }

        if (version >= 21) pos += 13; // trailer: tag, offset, length
        return V8ValueReader.Read(value, pos);
    }

    /// <summary>
    /// A value too large for LevelDB lives in a file under the blob folder:
    /// <c>{database:x}/{number >> 8:x2}/{number:x}</c>. The record's blob entry
    /// lists its external objects; the envelope names one by position.
    /// </summary>
    private byte[]? ReadBlob(long dbId, long storeId, string key, int index)
    {
        if (_blobDirectory is null) return null;
        if (!_blobEntries.TryGetValue((dbId, storeId, key), out var entry)) return null;

        var data = entry.Value;
        var pos = 0;
        for (var i = 0; pos < data.Length; i++)
        {
            var type = data[pos++];
            if (type > 1) return null; // a file system handle: not a value
            var number = (long)LevelDbReader.ReadVarint(data, ref pos);
            var mimeLength = (int)LevelDbReader.ReadVarint(data, ref pos);
            pos += mimeLength * 2;
            LevelDbReader.ReadVarint(data, ref pos); // size
            if (type == 1)
            {
                var nameLength = (int)LevelDbReader.ReadVarint(data, ref pos);
                pos += nameLength * 2;
                LevelDbReader.ReadVarint(data, ref pos); // last modified
            }

            if (i != index) continue;
            var path = Path.Combine(_blobDirectory, dbId.ToString("x"), (number >> 8).ToString("x2"), number.ToString("x"));
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[stream.Length];
            var read = 0;
            while (read < bytes.Length)
            {
                var n = stream.Read(bytes, read, bytes.Length - read);
                if (n == 0) break;
                read += n;
            }
            return bytes;
        }
        return null;
    }
}
