using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Reads a value written by V8's ValueSerializer, the format Chromium stores
/// IndexedDB values in. Objects come back as dictionaries keyed by property
/// name, arrays as lists, numbers as doubles, dates as <see cref="DateTime"/>
/// (UTC), and <c>undefined</c> and <c>null</c> as null. Only what plain data
/// needs is supported; a host object (a Blob, a File) throws.
/// See https://github.com/v8/v8/blob/main/src/objects/value-serializer.cc.
/// </summary>
public sealed class V8ValueReader
{
    private readonly byte[] _data;
    private int _pos;
    private readonly List<object?> _objects = new();
    private int _version;

    private V8ValueReader(byte[] data, int offset)
    {
        _data = data;
        _pos = offset;
    }

    /// <summary>Reads one value, header included, starting at <paramref name="offset"/>.</summary>
    public static object? Read(byte[] data, int offset = 0)
    {
        var reader = new V8ValueReader(data, offset);
        if (reader.ReadTag() != 0xFF) throw new InvalidDataException("V8: no version header.");
        reader._version = (int)reader.ReadVarint();
        return reader.ReadObject();
    }

    private object? ReadObject()
    {
        var value = ReadObjectInternal();
        // A typed array is an ArrayBuffer followed by a view on it.
        if (PeekTag() == (byte)'V')
        {
            ReadTag();
            ReadVarint(); // subtag
            ReadVarint(); // byte offset
            ReadVarint(); // byte length
            if (_version >= 14) ReadVarint(); // flags
        }
        return value;
    }

    private object? ReadObjectInternal()
    {
        var tag = ReadTag();
        switch ((char)tag)
        {
            case '?': // verify object count: obsolete, ignored
                ReadVarint();
                return ReadObjectInternal();
            case '_': case '-': case '0': return null;
            case 'T': return true;
            case 'F': return false;
            case 'I':
                var zigzag = ReadVarint();
                return (double)(long)((zigzag >> 1) ^ (ulong)-(long)(zigzag & 1));
            case 'U': return (double)ReadVarint();
            case 'N': return ReadDouble();
            case 'Z': ReadBigInt(); return null;
            case 'S': return ReadString(Encoding.UTF8);
            case '"': return ReadString(Latin1);
            case 'c': return ReadString(Encoding.Unicode);
            case '^':
                var id = (int)ReadVarint();
                if (id < 0 || id >= _objects.Count) throw new InvalidDataException("V8: bad object reference.");
                return _objects[id];
            case 'o': return ReadJsObject();
            case 'a': return ReadSparseArray();
            case 'A': return ReadDenseArray();
            case 'D':
                var date = DateTime.SpecifyKind(new DateTime(1970, 1, 1), DateTimeKind.Utc).AddMilliseconds(ReadDouble());
                _objects.Add(date);
                return date;
            case 'y': return Wrapped(true);
            case 'x': return Wrapped(false);
            case 'n': return Wrapped(ReadDouble());
            case 'z': ReadBigInt(); return Wrapped(null);
            case 's': return Wrapped(ReadObjectInternal());
            case 'R':
                var pattern = ReadObjectInternal();
                ReadVarint(); // flags
                _objects.Add(pattern);
                return pattern;
            case ';': return ReadMap();
            case '\'': return ReadSet();
            case 'B':
                var length = (int)ReadVarint();
                var buffer = ReadBytes(length);
                _objects.Add(buffer);
                return buffer;
            default:
                throw new InvalidDataException($"V8: unsupported tag 0x{tag:X2}.");
        }
    }

    private object? Wrapped(object? value)
    {
        _objects.Add(value);
        return value;
    }

    private Dictionary<string, object?> ReadJsObject()
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        _objects.Add(result);
        ReadProperties((byte)'{', (k, v) => result[k] = v);
        ReadVarint(); // property count
        return result;
    }

    private List<object?> ReadSparseArray()
    {
        var length = (int)ReadVarint();
        var result = new List<object?>(Math.Min(length, 4096));
        _objects.Add(result);
        ReadProperties((byte)'@', (k, v) => SetIndex(result, k, v));
        ReadVarint(); // property count
        ReadVarint(); // length
        return result;
    }

    private List<object?> ReadDenseArray()
    {
        var length = (int)ReadVarint();
        if (length < 0 || length > _data.Length) throw new InvalidDataException("V8: bad array length.");
        var result = new List<object?>(length);
        _objects.Add(result);
        for (var i = 0; i < length; i++) result.Add(ReadObject());
        ReadProperties((byte)'$', (k, v) => SetIndex(result, k, v));
        ReadVarint(); // property count
        ReadVarint(); // length
        return result;
    }

    private Dictionary<string, object?> ReadMap()
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        _objects.Add(result);
        while (PeekTag() != (byte)':')
        {
            var key = KeyText(ReadObject());
            result[key] = ReadObject();
        }
        ReadTag();
        ReadVarint(); // length
        return result;
    }

    private List<object?> ReadSet()
    {
        var result = new List<object?>();
        _objects.Add(result);
        while (PeekTag() != (byte)',') result.Add(ReadObject());
        ReadTag();
        ReadVarint(); // length
        return result;
    }

    private void ReadProperties(byte endTag, Action<string, object?> add)
    {
        while (PeekTag() != endTag)
        {
            var key = KeyText(ReadObject());
            add(key, ReadObject());
        }
        ReadTag();
    }

    private static void SetIndex(List<object?> list, string key, object? value)
    {
        if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index)) return;
        if (index > 1_000_000) return;
        while (list.Count <= index) list.Add(null);
        list[index] = value;
    }

    private static string KeyText(object? key) => key switch
    {
        string s => s,
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        null => "",
        _ => Convert.ToString(key, CultureInfo.InvariantCulture) ?? "",
    };

    private void ReadBigInt()
    {
        var bitfield = ReadVarint();
        var bytes = (int)(bitfield >> 1);
        ReadBytes(bytes);
    }

    private string ReadString(Encoding encoding)
    {
        var length = (int)ReadVarint();
        if (length < 0 || _pos + length > _data.Length) throw new InvalidDataException("V8: string runs past the end.");
        var text = encoding.GetString(_data, _pos, length);
        _pos += length;
        return text;
    }

    private byte[] ReadBytes(int length)
    {
        if (length < 0 || _pos + length > _data.Length) throw new InvalidDataException("V8: data runs past the end.");
        var bytes = new byte[length];
        Buffer.BlockCopy(_data, _pos, bytes, 0, length);
        _pos += length;
        return bytes;
    }

    private double ReadDouble()
    {
        if (_pos + 8 > _data.Length) throw new InvalidDataException("V8: number runs past the end.");
        var value = BitConverter.ToDouble(_data, _pos);
        _pos += 8;
        return value;
    }

    private byte ReadTag()
    {
        while (true)
        {
            if (_pos >= _data.Length) throw new InvalidDataException("V8: data ends early.");
            var tag = _data[_pos++];
            if (tag != 0) return tag; // 0 is padding
        }
    }

    private byte PeekTag()
    {
        var saved = _pos;
        try { return _pos < _data.Length ? ReadTag() : (byte)0; }
        catch (InvalidDataException) { return 0; }
        finally { _pos = saved; }
    }

    private ulong ReadVarint() => LevelDbReader.ReadVarint(_data, ref _pos);

    private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
}
