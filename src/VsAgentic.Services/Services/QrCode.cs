using System.Text;

namespace VsAgentic.Services.Services;

/// <summary>
/// A QR code (ISO/IEC 18004) for a short text, such as the address of a
/// remote control session, so a phone can open it from the screen.
///
/// Only what that needs: byte mode, error correction level M (15 % of the
/// code can be lost), versions 1 to 10 (up to 213 bytes of UTF-8). The mask
/// is chosen by the standard's penalty score. Written here rather than taken
/// from a package, so the extension carries no dependency for it.
/// </summary>
public sealed class QrCode
{
    /// <summary>The largest version this encoder makes.</summary>
    public const int MaxVersion = 10;

    private readonly bool[,] _modules;    // [y, x], true = dark
    private readonly bool[,] _isFunction; // finder, timing, alignment, format and version modules

    private QrCode(int version)
    {
        Version = version;
        Size = version * 4 + 17;
        _modules = new bool[Size, Size];
        _isFunction = new bool[Size, Size];
    }

    /// <summary>The version: 1 is 21×21 modules, each step adds 4.</summary>
    public int Version { get; }

    /// <summary>Modules per side, without the quiet zone.</summary>
    public int Size { get; }

    /// <summary>The mask the encoder chose (0–7).</summary>
    public int Mask { get; private set; }

    /// <summary>Whether the module at column <paramref name="x"/>, row <paramref name="y"/> is dark.</summary>
    public bool IsDark(int x, int y) => _modules[y, x];

    // ── Level M, versions 1–10 ────────────────────────────────────────────
    // Per version: error correction codewords per block, then the blocks as
    // (count, data codewords) pairs, short blocks first. ISO/IEC 18004 table 9.
    private static readonly int[] EccPerBlock = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
    private static readonly int[][] Blocks =
    {
        new int[0],
        new[] { 1, 16 },
        new[] { 1, 28 },
        new[] { 1, 44 },
        new[] { 2, 32 },
        new[] { 2, 43 },
        new[] { 4, 27 },
        new[] { 4, 31 },
        new[] { 2, 38, 2, 39 },
        new[] { 3, 36, 2, 37 },
        new[] { 4, 43, 1, 44 },
    };

    // Centres of the alignment patterns, per version. ISO/IEC 18004 annex E.
    private static readonly int[][] AlignmentPositions =
    {
        new int[0],
        new int[0],
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
        new[] { 6, 24, 42 },
        new[] { 6, 26, 46 },
        new[] { 6, 28, 50 },
    };

    private static int DataCodewords(int version)
    {
        var b = Blocks[version];
        var n = 0;
        for (var i = 0; i < b.Length; i += 2) n += b[i] * b[i + 1];
        return n;
    }

    /// <summary>
    /// Encodes <paramref name="text"/> as UTF-8 in the smallest version that
    /// holds it. Throws when it does not fit in version 10.
    /// </summary>
    public static QrCode Encode(string text, int? mask = null)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        var data = Encoding.UTF8.GetBytes(text);

        var version = 1;
        for (; version <= MaxVersion; version++)
        {
            var countBits = version < 10 ? 8 : 16;
            if (4 + countBits + data.Length * 8 <= DataCodewords(version) * 8) break;
        }
        if (version > MaxVersion)
            throw new ArgumentException($"Text of {data.Length} bytes does not fit in a version {MaxVersion} QR code.", nameof(text));

        var qr = new QrCode(version);
        var codewords = AddErrorCorrection(version, BuildDataCodewords(version, data));
        qr.DrawFunctionPatterns();
        qr.DrawCodewords(codewords);

        if (mask is { } fixedMask)
        {
            if (fixedMask < 0 || fixedMask > 7) throw new ArgumentOutOfRangeException(nameof(mask));
            qr.ApplyMask(fixedMask);
            qr.DrawFormatBits(fixedMask);
            qr.Mask = fixedMask;
            return qr;
        }

