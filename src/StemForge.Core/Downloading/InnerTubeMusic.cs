using System.Text.Json.Nodes;

namespace StemForge.Core.Downloading;

/// <summary>Unauthenticated requests to YouTube Music's InnerTube API, always in English (ADR 0017).</summary>
internal static class InnerTubeMusic
{
    public const string HttpClientName = "innertube";

    /// <summary>The <c>next</c> response whose first queue item is <paramref name="videoId"/> itself.</summary>
    public static Task<JsonNode?> WatchAsync(
        HttpClient http,
        string videoId,
        CancellationToken ct
    ) =>
        PostAsync(
            http,
            "next",
            new JsonObject
            {
                ["videoId"] = videoId,
                ["playlistId"] = "RDAMVM" + videoId,
                ["isAudioOnly"] = true,
                ["enablePersistentPlaylistPanel"] = true,
                ["tunerSettingValue"] = "AUTOMIX_SETTING_NORMAL",
            },
            ct
        );

    public static async Task<JsonNode?> PostAsync(
        HttpClient http,
        string endpoint,
        JsonObject body,
        CancellationToken ct
    )
    {
        body["context"] = new JsonObject
        {
            ["client"] = new JsonObject
            {
                ["clientName"] = "WEB_REMIX",
                ["clientVersion"] = "1.20251110.03.00",
                ["hl"] = "en",
            },
        };

        using var response = await http.PostAsJsonAsync($"youtubei/v1/{endpoint}", body, ct);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<JsonNode>(ct);
    }
}
