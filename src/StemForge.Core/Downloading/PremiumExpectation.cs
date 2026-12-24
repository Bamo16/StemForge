namespace StemForge.Core.Downloading;

/// <summary>
/// How an acquisition compares against the user's premium expectation. Every outcome other than
/// <see cref="Premium"/> is a [[Premium shortfall]] in glossary terms; they are separated here
/// because each one calls for a different response from the user.
/// </summary>
public enum PremiumStatus
{
    /// <summary>No premium expectation held, or the source is not YouTube. Nothing to report.</summary>
    NotApplicable,

    /// <summary>The format being fetched is premium. The expectation is met.</summary>
    Premium,

    /// <summary>
    /// The source offers a premium format, but the one being fetched is not it. Nothing is wrong
    /// with the session, so this must never be reported in the language of the outcomes below: they
    /// all diagnose a missing premium ladder, and the ladder is present here.
    ///
    /// Reached only by an explicit choice: the GUI picker or <c>--format-id</c>. The automatic pick
    /// does not land here, because it takes the highest quality label on offer, and the
    /// premium rungs (141, 774) are labelled high while the free ones (140, 251) are medium.
    ///
    /// Still worth stating rather than treating as self-evident. The picker lists bitrates, not
    /// what is being given up, so choosing a format for its sample rate or codec can cost the
    /// premium rung without that being apparent at the moment of choosing.
    /// </summary>
    PremiumNotSelected,

    /// <summary>
    /// The session check found the session signed in to an account without Premium. The most
    /// likely cause is cookies read from a browser profile signed into a different account than
    /// intended. Only the session check gives it (#116).
    /// </summary>
    AccountNotPremium,

    /// <summary>The session check found the session not signed in. Only the session check gives it.</summary>
    NotSignedIn,

    /// <summary>
    /// The session check found a Premium session, yet this source offered no Premium format. A
    /// property of the source, not of the session.
    /// </summary>
    SourceHasNoPremiumAudio,

    /// <summary>
    /// Not a music track and no Premium format, so there was no premium ladder to expect. The
    /// ordinary outcome for a video upload (29% of non-music sources in the corpus, with working
    /// cookies). Not a session problem, and the useful thing to say is that a song version may
    /// exist.
    /// </summary>
    NoPremiumLadder,

    /// <summary>
    /// The cookie source was named but could not be read, so the request went out signed out and
    /// nothing is known about the account. Replaces the silent <see cref="NotApplicable"/> that
    /// unread cookies used to produce (#115): a caller that asked for Premium has to be told why
    /// it did not get it, and "the upload has none" would be a guess.
    /// </summary>
    CookiesUnreadable,

    /// <summary>
    /// No Premium format was offered and the session has not been confirmed, so the session is
    /// neither confirmed nor blamed. What a music track without Premium formats gets from its own
    /// metadata, which cannot tell a signed-out session from a free account (#116); the session
    /// check replaces it with its verdict. It stays when that check could not resolve either
    /// reference track (network, region, taken down).
    /// </summary>
    Unconfirmed,

    /// <summary>
    /// The session check resolved a reference track but could not tell the session state
    /// (<see cref="SessionOutcome.Undetermined"/>): YouTube changed what the check reads. Said as
    /// loudly as a session problem, because guessing is how #116 happened.
    /// </summary>
    SessionUndetermined,
}

/// <summary>
/// Evaluates whether an acquisition met the user's premium expectation.
///
/// The expectation is inferred from the user having configured a cookie source rather than from
/// a setting of its own: that field is opt-in, blank by default, and exists precisely to obtain
/// YouTube Premium audio, so filling it in is the declaration. A user who never configured
/// cookies holds no expectation and is told nothing about premium formats.
///
/// Provisioning attaches to the [[Music track entity]], not the video: in a 552-video corpus all
/// 326 music-typed sources carried the full ladder, while 29% of non-music sources carried none
/// despite working cookies. So a missing ladder only points at the session on a music track.
/// Which session fault it is cannot be read off the formats any more: format 250 once proved a
/// session, and since yt-dlp 2026.12.22 a signed-out request is offered it too (#116). The
/// session check (<see cref="SessionCheck"/>) answers that, and <see cref="Reconcile"/> folds it in.
///
/// See ADR 0013.
/// </summary>
public static class PremiumExpectation
{
    /// <summary>True when the user has configured a cookie source, in settings or per-invocation.</summary>
    public static bool IsHeldBy(AppSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.YtdlpCookiesFromBrowser);

