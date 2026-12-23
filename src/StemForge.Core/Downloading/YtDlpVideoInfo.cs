using System.Text.Json.Serialization;

namespace StemForge.Core.Downloading;

/// <summary>Top-level object returned by yt-dlp --dump-single-json.</summary>
public sealed record YtDlpVideoInfo
{
    public string Title { get; init; } = string.Empty;
    public string? Artist { get; init; }

    /// <summary>
    /// Structured credit list, preferred over the flattened <see cref="Artist"/> string because a
    /// name may itself contain a comma. YouTube Music repeats a contributor once per role, so this
    /// arrives with duplicates; <see cref="ArtistNames.Canonical"/> collapses them.
    /// </summary>
    public List<string>? Artists { get; init; }
    public string? Uploader { get; init; }
    public double? Duration { get; init; }
    public string? FormatId { get; init; }
    public string? FormatNote { get; init; }
    public string? Url { get; init; }

    /// <summary>Canonical page URL for the source, e.g. the YouTube watch page.</summary>
    [JsonPropertyName("webpage_url")]
    public string? WebpageUrl { get; init; }

    /// <summary>The URL originally requested, before any redirects/normalisation by yt-dlp.</summary>
    [JsonPropertyName("original_url")]
    public string? OriginalUrl { get; init; }

    [JsonPropertyName("ext")]
    public string? Extension { get; init; }

    [JsonPropertyName("acodec")]
    public string? AudioCodec { get; init; }

    [JsonPropertyName("vcodec")]
    public string? VideoCodec { get; init; }

    [JsonPropertyName("abr")]
    public double? AverageAudioBitrate { get; init; }

    [JsonPropertyName("tbr")]
    public double? AverageTotalBitrate { get; init; }

    [JsonPropertyName("asr")]
    public int? AudioSampleRate { get; init; }
    public int? AudioChannels { get; init; }

    [JsonPropertyName("filesize")]
    public long? FileSize { get; init; }

    [JsonPropertyName("filesize_approx")]
    public long? FileSizeApprox { get; init; }

    /// <summary>URL of the highest-quality thumbnail. Null for local files.</summary>
    public string? Thumbnail { get; init; }

    /// <summary>Lowercase extractor name from yt-dlp, e.g. "youtube".</summary>
    public string? Extractor { get; init; }

    /// <summary>yt-dlp's extractor key, e.g. "Soundcloud" or "Generic".</summary>
    public string? ExtractorKey { get; init; }

    /// <summary>The source's own ID for the track; for a direct link, only its file name.</summary>
    public string? Id { get; init; }

    /// <summary>The day the source was uploaded, <c>yyyyMMdd</c>.</summary>
    public string? UploadDate { get; init; }

    public int? ReleaseYear { get; init; }

    /// <summary>The day the track was released, <c>yyyyMMdd</c>; the year's fallback when <see cref="ReleaseYear"/> is absent.</summary>
    public string? ReleaseDate { get; init; }

    /// <summary>
    /// The release year as the tag should carry it: yt-dlp's own <c>release_year</c>, else the year
    /// of <c>release_date</c>. The two can disagree on one video, and the explicit year wins. A year
    /// before recorded music or still to come is the uploader's mistake and is ignored.
    /// </summary>
    [JsonIgnore]
    public int? EffectiveReleaseYear =>
        Plausible(ReleaseYear)
        ?? Plausible(
            ReleaseDate is { Length: >= 4 } date && int.TryParse(date.AsSpan(0, 4), out var year)
                ? year
                : null
        );

    private static int? Plausible(int? year) =>
        year >= 1890 && year <= DateTime.UtcNow.Year + 1 ? year : null;

    public string? Album { get; init; }

    public string? AlbumArtist { get; init; }

    public int? TrackNumber { get; init; }

    public List<YtDlpFormat> Formats { get; init; } = [];

    /// <summary>
    /// Full thumbnails array from yt-dlp. Entries may omit width/height (e.g. for auto-generated
    /// YouTube thumbnails); those entries are treated as dimension-unknown and skipped when
    /// selecting by aspect ratio.
    /// </summary>
    public List<YtDlpThumbnail> Thumbnails { get; init; } = [];

