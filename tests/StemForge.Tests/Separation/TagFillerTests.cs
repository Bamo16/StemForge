using StemForge.Core.Downloading;
using TagLib;
using TFile = TagLib.File;

namespace StemForge.Tests.Separation;

public sealed class TagFillerTests : IDisposable
{
    private static readonly byte[] _minimalFlac =
    [
        0x66,
        0x4C,
        0x61,
        0x43,
        0x80,
        0x00,
        0x00,
        0x22,
        .. new byte[34],
    ];

    private static readonly byte[] _cover = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6];

    private readonly string _dir = Path.Combine(
        Path.GetTempPath(),
        $"sftest-fill-{Guid.NewGuid():N}"
    );

    public TagFillerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch { }
    }

    private string MakeFile(string videoId, Action<Tag>? tags = null)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.flac");
        System.IO.File.WriteAllBytes(path, _minimalFlac);
        using (var f = TFile.Create(path))
        {
            f.Tag.Comment =
                $"stemforge/0.5.1 | date: 2026-01-01 | source: https://music.youtube.com/watch?v={videoId} | codec: mp4a.40.2";
            f.Tag.Pictures =
            [
                new Picture([.. _cover]) { Type = PictureType.FrontCover, MimeType = "image/jpeg" },
            ];
            tags?.Invoke(f.Tag);
            f.Save();
        }

        return path;
    }

    private static YtDlpMetadata Meta(string album = "7LLVSION", int? year = 2025) =>
        new(
            SourceUrl: "https://www.youtube.com/watch?v=I-S_KVXMyjg",
            Title: "Sireneh",
            Artists: ["Boys Noize"],
            Uploader: null,
            SourceCodec: "mp4a.40.2",
            SourceBitrateKbps: 128,
            DurationSeconds: 200,
            FormatId: "140",
            MediaUrl: "https://media.example.com/audio",
            ReleaseYear: year,
            Album: album
        );

    private static Func<string, CancellationToken, Task<YtDlpMetadata>> Resolver(
        YtDlpMetadata meta
    ) => (_, _) => Task.FromResult(meta);

    [Fact]
    public async Task Empty_tags_are_filled_and_the_dry_run_writes_nothing()
    {
        var path = MakeFile("I-S_KVXMyjg", t => t.Title = "Boys Noize - Sireneh");

        var dry = await TagFiller.RunAsync(
            [path],
            Resolver(Meta()),
            dryRun: true,
            ct: TestContext.Current.CancellationToken
        );
        Assert.Equal(TagFillStatus.WouldFill, dry[0].Status);
        Assert.Contains(new KeyValuePair<string, string>("album", "7LLVSION"), dry[0].Fields!);
        Assert.Contains(new KeyValuePair<string, string>("year", "2025"), dry[0].Fields!);
        using (var f = TFile.Create(path))
            Assert.True(string.IsNullOrEmpty(f.Tag.Album));

        var real = await TagFiller.RunAsync(
            [path],
            Resolver(Meta()),
            dryRun: false,
            ct: TestContext.Current.CancellationToken
        );
        Assert.Equal(TagFillStatus.Filled, real[0].Status);
        using var written = TFile.Create(path);
        Assert.Equal("7LLVSION", written.Tag.Album);
        Assert.Equal(2025u, written.Tag.Year);
        Assert.Equal(["Boys Noize"], written.Tag.Performers);
    }

    [Fact]
    public async Task A_tag_that_already_has_a_value_is_kept()
    {
        var path = MakeFile("I-S_KVXMyjg", t =>
        {
            t.Title = "My own title";
            t.Performers = ["Mine"];
            t.Album = "My Album";
            t.Year = 1999;
        });

        var rows = await TagFiller.RunAsync(
            [path],
            Resolver(Meta()),
            dryRun: false,
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(TagFillStatus.AlreadyFull, rows[0].Status);
        using var f = TFile.Create(path);
        Assert.Equal("My own title", f.Tag.Title);
        Assert.Equal("My Album", f.Tag.Album);
        Assert.Equal(1999u, f.Tag.Year);
        Assert.Equal(["Mine"], f.Tag.Performers);
    }

    [Fact]
    public async Task The_cover_and_provenance_are_untouched_when_tags_are_filled()
    {
        var path = MakeFile("I-S_KVXMyjg");
        string commentBefore;
        using (var before = TFile.Create(path))
            commentBefore = before.Tag.Comment;

        var rows = await TagFiller.RunAsync(
            [path],
            Resolver(Meta()),
            dryRun: false,
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(TagFillStatus.Filled, rows[0].Status);
        using var f = TFile.Create(path);
        Assert.Single(f.Tag.Pictures);
        Assert.Equal(_cover, f.Tag.Pictures[0].Data.Data);
        Assert.Equal(commentBefore, f.Tag.Comment);
    }

    [Fact]
    public async Task A_video_that_is_no_longer_online_is_reported_and_skipped()
    {
        var path = MakeFile("I-S_KVXMyjg");
        var before = System.IO.File.ReadAllBytes(path);

        var rows = await TagFiller.RunAsync(
            [path],
            (_, _) =>
                Task.FromException<YtDlpMetadata>(
                    new ResolveFailedException(
                        ResolveFailureKind.Unknown,
                        "Video unavailable",
                        new Exception()
                    )
                ),
            dryRun: false,
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(TagFillStatus.Offline, rows[0].Status);
        Assert.Equal(before, System.IO.File.ReadAllBytes(path));
    }

    [Fact]
    public async Task A_file_without_a_video_id_is_skipped_and_an_id_is_resolved_once()
    {
        var plain = Path.Combine(_dir, "plain.flac");
        System.IO.File.WriteAllBytes(plain, _minimalFlac);
        var a = MakeFile("I-S_KVXMyjg");
        var b = MakeFile("I-S_KVXMyjg");
        var calls = 0;

        var rows = await TagFiller.RunAsync(
            [plain, a, b],
            (_, _) =>
            {
                calls++;
                return Task.FromResult(Meta());
            },
            dryRun: true,
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(TagFillStatus.NoVideoId, rows[0].Status);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("https://music.youtube.com/watch?v=I-S_KVXMyjg", "I-S_KVXMyjg")]
    [InlineData("https://www.youtube.com/watch?v=I-S_KVXMyjg&list=x", "I-S_KVXMyjg")]
    [InlineData("https://soundcloud.com/a/b", null)]
    [InlineData(null, null)]
    public void The_video_id_is_read_from_the_source_url(string? url, string? expected) =>
        Assert.Equal(expected, TagFiller.VideoIdFromSource(url));
}