    /// <summary>
    /// Compares a resolved source against the expectation, from the resolve alone. The session
    /// outcomes are not reached here: a music track without Premium is <see cref="PremiumStatus.Unconfirmed"/>
    /// until the session check says why.
    ///
    /// <paramref name="selectedFormatId"/> overrides which format the verdict is about. It exists
    /// because the format actually being fetched is not always the one resolution picked: the GUI
    /// picker and <c>--format-id</c> both substitute another. Passing null asks about the format
    /// resolution chose.
    /// </summary>
    public static PremiumStatus Evaluate(
        YtDlpMetadata meta,
        bool expectationHeld,
        string? selectedFormatId = null
    ) =>
        meta switch
        {
            // Nothing is surfaced to a user who never asked for premium audio.
            _ when !expectationHeld => PremiumStatus.NotApplicable,

            // Premium is a YouTube concept; nothing can be inferred about any other source.
            { IsYouTube: false } => PremiumStatus.NotApplicable,

            // The cookie source was unreadable or partly skipped, so nothing is known about the
            // account and the request went out signed out; an advisory about "the session" would
            // be a guess about cookies that never loaded. Named as its own outcome (#115) rather
            // than left silent; the cookie warning itself says which source (#76).
            { CookieWarnings.Count: > 0 } => PremiumStatus.CookiesUnreadable,

            _ when meta.IsFormatPremium(selectedFormatId ?? meta.FormatId) => PremiumStatus.Premium,

            // Tested before the arms below because every one of them explains why no premium format
            // was on offer. When one is on offer and simply was not the one taken, all of those
            // explanations are false, and the account-not-premium arm in particular would accuse a
            // paying user of not having paid.
            { OffersPremiumFormat: true } => PremiumStatus.PremiumNotSelected,

            // A music track was always provisioned a ladder, so its absence is about the request
            // rather than the source. Whether signed out or a free account, the formats cannot say.
            { IsMusicTrackEntity: true } => PremiumStatus.Unconfirmed,

            // Not a music track, so nothing was promised. Report what the source is like and stay
            // well away from implicating the user's cookies.
            _ => PremiumStatus.NoPremiumLadder,
        };

    /// <summary>
    /// The advisory text for an outcome, or null when there is nothing to say. Single source for
    /// both front-ends so the wording cannot drift between the GUI tooltip and the CLI's stderr.
    ///
    /// The met outcome deliberately has none. Explaining a success is noise, and the wordmark
    /// alongside the bitrate already shows what was obtained; leaving it silent also keeps the
    /// hover-help affordance meaningful, since it then appears only when something needs saying.
    /// </summary>
    public static string? AdvisoryFor(PremiumStatus status) =>
        status switch
        {
            PremiumStatus.PremiumNotSelected => PremiumNotSelectedMessage,
            PremiumStatus.NotSignedIn => NotSignedInMessage,
            PremiumStatus.AccountNotPremium => AccountNotPremiumMessage,
            PremiumStatus.SourceHasNoPremiumAudio => NoPremiumAudioMessage,
            PremiumStatus.NoPremiumLadder => NoPremiumLadderMessage,
            PremiumStatus.CookiesUnreadable => CookiesUnreadableMessage,
            PremiumStatus.Unconfirmed => UnconfirmedMessage,
            PremiumStatus.SessionUndetermined => SessionUndeterminedMessage,
            _ => null,
        };