    /// <summary>
    /// Audio-only candidates, with AI auto-dubbed tracks removed.
    ///
    /// YouTube's auto-dubbing emits one audio format per language, and a dub can carry a
    /// <em>higher</em> bitrate than the original, so any bitrate-driven choice will sometimes pick
    /// one. That matters more here than a wrong language would: a dub is produced by separating
    /// the original's vocal stem, replacing it with synthesised speech, and remixing, so it is
    /// already-separated audio being fed into a separator, and the artifacts compound.
    ///
    /// The filter is relative, not a threshold. <see cref="YtDlpFormat.LanguagePreference"/> marks
    /// the original track 10 and dubs -1, but on an undubbed video every format is -1, so keeping
    /// only the highest-scoring group leaves an undubbed video untouched while reducing a dubbed
    /// one to its original-language tracks.
    /// </summary>
    [JsonIgnore]
    public List<YtDlpFormat> AudioOnlyFormats
    {
        get
        {
            List<YtDlpFormat> audio = [.. Formats.Where(f => f.IsAudioOnly)];
            if (audio.Count == 0)
                return audio;

            var original = audio.Max(f => f.LanguagePreference);
            List<YtDlpFormat> originalLanguage =
            [
                .. audio.Where(f => f.LanguagePreference == original),
            ];

            // Drop a DRC variant when its bare twin survived. DRC is a parallel copy of the same
            // rung, not a quality tier, and it can carry a marginally higher bitrate than its base
            // itag, so ranking alone would sometimes still choose the compressed one. Where the
            // bare itag is absent entirely the DRC variant is the only way to get that rung and is
            // kept. This also keeps near-duplicate rows out of the format picker.
            var bareItags = originalLanguage
                .Where(f => !f.IsDrc)
                .Select(f => f.Itag)
                .Where(itag => itag is not null)
                .ToHashSet(StringComparer.Ordinal);

            return [.. originalLanguage.Where(f => !f.IsDrc || !bareItags.Contains(f.Itag))];
        }
    }

    /// <summary>
    /// Audio-only formats ordered best-first by quality so the picker reads top-down from the
    /// highest-quality option: descending bitrate, then channels, then a codec-preference
    /// tiebreak, then filesize, with a deterministic format-id final tiebreak. The recommended
    /// ("AUTO") pick (see <see cref="SelectBestAudioFormat"/>) is surfaced by the picker's AUTO
    /// tag in place and is deliberately NOT reordered to the top: the 44.1 kHz pick can sit just
    /// below a marginally higher-bitrate 48 kHz option, which is where the user expects to see it.
    /// </summary>
    public List<YtDlpFormat> AudioFormatsByPreference() =>
        [
            .. AudioOnlyFormats
                .OrderByDescending(f => f.AudioBitrate)
                .ThenByDescending(f => f.AudioChannels ?? 0)
                .ThenByDescending(f => f.CodecPreference)
                // A DRC variant sits below its bare equivalent: same rung, compressed dynamics.
                .ThenBy(f => f.IsDrc)
                .ThenByDescending(f => f.FileSize ?? f.FileSizeApprox ?? 0)
                .ThenBy(f => f.FormatId, StringComparer.Ordinal),
        ];

    /// <summary>
    /// Selects the best audio-only format from the formats list.
    ///
    /// YouTube labels its own quality tiers in <c>format_note</c> (see
    /// <see cref="YtDlpFormat.QualityRank"/>), so when the formats carry that label the choice is
    /// the highest label on offer, then 44.1 kHz within it (audio-separator always resamples to
    /// 44.1 kHz, so another rate only adds a lossy step), then bitrate. Formats of one label are
    /// treated as one quality: 141 and 774 are both "high", and the one that needs no resampling
    /// wins although 774 has the higher bitrate (#115, settling #82).
    ///
    /// When no format carries a label (other sites), the bitrate rule applies: prefer 44.1 kHz
    /// unless the best other format has more than 11.1% higher bitrate (a non-44.1 kHz format is
    /// scored at 90% of its bitrate, and 1 / 0.9 is 1.111).
    /// </summary>
    public YtDlpFormat SelectBestAudioFormat() =>
        // MaxBy keeps the first maximal element, so ordering non-DRC first makes the bare variant
        // win whenever it ties with its DRC twin, which is the common case (their bitrates differ
        // by a fraction of a percent).
        (
            AudioOnlyFormats.Any(f => f.QualityRank is not null)
                ? AudioOnlyFormats
                    .OrderBy(f => f.IsDrc)
                    .MaxBy(f =>
                        (f.QualityRank ?? -1, f.AudioSampleRate == 44100 ? 1 : 0, f.AudioBitrate)
                    )
                : AudioOnlyFormats
                    .OrderBy(f => f.IsDrc)
                    .MaxBy(f =>
                        f is { AudioSampleRate: 44100, AudioBitrate: var br441 }
                            ? br441
                            : f.AudioBitrate * 0.90
                    )
        )
        ?? new YtDlpFormat
        {
            FormatId = FormatId,
            FormatNote = FormatNote,
            Url = Url,
            Extension = Extension,
            AudioCodec = AudioCodec,
            VideoCodec = VideoCodec,
            AverageAudioBitrate = AverageAudioBitrate,
            AverageTotalBitrate = AverageTotalBitrate,
            AudioSampleRate = AudioSampleRate,
            AudioChannels = AudioChannels,
            FileSize = FileSize,
            FileSizeApprox = FileSizeApprox,
        };

