using System.Diagnostics.CodeAnalysis;

namespace StemForge.Core.Downloading;

public sealed record YtDlpMetadata(
    string SourceUrl,
    string Title,
    IReadOnlyList<string>? Artists,
    string? Uploader,
    string? SourceCodec,
    double? SourceBitrateKbps,
    double? DurationSeconds,
    string? FormatId,
    string MediaUrl,
    string? ThumbnailUrl = null,
    IReadOnlyList<YtDlpFormat>? AudioFormats = null,
    string? Extractor = null,
    string? InfoJson = null,
    string? ExtractorKey = null,
    string? Id = null,
    string? UploadDate = null,
    int? ReleaseYear = null,
    string? Album = null,
    string? AlbumArtist = null,
    int? TrackNumber = null,
    // The upload's own title when Title is YouTube Music's English form, kept for the provenance.
    string? OriginalTitle = null,
    // Plain notices that the cookie source was broken or unused during this resolve (#76).
    IReadOnlyList<string>? CookieWarnings = null
)
{
    /// <summary>
    /// True for a direct link to a media file, which yt-dlp reads with its generic extractor: the
    /// file's own tags are better than anything yt-dlp could say about it.
    /// </summary>
    public bool IsGeneric =>
        Extractor is { } extractor
        && extractor.Equals("generic", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Every credited artist as one string, in first-seen order. The only place the credit list is
    /// flattened, and what reaches the file's ARTIST tag and the CLI's JSON row. Null when the
    /// source credits no artist, which is what marks it as an ordinary upload.
    /// </summary>
    public string? Artist => Artists is { Count: > 0 } names ? string.Join(", ", names) : null;

    /// <summary>
    /// "Artist - Title" when artist is available, plain Title otherwise. An artist the title
    /// already credits as a featured performer is dropped here so the name does not say it twice;
    /// <see cref="Artist"/> itself keeps every credit, because the provenance tag written into the
    /// file must stay true (see <see cref="ArtistNames"/>). The title's video packaging, such as
    /// "(Official Video)", is dropped (see <see cref="TitlePackaging"/>); <see cref="Title"/> stays
    /// as the source reported it.
    /// </summary>
    public string DisplayTitle
    {
        get
        {
            var title = TitlePackaging.Strip(Title);

            if (Artists is not { Count: > 0 } credits)
                return title;

            var named = string.Join(", ", ArtistNames.WithoutFeatured(credits, Title));

            // IsNullOrWhiteSpace rather than a length pattern: patterns have no concept of
            // whitespace, and a credit list of blanks must fall through to the bare title.
            return string.IsNullOrWhiteSpace(named) ? title : $"{named} - {title}";
        }
    }

    /// <summary>
    /// The base name the downloaded source file will be given, without extension: the display
    /// title with characters no filesystem accepts removed, shortened by <see cref="FileTitle"/>
    /// when long. Sole definition of that rule, so the name a caller is told to expect and the name
    /// the download actually writes cannot drift (short of a folder too deep for MAX_PATH).
    /// Stems derive from this, conventionally as "{BaseName} ({stem})", but a preset template or a
    /// collision suffix may reshape them, so only the source file's name is promised.
    /// </summary>
    public string BaseName =>
        FileTitle.Fit(
            string.Concat(DisplayTitle.Where(c => !PortableFileName.InvalidChars.Contains(c)))
        );

    /// <summary>
    /// True when this came from YouTube. Format ids mean different things per extractor, so every
    /// gating and premium inference is scoped to it.
    /// </summary>
    public bool IsYouTube =>
        Extractor is { } extractor
        && extractor.Equals("youtube", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when YouTube surfaces this as a music track rather than an ordinary upload. Artist
    /// metadata is the marker: it is populated on YouTube Music track entities (typically served
    /// from a <c>- Topic</c> channel, alongside track and album) and absent from video uploads,
    /// including official ones from the artist's or label's own channel. Artist alone is
    /// sufficient: track, album and the plural artists field select an identical set, while the
    /// <c>- Topic</c> channel name disagrees on 102 of 552 corpus sources and is the wrong signal.
    /// </summary>
    public bool IsMusicTrackEntity => !string.IsNullOrWhiteSpace(Artist);

    /// <summary>
    /// True when the format actually selected for download is premium: gated behind
    /// authentication <em>and</em> better than anything this source offers ungated.
    /// </summary>
    public bool SelectedFormatIsPremium => IsFormatPremium(FormatId);

    /// <summary>
    /// True when <paramref name="formatId"/> is premium by that same measure. Takes the id rather
    /// than reading <see cref="FormatId"/> because the format being fetched is not always the one
    /// resolution picked: the GUI picker and <c>--format-id</c> both substitute another, and the
    /// verdict has to be about what is actually being downloaded.
    /// </summary>
    public bool IsFormatPremium(string? formatId) =>
        AudioFormats is { } formats
        && formats.FirstOrDefault(f => f.FormatId == formatId) is { } selected
        && PremiumFormats.IsPremium(selected, formats, Extractor);

    /// <summary>True when any candidate format is premium by that same measure.</summary>
    public bool OffersPremiumFormat =>
        AudioFormats is { } formats
        && formats.Any(f => PremiumFormats.IsPremium(f, formats, Extractor));

    /// <summary>
    /// True when any candidate format is authentication-gated regardless of its bitrate. Proves
    /// the browser session is still signed in, even when it bought nothing worth having.
    /// </summary>
    public bool HasAuthenticatedSessionEvidence =>
        AudioFormats is { } formats && PremiumFormats.AnyAuthGated(formats, Extractor);

    /// <summary>
    /// Re-points this metadata at the best Premium format for <c>--require-premium</c> (#115), or
    /// returns false when there is none. A candidate qualifies only when it is Premium <em>and</em>
    /// YouTube labels it <c>high</c> (in the corpus exactly 141 and 774), so a lesser gated format
    /// YouTube might add later is refused rather than accepted as Premium. Among those, 44.1 kHz
    /// first, then bitrate, as <see cref="YtDlpVideoInfo.SelectBestAudioFormat"/> chooses.
    /// </summary>
    public bool TryPinPremium([NotNullWhen(true)] out YtDlpMetadata? pinned)
    {
        var best =
            IsYouTube && AudioFormats is { } formats
                ? formats
                    .Where(f =>
                        f is { Url: not null, QualityRank: YtDlpFormat.HighQualityRank }
                        && PremiumFormats.IsPremium(f, formats, Extractor)
                    )
                    .OrderBy(f => f.IsDrc)
                    .MaxBy(f => (f.AudioSampleRate == 44100 ? 1 : 0, f.AudioBitrate))
                : null;

        pinned = null;
        return best?.FormatId is { } id && TryPinFormat(id, out pinned);
    }

    /// <summary>
    /// Re-points this metadata at a specific candidate format instead of the one the selection
    /// policy chose, for callers that need identical acquisition across a set rather than the
    /// best result per source. Returns false when the source does not offer that format, or
    /// offers it without a directly streamable URL; callers are expected to fail rather than
    /// fall back, since a silent substitution is what pinning exists to prevent.
    /// </summary>
    public bool TryPinFormat(string formatId, [NotNullWhen(true)] out YtDlpMetadata? pinned)
    {
        // Exact id first. Failing that, match on the bare itag: on a video with AI auto-dubs the
        // bare id does not exist at all (140 becomes 140-0 … 140-N, one per language), so pinning
        // "140" would fail on a source that plainly offers it. The candidate list has already had
        // dubs removed, so an itag match resolves to the original-language track, and the
        // non-DRC variant is preferred. This is not a silent substitution of a different format:
        // the suffix is a per-video index onto the same itag, and the id actually used is reported
        // back in the result.
        var match = AudioFormats?.FirstOrDefault(f =>
            string.Equals(f.FormatId, formatId, StringComparison.Ordinal)
        )
            ?? AudioFormats
                ?.Where(f =>
                    f.Itag is { } itag
                    && string.Equals(
                        itag,
                        AudioFormatInfo.BareItag(formatId),
                        StringComparison.Ordinal
                    )
                )
                .OrderBy(f => f.IsDrc)
                .FirstOrDefault();

        if (match is not { Url: { } url })
        {
            pinned = null;
            return false;
        }

        pinned = this with
        {
            FormatId = match.FormatId,
            SourceCodec = match.AudioCodec,
            SourceBitrateKbps = match.AudioBitrate,
            MediaUrl = url,
        };
        return true;
    }
}
