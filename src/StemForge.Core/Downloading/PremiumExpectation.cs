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
    /// does not land here, because it scores a 44.1 kHz candidate at its full bitrate and the
    /// premium AAC rung (141, ~257 kbps) therefore always beats the free one (140, ~130 kbps).
    ///
    /// Still worth stating rather than treating as self-evident. The picker lists bitrates, not
    /// what is being given up, so choosing a format for its sample rate or codec can cost the
    /// premium rung without that being apparent at the moment of choosing.
    /// </summary>
    PremiumNotSelected,

    /// <summary>
    /// A music track, signed in, but no Premium format on offer. Music track entities are
    /// reliably provisioned (326/326 in the corpus), and a signed-in <em>free</em> account is
    /// shown the session-gated formats while being withheld the Premium ones, so this is what a
    /// non-Premium account looks like. The most likely cause is cookies read from a browser
    /// profile signed into a different account than intended.
    /// </summary>
    AccountNotPremium,

    /// <summary>
    /// A music track with no authentication evidence at all, not even the session-gated formats a
    /// free account would see. That is the logged-out format set, so the session is not
    /// authenticated.
    /// </summary>
    NotSignedIn,

    /// <summary>
    /// Not a music track, but signed in, and the source offers nothing better than its own free
    /// formats. Gated does not mean good: format 250 is session-gated at around 65 kbps and loses
    /// to the freely-available 140 at 130 kbps. A property of the source, not of the session.
    /// </summary>
    SourceHasNoPremiumAudio,

    /// <summary>
    /// Not a music track and nothing gated at all, so there was no premium ladder to expect. The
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
    /// No Premium format was offered, and the session check could not resolve either reference
    /// track (network, region, taken down), so the session is neither confirmed nor blamed. Only
    /// reported when the input's own metadata said nothing more definite than a property of the
    /// upload (<see cref="SourceHasNoPremiumAudio"/>, <see cref="NoPremiumLadder"/>).
    /// </summary>
    Unconfirmed,
}

/// <summary>
/// Evaluates whether an acquisition met the user's premium expectation.
///
/// The expectation is inferred from the user having configured a cookie source rather than from
/// a setting of its own: that field is opt-in, blank by default, and exists precisely to obtain
/// YouTube Premium audio, so filling it in is the declaration. A user who never configured
/// cookies holds no expectation and is told nothing about premium formats.
///
/// Two independent facts make the outcome diagnosable, both measured on a 552-video corpus
/// resolved three times over (logged out, signed-in free, signed-in Premium):
///
/// <list type="bullet">
/// <item>Provisioning attaches to the [[Music track entity]], not the video. All 326 music-typed
/// sources carried the full ladder; 29% of non-music sources carried none at all despite working
/// cookies. So "nothing gated" only means something is wrong when the source is a music track.</item>
/// <item>Gating comes in two tiers. 141 and 774 are withheld from a signed-in free account
/// (0/552), while 250 and the suffixed variants are shown to it. So the presence of any gated
/// format proves a session, and the absence of specifically the Premium ones distinguishes a
/// free account from a dead session.</item>
/// </list>
///
/// See ADR 0013.
/// </summary>
public static class PremiumExpectation
{
    /// <summary>True when the user has configured a cookie source, in settings or per-invocation.</summary>
    public static bool IsHeldBy(AppSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.YtdlpCookiesFromBrowser);

    /// <summary>
    /// Compares a resolved source against the expectation. Reads as a decision table: the two
    /// music-track arms are the ones a user can act on, and the two below them are properties of
    /// the source that only merit a note.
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
            // rather than the source. Which gated formats survived says which: a signed-in free
            // account still sees the session-gated rungs, a logged-out one sees none.
            { IsMusicTrackEntity: true, HasAuthenticatedSessionEvidence: true } =>
                PremiumStatus.AccountNotPremium,

            { IsMusicTrackEntity: true } => PremiumStatus.NotSignedIn,

            // Not a music track, so nothing was promised. Report what the source is like and stay
            // well away from implicating the user's cookies.
            { HasAuthenticatedSessionEvidence: true } => PremiumStatus.SourceHasNoPremiumAudio,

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
            _ => null,
        };

    /// <summary>
    /// Folds the session check into the status the input's own metadata gave (#115). Only
    /// meaningful for a shortfall: a Premium resolve never runs the check.
    ///
    /// A verdict about the session overrides whatever the metadata suggested, because without
    /// <c>artist</c> metadata a bad session was blamed on the upload (94 of the 226 corpus videos
    /// without it did have Premium formats). <see cref="SessionOutcome.Premium"/> leaves the
    /// metadata's status alone: the session is fine, so this track was missed on its own account.
    /// When the check could not resolve either reference track, the metadata's session verdicts
    /// stand and an upload verdict becomes <see cref="PremiumStatus.Unconfirmed"/>, since it may
    /// have been the session after all.
    /// </summary>
    public static PremiumStatus Reconcile(PremiumStatus fromMetadata, SessionOutcome? check) =>
        check switch
        {
            SessionOutcome.AccountNotPremium => PremiumStatus.AccountNotPremium,
            SessionOutcome.NotSignedIn => PremiumStatus.NotSignedIn,
            SessionOutcome.CookiesUnreadable => PremiumStatus.CookiesUnreadable,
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
    /// Advisory when no Premium format was offered and the session could not be tested, because
    /// neither reference track resolved. Does not blame the upload, which is the point.
    /// </summary>
    public const string UnconfirmedMessage =
        "No Premium format was offered, and the session could not be tested because the reference "
        + "tracks did not resolve (network or region?). It is not known whether the upload or the "
        + "session is the cause.";

    /// <summary>
    /// Advisory when a premium format was on offer but a different one is being fetched. States the
    /// fact and stops. There is nothing to fix and no cause to attribute: the user may have chosen
    /// this deliberately, and the automatic pick may have chosen it for a good reason.
    /// </summary>
    public const string PremiumNotSelectedMessage =
        "A Premium format is available for this source, but a different one was selected.";

    /// <summary>
    /// Advisory when a music track offered no gated format at all. This is the only case that
    /// points at the session, and it is the one the whole signal exists to catch.
    /// </summary>
    public const string NotSignedInMessage =
        "No Premium format was offered for this track, and neither were the formats a signed-in "
        + "account normally sees. Your browser session is probably no longer signed in to YouTube.";

    /// <summary>
    /// Advisory when a music track yielded session-gated formats but no Premium ones. Names the
    /// browser profile explicitly, because cookies read from a bare browser name follow whichever
    /// profile was used most recently, which is the likely way to end up on the wrong account.
    /// </summary>
    public const string AccountNotPremiumMessage =
        "This track has Premium audio, but it was not offered. The browser session is signed in, "
        + "so the account it belongs to does not have YouTube Premium. If you have more than one "
        + "browser profile, check which one the cookies are being read from.";

    /// <summary>
    /// Advisory when nothing was gated and the source is not a music track entity. Says nothing
    /// about cookies, and instead points at the thing the user can act on.
    /// </summary>
    public const string NoPremiumLadderMessage =
        "This is a video upload rather than a YouTube Music track, and no Premium format was "
        + "offered. If a song version of this track exists, it may offer a higher bitrate.";

    /// <summary>
    /// Advisory when the session is provably fine but a non-music source has nothing better than
    /// its freely-available formats. Deliberately says nothing about cookies.
    /// </summary>
    public const string NoPremiumAudioMessage =
        "This source offers no audio better than its freely-available formats. Your YouTube "
        + "session is signed in, so this is a property of the source, not your cookies.";
}
