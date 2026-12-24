namespace StemForge.Tests.TestDoubles;

/// <summary>The smallest headers that state a picture's size, one per format YouTube serves.</summary>
internal static class TestPictures
{
    public static byte[] Png(int width, int height) =>
        [
            0x89,
            0x50,
            0x4E,
            0x47,
            0x0D,
            0x0A,
            0x1A,
            0x0A,
            0,
            0,
            0,
            13,
            (byte)'I',
            (byte)'H',
            (byte)'D',
            (byte)'R',
            0,
            0,
            (byte)(width >> 8),
            (byte)width,
            0,
            0,
            (byte)(height >> 8),
            (byte)height,
            8,
            2,
            0,
            0,
            0,
        ];

    // A JFIF segment to skip, then the start-of-frame that carries the size.
    public static byte[] Jpeg(int width, int height) =>
        [
            0xFF,
            0xD8,
            0xFF,
            0xE0,
            0,
            16,
            .. new byte[14],
            0xFF,
            0xC0,
            0,
            17,
            8,
            (byte)(height >> 8),
            (byte)height,
            (byte)(width >> 8),
            (byte)width,
            3,
            .. new byte[9],
            0xFF,
            0xD9,
        ];

    public static byte[] WebPExtended(int width, int height) =>
        WebP(
            "VP8X",
            [
                10,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                (byte)(width - 1),
                (byte)((width - 1) >> 8),
                0,
                (byte)(height - 1),
                (byte)((height - 1) >> 8),
                0,
            ]
        );

    public static byte[] WebPLossy(int width, int height) =>
        WebP(
            "VP8 ",
            [
                10,
                0,
                0,
                0,
                0,
                0,
                0,
                0x9D,
                0x01,
                0x2A,
                (byte)width,
                (byte)(width >> 8),
                (byte)height,
                (byte)(height >> 8),
            ]
        );

    public static byte[] WebPLossless(int width, int height)
    {
        var bits = (uint)(width - 1) | ((uint)(height - 1) << 14);

        return WebP("VP8L", [10, 0, 0, 0, 0x2F, .. BitConverter.GetBytes(bits), 0, 0, 0, 0, 0]);
    }

    private static byte[] WebP(string chunk, byte[] rest) =>
        [
            .. "RIFF"u8,
            0,
            0,
            0,
            0,
            .. "WEBP"u8,
            .. System.Text.Encoding.ASCII.GetBytes(chunk),
            .. rest,
        ];
}
