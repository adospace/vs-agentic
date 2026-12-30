using System;
using System.IO;
using System.Text;

namespace VsAgentic.Services.Mail;

/// <summary>
/// Outlook keeps the body of many emails only as compressed RTF
/// (PR_RTF_COMPRESSED), with the HTML of an HTML email wrapped inside. This
/// expands it, as described in [MS-OXRTFCP]: a 16-byte header, then groups
/// of eight items behind a control byte, each a literal byte or a reference
/// into a 4096-byte dictionary that starts filled with a fixed RTF preamble.
/// </summary>
public static class CompressedRtf
{
    private const uint Compressed = 0x75465A4C;   // "LZFu"
    private const uint Uncompressed = 0x414C454D; // "MELA"

    private const string Preamble =
        "{\\rtf1\\ansi\\mac\\deff0\\deftab720{\\fonttbl;}{\\f0\\fnil \\froman \\fswiss \\fmodern \\fscript \\fdecor MS Sans SerifSymbolArialTimes New RomanCourier{\\colortbl\\red0\\green0\\blue0\r\n\\par \\pard\\plain\\f0\\fs20\\b\\i\\u\\tab\\tx";

    public static byte[] Decompress(byte[] data)
    {
        if (data.Length < 16) throw new InvalidDataException("RTF: header too short.");
        var compressedSize = BitConverter.ToUInt32(data, 0);
        var rawSize = BitConverter.ToUInt32(data, 4);
        var type = BitConverter.ToUInt32(data, 8);

        if (type == Uncompressed)
        {
            var length = (int)Math.Min(rawSize, (uint)(data.Length - 16));
            var plain = new byte[length];
            Buffer.BlockCopy(data, 16, plain, 0, length);
            return plain;
        }
        if (type != Compressed) throw new InvalidDataException("RTF: unknown compression.");

        var dictionary = new byte[4096];
        var preamble = Encoding.ASCII.GetBytes(Preamble);
        Buffer.BlockCopy(preamble, 0, dictionary, 0, preamble.Length);
        var write = preamble.Length;

        var output = new MemoryStream((int)Math.Min(rawSize, 16 * 1024 * 1024));
        var end = (int)Math.Min((long)data.Length, compressedSize + 4L);
        var pos = 16;
        while (pos < end)
        {
            var control = data[pos++];
            for (var bit = 0; bit < 8; bit++)
            {
                if (pos >= end) return output.ToArray();
                if ((control & (1 << bit)) == 0)
                {
                    Put(data[pos++]);
                    continue;
                }

                if (pos + 1 >= end) return output.ToArray();
                var word = (data[pos] << 8) | data[pos + 1];
                pos += 2;
                var offset = word >> 4;
                var count = (word & 0xF) + 2;
                if (offset == write) return output.ToArray(); // end marker
                for (var i = 0; i < count; i++) Put(dictionary[(offset + i) & 0xFFF]);
            }
        }
        return output.ToArray();

        void Put(byte b)
        {
            output.WriteByte(b);
            dictionary[write] = b;
            write = (write + 1) & 0xFFF;
        }
    }
}