        var best = 0;
        var bestPenalty = int.MaxValue;
        for (var m = 0; m < 8; m++)
        {
            qr.ApplyMask(m);
            qr.DrawFormatBits(m);
            var penalty = qr.Penalty();
            if (penalty < bestPenalty)
            {
                best = m;
                bestPenalty = penalty;
            }
            qr.ApplyMask(m); // XOR again undoes it
        }
        qr.ApplyMask(best);
        qr.DrawFormatBits(best);
        qr.Mask = best;
        return qr;
    }

    // ── Data ──────────────────────────────────────────────────────────────

    private static byte[] BuildDataCodewords(int version, byte[] data)
    {
        var capacityBits = DataCodewords(version) * 8;
        var bits = new List<bool>(capacityBits);
        void Append(int value, int length)
        {
            for (var i = length - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
        }

        Append(0b0100, 4);                       // byte mode
        Append(data.Length, version < 10 ? 8 : 16);
        foreach (var b in data) Append(b, 8);

        Append(0, Math.Min(4, capacityBits - bits.Count)); // terminator
        Append(0, (8 - bits.Count % 8) % 8);               // to a whole byte

        var result = new byte[capacityBits / 8];
        for (var i = 0; i < bits.Count; i++)
            if (bits[i]) result[i >> 3] |= (byte)(0x80 >> (i & 7));
        for (int i = bits.Count / 8, pad = 0; i < result.Length; i++, pad ^= 1)
            result[i] = pad == 0 ? (byte)0xEC : (byte)0x11;
        return result;
    }

    /// <summary>
    /// Splits the data into blocks, adds each block's Reed–Solomon codewords,
    /// and interleaves: the data codewords column by column across blocks,
    /// then the error correction codewords the same way.
    /// </summary>
    private static byte[] AddErrorCorrection(int version, byte[] data)
    {
        var eccLength = EccPerBlock[version];
        var divisor = ReedSolomonDivisor(eccLength);
        var layout = Blocks[version];

        var dataBlocks = new List<byte[]>();
        var eccBlocks = new List<byte[]>();
        var offset = 0;
        for (var g = 0; g < layout.Length; g += 2)
        {
            for (var n = 0; n < layout[g]; n++)
            {
                var block = new byte[layout[g + 1]];
                Array.Copy(data, offset, block, 0, block.Length);
                offset += block.Length;
                dataBlocks.Add(block);
                eccBlocks.Add(ReedSolomonRemainder(block, divisor));
            }
        }

        var result = new List<byte>(data.Length + eccLength * dataBlocks.Count);
        var longest = dataBlocks.Max(b => b.Length);
        for (var i = 0; i < longest; i++)
            foreach (var block in dataBlocks)
                if (i < block.Length) result.Add(block[i]);
        for (var i = 0; i < eccLength; i++)
            foreach (var block in eccBlocks)
                result.Add(block[i]);
        return result.ToArray();
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = GfMultiply(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = GfMultiply(root, 0x02);
        }
        return result;
    }

    private static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[result.Length - 1] = 0;
            for (var i = 0; i < result.Length; i++)
                result[i] ^= GfMultiply(divisor[i], factor);
        }
        return result;
    }

    // Multiplication in GF(2^8) modulo x^8 + x^4 + x^3 + x^2 + 1.
    private static byte GfMultiply(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    // ── Function patterns ─────────────────────────────────────────────────

    private void SetFunction(int x, int y, bool dark)
    {
        _modules[y, x] = dark;
        _isFunction[y, x] = true;
    }

    private void DrawFunctionPatterns()
    {
        for (var i = 0; i < Size; i++)
        {
            SetFunction(6, i, i % 2 == 0);
            SetFunction(i, 6, i % 2 == 0);
        }

        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);

        var positions = AlignmentPositions[Version];
        var count = positions.Length;
        for (var i = 0; i < count; i++)
        {
            for (var j = 0; j < count; j++)
            {
                // Not over the three finder patterns.
                if (i == 0 && j == 0 || i == 0 && j == count - 1 || i == count - 1 && j == 0) continue;
                DrawAlignment(positions[i], positions[j]);
            }
        }

        DrawFormatBits(0); // reserves the area; drawn again with the chosen mask
        DrawVersionBits();
    }

    private void DrawFinder(int cx, int cy)
    {
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if (x < 0 || x >= Size || y < 0 || y >= Size) continue;
                var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunction(x, y, distance != 2 && distance != 4);
            }
        }
    }

    private void DrawAlignment(int cx, int cy)
    {
        for (var dy = -2; dy <= 2; dy++)
            for (var dx = -2; dx <= 2; dx++)
                SetFunction(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    /// <summary>
    /// The 15 format bits (level M is 00, then the mask), BCH-coded and
    /// XORed with 101010000010010, in both copies; plus the dark module.
    /// </summary>
    private void DrawFormatBits(int mask)
    {
        var data = (0b00 << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        var bits = ((data << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;

        for (var i = 0; i <= 5; i++) SetFunction(8, i, Bit(i));
        SetFunction(8, 7, Bit(6));
        SetFunction(8, 8, Bit(7));
        SetFunction(7, 8, Bit(8));
        for (var i = 9; i < 15; i++) SetFunction(14 - i, 8, Bit(i));

        for (var i = 0; i < 8; i++) SetFunction(Size - 1 - i, 8, Bit(i));
        for (var i = 8; i < 15; i++) SetFunction(8, Size - 15 + i, Bit(i));
        SetFunction(8, Size - 8, true);
    }

    /// <summary>The 18 version bits, BCH-coded, from version 7 on.</summary>
    private void DrawVersionBits()
    {
        if (Version < 7) return;
        var rem = Version;
        for (var i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        var bits = (Version << 12) | rem;
        for (var i = 0; i < 18; i++)
        {
            var dark = ((bits >> i) & 1) != 0;
            int a = Size - 11 + i % 3, b = i / 3;
            SetFunction(a, b, dark);
            SetFunction(b, a, dark);
        }
    }

    // ── Data placement and masks ──────────────────────────────────────────

    /// <summary>
    /// Places the codewords in the zigzag: two columns at a time from the
    /// right, upwards then downwards, skipping the vertical timing column.
    /// The remainder bits after the last codeword stay light.
    /// </summary>
    private void DrawCodewords(byte[] codewords)
    {
        var i = 0;
        var total = codewords.Length * 8;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < Size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? Size - 1 - vert : vert;
                    if (_isFunction[y, x] || i >= total) continue;
                    _modules[y, x] = ((codewords[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                    i++;
                }
            }
        }
    }

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (_isFunction[y, x]) continue;
                bool invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                if (invert) _modules[y, x] = !_modules[y, x];
            }
        }
    }

    /// <summary>
    /// The penalty score of ISO/IEC 18004 section 7.8.3: runs of five or more
    /// modules of one colour, 2×2 blocks, finder-like patterns, and the
    /// balance of dark and light. The mask with the lowest score is used.
    /// </summary>
    private int Penalty()
    {
        var penalty = 0;

        // Runs, in rows and in columns.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var a = 0; a < Size; a++)
            {
                var run = 1;
                for (var b = 1; b < Size; b++)
                {
                    bool prev = pass == 0 ? _modules[a, b - 1] : _modules[b - 1, a];
                    bool cur = pass == 0 ? _modules[a, b] : _modules[b, a];
                    if (cur == prev)
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty++;
                    }
                    else
                    {
                        run = 1;
                    }
                }
            }
        }

        // 2×2 blocks of one colour.
        for (var y = 0; y < Size - 1; y++)
            for (var x = 0; x < Size - 1; x++)
            {
                var c = _modules[y, x];
                if (c == _modules[y, x + 1] && c == _modules[y + 1, x] && c == _modules[y + 1, x + 1])
                    penalty += 3;
            }

        // 1:1:3:1:1 with four light modules on one side, in rows and columns.
        bool[] p1 = { true, false, true, true, true, false, true, false, false, false, false };
        bool[] p2 = { false, false, false, false, true, false, true, true, true, false, true };
        for (var pass = 0; pass < 2; pass++)
        {
            for (var a = 0; a < Size; a++)
            {
                for (var b = 0; b + 11 <= Size; b++)
                {
                    bool m1 = true, m2 = true;
                    for (var k = 0; k < 11 && (m1 || m2); k++)
                    {
                        var v = pass == 0 ? _modules[a, b + k] : _modules[b + k, a];
                        if (v != p1[k]) m1 = false;
                        if (v != p2[k]) m2 = false;
                    }
                    if (m1) penalty += 40;
                    if (m2) penalty += 40;
                }
            }
        }

        // Balance: 10 points for each full 5 % away from half dark.
        var dark = 0;
        foreach (var m in _modules) if (m) dark++;
        var total = Size * Size;
        var k5 = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        penalty += k5 * 10;

        return penalty;
    }
}
