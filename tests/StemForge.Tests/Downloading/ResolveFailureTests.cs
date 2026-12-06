using StemForge.Tests.TestDoubles;

namespace StemForge.Tests.Downloading;

/// <summary>
/// Pins the classification of yt-dlp stderr (#76) against hand-built samples of its wording. No
/// network and no real cookies are involved.
/// </summary>
public sealed class ResolveFailureTests
{
    private const string ValidJson = """
        {
          "title": "Test Track",
          "url": "https://media.example.com/fallback",
          "acodec": "opus",
          "abr": 160.0,
          "format_id": "251",
          "formats": [
            { "format_id": "251", "acodec": "opus", "vcodec": "none", "abr": 160.0,
              "asr": 48000, "url": "https://media.example.com/251" }
          ]
        }
        """;

    [Theory]
    [InlineData(
        "ERROR: [youtube] abc: Sign in to confirm your age. This video may be inappropriate for some users. Use --cookies-from-browser or --cookies for the authentication. See  https://github.com/yt-dlp/yt-dlp/wiki/FAQ",
        ResolveFailureKind.AuthRequired
    )]
    [InlineData(
        "ERROR: [youtube] abc: Private video. Sign in if you've been granted access to this video",
        ResolveFailureKind.AuthRequired
    )]
    [InlineData(
        "ERROR: [youtube] abc: The uploader has not made this video available in your country",
        ResolveFailureKind.GeoRestricted
    )]
    [InlineData(
        "ERROR: [youtube] abc: Unable to download webpage: <urlopen error [Errno 11001] getaddrinfo failed>",
        ResolveFailureKind.Network
    )]
    [InlineData(
        "ERROR: Unable to download webpage: HTTPSConnectionPool: Read timed out.",
        ResolveFailureKind.Network
    )]
    [InlineData("ERROR: Unsupported URL: https://example.com/nothing", ResolveFailureKind.BadUrl)]
    [InlineData(
        "ERROR: [youtube:truncated_id] abc: Incomplete YouTube ID abc. URL https://youtu.be/abc looks truncated.",
        ResolveFailureKind.BadUrl
    )]
    [InlineData("ERROR: [youtube] abc: Video unavailable", ResolveFailureKind.BadUrl)]
    [InlineData(
        "http.cookiejar.LoadError: 'C:\\cookies.json' does not look like a Netscape format cookies file",
        ResolveFailureKind.CookieSource
    )]
    [InlineData(
        "WARNING: skipping cookie file entry due to invalid expiry at line 4",
        ResolveFailureKind.CookieSource
    )]
    [InlineData(
        "ERROR: Could not copy Chrome cookie database. See  https://github.com/yt-dlp/yt-dlp/issues/7271  for more info",
        ResolveFailureKind.CookieSource
    )]
    public void Classify_KnownStderr_GivesItsKind(string stderr, ResolveFailureKind expected) =>
        Assert.Equal(expected, ResolveFailure.Classify(stderr));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ERROR: something yt-dlp has never said before")]
    [InlineData("ERROR: yt-dlp metadata missing direct media URL")]
    // A format shortfall or a stale session says nothing in stderr, so it must stay unclassified.
    [InlineData("WARNING: [youtube] No title found in player responses")]
    public void Classify_UnrecognisedStderr_FailsClosedToUnknown(string? stderr) =>
        Assert.Equal(ResolveFailureKind.Unknown, ResolveFailure.Classify(stderr));

    [Fact]
    public void Describe_UnknownHasNoMessage_EveryOtherKindHasOne()
    {
        Assert.Null(ResolveFailure.Describe(ResolveFailureKind.Unknown));
        foreach (
            var kind in Enum.GetValues<ResolveFailureKind>()
                .Where(k => k != ResolveFailureKind.Unknown)
        )
            Assert.False(string.IsNullOrWhiteSpace(ResolveFailure.Describe(kind)));
    }

    [Fact]
    public void Describe_AuthRequired_DoesNotCallItABrokenSession() =>
        Assert.DoesNotContain(
            "expired",
            ResolveFailure.Describe(ResolveFailureKind.AuthRequired),
            StringComparison.OrdinalIgnoreCase
        );

    [Fact]
    public void CookieWarning_NoCookieText_IsNull() =>
        Assert.Null(ResolveFailure.CookieWarning("WARNING: [youtube] some other warning"));

    private static YouTubeAudioService BuildService(IProcessRunner fake)
    {
        var settings = new AppSettings();
        settings.SetToolPathOverride(ToolKind.Ytdlp, "yt-dlp");
        var paths = new AppPaths(settings, PlatformInfo.Current);
        return new YouTubeAudioService(
            fake,
            paths,
            new YtdlpUpdater(fake, paths, TimeProvider.System)
        );
    }

    [Fact]
    public async Task Preview_AgeRestricted_ReportsAuthRequiredNotGenericFailure()
    {
        var fake = new FakeProcessRunner();
        fake.Setup(
            "yt-dlp",
            new FakeProcessRunner.FakeResult(
                1,
                Stderr: "ERROR: [youtube] abc: Sign in to confirm your age. Use --cookies-from-browser or --cookies for the authentication."
            )
        );

        var preview = await BuildService(fake)
            .PreviewAudioFormatAsync(
                "https://youtu.be/abc",
                new AppSettings(),
                TestContext.Current.CancellationToken
            );

        Assert.Null(preview.Meta);
        Assert.Equal(ResolveFailureKind.AuthRequired, preview.Failure);
        Assert.Equal(ResolveFailure.Describe(ResolveFailureKind.AuthRequired), preview.Message);
    }

    [Fact]
    public async Task Preview_UnrecognisedFailure_KeepsNoReason()
    {
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", new FakeProcessRunner.FakeResult(1, Stderr: "ERROR: new wording"));

        var preview = await BuildService(fake)
            .PreviewAudioFormatAsync(
                "https://youtu.be/abc",
                new AppSettings(),
                TestContext.Current.CancellationToken
            );

        Assert.Null(preview.Meta);
        Assert.Equal(ResolveFailureKind.Unknown, preview.Failure);
        Assert.Null(preview.Message);
    }

    [Fact]
    public async Task Resolve_CookieWarningOnSuccess_IsCarriedOnTheMetadata()
    {
        var fake = new FakeProcessRunner();
        fake.Setup(
            "yt-dlp",
            new FakeProcessRunner.FakeResult(
                0,
                ValidJson,
                "WARNING: skipping cookie file entry due to invalid expiry at line 4"
            )
        );
        var logged = new List<string>();

        var meta = await BuildService(fake)
            .ResolveAsync(
                "https://youtu.be/abc",
                new AppSettings(),
                new Progress<string>(logged.Add),
                TestContext.Current.CancellationToken
            );

        Assert.NotNull(meta.CookieWarnings);
        Assert.Single(meta.CookieWarnings);
    }

    [Fact]
    public async Task Resolve_NoCookieWarning_CarriesNone()
    {
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", new FakeProcessRunner.FakeResult(0, ValidJson, "WARNING: other"));

        var meta = await BuildService(fake)
            .ResolveAsync(
                "https://youtu.be/abc",
                new AppSettings(),
                null,
                TestContext.Current.CancellationToken
            );

        Assert.Empty(meta.CookieWarnings!);
    }
}
