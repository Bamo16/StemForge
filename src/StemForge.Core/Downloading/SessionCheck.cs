namespace StemForge.Core.Downloading;

/// <summary>
/// What the session check found out about the configured cookie source (#115). Named for what it
/// says about the session, not about any one track.
/// </summary>
public enum SessionOutcome
{
    /// <summary>YouTube's page says signed in, and a reference track offered a Premium format.</summary>
    Premium,

    /// <summary>
    /// YouTube's page says signed in and shows the plain logo, and no reference track offered a
    /// Premium format: a signed-in account without Premium.
    /// </summary>
    AccountNotPremium,

    /// <summary>YouTube's page says the session is not signed in.</summary>
    NotSignedIn,

    /// <summary>
    /// A reference track resolved, but the session state cannot be told: YouTube's page did not
    /// say whether it was signed in, or what it said disagrees with the formats offered. Reported
    /// instead of guessing (#116), since a guess is how a signed-out session came to be called
    /// "not Premium" when format 250 stopped being withheld.
    /// </summary>
    Undetermined,

    /// <summary>The cookie source could not be read.</summary>
    CookiesUnreadable,

    /// <summary>No cookie source is configured, so there is no session to test.</summary>
    NoCookieSource,

    /// <summary>Neither reference track could be resolved (network, region, taken down).</summary>
    Unknown,
}

/// <summary>
/// Tests the configured session against tracks that are known to offer Premium audio, so a
/// shortfall on some other input is blamed on the right thing: a bad session is never read off an
/// upload's own metadata, which says nothing without <c>artist</c> (ADR 0013, amended).
///
/// Signed in or out is what YouTube's watch page says (<see cref="YouTubePageSession"/>), not a
/// format: format 250 told them apart until yt-dlp 2026.12.22, when a signed-out request began to
/// be offered it (#116). Premium is the Premium formats, with the page's logo as corroboration
/// before an account is called "not Premium". Whatever the two cannot settle is
/// <see cref="SessionOutcome.Undetermined"/>.
///
/// Resolves the reference track, with no download, and the backup only when the first cannot be
/// resolved or offers no Premium format. On 2026-12-20 both offered 141 and 774, and YouTube
/// listed both as available in 249 countries. The YouTube Music version of the first
/// (<c>lYBUbBu4W08</c>) is listed in only 123, so it is not used.
///
/// One instance serves one invocation: the result is kept, so a batch runs the check at most once.
/// </summary>
public sealed class SessionCheck(
    Func<string, AppSettings, CancellationToken, Task<YtDlpMetadata>> resolve,
    AppSettings settings
)
{
    /// <summary>Rick Astley - Never Gonna Give You Up.</summary>
    public const string ReferenceVideoId = "dQw4w9WgXcQ";

    /// <summary>PSY - Gangnam Style, used when the reference cannot be resolved or has no Premium.</summary>
    public const string BackupVideoId = "9bZkp7q19f0";

    private Task<SessionOutcome>? _outcome;

    /// <summary>A check that resolves through <paramref name="audio"/>, the way every download does.</summary>
    public static SessionCheck For(YouTubeAudioService audio, AppSettings settings) =>
        new(audio.ProbeSessionAsync, settings);

    /// <summary>The outcome, running the check on first use and reusing it afterwards.</summary>
    public Task<SessionOutcome> RunAsync(CancellationToken ct = default) =>
        _outcome ??= RunCoreAsync(ct);

    /// <summary>
    /// The outcome for a resolve that already found its cookie source unreadable, without
    /// resolving anything: the reference tracks would hit the same source. Still kept for the
    /// invocation, since the cookie source is the same for every input.
    /// </summary>
    public Task<SessionOutcome> RunAsync(YtDlpMetadata resolved, CancellationToken ct = default) =>
        _outcome ??= resolved.CookieWarnings is { Count: > 0 }
            ? Task.FromResult(SessionOutcome.CookiesUnreadable)
            : RunCoreAsync(ct);

    private async Task<SessionOutcome> RunCoreAsync(CancellationToken ct)
    {
        if (!PremiumExpectation.IsHeldBy(settings))
            return SessionOutcome.NoCookieSource;

        // Only the cookie source matters to a reference resolve; the rest of the settings (the
        // English-name lookup in particular) would add a call that tells nothing about the session.
        var probe = new AppSettings { YtdlpCookiesFromBrowser = settings.YtdlpCookiesFromBrowser };

        var anyResolved = false;
        var notPremium = false;
        foreach (var id in new[] { ReferenceVideoId, BackupVideoId })
        {
            YtDlpMetadata meta;
            try
            {
                meta = await resolve($"https://www.youtube.com/watch?v={id}", probe, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.Debug("session", $"Reference {id} did not resolve: {ex.Message}");
                continue;
            }

            if (meta.CookieWarnings is { Count: > 0 })
                return SessionOutcome.CookiesUnreadable;

            anyResolved = true;
            switch (meta.PageSession, meta.OffersPremiumFormat)
            {
                // Premium formats for a page that says signed out: one of the signals is wrong.
                case ({ SignedIn: false }, true):
                    return SessionOutcome.Undetermined;
                case ({ SignedIn: false }, false):
                    return SessionOutcome.NotSignedIn;
                case ({ SignedIn: true }, true):
                    return SessionOutcome.Premium;
                // Signed in, no Premium format, and the page agrees there is no Premium. The
                // backup is still asked, in case only the reference lost its Premium formats.
                case ({ SignedIn: true, PremiumBadge: false }, false):
                    notPremium = true;
                    break;
                default:
                    // The page said nothing about the session, or shows the Premium logo while
                    // no Premium format was offered: undetermined unless the backup settles it.
                    AppLogger.Debug(
                        "session",
                        $"Reference {id} did not settle the session: {meta.PageSession}, "
                            + $"Premium format offered: {meta.OffersPremiumFormat}"
                    );
                    break;
            }
        }

        return !anyResolved ? SessionOutcome.Unknown
            : notPremium ? SessionOutcome.AccountNotPremium
            : SessionOutcome.Undetermined;
    }
}
