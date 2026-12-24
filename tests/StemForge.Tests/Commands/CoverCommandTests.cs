using System.Diagnostics;
using StemForge.Cli.Commands;
using StemForge.Cli.Json;
using StemForge.Tests.TestDoubles;

namespace StemForge.Tests.Commands;

public sealed class CoverCommandTests : IDisposable
{
    private const string Url = "https://music.youtube.com/watch?v=abcdefghijk";

    private readonly string _dir = Directory.CreateTempSubdirectory("sftests-cover-").FullName;

    private string Output => Path.Combine(_dir, "nested", "cover.jpg");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData(544, 544, "music")]
    [InlineData(1280, 720, "video")]
    public async Task SaveAsync_WritesThePictureAndNamesItsSource(
        int width,
        int height,
        string source
    )
    {
        var picture = TestPictures.Jpeg(width, height);

        var result = await SaveAsync(Resolves("https://example.com/a.jpg"), Fetches(picture));

        Assert.Equal(new CoverCommand.CoverResult(true, Output, width, height, source), result);
        Assert.Equal(
            picture,
            await File.ReadAllBytesAsync(Output, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task SaveAsync_ReplacesAFileAlreadyThere()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Output)!);
        await File.WriteAllTextAsync(Output, "old", TestContext.Current.CancellationToken);

        var result = await SaveAsync(
            Resolves("https://example.com/a.jpg"),
            Fetches(TestPictures.Png(10, 10))
        );

        Assert.True(result.Succeeded);
        Assert.Equal(TestPictures.Png(10, 10).Length, new FileInfo(Output).Length);
    }

    [Fact]
    public async Task SaveAsync_NoThumbnail_SaysThereIsNoPicture()
    {
        var result = await SaveAsync(Resolves(null), Fetches([1]));

        Assert.False(result.Succeeded);
        Assert.Equal("NoPicture", result.Reason);
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public async Task SaveAsync_DownloadFails_IsAFailureNotAnAbsence()
    {
        var result = await SaveAsync(
            Resolves("https://example.com/a.jpg"),
            new StubThumbnailFetcher()
        );

        Assert.False(result.Succeeded);
        Assert.Equal("Failed", result.Reason);
        Assert.NotNull(result.Error);
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public async Task SaveAsync_NotAPicture_FailsAndWritesNothing()
    {
        var result = await SaveAsync(
            Resolves("https://example.com/a.jpg"),
            Fetches("<html>"u8.ToArray())
        );

        Assert.Equal("Failed", result.Reason);
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public async Task SaveAsync_ResolveFails_ReportsWhy()
    {
        var result = await SaveAsync(
            (_, _) => throw new InvalidOperationException("Video unavailable"),
            Fetches([1])
        );

        Assert.Equal("Failed", result.Reason);
        Assert.Equal("Video unavailable", result.Error);
    }

    [Fact]
    public async Task SaveAsync_NotAUrl_FailsWithoutResolving()
    {
        var result = await CoverCommand.SaveAsync(
            "nonsense",
            Output,
            (_, _) => throw new UnreachableException(),
            Fetches([1]),
            TestContext.Current.CancellationToken
        );

        Assert.Equal("Failed", result.Reason);
        Assert.Equal("not a recognized URL: nonsense", result.Error);
    }

    [Fact]
    public void Result_SerializesInCamelCase() =>
        Assert.Equal(
            """{"succeeded":true,"path":"c","width":2,"height":2,"source":"music","reason":null,"error":null}""",
            CliJson.Serialize(new CoverCommand.CoverResult(true, "c", 2, 2, "music"))
        );

    private Task<CoverCommand.CoverResult> SaveAsync(
        Func<string, CancellationToken, Task<YtDlpMetadata>> resolve,
        IThumbnailFetcher fetcher
    ) =>
        CoverCommand.SaveAsync(
            Url,
            Output,
            resolve,
            fetcher,
            TestContext.Current.CancellationToken
        );

    private static Func<string, CancellationToken, Task<YtDlpMetadata>> Resolves(
        string? thumbnail
    ) =>
        (url, _) =>
            Task.FromResult(
                new YtDlpMetadata(
                    url,
                    "Track",
                    null,
                    null,
                    "aac",
                    128,
                    180,
                    "140",
                    "https://media.example.com/x",
                    ThumbnailUrl: thumbnail
                )
            );

    private static WritingFetcher Fetches(byte[] picture) => new(picture);

    private sealed class WritingFetcher(byte[] picture) : IThumbnailFetcher
    {
        public async Task<string?> DownloadAsync(
            string? url,
            string outDir,
            CancellationToken ct = default
        )
        {
            var path = Path.Combine(outDir, "thumbnail.jpg");
            await File.WriteAllBytesAsync(path, picture, ct);
            return path;
        }
    }
}
