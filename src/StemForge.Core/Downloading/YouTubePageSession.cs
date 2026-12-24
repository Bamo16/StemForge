using System.Text.RegularExpressions;

namespace StemForge.Core.Downloading;

/// <summary>
/// What YouTube's own pages say about the session that fetched them (#116): whether it is signed
/// in (<c>ytcfg</c>'s <c>LOGGED_IN</c>), and whether the top bar shows the Premium logo. Read from
/// the pages yt-dlp writes with <c>--write-pages</c>, because yt-dlp's JSON carries neither.
///
/// Each is null when the pages do not say, or say both: a page YouTube has reshaped must read as
/// "can't tell", never as signed out or not Premium. Measured on 2026-12-23 with yt-dlp 2026.12.22:
/// no cookies, a header-only cookie file and a forged one gave <c>LOGGED_IN</c> false and
/// <c>YOUTUBE_LOGO</c>; a live Premium session gave true and <c>YOUTUBE_PREMIUM_LOGO</c>.
/// </summary>
public sealed partial record YouTubePageSession(bool? SignedIn, bool? PremiumBadge)
{
    /// <summary>Reads both facts from the text of every page fetched for one resolve.</summary>
    public static YouTubePageSession Read(IEnumerable<string> pages)
    {
        var signedIn = new HashSet<bool>();
        var logos = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            foreach (Match m in LoggedInPattern().Matches(page))
                signedIn.Add(m.Groups[1].Value == "true");
            foreach (Match m in LogoPattern().Matches(page))
                logos.Add(m.Groups[1].Value);
        }

        return new(
            signedIn.Count == 1 ? signedIn.Single() : null,
            logos.Count == 1
                ? logos.Single() switch
                {
                    PremiumLogo => true,
                    PlainLogo => false,
                    _ => null,
                }
                : null
        );
    }

    private const string PremiumLogo = "YOUTUBE_PREMIUM_LOGO";
    private const string PlainLogo = "YOUTUBE_LOGO";

    [GeneratedRegex("\"LOGGED_IN\"\\s*:\\s*(true|false)")]
    private static partial Regex LoggedInPattern();

    [GeneratedRegex(
        "\"topbarLogoRenderer\"\\s*:\\s*\\{\\s*\"iconImage\"\\s*:\\s*\\{\\s*\"iconType\"\\s*:\\s*\"([A-Z_]+)\""
    )]
    private static partial Regex LogoPattern();
}
