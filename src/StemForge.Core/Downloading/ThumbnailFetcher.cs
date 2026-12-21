using System.Net;

namespace StemForge.Core.Downloading;

public interface IThumbnailFetcher
{
    /// <summary>
    /// Downloads the thumbnail image at <paramref name="url"/> into <paramref name="outDir"/>
    /// and returns the local path. Returns null on failure (non-fatal).
    /// </summary>
    Task<string?> DownloadAsync(string? url, string outDir, CancellationToken ct = default);
}

public sealed class ThumbnailFetcher(IHttpClientFactory factory) : IThumbnailFetcher
{
    private const int Attempts = 3;

    private readonly IHttpClientFactory _factory = factory;

    /// <summary>The wait before the second attempt; the third waits twice as long.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    public async Task<string?> DownloadAsync(
        string? url,
        string outDir,
        CancellationToken ct = default
    )
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        try
        {
            // Derive extension from URL path; default to .jpg which ffmpeg handles universally.
            var uriPath = new Uri(url).LocalPath;
            var ext = Path.GetExtension(uriPath);
            if (string.IsNullOrEmpty(ext))
                ext = ".jpg";

            var dest = Path.Combine(outDir, $"thumbnail{ext}");
            var http = _factory.CreateClient("thumbnail");
            var bytes = await GetWithRetriesAsync(http, url, ct);
            await File.WriteAllBytesAsync(dest, bytes, ct);
            return dest;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warning(
                "yt-dlp",
                $"Cover art download failed, so the file gets no cover: {ex.Message}"
            );
            return null;
        }
    }

    private async Task<byte[]> GetWithRetriesAsync(
        HttpClient http,
        string url,
        CancellationToken ct
    )
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await http.GetByteArrayAsync(url, ct);
            }
            catch (HttpRequestException ex) when (attempt < Attempts && IsTransient(ex))
            {
                AppLogger.Debug("yt-dlp", $"Cover art attempt {attempt} failed: {ex.Message}");
                await Task.Delay(RetryDelay * attempt, ct);
            }
        }
    }

    // No status means the connection itself failed; any other 4xx would only repeat.
    private static bool IsTransient(HttpRequestException ex) =>
        ex.StatusCode
            is null
                or HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests
                or >= HttpStatusCode.InternalServerError;
}
