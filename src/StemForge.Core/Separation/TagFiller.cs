using System.Globalization;
using System.Text.RegularExpressions;
using StemForge.Core.Downloading;
using TagLib;
using TFile = TagLib.File;

namespace StemForge.Core.Separation;

/// <summary>What happened to one file in a <see cref="TagFiller"/> run.</summary>
public enum TagFillStatus
{
    /// <summary>Tags were empty and have been written.</summary>
    Filled,

    /// <summary>Dry run: these tags are empty and would be written.</summary>
    WouldFill,

    /// <summary>Every tag the source knows is already set.</summary>
    AlreadyFull,

    /// <summary>The video is no longer online (or yt-dlp could not resolve it); the file is left alone.</summary>
    Offline,

    /// <summary>The resolve failed for a reason that is not the video (network, cookies); try again.</summary>
    ResolveError,

    /// <summary>The file carries no YouTube video id in its provenance.</summary>
    NoVideoId,

    /// <summary>The file could not be read or written.</summary>
    FileError,
}

/// <summary>One file's outcome: the tags (name and value) that were or would be filled.</summary>
public sealed record TagFillRow(
    string Path,
    TagFillStatus Status,
    string? VideoId = null,
    IReadOnlyList<KeyValuePair<string, string>>? Fields = null,
    string? Reason = null
);

/// <summary>
/// Metadata-only true-up for files StemForge already downloaded: resolves the video id recorded in
/// each file's provenance and writes yt-dlp's tags into the ones that are <b>empty</b>. A tag that
/// has a value is never replaced; the cover, the Comment (provenance) and the audio are never
/// touched, and nothing is re-encoded.
/// </summary>
public static partial class TagFiller
{
    public const string TitleField = "title";
    public const string ArtistField = "artist";
    public const string AlbumField = "album";
    public const string YearField = "year";
    public const string AlbumArtistField = "albumArtist";
    public const string TrackField = "track";

    [GeneratedRegex(
        @"^https?://(?:[\w-]+\.)*(?:youtube\.com|youtu\.be)/.*?[?&]v=(?<id>[\w-]{11})(?:[&#]|$)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex WatchUrlRegex();

    /// <summary>The video id from a provenance <c>source:</c> URL, or null when it is not a YouTube watch link.</summary>
    public static string? VideoIdFromSource(string? sourceUrl) =>
        sourceUrl is { Length: > 0 } && WatchUrlRegex().Match(sourceUrl) is { Success: true } m
            ? m.Groups["id"].Value
            : null;

    /// <summary>Tags in <paramref name="path"/> that are empty but known to <paramref name="meta"/>.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Plan(string path, YtDlpMetadata meta)
    {
        using var f = TFile.Create(path);
        var tag = f.Tag;
        var fields = new List<KeyValuePair<string, string>>();

        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                fields.Add(new(name, value));
        }

        if (string.IsNullOrWhiteSpace(tag.Title))
            Add(TitleField, meta.IsGeneric ? null : meta.DisplayTitle);
        if (tag.Performers.All(string.IsNullOrWhiteSpace))
            Add(ArtistField, meta.Artist);
        if (string.IsNullOrWhiteSpace(tag.Album))
            Add(AlbumField, meta.Album);
        if (tag.Year == 0 && meta.ReleaseYear is > 0 and var year)
            Add(YearField, year.ToString(CultureInfo.InvariantCulture));
        if (tag.AlbumArtists.All(string.IsNullOrWhiteSpace))
            Add(AlbumArtistField, meta.AlbumArtist);
        if (tag.Track == 0 && meta.TrackNumber is > 0 and var track)
            Add(TrackField, track.ToString(CultureInfo.InvariantCulture));

        return fields;
    }

    /// <summary>
    /// Runs the true-up over <paramref name="files"/>. <paramref name="resolve"/> fetches a video's
    /// metadata by id (no audio); each id is resolved once however many files carry it.
    /// </summary>
    public static async Task<IReadOnlyList<TagFillRow>> RunAsync(
        IEnumerable<string> files,
        Func<string, CancellationToken, Task<YtDlpMetadata>> resolve,
        bool dryRun,
        CancellationToken ct = default
    )
    {
        var rows = new List<TagFillRow>();
        var cache = new Dictionary<string, (YtDlpMetadata? Meta, TagFillRow? Failure)>();

        foreach (var path in files)
        {
            ct.ThrowIfCancellationRequested();

            string? sourceUrl;
            try
            {
                sourceUrl = AudioTagger.ReadFromFile(path)?.SourceUrl;
            }
            catch (AudioTagException ex)
            {
                rows.Add(new TagFillRow(path, TagFillStatus.FileError, Reason: ex.Message));
                continue;
            }

            if (VideoIdFromSource(sourceUrl) is not { } id)
            {
                rows.Add(new TagFillRow(path, TagFillStatus.NoVideoId));
                continue;
            }

            if (!cache.TryGetValue(id, out var resolved))
            {
                try
                {
                    resolved = (await resolve(id, ct), null);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var transient =
                        ex
                            is ResolveFailedException
                            {
                                Kind: ResolveFailureKind.Network or ResolveFailureKind.CookieSource
                            }
                                or HttpRequestException;
                    resolved = (
                        null,
                        new TagFillRow(
                            path,
                            transient ? TagFillStatus.ResolveError : TagFillStatus.Offline,
                            id,
                            Reason: ex.Message
                        )
                    );
                }

                cache[id] = resolved;
            }

            if (resolved.Meta is not { } meta)
            {
                rows.Add(resolved.Failure! with { Path = path });
                continue;
            }

            try
            {
                var fields = Plan(path, meta);
                if (fields.Count == 0)
                {
                    rows.Add(new TagFillRow(path, TagFillStatus.AlreadyFull, id));
                    continue;
                }

                if (!dryRun)
                    Write(path, fields);

                rows.Add(
                    new TagFillRow(
                        path,
                        dryRun ? TagFillStatus.WouldFill : TagFillStatus.Filled,
                        id,
                        fields
                    )
                );
            }
            catch (Exception ex)
                when (ex
                        is IOException
                            or UnauthorizedAccessException
                            or CorruptFileException
                            or UnsupportedFormatException
                )
            {
                rows.Add(new TagFillRow(path, TagFillStatus.FileError, id, Reason: ex.Message));
            }
        }

        return rows;
    }

    // Sets only the planned fields on a file opened fresh: Pictures and Comment are never assigned.
    private static void Write(string path, IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        using var f = TFile.Create(path);
        foreach (var (name, value) in fields)
        {
            switch (name)
            {
                case TitleField:
                    f.Tag.Title = value;
                    break;
                case ArtistField:
                    f.Tag.Performers = [value];
                    break;
                case AlbumField:
                    f.Tag.Album = value;
                    break;
                case YearField:
                    f.Tag.Year = uint.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case AlbumArtistField:
                    f.Tag.AlbumArtists = [value];
                    break;
                case TrackField:
                    f.Tag.Track = uint.Parse(value, CultureInfo.InvariantCulture);
                    break;
            }
        }

        f.Save();
    }
}