    /// <summary>
    /// Folds the session check into the status the input's own metadata gave (#115). Only
    /// meaningful for a shortfall: a Premium resolve never runs the check.
    ///
    /// A verdict about the session overrides whatever the metadata suggested, because without
    /// <c>artist</c> metadata a bad session was blamed on the upload (94 of the 226 corpus videos
    /// without it did have Premium formats). <see cref="SessionOutcome.Premium"/> means this track
    /// was missed on its own account: a music track's <see cref="PremiumStatus.Unconfirmed"/>
    /// becomes <see cref="PremiumStatus.SourceHasNoPremiumAudio"/>, and an upload's status stands.
    /// <see cref="SessionOutcome.Undetermined"/> is reported as itself, never as a guess. When the
    /// check could not resolve either reference track, an unreadable cookie source stands and
    /// anything else becomes <see cref="PremiumStatus.Unconfirmed"/>, since it may have been the
    /// session after all.
    /// </summary>
    public static PremiumStatus Reconcile(PremiumStatus fromMetadata, SessionOutcome? check) =>
        check switch
        {
            SessionOutcome.AccountNotPremium => PremiumStatus.AccountNotPremium,
            SessionOutcome.NotSignedIn => PremiumStatus.NotSignedIn,
            SessionOutcome.CookiesUnreadable => PremiumStatus.CookiesUnreadable,
            SessionOutcome.Undetermined => PremiumStatus.SessionUndetermined,
            SessionOutcome.Premium when fromMetadata is PremiumStatus.Unconfirmed =>
                PremiumStatus.SourceHasNoPremiumAudio,
            SessionOutcome.Unknown => fromMetadata
                is PremiumStatus.AccountNotPremium
                    or PremiumStatus.NotSignedIn
                    or PremiumStatus.CookiesUnreadable
                ? fromMetadata
                : PremiumStatus.Unconfirmed,
            _ => fromMetadata,
        };

    /// <summary>
    /// True when the session check should run for this resolve: a YouTube input with no Premium
    /// format, with a cookie source configured. A successful Premium resolve never triggers it.
    /// </summary>
    public static bool NeedsSessionCheck(YtDlpMetadata meta, bool expectationHeld) =>
        expectationHeld && meta is { IsYouTube: true, OffersPremiumFormat: false };

    /// <summary>Advisory when the cookie source could not be read, so the request went out signed out.</summary>
    public const string CookiesUnreadableMessage =
        "The cookie source could not be read, so YouTube was asked without a session and Premium "
        + "audio is unavailable. Nothing is known about the account; fix the cookie source first.";

    /// <summary>
    /// Advisory when no Premium format was offered and the session has not been confirmed: in the
    /// GUI, which does not run the session check, and in the CLI when neither reference track
    /// resolved. Blames neither the upload nor the session, which is the point.
    /// </summary>
    public const string UnconfirmedMessage =
        "No Premium format was offered, and the session was not confirmed, so it is not known "
        + "whether the upload or the session is the cause. stemforge-cli session tests it.";

    /// <summary>Advisory when the session check could not tell the session state (#116).</summary>
    public const string SessionUndeterminedMessage =
        "No Premium format was offered, and the session state can't be told: YouTube's page no "
        + "longer says clearly whether the session is signed in. StemForge needs an update; until "
        + "then, check the browser session by hand.";

    /// <summary>
    /// Advisory when a premium format was on offer but a different one is being fetched. States the
    /// fact and stops. There is nothing to fix and no cause to attribute: the user may have chosen
    /// this deliberately, and the automatic pick may have chosen it for a good reason.
    /// </summary>
    public const string PremiumNotSelectedMessage =
        "A Premium format is available for this source, but a different one was selected.";

    /// <summary>Advisory when the session check found the session signed out.</summary>
    public const string NotSignedInMessage =
        "No Premium format was offered for this track, and YouTube says the browser session is "
        + "not signed in. Sign in to YouTube again in that browser.";

    /// <summary>
    /// Advisory when the session check found a signed-in account without Premium. Names the
    /// browser profile explicitly, because cookies read from a bare browser name follow whichever
    /// profile was used most recently, which is the likely way to end up on the wrong account.
    /// </summary>
    public const string AccountNotPremiumMessage =
        "No Premium format was offered. The browser session is signed in, but the account it "
        + "belongs to does not have YouTube Premium. If you have more than one browser profile, "
        + "check which one the cookies are being read from.";

    /// <summary>
    /// Advisory when nothing was gated and the source is not a music track entity. Says nothing
    /// about cookies, and instead points at the thing the user can act on.
    /// </summary>
    public const string NoPremiumLadderMessage =
        "This is a video upload rather than a YouTube Music track, and no Premium format was "
        + "offered. If a song version of this track exists, it may offer a higher bitrate.";

    /// <summary>
    /// Advisory when the session is provably fine but the source has nothing better than its
    /// freely-available formats. Deliberately says nothing about cookies.
    /// </summary>
    public const string NoPremiumAudioMessage =
        "This source offers no audio better than its freely-available formats. Your YouTube "
        + "session is signed in, so this is a property of the source, not your cookies.";
}
