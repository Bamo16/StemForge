using System.Globalization;
using System.Text.Json;

namespace StemForge.Core.Downloading;

/// <summary>
/// Downloads a URL's audio: yt-dlp resolves the metadata and picks a format, then streams that
/// format into ffmpeg, which encodes it to the output format at 44.1 kHz as it arrives.
/// </summary>
public sealed class YouTubeAudioService(
    IProcessRunner runner,
    AppPaths paths,
    YtdlpUpdater updater,
    IEnglishTitleLookup? englishTitles = null
)
{
    private readonly IProcessRunner _runner = runner;
    private readonly AppPaths _paths = paths;
    private readonly YtdlpUpdater _updater = updater;
    private readonly IEnglishTitleLookup? _englishTitles = englishTitles;

    public async Task<YtDlpMetadata> ResolveAsync(
        string url,
        AppSettings settings,
        IProgress<string>? log = null,
        CancellationToken ct = default
    )
    {
        try
        {
            return await ResolveCoreAsync(url, settings, log, pagesDir: null, ct);
        }
        catch (ProcessRunner.ProcessFailedException ex)
            when (ResolveFailure.Classify(ex.Stderr) is var kind
                && ResolveFailure.Describe(kind) is { } plain
            )
        {
            AppLogger.Debug("yt-dlp", $"Resolve failed ({kind}): {ex.Message}");
            throw new ResolveFailedException(kind, plain, ex);
        }
    }

    /// <summary>
    /// A resolve for the session check (#116): as <see cref="ResolveAsync"/>, with what YouTube's
    /// own pages said about the session in <see cref="YtDlpMetadata.PageSession"/>. yt-dlp writes
    /// the pages it fetched (<c>--write-pages</c>) into a temporary folder, which is read and then
    /// removed: the formats alone stopped telling signed in from signed out when a signed-out
    /// request began to be offered format 250.
    /// </summary>
    public async Task<YtDlpMetadata> ProbeSessionAsync(
        string url,
        AppSettings settings,
        CancellationToken ct = default
    )
    {
        var pagesDir = Path.Combine(Path.GetTempPath(), $"stemforge-session-{Guid.NewGuid():N}");
        Directory.CreateDirectory(pagesDir);
        try
        {
            var meta = await ResolveCoreAsync(url, settings, log: null, pagesDir, ct);
            var pages = Directory
                .EnumerateFiles(pagesDir, "*.dump")
                .Select(File.ReadAllText)
                .ToList();
            return meta with { PageSession = YouTubePageSession.Read(pages) };
        }
        catch (ProcessRunner.ProcessFailedException ex)
            when (ResolveFailure.Classify(ex.Stderr) is var kind
                && ResolveFailure.Describe(kind) is { } plain
            )
        {
            AppLogger.Debug("yt-dlp", $"Session probe failed ({kind}): {ex.Message}");
            throw new ResolveFailedException(kind, plain, ex);
        }
        finally
        {
            try
            {
                Directory.Delete(pagesDir, recursive: true);
            }
            catch (IOException ex)
            {
                AppLogger.Debug("session", $"Could not remove {pagesDir}: {ex.Message}");
            }
        }
    }

    private async Task<YtDlpMetadata> ResolveCoreAsync(
        string url,
        AppSettings settings,
        IProgress<string>? log,
        string? pagesDir,
        CancellationToken ct
    )
    {
        // Cookie-source warnings the user would otherwise never see (#76).
        var cookieWarnings = new List<string>();

        // A stale yt-dlp gets media URLs YouTube refuses (#95), so bring it current first.
        await _updater.EnsureCurrentAsync(ct);

        var args = new List<string>
        {
            "--dump-single-json",
            "--no-playlist",
            "--format",
            "bestaudio/best",
            // YouTube rotates JS-based "n-challenges" that require an up-to-date solver script.
            // ejs:github fetches that script from the yt-dlp/yt-dlp-ejs repo (cached locally by
            // yt-dlp; not a GitHub round-trip on every call). Without it, format extraction
            // silently returns only image thumbnails ("Requested format is not available").
            // This is intentionally unconditional: we cannot reliably determine at call-time
            // whether a usable JS runtime is present (the user may have deno on PATH or a
            // bare-name settings override rather than StemForge's bundled binary).
            "--remote-components",
            "ejs:github",
        };

        // Point yt-dlp at StemForge's deno when it exists; a bare-name override leaves yt-dlp to
        // find deno on PATH itself. ArgumentList handles OS-level quoting; no embedded quotes needed.
        if (File.Exists(_paths.Deno))
            args.AddRange(["--js-runtimes", $"deno:{_paths.Deno}"]);
        if (pagesDir is not null)
            args.Add("--write-pages");
        args.Add(url);

        Task<ProcessRunner.Result> Run(IEnumerable<string> a) =>
            pagesDir is null
                ? _runner.RunStreamingStderrAsync(_paths.Ytdlp, a, log, ct: ct)
                : _runner.RunStreamingStderrInAsync(pagesDir, _paths.Ytdlp, a, log, ct);

        // Stderr streams live (yt-dlp info lines); stdout (the JSON blob) is captured silently.
        ProcessRunner.Result result;
        if (CookieArgs(settings.YtdlpCookiesFromBrowser) is not { } cookieArgs)
            result = await Run(args);
        else
        {
            try
            {
                result = await Run([.. cookieArgs, .. args]);
            }
            catch (ProcessRunner.ProcessFailedException ex)
                when (ex.Stderr.Contains("cookie", StringComparison.OrdinalIgnoreCase)
                    // A sign-in error names --cookies too, and says nothing about the source.
                    && ResolveFailure.Classify(ex.Stderr) != ResolveFailureKind.AuthRequired
                )
            {
                // Unreadable cookies (Chrome locks its database and, on Windows, encrypts it so
                // only Chrome can read it) shouldn't cost the download; premium formats are what
                // they bought, and the premium check reports their absence.
                var message =
                    $"Could not read cookies from \"{settings.YtdlpCookiesFromBrowser}\"; "
                    + "continuing without them, so premium formats are unavailable.";
                AppLogger.Warning("yt-dlp", message);
                log?.Report($"WARNING: {message}");
                cookieWarnings.Add(message);

                result = await Run(args);
            }
        }

        // A malformed cookie file or unreadable browser database warns yet still resolves, so the
        // warning is the only sign the cookies were not used.
        if (ResolveFailure.CookieWarning(result.Stderr) is { } cookieWarning)
        {
            AppLogger.Warning("yt-dlp", cookieWarning);
            log?.Report($"WARNING: {cookieWarning}");
            cookieWarnings.Add(cookieWarning);
        }

        var info = DeserializeVideoInfo(result.Stdout);

        // Pick the best audio format — prefer 44.1 kHz to avoid resampling loss (audio-separator
        // normalises everything to 44.1 kHz internally). Fall back to yt-dlp's top-level url.
        if (info.SelectBestAudioFormat() is not { Url: { } mediaUrl } selected)
        {
            throw new InvalidOperationException(
                "yt-dlp metadata missing direct media URL; check format selector."
            );
        }

        LogAudioFormats(info.AudioOnlyFormats, selected.FormatId);

        var meta = new YtDlpMetadata(
            // Prefer yt-dlp's canonical page URL so the provenance tag is stable and free of
            // tracking params. Fall back to the originally requested URL if it is absent.
            SourceUrl: info.WebpageUrl ?? info.OriginalUrl ?? url,
            Title: info.Title,
            // Collapse YouTube Music's per-role repeats before anything downstream sees them:
            // this value reaches the filename, the JSON row and the file's own ARTIST tag.
            Artists: ArtistNames.Canonical(info.Artists, info.Artist),
            Uploader: info.Uploader,
            SourceCodec: selected.AudioCodec,
            SourceBitrateKbps: selected.AudioBitrate,
            DurationSeconds: info.Duration,
            FormatId: selected.FormatId,
            MediaUrl: mediaUrl,
            ThumbnailUrl: info.SelectBestThumbnail(),
            // Ordered best-first by bitrate; the AUTO pick (selected) is tagged in place by the
            // picker rather than floated to the top.
            AudioFormats: info.AudioFormatsByPreference() is { Count: > 0 } ranked
                ? ranked
                : [selected],
            Extractor: info.Extractor,
            InfoJson: result.Stdout,
            ExtractorKey: info.ExtractorKey,
            Id: info.Id,
            UploadDate: info.UploadDate,
            ReleaseYear: info.EffectiveReleaseYear,
            Album: info.Album,
            AlbumArtist: info.AlbumArtist,
            TrackNumber: info.TrackNumber,
            CookieWarnings: cookieWarnings
        );

        // Here, before anything reads the name, so the reported and written names stay one (ADR 0014).
        return settings.PreferEnglishNames ? await WithEnglishTitleAsync(meta, log, ct) : meta;
    }

    private async Task<YtDlpMetadata> WithEnglishTitleAsync(
        YtDlpMetadata meta,
        IProgress<string>? log,
        CancellationToken ct
    )
    {
        if (_englishTitles is null || meta is not { IsYouTube: true, Id: { Length: > 0 } id })
            return meta;

        switch (await _englishTitles.LookupAsync(id, ct))
        {
            case EnglishTitleOutcome.Found(var english)
                when !string.Equals(english, meta.Title, StringComparison.Ordinal):
                return meta with { Title = english, OriginalTitle = meta.Title };
            case EnglishTitleOutcome.Failed(var error):
                var message =
                    $"Could not look up the English name on YouTube Music ({error}); "
                    + $"keeping \"{meta.Title}\".";
                AppLogger.Warning("ytmusic", message);
                log?.Report($"WARNING: {message}");

                return meta;
            default:
                return meta;
        }
    }

    /// <summary>yt-dlp's cookie arguments for a browser name or a cookies.txt path, or null for none.</summary>
    private static string[]? CookieArgs(string? cookies)
    {
        if (string.IsNullOrWhiteSpace(cookies))
            return null;

        // A path, or a name ending .txt, is an exported cookies file; anything else is a browser.
        var isFile =
            cookies.Contains(Path.DirectorySeparatorChar)
            || cookies.Contains(Path.AltDirectorySeparatorChar)
            || cookies.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

        return [isFile ? "--cookies" : "--cookies-from-browser", cookies];
    }

    /// Resolves metadata for a URL and returns it, or null if the URL is invalid or yt-dlp fails.
    /// Used for format preview — never throws.
    public async Task<YtDlpMetadata?> GetAudioFormatInfoAsync(
        string url,
        AppSettings settings,
        CancellationToken ct = default
    ) => (await PreviewAudioFormatAsync(url, settings, ct)).Meta;

    /// <summary>
    /// The preview resolve with a reason for a failure alongside the null metadata (#76). Still
    /// never throws; <see cref="ResolveFailureKind.Unknown"/> means no cause was recognised.
    /// </summary>
    public async Task<PreviewResult> PreviewAudioFormatAsync(
        string url,
        AppSettings settings,
        CancellationToken ct = default
    )
    {
        try
        {
            return new PreviewResult(await ResolveAsync(url, settings, log: null, ct));
        }
        catch (OperationCanceledException)
        {
            return new PreviewResult(null);
        }
        catch (ResolveFailedException ex)
        {
            AppLogger.Debug(
                "yt-dlp",
                $"Format preview failed ({ex.Kind}): {ex.InnerException?.Message}"
            );
            return new PreviewResult(null, ex.Kind, ex.Message);
        }
        catch (Exception ex)
        {
            AppLogger.Debug("yt-dlp", $"Format preview failed: {ex.Message}");
            return new PreviewResult(null);
        }
    }

    /// <summary>A preview resolve: the metadata, or null with why (<see cref="Failure"/> and its plain <see cref="Message"/>).</summary>
    public sealed record PreviewResult(
        YtDlpMetadata? Meta,
        ResolveFailureKind Failure = ResolveFailureKind.Unknown,
        string? Message = null
    );

    public async Task<string> DownloadAsync(
        YtDlpMetadata meta,
        AudioFormat format,
        string outDir,
        IProgress<string>? log,
        CancellationToken ct
    )
    {
        Directory.CreateDirectory(outDir);
        var baseName = FileTitle.Fit(meta.BaseName, _paths.MaxTitleLengthIn(outDir));
        var outputPath = Path.Combine(outDir, $"{baseName}.{FfmpegArgs.Extension(format)}");

        // yt-dlp fetches the stream and ffmpeg encodes it as it arrives, so the audio is never
        // written anywhere but the output. ffmpeg used to fetch the media URL itself, but YouTube
        // refuses a client that skips what yt-dlp does for each request, sometimes partway (#95).
        // Only the resolve's JSON goes to a temp file, for --load-info-json.
        var work = Path.Combine(Path.GetTempPath(), $"stemforge-source-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            List<string> ffmpegArgs =
            [
                .. FfmpegArgs.Baseline,
                "-i",
                "pipe:0",
                // Normalise to 44.1 kHz: audio-separator uses this internally, so keeping 48 kHz
                // sources at their native rate only introduces a resampling step at separation time.
                "-ar",
                "44100",
                .. FfmpegArgs.Codec(format),
                outputPath,
            ];
            await _runner.RunPipedAsync(
                _paths.Ytdlp,
                await YtdlpStreamArgsAsync(meta, work, ct),
                _paths.Ffmpeg,
                ffmpegArgs,
                log,
                ct
            );
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Debug("yt-dlp", $"Could not remove {work}: {ex.Message}");
            }
        }

        return outputPath;
    }

    /// <summary>yt-dlp's arguments to write the chosen format's stream, untouched, to stdout.</summary>
    private static async Task<List<string>> YtdlpStreamArgsAsync(
        YtDlpMetadata meta,
        string work,
        CancellationToken ct
    )
    {
        List<string> args =
        [
            "--format",
            meta.FormatId ?? "bestaudio/best",
            "--output",
            "-",
            "--no-progress",
            "--no-playlist",
        ];

        // Reuse the resolve's own JSON rather than resolving again: it carries the formats, the
        // headers and any cookies, so the download needs no second extraction or challenge.
        if (meta.InfoJson is { } infoJson)
        {
            var infoPath = Path.Combine(work, "info.json");
            await File.WriteAllTextAsync(infoPath, infoJson, ct);
            args.AddRange(["--load-info-json", infoPath]);
        }
        else
        {
            args.Add(meta.SourceUrl);
        }

        return args;
    }

    private static void LogAudioFormats(List<YtDlpFormat> formats, string? selectedFormatId)
    {
        if (formats.OrderByDescending(f => f.AudioBitrate).ToList() is not { Count: > 0 } rows)
            return;

        AppLogger.Info("yt-dlp", $"  {"ID", -14} {"Codec", -8} {"kbps", 6} {"kHz", 6}  Note");
        foreach (var f in rows)
        {
            var marker = f.FormatId == selectedFormatId ? ">" : " ";
            var kbps = f.AudioBitrate.ToString("F0", CultureInfo.InvariantCulture);
            var khz = f.AudioSampleRate is { } hz
                ? (hz / 1000.0).ToString("F1", CultureInfo.InvariantCulture)
                : "?";
            AppLogger.Info(
                "yt-dlp",
                $"{marker} {f.FormatId, -14} {f.AudioCodec, -8} {kbps, 6} {khz, 6}  {f.FormatNote ?? ""}"
            );
        }
    }

    // ── Parsing ───────────────────────────────────────────────────────────────

    internal static YtDlpVideoInfo DeserializeVideoInfo(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException("yt-dlp returned no metadata.");

        // Strip any stray non-JSON lines (warnings, stderr bleed, etc.).
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new InvalidOperationException("yt-dlp metadata was not valid JSON.");

        return JsonSerializer.Deserialize(
            raw[start..(end + 1)],
            YtDlpJsonContext.Default.YtDlpVideoInfo
        ) ?? throw new InvalidOperationException("yt-dlp metadata deserialization returned null.");
    }
}
