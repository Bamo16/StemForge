namespace StemForge.Core.Downloading;

/// <summary>One plain sentence per <see cref="SessionOutcome"/>, shared by every front-end.</summary>
public static class SessionMessages
{
    public static string For(SessionOutcome outcome) =>
        outcome switch
        {
            SessionOutcome.Premium =>
                "The session is signed in to a YouTube Premium account; Premium audio is offered.",
            SessionOutcome.AccountNotPremium =>
                "The session is signed in, but the account does not have YouTube Premium. If you "
                    + "have more than one browser profile, check which one the cookies are read from.",
            SessionOutcome.NotSignedIn =>
                "The cookie source is read, but its session is not signed in to YouTube. "
                    + "Sign in again in that browser.",
            SessionOutcome.CookiesUnreadable =>
                "The cookie source could not be read, so YouTube was asked without a session.",
            SessionOutcome.NoCookieSource =>
                "No cookie source is configured, so there is no session to test.",
            SessionOutcome.Unknown =>
                "Neither reference track could be resolved (network, region, or taken down), "
                    + "so the session could not be tested.",
            _ => outcome.ToString(),
        };
}
