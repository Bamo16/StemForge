namespace StemForge.Core.Downloading;

/// <summary>
/// A picture's width and height, read from the header of the formats a thumbnail comes in (JPEG,
/// PNG, WebP), so a saved cover can be measured with no image library or external tool.
/// </summary>
public static class ImageSize
{
    /// <summary>The size, or null when <paramref name="picture"/> is none of those formats.</summary>
    public static (int Width, int Height)? Read(Stream picture)
    {
        var head = new byte[30];
        var read = picture.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);

        if (read >= 24 && head[0] is 0x89 && head.AsSpan(1, 3).SequenceEqual("PNG"u8))
            return (BigEndian(head, 16), BigEndian(head, 20));

        if (read >= 4 && head[0] is 0xFF && head[1] is 0xD8)
            return Jpeg(picture);

        if (read >= 30 && head.AsSpan(0, 4).SequenceEqual("RIFF"u8))
            return WebP(head);

        return null;
    }

    private static int BigEndian(byte[] b, int at) =>
        (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];

    // Walks the segments to the start-of-frame, the one that states the size.
    private static (int, int)? Jpeg(Stream picture)
    {
        picture.Position = 2;
        var segment = new byte[7];

        while (true)
        {
            int marker;

            do marker = picture.ReadByte();
            while (marker is not 0xFF and not -1);

            do marker = picture.ReadByte();
            while (marker is 0xFF);

            if (marker is -1)
                return null;

            // Markers that stand alone, with no length after them.
            if (marker is 0x01 or (>= 0xD0 and <= 0xD9))
                continue;

            if (picture.ReadAtLeast(segment, 7, throwOnEndOfStream: false) < 7)
                return null;

            if (marker is (>= 0xC0 and <= 0xCF) and not 0xC4 and not 0xC8 and not 0xCC)
                return ((segment[5] << 8) | segment[6], (segment[3] << 8) | segment[4]);

            picture.Seek(((segment[0] << 8) | segment[1]) - 7, SeekOrigin.Current);
        }
    }

    private static (int, int)? WebP(byte[] b) =>
        (char)b[15] switch
        {
            'X' => (
                1 + (b[24] | (b[25] << 8) | (b[26] << 16)),
                1 + (b[27] | (b[28] << 8) | (b[29] << 16))
            ),
            ' ' => ((b[26] | (b[27] << 8)) & 0x3FFF, (b[28] | (b[29] << 8)) & 0x3FFF),
            'L' => (
                1 + ((b[21] | (b[22] << 8)) & 0x3FFF),
                1 + (((b[22] >> 6) | (b[23] << 2) | (b[24] << 10)) & 0x3FFF)
            ),
            _ => null,
        };
}
