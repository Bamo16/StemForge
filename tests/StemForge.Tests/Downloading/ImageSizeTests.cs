using StemForge.Tests.TestDoubles;

namespace StemForge.Tests.Downloading;

public sealed class ImageSizeTests
{
    public static TheoryData<string, byte[]> Pictures =>
        new()
        {
            { "png", TestPictures.Png(544, 540) },
            { "jpeg", TestPictures.Jpeg(544, 540) },
            { "webp extended", TestPictures.WebPExtended(544, 540) },
            { "webp lossy", TestPictures.WebPLossy(544, 540) },
            { "webp lossless", TestPictures.WebPLossless(544, 540) },
        };

    [Theory]
    [MemberData(nameof(Pictures))]
    public void Read_ReturnsWidthAndHeight(string format, byte[] picture) =>
        Assert.True(ImageSize.Read(new MemoryStream(picture)) == (544, 540), format);

    [Fact]
    public void Read_NotAPicture_ReturnsNull() =>
        Assert.Null(ImageSize.Read(new MemoryStream("<html></html>"u8.ToArray())));

    [Fact]
    public void Read_TruncatedJpeg_ReturnsNull() =>
        Assert.Null(ImageSize.Read(new MemoryStream([0xFF, 0xD8, 0xFF])));
}
