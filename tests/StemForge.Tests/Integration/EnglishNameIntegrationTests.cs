using Microsoft.Extensions.DependencyInjection;

namespace StemForge.Tests.Integration;

/// <summary>
/// Resolves the four tracks #86 measured against live YouTube and YouTube Music, with English
/// names on and off. Runs only with STEMFORGE_INTEGRATION=1, using the installed yt-dlp.
/// </summary>
public sealed class EnglishNameIntegrationTests
{
    public static bool Enabled => IntegrationGate.Enabled;

    [Fact(SkipUnless = nameof(Enabled), Skip = IntegrationGate.SkipReason)]
    public async Task A_track_with_an_English_form_is_named_by_it_only_when_asked()
    {
        var (on, off) = await ResolveBothWaysAsync("D0WR8r4gjmE");

        Assert.Equal("ShibayanRecords - Tiny Little Adiantum", on.BaseName);
        Assert.Equal("タイニーリトル・アジアンタム", on.OriginalTitle);
        Assert.Equal("ShibayanRecords - タイニーリトル・アジアンタム", off.BaseName);
    }

    [Theory(SkipUnless = nameof(Enabled), Skip = IntegrationGate.SkipReason)]
    [InlineData("GyYXImOwxQk")]
    [InlineData("UME07HidbXk")]
    [InlineData("oOhPu8fc9a0")]
    public async Task A_track_with_only_one_form_is_named_the_same_both_ways(string videoId)
    {
        var (on, off) = await ResolveBothWaysAsync(videoId);

        Assert.StartsWith("GYARI", off.BaseName, StringComparison.Ordinal);
        Assert.Equal(off.BaseName, on.BaseName);
        Assert.Null(on.OriginalTitle);
    }

    private static async Task<(YtDlpMetadata On, YtDlpMetadata Off)> ResolveBothWaysAsync(
        string videoId
    )
    {
        var services = new ServiceCollection();
        services.AddStemForgeCore();
        await using var provider = services.BuildServiceProvider();
        var youTube = provider.GetRequiredService<YouTubeAudioService>();
        var url = $"https://music.youtube.com/watch?v={videoId}";
        var ct = TestContext.Current.CancellationToken;

        var on = await youTube.ResolveAsync(
            url,
            new AppSettings { PreferEnglishNames = true },
            null,
            ct
        );
        var off = await youTube.ResolveAsync(url, new AppSettings(), null, ct);

        return (on, off);
    }
}