    // Selection-policy thresholds for SelectBestThumbnail. The square-shape definition itself lives
    // on YtDlpThumbnail.IsSquare.
    private const int SquareSizeCap = 1200;
    private const int TinySquareThreshold = 300;
    private const double DramaticallyLargerFactor = 3.0;

    /// <summary>
    /// Picks the best thumbnail URL from the <see cref="Thumbnails"/> array, preferring a square
    /// (aspect ratio within 0.95 to 1.05).
    ///
    /// Selection policy:
    ///   - Among thumbnails with known dimensions, identify square candidates (ratio 0.95 to 1.05).
    ///   - Prefer the largest square whose longest side is at or below <see cref="SquareSizeCap"/>
    ///     (1200 px). If all squares exceed the cap, take the smallest square instead.
    ///   - When the best square is tiny (longest side below <see cref="TinySquareThreshold"/>, 300 px)
    ///     AND the largest non-square thumbnail with known dimensions is at least
    ///     <see cref="DramaticallyLargerFactor"/> (3x) bigger on its longest side, the larger
    ///     non-square wins.
    ///   - When no square with known dimensions exists, or when the list is empty, fall back to
    ///     <see cref="Thumbnail"/> (today's single-best thumbnail from yt-dlp).
    ///
    /// Mirrors the "prefer X unless the alternative is materially better" idiom used in
    /// <see cref="SelectBestAudioFormat"/>.
    /// </summary>
    public string? SelectBestThumbnail()
    {
        var sized = Thumbnails.Where(t => t.IsSized).ToList();
        var squares = sized.Where(t => t.IsSquare).ToList();
        if (squares.Count == 0)
            return Thumbnail;

        // Largest square at or below the cap; if every square exceeds it, the smallest square.
        var bestSquare = squares
            .Where(t => t.LongestSide <= SquareSizeCap)
            .MaxBy(t => t.LongestSide)
            ?? squares.MinBy(t => t.LongestSide)!;

        // A tiny square yields to a dramatically larger non-square.
        if (bestSquare.LongestSide < TinySquareThreshold)
        {
            var bestNonSquare = sized.Where(t => !t.IsSquare).MaxBy(t => t.LongestSide);
            if (
                bestNonSquare is { } nonSquare
                && nonSquare.LongestSide >= bestSquare.LongestSide * DramaticallyLargerFactor
            )
                return nonSquare.Url;
        }

        return bestSquare.Url;
    }
}

public sealed record YtDlpFormat
{
    public string? FormatId { get; init; }
    public string? FormatNote { get; init; }
    public string? Url { get; init; }

    [JsonPropertyName("ext")]
    public string? Extension { get; init; }

    [JsonPropertyName("acodec")]
    public string? AudioCodec { get; init; }

    [JsonPropertyName("vcodec")]
    public string? VideoCodec { get; init; }

    /// <summary>Average audio bitrate in kbps. Set by YouTube; equals tbr for audio-only formats.</summary>
    [JsonPropertyName("abr")]
    public double? AverageAudioBitrate { get; init; }

    /// <summary>
    /// Average total (audio + video) bitrate in kbps. For audio-only formats this equals abr.
    /// yt-dlp's br sort composite checks tbr first, so this is the primary bitrate signal.
    /// </summary>
    [JsonPropertyName("tbr")]
    public double? AverageTotalBitrate { get; init; }

    /// <summary>Audio sampling rate in Hz.</summary>
    [JsonPropertyName("asr")]
    public int? AudioSampleRate { get; init; }

    /// <summary>
    /// yt-dlp's relative ranking of this format's audio language. The original audio track scores
    /// 10; AI auto-dubbed tracks score -1, as does every format on a video with no dubs at all.
    /// Only ever meaningful <em>relative to the other formats on the same video</em> — an absolute
    /// threshold would reject every format on an undubbed video, since nothing there scores above
    /// -1. Defaults to -1 so a video whose formats omit the field forms one flat group.
    /// </summary>
    [JsonPropertyName("language_preference")]
    public int LanguagePreference { get; init; } = -1;

    /// <summary>
    /// YouTube's own quality tier for this format, read from the end of <c>format_note</c>:
    /// 0 ultralow, 1 low, 2 medium, 3 high; null when the note carries none (other sites). A
    /// suffixed format carries the label inside a longer note
    /// (<c>English (US) original (default), medium</c>), so the last comma-separated part is read.
    /// 141 and 774 are high, 140 and 251 medium, 249 and 250 low.
    /// </summary>
    [JsonIgnore]
    public int? QualityRank =>
        FormatNote?.Split(',')[^1].Trim().ToLowerInvariant() switch
        {
            "ultralow" => 0,
            "low" => 1,
            "medium" => 2,
            "high" => HighQualityRank,
            _ => null,
        };

