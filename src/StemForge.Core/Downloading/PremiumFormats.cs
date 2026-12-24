namespace StemForge.Core.Downloading;

/// <summary>
/// Decides which candidate formats count as premium, in the sense the product cares about:
/// <b>a higher bitrate than the source offers without authentication</b>.
///
/// Gating alone was not enough while gating came in two tiers. Format 250 (opus, around 65 kbps)
/// was <i>session</i>-gated, shown to any signed-in account, and lost to the freely-available
/// format 140 at 130 kbps (gated on 486 of a 552-video corpus, better than the free formats on
/// none). Since yt-dlp 2026.12.22 it is offered with no session at all (#116), so only 141 and
/// 774, withheld even from a signed-in free account, are gated. The bitrate bar stays: it is what
/// keeps a lesser gated format YouTube might add from being called Premium.
///
/// The comparison is made within a single candidate list rather than against a hardcoded table,
/// since the ungated candidates are offered regardless of authentication and so stand in for what
/// the request would have received without it. Not an exact stand-in: signing in also withdraws
/// format 139, so an anonymous request sees one format a signed-in request does not. It never
/// changes the outcome, as 139 is the lowest rung at around 49 kbps and never sets the bar.
/// </summary>
public static class PremiumFormats
{
    /// <summary>
    /// True when <paramref name="format"/> is authentication-gated and beats every format the
    /// source offers ungated. <paramref name="all"/> must be the full candidate list.
    /// </summary>
    public static bool IsPremium(
        YtDlpFormat format,
        IReadOnlyList<YtDlpFormat> all,
        string? extractor
    ) =>
        AudioFormatInfo.IsAuthGated(format.FormatId, extractor)
        && format.AudioBitrate > BestUngatedBitrate(all, extractor);

    /// <summary>
    /// Highest bitrate among candidates that are not authentication-gated, i.e. the bar a gated
    /// format has to clear to have been worth authenticating for. Zero when every candidate is
    /// gated, which makes any gated format count as an improvement.
    /// </summary>
    public static double BestUngatedBitrate(IReadOnlyList<YtDlpFormat> all, string? extractor) =>
        all.Where(f => !AudioFormatInfo.IsAuthGated(f.FormatId, extractor))
            .Select(f => f.AudioBitrate)
            .DefaultIfEmpty(0)
            .Max();
}
