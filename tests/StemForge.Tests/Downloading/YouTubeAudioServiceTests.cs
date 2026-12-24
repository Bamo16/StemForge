using StemForge.Tests.TestDoubles;

namespace StemForge.Tests.Downloading;

public sealed class YouTubeAudioServiceTests
{
    private const string ValidJson = """
        {
          "title": "Test Track",
          "artist": "Test Artist",
          "thumbnail": "https://img.example.com/thumb.jpg",
          "url": "https://media.example.com/fallback",
          "acodec": "opus",
          "abr": 160.0,
          "duration": 240.0,
          "format_id": "251",
          "formats": [
            {
              "format_id": "251",
              "acodec": "opus",
              "vcodec": "none",
              "abr": 160.0,
              "asr": 48000,
              "url": "https://media.example.com/251"
            },
            {
              "format_id": "140",
              "acodec": "mp4a.40.2",
              "vcodec": "none",
              "abr": 128.0,
              "asr": 44100,
              "url": "https://media.example.com/140"
            }
          ]
        }
        """;

    // ── DeserializeVideoInfo ─────────────────────────────────────────────────

    [Fact]
    public void DeserializeVideoInfo_ValidJson_FieldsArePopulated()
    {
        var info = YouTubeAudioService.DeserializeVideoInfo(ValidJson);

        Assert.Equal("Test Track", info.Title);
        Assert.Equal("Test Artist", info.Artist);
        Assert.Equal("https://img.example.com/thumb.jpg", info.Thumbnail);
        Assert.NotNull(info.Formats);
        Assert.Equal(2, info.Formats.Count);
    }

    [Fact]
    public void DeserializeVideoInfo_SiteTrack_ReadsExtractorKeyIdAndRelease()
    {
        var info = YouTubeAudioService.DeserializeVideoInfo(
            """
            {
              "title": "Track", "extractor": "bandcamp", "extractor_key": "Bandcamp",
              "id": "118527279", "upload_date": "20160601", "release_year": 1998,
              "album": "Album", "album_artist": "Band", "track_number": 3, "formats": []
            }
            """
        );

        Assert.Equal("Bandcamp", info.ExtractorKey);
        Assert.Equal("118527279", info.Id);
        Assert.Equal("20160601", info.UploadDate);
        Assert.Equal(1998, info.ReleaseYear);
        Assert.Equal("Album", info.Album);
        Assert.Equal("Band", info.AlbumArtist);
        Assert.Equal(3, info.TrackNumber);
    }

    [Fact]
    public void DeserializeVideoInfo_ReleaseYear_WinsOverReleaseDate_AndDateIsTheFallback()
    {
        var both = YouTubeAudioService.DeserializeVideoInfo(
            """{"title": "T", "release_year": 2025, "release_date": "20261106", "formats": []}"""
        );
        var dateOnly = YouTubeAudioService.DeserializeVideoInfo(
            """{"title": "T", "release_date": "20261106", "formats": []}"""
        );

        Assert.Equal(2025, both.EffectiveReleaseYear);
        Assert.Equal(2026, dateOnly.EffectiveReleaseYear);
    }

    [Theory]
    [InlineData("\"release_year\": 1048", null)]
    [InlineData("\"release_year\": 2526", null)]
    [InlineData("\"release_year\": 2526, \"release_date\": \"20230101\"", 2023)]
    public void DeserializeVideoInfo_AYearNoReleaseCanHave_IsIgnored(string fields, int? year)
    {
        var info = YouTubeAudioService.DeserializeVideoInfo(
            $$"""{"title": "T", {{fields}}, "formats": []}"""
        );

        Assert.Equal(year, info.EffectiveReleaseYear);
    }

    [Fact]
    public void DeserializeVideoInfo_WithNonJsonPrefixLines_ParsesCorrectly()
    {
        var raw = "INFO:yt-dlp: Downloading metadata\nWARNING: some warning\n" + ValidJson;

        var info = YouTubeAudioService.DeserializeVideoInfo(raw);

        Assert.Equal("Test Track", info.Title);
    }

    [Fact]
    public void DeserializeVideoInfo_EmptyString_ThrowsInvalidOperationException()
    {
        Assert.Throws<InvalidOperationException>(() =>
            YouTubeAudioService.DeserializeVideoInfo("")
        );
    }

    [Fact]
    public void DeserializeVideoInfo_NonJsonString_ThrowsInvalidOperationException()
    {
        Assert.Throws<InvalidOperationException>(() =>
            YouTubeAudioService.DeserializeVideoInfo("this is definitely not json")
        );
    }

