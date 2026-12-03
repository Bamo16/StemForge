using System.Text.Json;
using System.Text.Json.Nodes;

namespace StemForge.Core.Downloading;

/// <summary>
/// Asks YouTube Music for a video's title as it shows it in English (#86). yt-dlp never returns
/// that form, and nothing here translates: the answer is the platform's own, or the same title.
/// </summary>
public sealed class EnglishTitleLookup(IHttpClientFactory factory, TimeProvider time)
    : IEnglishTitleLookup
{
    private static readonly TimeSpan RetryGap = TimeSpan.FromMilliseconds(1100);

    private readonly IHttpClientFactory _factory = factory;
    private readonly TimeProvider _time = time;

    public async Task<EnglishTitleOutcome> LookupAsync(
        string videoId,
        CancellationToken ct = default
    )
    {
        var http = _factory.CreateClient(InnerTubeMusic.HttpClientName);

        if (await TryOnceAsync(http, videoId, ct) is EnglishTitleOutcome.Found found)
            return found;

        // YouTube Music now and then answers with no content and succeeds when asked again.
        await Task.Delay(RetryGap, _time, ct);

        return await TryOnceAsync(http, videoId, ct);
    }

    private static async Task<EnglishTitleOutcome> TryOnceAsync(
        HttpClient http,
        string videoId,
        CancellationToken ct
    )
    {
        try
        {
            // player, not next: next joins both forms ("<original> - <English>"), while player
            // gives the English form alone (measured on D0WR8r4gjmE, 2026-12-03).
            var player = await InnerTubeMusic.PostAsync(
                http,
                "player",
                new JsonObject { ["videoId"] = videoId },
                ct
            );

            return InnerTubeMusicParser.ParsePlayerTitle(player, videoId) is { } title
                ? new EnglishTitleOutcome.Found(title)
                : new EnglishTitleOutcome.Failed("YouTube Music returned no title for the video");
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException
                || ex is TaskCanceledException && !ct.IsCancellationRequested
            )
        {
            return new EnglishTitleOutcome.Failed(ex.Message);
        }
    }
}

public interface IEnglishTitleLookup
{
    /// <summary>The title YouTube Music shows an English listener for a video, retried once on failure.</summary>
    Task<EnglishTitleOutcome> LookupAsync(string videoId, CancellationToken ct = default);
}

public abstract record EnglishTitleOutcome
{
    private EnglishTitleOutcome() { }

    public sealed record Found(string Title) : EnglishTitleOutcome;

    public sealed record Failed(string Error) : EnglishTitleOutcome;
}
