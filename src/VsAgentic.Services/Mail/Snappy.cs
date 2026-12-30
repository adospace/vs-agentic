using System;
using System.IO;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Decompresses the raw Snappy format (no framing), which LevelDB uses for
/// its table blocks and Chromium's IndexedDB for large values.
/// See https://github.com/google/snappy/blob/main/format_description.txt.
/// </summary>
public static class Snappy
{
    public static byte[] Decompress(byte[] source) => Decompress(source, 0, source.Length);

    public static byte[] Decompress(byte[] source, int offset, int count)
    {
        var pos = offset;
        var end = offset + count;
        var length = ReadVarint(source, ref pos, end);
        if (length > int.MaxValue) throw new InvalidDataException("Snappy: block too large.");

        var output = new byte[length];
        var written = 0;
        while (pos < end)
        {
            var tag = source[pos++];
            int copyLength;
            int copyOffset;
            switch (tag & 3)
            {
                case 0:
                    var literal = tag >> 2;
                    if (literal >= 60)
                    {
                        var extra = literal - 59;
                        if (pos + extra > end) throw Truncated();
                        literal = 0;
                        for (var i = 0; i < extra; i++) literal |= source[pos++] << (8 * i);
                    }
                    literal++;
                    if (literal < 0 || pos + literal > end || written + literal > output.Length) throw Truncated();
                    Buffer.BlockCopy(source, pos, output, written, literal);
                    pos += literal;
                    written += literal;
                    continue;
                case 1:
                    if (pos + 1 > end) throw Truncated();
                    copyLength = ((tag >> 2) & 7) + 4;
                    copyOffset = ((tag >> 5) << 8) | source[pos++];
                    break;
                case 2:
                    if (pos + 2 > end) throw Truncated();
                    copyLength = (tag >> 2) + 1;
                    copyOffset = source[pos] | (source[pos + 1] << 8);
                    pos += 2;
                    break;
                default:
                    if (pos + 4 > end) throw Truncated();
                    copyLength = (tag >> 2) + 1;
                    copyOffset = BitConverter.ToInt32(source, pos);
                    pos += 4;
                    break;
            }

            if (copyOffset <= 0 || copyOffset > written || written + copyLength > output.Length)
                throw new InvalidDataException("Snappy: copy outside the output.");

            // Byte by byte: the source and the target may overlap, which is how
            // Snappy writes runs.
            var from = written - copyOffset;
            for (var i = 0; i < copyLength; i++) output[written + i] = output[from + i];
            written += copyLength;
        }

        if (written != output.Length) throw Truncated();
        return output;
    }

    private static ulong ReadVarint(byte[] source, ref int pos, int end)
    {
        ulong result = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (pos >= end) throw Truncated();
            var b = source[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
        }
        throw new InvalidDataException("Snappy: bad length.");
    }

    private static InvalidDataException Truncated() => new("Snappy: data ends early.");
}
