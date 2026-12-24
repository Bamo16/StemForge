namespace StemForge.Tests.Downloading;

/// <summary>
/// Reading the session state off the pages yt-dlp fetched (#116). The snippets are the shapes
/// seen in real watch pages on 2026-12-23: <c>ytcfg</c>'s <c>LOGGED_IN</c>, and the top bar's logo.
/// </summary>
public sealed class YouTubePageSessionTests
{
    private const string SignedOutWatch =
        """ytcfg.set({"LOGGED_IN":false,"HL":"en"}); var ytInitialData = {"topbar":{"desktopTopbarRenderer":{"logo":{"topbarLogoRenderer":{"iconImage":{"iconType":"YOUTUBE_LOGO"}}}}}};""";

    private const string PremiumWatch =
        """ytcfg.set({"LOGGED_IN":true,"HL":"en"}); var ytInitialData = {"topbar":{"desktopTopbarRenderer":{"logo":{"topbarLogoRenderer":{"iconImage":{"iconType":"YOUTUBE_PREMIUM_LOGO"}}}}}};""";

    private const string FreeWatch =
        """ytcfg.set({"LOGGED_IN":true}); {"topbarLogoRenderer":{"iconImage":{"iconType":"YOUTUBE_LOGO"}}}""";

    [Fact]
    public void SignedOutPage_IsSignedOut_WithThePlainLogo()
    {
        var page = YouTubePageSession.Read([SignedOutWatch, """{"LOGGED_IN":false}"""]);

        Assert.False(page.SignedIn);
        Assert.False(page.PremiumBadge);
    }

    [Fact]
    public void PremiumPage_IsSignedIn_WithThePremiumLogo()
    {
        var page = YouTubePageSession.Read([PremiumWatch, """{"LOGGED_IN":true}"""]);

        Assert.True(page.SignedIn);
        Assert.True(page.PremiumBadge);
    }

    [Fact]
    public void FreeAccountPage_IsSignedIn_WithThePlainLogo()
    {
        var page = YouTubePageSession.Read([FreeWatch]);

        Assert.True(page.SignedIn);
        Assert.False(page.PremiumBadge);
    }

    [Fact]
    public void NoPages_SayNothing()
    {
        var page = YouTubePageSession.Read([]);

        Assert.Null(page.SignedIn);
        Assert.Null(page.PremiumBadge);
    }

    [Fact]
    public void PagesWithoutTheMarkers_SayNothing_RatherThanSignedOut()
    {
        // What a YouTube redesign would look like: no LOGGED_IN, an unknown logo. Must not read as false.
        var page = YouTubePageSession.Read([
            """{"SIGNED_IN_STATE":1}""",
            """{"topbarLogoRenderer":{"iconImage":{"iconType":"YOUTUBE_NEW_LOGO"}}}""",
        ]);

        Assert.Null(page.SignedIn);
        Assert.Null(page.PremiumBadge);
    }

    [Fact]
    public void PagesThatDisagree_SayNothing()
    {
        var page = YouTubePageSession.Read([SignedOutWatch, PremiumWatch]);

        Assert.Null(page.SignedIn);
        Assert.Null(page.PremiumBadge);
    }
}
