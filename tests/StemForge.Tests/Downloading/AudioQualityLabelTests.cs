namespace StemForge.Tests.Downloading;

/// <summary>
/// The source format is chosen by YouTube's own quality label (<c>format_note</c>), then 44.1 kHz,
/// then bitrate (#115, settling #82). The numbers are Drake - God's Plan (<c>FrsOnNxIrg8</c>),
/// where 774 (298 kbps) used to beat 141 (258 kbps) although both are the "high" tier.
/// </summary>
public sealed class AudioQualityLabelTests
{
    [Theory]
    [InlineData("high", 3)]
    [InlineData("medium", 2)]
    [InlineData("low", 1)]
    [InlineData("ultralow", 0)]
    [InlineData("English (US) original (default), medium", 2)]
    [InlineData("Japanese, high", 3)]
    [InlineData("medium, DRC", null)]
    [InlineData("m4a_dash container", null)]
    [InlineData(null, null)]
    public void QualityRank_ReadsTheLabelFromTheEndOfTheNote(string? note, int? expected) =>
        Assert.Equal(expected, new YtDlpFormat { FormatNote = note }.QualityRank);

    [Fact]
    public void SelectBestAudioFormat_PremiumPair_Picks141OverTheHigherBitrate774()
    {
        var info = Info(
            Fmt("774", 297.7, 48000, "high"),
            Fmt("141", 257.6, 44100, "high"),
            Fmt("251", 150.7, 48000, "medium"),
            Fmt("140", 129.6, 44100, "medium"),
            Fmt("250", 76.1, 48000, "low")
        );

        Assert.Equal("141", info.SelectBestAudioFormat().FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_FreePair_Picks140Over251()
    {
        var info = Info(
            Fmt("251", 200.0, 48000, "medium"),
            Fmt("140", 129.6, 44100, "medium"),
            Fmt("250", 76.1, 48000, "low")
        );

        Assert.Equal("140", info.SelectBestAudioFormat().FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_HigherLabelWinsOverSampleRate()
    {
        // Only a 48 kHz format carries the top label, so it beats a 44.1 kHz lower label.
        var info = Info(Fmt("774", 297.7, 48000, "high"), Fmt("140", 129.6, 44100, "medium"));

        Assert.Equal("774", info.SelectBestAudioFormat().FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_SuffixedNotes_AreReadByTheirLabel()
    {
        var info = Info(
            Fmt("251-9", 200.0, 48000, "English (US) original (default), medium"),
            Fmt("140-9", 129.6, 44100, "English (US) original (default), medium")
        );

        Assert.Equal("140-9", info.SelectBestAudioFormat().FormatId);
    }

    [Fact]
    public void SelectBestAudioFormat_NoLabels_KeepsTheBitrateRule()
    {
        // 140 at 128 against 251 at 145: 145 * 0.9 = 130.5 > 128, so the 48 kHz format is over the
        // 11.1% margin and wins; at 140 it would not.
        Assert.Equal(
            "251",
            Info(Fmt("140", 128.0, 44100, null), Fmt("251", 145.0, 48000, null))
                .SelectBestAudioFormat()
                .FormatId
        );
        Assert.Equal(
            "140",
            Info(Fmt("140", 128.0, 44100, null), Fmt("251", 140.0, 48000, null))
                .SelectBestAudioFormat()
                .FormatId
        );
    }

    private static YtDlpVideoInfo Info(params YtDlpFormat[] formats) =>
        new()
        {
            Title = "T",
            Extractor = "youtube",
            Formats = [.. formats],
        };

    private static YtDlpFormat Fmt(string id, double kbps, int asr, string? note) =>
        new()
        {
            FormatId = id,
            AverageAudioBitrate = kbps,
            AudioSampleRate = asr,
            AudioCodec = id.StartsWith("14", StringComparison.Ordinal) ? "mp4a.40.2" : "opus",
            VideoCodec = "none",
            Url = $"https://media.example.com/{id}",
            FormatNote = note,
        };
}