    /// <summary>The <see cref="QualityRank"/> of YouTube's top tier, <c>high</c>.</summary>
    public const int HighQualityRank = 3;

    /// <summary>BCP-47 language tag of this audio track, when the video has more than one.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// The bare itag, with any trailing per-video suffix removed: <c>140-drc</c> and <c>140-9</c>
    /// both reduce to <c>140</c>. On a dubbed video the bare id ceases to exist entirely, so
    /// comparing raw format-id strings against a known set silently matches nothing.
    /// </summary>
    [JsonIgnore]
    public string? Itag =>
        FormatId is null ? null
        : FormatId.IndexOf('-') is var dash && dash > 0 ? FormatId[..dash]
        : FormatId;

    /// <summary>
    /// True for a Dynamic Range Compression variant (YouTube's "Stable Volume" audio). A parallel
    /// copy of the same rung rather than a quality tier: same codec and sample rate, bitrate
    /// within a fraction of a percent of its base itag. Compressed dynamics are processed audio,
    /// so the bare variant is preferred when both are offered.
    /// </summary>
    [JsonIgnore]
    public bool IsDrc => FormatId?.EndsWith("-drc", StringComparison.OrdinalIgnoreCase) ?? false;

    /// <summary>Number of audio channels.</summary>
    public int? AudioChannels { get; init; }

    /// <summary>The number of bytes, if known in advance.</summary>
    [JsonPropertyName("filesize")]
    public long? FileSize { get; init; }

    /// <summary>An estimate for the number of bytes.</summary>
    [JsonPropertyName("filesize_approx")]
    public long? FileSizeApprox { get; init; }

    [JsonIgnore]
    public bool HasAudio => AudioCodec is not (null or "none");

    [JsonIgnore]
    public bool HasVideo => VideoCodec is not (null or "none");

    /// <summary>
    /// True when the format carries audio, no video track, and has a direct URL.
    /// Formats without a URL (e.g. fragmented DASH) are excluded as they cannot be
    /// streamed directly by ffmpeg without manifest parsing.
    /// </summary>
    [JsonIgnore]
    public bool IsAudioOnly => HasAudio && !HasVideo && Url is not null;

    /// <summary>
    /// Best available bitrate estimate in kbps. abr and tbr are equal for YouTube audio-only
    /// formats; tbr is used as the primary signal when abr is absent (mirrors yt-dlp's own
    /// br sort composite: tbr → vbr → abr).
    /// </summary>
    [JsonIgnore]
    public double AudioBitrate => AverageAudioBitrate ?? AverageTotalBitrate ?? 0;

    /// <summary>
    /// Codec preference rank used as a tiebreak when bitrate and channels are equal. Higher is
    /// better. Mirrors the relative ordering of yt-dlp's default acodec preference list
    /// (lossless first, then opus/aac, down to mp3 and unknown codecs).
    /// </summary>
    [JsonIgnore]
    public int CodecPreference =>
        (AudioCodec ?? string.Empty) switch
        {
            "flac" => 7,
            "alac" => 6,
            "opus" => 5,
            "mp4a.40.2" or "mp4a.40.5" or "mp4a.40.29" or "aac" => 4,
            "vorbis" => 3,
            "ac-3" or "a52" or "ec-3" => 2,
            "mp4a.40.34" or "mp3" => 1,
            _ => 0,
        };
}

/// <summary>
/// One entry from the yt-dlp <c>thumbnails</c> array. Width, height, and resolution are
/// optional because many auto-generated thumbnails (e.g. YouTube's hqdefault) omit them.
/// </summary>
public sealed record YtDlpThumbnail
{
    private const double SquareRatioMin = 0.95;
    private const double SquareRatioMax = 1.05;

    public string? Id { get; init; }
    public string Url { get; init; } = string.Empty;
    public int? Preference { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? Resolution { get; init; }

    /// <summary>True when both <see cref="Width"/> and <see cref="Height"/> are known.</summary>
    [JsonIgnore]
    public bool IsSized => Width.HasValue && Height.HasValue;

    /// <summary>Longest side in pixels, or 0 when dimensions are unknown.</summary>
    [JsonIgnore]
    public int LongestSide => Math.Max(Width ?? 0, Height ?? 0);

    /// <summary>True when the thumbnail is sized and roughly square (aspect 0.95 to 1.05).</summary>
    [JsonIgnore]
    public bool IsSquare =>
        IsSized && (double)Width!.Value / Height!.Value is >= SquareRatioMin and <= SquareRatioMax;
}

/// <summary>
/// Source-generated serializer context for yt-dlp metadata. The snake_case naming policy lives
/// here, co-located with the DTO it describes, rather than on a distant call site.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(YtDlpVideoInfo))]
internal sealed partial class YtDlpJsonContext : JsonSerializerContext { }
