namespace VsAgentic.Services.Mail;

/// <summary>Reads the size in pixels from the header of a PNG, GIF, JPEG or BMP file.</summary>
public static class ImageSize
{
    public static bool TryRead(byte[] data, out int width, out int height)
    {
        width = height = 0;
        if (data.Length >= 24 && data[0] == 0x89 && data[1] == (byte)'P' && data[2] == (byte)'N' && data[3] == (byte)'G')
        {
            width = BigEndian32(data, 16);
            height = BigEndian32(data, 20);
            return width > 0 && height > 0;
        }
        if (data.Length >= 10 && data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F')
        {
            width = data[6] | (data[7] << 8);
            height = data[8] | (data[9] << 8);
            return width > 0 && height > 0;
        }
        if (data.Length >= 26 && data[0] == (byte)'B' && data[1] == (byte)'M')
        {
            width = System.Math.Abs(System.BitConverter.ToInt32(data, 18));
            height = System.Math.Abs(System.BitConverter.ToInt32(data, 22));
            return width > 0 && height > 0;
        }
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
            return TryReadJpeg(data, out width, out height);
        return false;
    }

    /// <summary>Walks the JPEG segments to the start-of-frame marker, which holds the size.</summary>
    private static bool TryReadJpeg(byte[] data, out int width, out int height)
    {
        width = height = 0;
        var pos = 2;
        while (pos + 9 < data.Length)
        {
            if (data[pos] != 0xFF) return false;
            var marker = data[pos + 1];
            if (marker == 0xFF) { pos++; continue; } // fill byte
            var isFrame = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isFrame)
            {
                height = (data[pos + 5] << 8) | data[pos + 6];
                width = (data[pos + 7] << 8) | data[pos + 8];
                return width > 0 && height > 0;
            }
            var length = (data[pos + 2] << 8) | data[pos + 3];
            if (length < 2) return false;
            pos += 2 + length;
        }
        return false;
    }

    private static int BigEndian32(byte[] data, int offset) =>
        (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
}