    // ── SelectBestAudioFormat ────────────────────────────────────────────────

    [Fact]
    public void SelectBestAudioFormat_EmptyFormats_ReturnsFallbackWithNullUrl()
    {
        var info = new YtDlpVideoInfo { Formats = [] };
        Assert.Null(info.SelectBestAudioFormat().Url);
    }

    [Fact]
    public void SelectBestAudioFormat_Only441Formats_PicksHighestBitrate()
    {
        var info = new YtDlpVideoInfo
        {
            Formats =
            [
                MakeAudioFormat("140", "mp4a.40.2", abr: 128.0, asr: 44100),
                MakeAudioFormat("141", "mp4a.40.2", abr: 256.0, asr: 44100),
            ],
        };

        var result = info.SelectBestAudioFormat();

        Assert.Equal("141", result?.FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_Only48Formats_PicksHighestBitrate()
    {
        var info = new YtDlpVideoInfo
        {
            Formats =
            [
                MakeAudioFormat("250", "opus", abr: 70.0, asr: 48000),
                MakeAudioFormat("251", "opus", abr: 160.0, asr: 48000),
            ],
        };

        var result = info.SelectBestAudioFormat();

        Assert.Equal("251", result?.FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_441At128_Vs_48At140_Within10Pct_Picks441()
    {
        // 128 >= 140 * 0.90 (= 126) → within 10%, prefer 44.1 kHz
        var info = new YtDlpVideoInfo
        {
            Formats =
            [
                MakeAudioFormat("140", "mp4a.40.2", abr: 128.0, asr: 44100),
                MakeAudioFormat("251", "opus", abr: 140.0, asr: 48000),
            ],
        };

        var result = info.SelectBestAudioFormat();

        Assert.Equal("140", result?.FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_441At128_Vs_48At200_Over10Pct_Picks48()
    {
        // 128 < 200 * 0.90 (= 180) → 48 kHz has >10% advantage
        var info = new YtDlpVideoInfo
        {
            Formats =
            [
                MakeAudioFormat("140", "mp4a.40.2", abr: 128.0, asr: 44100),
                MakeAudioFormat("251", "opus", abr: 200.0, asr: 48000),
            ],
        };

        var result = info.SelectBestAudioFormat();

        Assert.Equal("251", result?.FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_VideoFormatsPresent_IgnoresThem()
    {
        var info = new YtDlpVideoInfo
        {
            Formats =
            [
                new YtDlpFormat
                {
                    FormatId = "137",
                    AudioCodec = "none",
                    VideoCodec = "avc1",
                    AverageAudioBitrate = 0,
                    Url = "https://media.example.com/137",
                },
                MakeAudioFormat("140", "mp4a.40.2", abr: 128.0, asr: 44100),
            ],
        };

        var result = info.SelectBestAudioFormat();

        Assert.Equal("140", result?.FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_AcodecNone_ExcludedFromSelection()
    {
        var info = new YtDlpVideoInfo
        {
            Formats =
            [
                new YtDlpFormat
                {
                    FormatId = "139",
                    AudioCodec = "none",
                    VideoCodec = "none",
                    Url = "https://media.example.com/139",
                },
            ],
        };

        Assert.Null(info.SelectBestAudioFormat().Url);
    }

    // ── AudioFormatsByPreference ─────────────────────────────────────────────

    [Fact]
    public void AudioFormatsByPreference_OrdersByBitrate_DoesNotFloatRecommended()
    {
        // Mirrors a real YouTube Music result: a 48 kHz Opus (774) edges out the 44.1 kHz AAC
        // (141) on raw bitrate, plus lower-bitrate options and a video-only format to ignore.
        var info = new YtDlpVideoInfo
        {
            Formats =
            [
                MakeAudioFormat("249", "opus", abr: 49.0, asr: 48000),
                new YtDlpFormat
                {
                    FormatId = "137",
                    AudioCodec = "none",
                    VideoCodec = "avc1",
                    Url = "https://media.example.com/137",
                },
                MakeAudioFormat("251", "opus", abr: 129.0, asr: 48000),
                MakeAudioFormat("140", "mp4a.40.2", abr: 130.0, asr: 44100),
                MakeAudioFormat("141", "mp4a.40.2", abr: 258.0, asr: 44100),
                MakeAudioFormat("774", "opus", abr: 259.0, asr: 48000),
            ],
        };

        var ordered = info.AudioFormatsByPreference();

        // Video-only 137 dropped; strict bitrate-descending order.
        Assert.Equal(["774", "141", "140", "251", "249"], ordered.Select(f => f.FormatId));

        // The AUTO pick is the 44.1 kHz 141 (avoids a 48->44.1 resample), and it is NOT floated
        // to the top: it sits in its bitrate position, just below the marginally higher 774.
        Assert.Equal("141", info.SelectBestAudioFormat().FormatId);
        Assert.Equal(1, ordered.FindIndex(f => f.FormatId == "141"));
    }

    [Fact]
    public void AudioFormatsByPreference_EqualBitrate_BreaksTieByCodecThenFormatId()
    {
        var info = new YtDlpVideoInfo
        {
            Formats =
            [
                MakeAudioFormat("a-mp3", "mp4a.40.34", abr: 128.0, asr: 44100),
                MakeAudioFormat("b-opus", "opus", abr: 128.0, asr: 48000),
                MakeAudioFormat("c-aac", "mp4a.40.2", abr: 128.0, asr: 44100),
            ],
        };

        var ordered = info.AudioFormatsByPreference();

        // Same bitrate/channels → codec preference: opus > aac > mp3.
        Assert.Equal(["b-opus", "c-aac", "a-mp3"], ordered.Select(f => f.FormatId));
    }

    // ── ResolveAsync ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolveAsync_HappyPath_ReturnsMappedMetadata()
    {
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", ValidJson);
        var svc = BuildService(fake);

        var meta = await svc.ResolveAsync(
            "https://youtu.be/abc",
            new AppSettings(),
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal("Test Track", meta.Title);
        Assert.Equal("Test Artist", meta.Artist);
        Assert.Equal("https://img.example.com/thumb.jpg", meta.ThumbnailUrl);
    }

    [Fact]
    public async Task ProbeSessionAsync_ReadsTheSessionOffThePagesYtdlpWrote_ThenRemovesThem()
    {
        // #116: the session probe has yt-dlp write the pages it fetched (--write-pages, into its
        // working directory) and reads YouTube's own LOGGED_IN off the watch page.
        var fake = new FakeProcessRunner
        {
            InWorkingDirectory = dir =>
                File.WriteAllText(
                    Path.Combine(dir, "abc_https_-_www.youtube.com_watchv=abc.dump"),
                    """ytcfg.set({"LOGGED_IN":false}); {"topbarLogoRenderer":{"iconImage":{"iconType":"YOUTUBE_LOGO"}}}"""
                ),
        };
        fake.Setup("yt-dlp", ValidJson);

        var meta = await BuildService(fake)
            .ProbeSessionAsync(
                "https://www.youtube.com/watch?v=abc",
                new AppSettings { YtdlpCookiesFromBrowser = "firefox" },
                TestContext.Current.CancellationToken
            );

        Assert.Equal(new YouTubePageSession(false, false), meta.PageSession);
        Assert.Contains("--write-pages", fake.Calls[^1].Args);
        var dir = Assert.Single(fake.WorkingDirectories);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task ProbeSessionAsync_NoPagesWritten_SaysNothing()
    {
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", ValidJson);

        var meta = await BuildService(fake)
            .ProbeSessionAsync(
                "https://www.youtube.com/watch?v=abc",
                new AppSettings { YtdlpCookiesFromBrowser = "firefox" },
                TestContext.Current.CancellationToken
            );

        Assert.Equal(new YouTubePageSession(null, null), meta.PageSession);
    }

    [Fact]
    public async Task ResolveAsync_DoesNotWritePages()
    {
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", ValidJson);

        var meta = await BuildService(fake)
            .ResolveAsync(
                "https://youtu.be/abc",
                new AppSettings(),
                ct: TestContext.Current.CancellationToken
            );

        Assert.Null(meta.PageSession);
        Assert.DoesNotContain("--write-pages", fake.Calls[^1].Args);
        Assert.Empty(fake.WorkingDirectories);
    }

    [Fact]
    public async Task ResolveAsync_ArtistPresent_DisplayTitleIncludesArtist()
    {
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", ValidJson);
        var svc = BuildService(fake);

        var meta = await svc.ResolveAsync(
            "https://youtu.be/abc",
            new AppSettings(),
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal("Test Artist - Test Track", meta.DisplayTitle);
    }

    [Fact]
    public async Task ResolveAsync_NoArtist_DisplayTitleIsJustTitle()
    {
        const string json = """
            {
              "title": "Solo Track",
              "url": "https://media.example.com/audio"
            }
            """;
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", json);
        var svc = BuildService(fake);

        var meta = await svc.ResolveAsync(
            "https://youtu.be/xyz",
            new AppSettings(),
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal("Solo Track", meta.DisplayTitle);
    }

    [Fact]
    public async Task ResolveAsync_MultipleAudioFormats_AudioFormatsPopulatedAndOrdered()
    {
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", ValidJson);
        var svc = BuildService(fake);

        var meta = await svc.ResolveAsync(
            "https://youtu.be/abc",
            new AppSettings(),
            ct: TestContext.Current.CancellationToken
        );

        Assert.NotNull(meta.AudioFormats);
        Assert.Equal(2, meta.AudioFormats.Count);
        // Ordered descending by bitrate: 251 (160kbps) first, 140 (128kbps) second
        Assert.Equal("251", meta.AudioFormats[0].FormatId);
        Assert.Equal("140", meta.AudioFormats[1].FormatId);
    }

    [Fact]
    public async Task ResolveAsync_441FormatAvailable_MediaUrlIsFormatUrl()
    {
        const string json = """
            {
              "title": "Track",
              "url": "https://media.example.com/fallback",
              "formats": [
                {
                  "format_id": "140",
                  "acodec": "mp4a.40.2",
                  "vcodec": "none",
                  "abr": 128.0,
                  "asr": 44100,
                  "url": "https://media.example.com/140-44khz"
                }
              ]
            }
            """;
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", json);
        var svc = BuildService(fake);

        var meta = await svc.ResolveAsync(
            "https://youtu.be/abc",
            new AppSettings(),
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal("https://media.example.com/140-44khz", meta.MediaUrl);
    }

    // ── Cookies ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolveAsync_CookiesUnreadable_RetriesWithoutThem()
    {
        var runner = new CookieFailingRunner(ValidJson);
        var settings = new AppSettings { YtdlpCookiesFromBrowser = "chrome" };
        settings.SetToolPathOverride(ToolKind.Ytdlp, "yt-dlp");
        var paths = new AppPaths(settings, PlatformInfo.Current);
        var svc = new YouTubeAudioService(
            runner,
            paths,
            new YtdlpUpdater(runner, paths, TimeProvider.System)
        );

        var meta = await svc.ResolveAsync(
            "https://youtu.be/test",
            settings,
            null,
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(meta);
        Assert.Equal(2, runner.Calls.Count);
        Assert.Contains("--cookies-from-browser", runner.Calls[0]);
        Assert.DoesNotContain("--cookies-from-browser", runner.Calls[1]);
    }

    // yt-dlp's sign-in errors mention --cookies, which is not a sign the cookies are unreadable.
    [Fact]
    public async Task ResolveAsync_SignInRequired_WithCookies_IsNotReportedAsUnreadableCookies()
    {
        var runner = new CookieFailingRunner(
            ValidJson,
            "ERROR: [youtube] abc: Sign in to confirm your age. Use --cookies-from-browser "
                + "or --cookies for the authentication."
        );
        var settings = new AppSettings { YtdlpCookiesFromBrowser = "chrome" };
        settings.SetToolPathOverride(ToolKind.Ytdlp, "yt-dlp");
        var paths = new AppPaths(settings, PlatformInfo.Current);
        var svc = new YouTubeAudioService(
            runner,
            paths,
            new YtdlpUpdater(runner, paths, TimeProvider.System)
        );

        var ex = await Assert.ThrowsAsync<ResolveFailedException>(() =>
            svc.ResolveAsync(
                "https://youtu.be/test",
                settings,
                null,
                TestContext.Current.CancellationToken
            )
        );

        Assert.Equal(ResolveFailureKind.AuthRequired, ex.Kind);
        Assert.Single(runner.Calls);
    }

    // ── English names from YouTube Music (#86) ──────────────────────────────

    private const string JapaneseTrackJson = """
        {
          "id": "D0WR8r4gjmE",
          "extractor": "youtube",
          "title": "タイニーリトル・アジアンタム",
          "artist": "ShibayanRecords",
          "url": "https://media.example.com/fallback",
          "format_id": "251",
          "formats": [
            { "format_id": "251", "acodec": "opus", "vcodec": "none", "abr": 160.0,
              "asr": 48000, "url": "https://media.example.com/251" }
          ]
        }
        """;

    private static async Task<YtDlpMetadata> ResolveJapaneseTrackAsync(
        StubEnglishTitleLookup lookup,
        bool preferEnglishNames,
        string json = JapaneseTrackJson,
        IProgress<string>? log = null
    )
    {
        var fake = new FakeProcessRunner();
        fake.Setup("yt-dlp", json);

        return await BuildService(fake, lookup)
            .ResolveAsync(
                "https://youtu.be/D0WR8r4gjmE",
                new AppSettings { PreferEnglishNames = preferEnglishNames },
                log,
                TestContext.Current.CancellationToken
            );
    }

    [Fact]
    public async Task With_English_names_preferred_the_English_title_names_the_file_and_the_original_is_kept()
    {
        var lookup = new StubEnglishTitleLookup(
            new EnglishTitleOutcome.Found("Tiny Little Adiantum")
        );

        var meta = await ResolveJapaneseTrackAsync(lookup, preferEnglishNames: true);

        Assert.Equal(["D0WR8r4gjmE"], lookup.VideoIds);
        Assert.Equal("Tiny Little Adiantum", meta.Title);
        Assert.Equal("タイニーリトル・アジアンタム", meta.OriginalTitle);
        Assert.Equal("ShibayanRecords - Tiny Little Adiantum", meta.BaseName);
    }

    [Fact]
    public async Task With_English_names_off_no_lookup_is_made_and_the_name_is_unchanged()
    {
        var lookup = new StubEnglishTitleLookup(
            new EnglishTitleOutcome.Found("Tiny Little Adiantum")
        );

        var meta = await ResolveJapaneseTrackAsync(lookup, preferEnglishNames: false);

        Assert.Empty(lookup.VideoIds);
        Assert.Equal("ShibayanRecords - タイニーリトル・アジアンタム", meta.BaseName);
        Assert.Null(meta.OriginalTitle);
    }

    [Fact]
    public async Task A_track_with_only_one_form_keeps_it_and_records_no_original()
    {
        var lookup = new StubEnglishTitleLookup(
            new EnglishTitleOutcome.Found("タイニーリトル・アジアンタム")
        );

        var meta = await ResolveJapaneseTrackAsync(lookup, preferEnglishNames: true);

        Assert.Equal("タイニーリトル・アジアンタム", meta.Title);
        Assert.Null(meta.OriginalTitle);
    }

    [Fact]
    public async Task A_failed_lookup_keeps_the_original_name_and_says_so_in_the_log()
    {
        var lookup = new StubEnglishTitleLookup(new EnglishTitleOutcome.Failed("timed out"));
        var lines = new List<string>();

        var meta = await ResolveJapaneseTrackAsync(
            lookup,
            preferEnglishNames: true,
            log: new SyncProgress(lines.Add)
        );

        Assert.Equal("ShibayanRecords - タイニーリトル・アジアンタム", meta.BaseName);
        Assert.Null(meta.OriginalTitle);
        Assert.Contains(lines, line => line.Contains("timed out", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_source_that_is_not_YouTube_is_never_looked_up()
    {
        var lookup = new StubEnglishTitleLookup(new EnglishTitleOutcome.Found("Other"));

        var meta = await ResolveJapaneseTrackAsync(
            lookup,
            preferEnglishNames: true,
            json: JapaneseTrackJson.Replace("\"youtube\"", "\"soundcloud\"")
        );

        Assert.Empty(lookup.VideoIds);
        Assert.Equal("タイニーリトル・アジアンタム", meta.Title);
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    // yt-dlp fails with a cookie error whenever cookies are passed, and succeeds without them.
    private sealed class CookieFailingRunner(
        string json,
        string stderr = "ERROR: Could not copy Chrome cookie database."
    ) : IProcessRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public Task<ProcessRunner.Result> RunStreamingStderrAsync(
            string fileName,
            IEnumerable<string> args,
            IProgress<string>? stderrProgress = null,
            bool logRawLines = true,
            CancellationToken ct = default
        )
        {
            var argList = args.ToList();
            Calls.Add(argList);

            return argList.Contains("--cookies-from-browser")
                ? throw new ProcessRunner.ProcessFailedException(fileName, 1, stderr)
                : Task.FromResult(new ProcessRunner.Result(0, json, string.Empty));
        }

        public Task<ProcessRunner.Result> RunAsync(
            string fileName,
            IEnumerable<string> args,
            bool logRawLines = true,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<ProcessRunner.Result> RunCheckedAsync(
            string fileName,
            IEnumerable<string> args,
            bool logRawLines = true,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task RunStreamingAsync(
            string fileName,
            IEnumerable<string> args,
            IProgress<string>? progress = null,
            bool logRawLines = true,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task RunPipedAsync(
            string producer,
            IEnumerable<string> producerArgs,
            string consumer,
            IEnumerable<string> consumerArgs,
            IProgress<string>? progress = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    // ── DownloadAsync ────────────────────────────────────────────────────────

    [Fact]
    public async Task DownloadAsync_YtdlpStreamsFromTheResolvedJson_IntoFfmpeg()
    {
        var outDir = Path.Combine(Path.GetTempPath(), $"sf-out-{Guid.NewGuid():N}");
        try
        {
            var fake = new FakeProcessRunner();
            fake.Setup("yt-dlp", string.Empty);
            fake.Setup("ffmpeg", string.Empty);
            var meta = Meta() with { FormatId = "140", InfoJson = """{"id":"abc"}""" };

            var output = await BuildService(fake)
                .DownloadAsync(
                    meta,
                    AudioFormat.Flac,
                    outDir,
                    null,
                    TestContext.Current.CancellationToken
                );

            var (ytdlpExe, ytdlpArgs) = fake.Calls[0];
            Assert.Equal("yt-dlp", ytdlpExe);
            Assert.Equal("140", After(ytdlpArgs, "--format"));
            Assert.Equal("-", After(ytdlpArgs, "--output"));
            Assert.Contains("--load-info-json", ytdlpArgs);
            Assert.DoesNotContain(meta.SourceUrl, ytdlpArgs);

            var (ffmpegExe, ffmpegArgs) = fake.Calls[1];
            Assert.Equal("ffmpeg", ffmpegExe);
            Assert.Equal("pipe:0", After(ffmpegArgs, "-i"));
            Assert.Equal("44100", After(ffmpegArgs, "-ar"));
            Assert.Equal(Path.Combine(outDir, $"{meta.BaseName}.flac"), output);
            Assert.Equal(output, ffmpegArgs[^1]);
        }
        finally
        {
            if (Directory.Exists(outDir))
                Directory.Delete(outDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAsync_YtdlpFails_ThrowsItsError()
    {
        var outDir = Path.Combine(Path.GetTempPath(), $"sf-out-{Guid.NewGuid():N}");
        try
        {
            var fake = new FakeProcessRunner();
            fake.Setup(
                "yt-dlp",
                new FakeProcessRunner.FakeResult(1, Stderr: "ERROR: HTTP Error 403")
            );
            fake.Setup("ffmpeg", string.Empty);

            var ex = await Assert.ThrowsAsync<ProcessRunner.ProcessFailedException>(() =>
                BuildService(fake)
                    .DownloadAsync(
                        Meta(),
                        AudioFormat.Flac,
                        outDir,
                        null,
                        TestContext.Current.CancellationToken
                    )
            );
            Assert.Contains("403", ex.Message);
        }
        finally
        {
            if (Directory.Exists(outDir))
                Directory.Delete(outDir, recursive: true);
        }
    }

    private static YtDlpMetadata Meta() =>
        new(
            SourceUrl: "https://www.youtube.com/watch?v=abc",
            Title: "Song",
            Artists: ["Artist"],
            Uploader: null,
            SourceCodec: "mp4a.40.2",
            SourceBitrateKbps: 130,
            DurationSeconds: 200,
            FormatId: "140",
            MediaUrl: "https://media.example.com/140"
        );

    private static string After(IReadOnlyList<string> args, string flag) =>
        args[args.ToList().IndexOf(flag) + 1];

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static YouTubeAudioService BuildService(
        FakeProcessRunner fake,
        IEnglishTitleLookup? englishTitles = null
    )
    {
        var settings = new AppSettings();
        // Pin yt-dlp's resolved path to the bare CLI name so tests are independent of whether
        // the host machine happens to have a bundled yt-dlp at %LOCALAPPDATA%\StemForge\bin.
        settings.SetToolPathOverride(ToolKind.Ytdlp, "yt-dlp");
        settings.SetToolPathOverride(ToolKind.Ffmpeg, "ffmpeg");
        var paths = new AppPaths(settings, PlatformInfo.Current);
        return new YouTubeAudioService(
            fake,
            paths,
            new YtdlpUpdater(fake, paths, TimeProvider.System),
            englishTitles
        );
    }

    private static YtDlpFormat MakeAudioFormat(string id, string acodec, double abr, int asr) =>
        new()
        {
            FormatId = id,
            AudioCodec = acodec,
            VideoCodec = "none",
            AverageAudioBitrate = abr,
            AudioSampleRate = asr,
            Url = $"https://media.example.com/{id}",
        };
}
