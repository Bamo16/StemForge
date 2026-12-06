namespace StemForge.Core.Downloading;

/// <summary>Why a yt-dlp resolve failed, as far as its stderr can say.</summary>
public enum ResolveFailureKind
{
    /// <summary>Nothing recognised. Callers keep their generic wording rather than guess.</summary>
    Unknown,
    BadUrl,
    Network,

    /// <summary>This specific video needs a sign-in (age-restricted, private, members-only).</summary>
    AuthRequired,
    GeoRestricted,

    /// <summary>The configured cookie file or browser database could not be used.</summary>
    CookieSource,
}

/// <summary>The thrown form of a classified resolve failure; its message is the plain one.</summary>
public sealed class ResolveFailedException(ResolveFailureKind kind, string message, Exception inner)
    : Exception(message, inner)
{
    public ResolveFailureKind Kind { get; } = kind;
}

/// <summary>
/// Reads yt-dlp's stderr to say why a resolve failed, or that its cookie source is broken (#76).
/// This matches yt-dlp's wording, which is not a stable contract, so the patterns are few and
/// narrow and fail closed: text that matches none of them classifies as
/// <see cref="ResolveFailureKind.Unknown"/> and the caller says nothing specific. A wrong
/// explanation is worse than none (ADR 0013). A dead session is silent in stderr and is not
/// detected here; that is the format-set inference of #74.
/// </summary>
public static class ResolveFailure
{
    // Cookie *source* problems. yt-dlp warns about these (or raises LoadError for a file that is
    // not Netscape format, the usual mistake with a JSON export); a cookie that loads but whose
    // session is dead says nothing at all.
    private static readonly string[] CookieFilePatterns =
    [
        "does not look like a netscape format cookies file",
        "loaderror",
        "skipping cookie file entry",
    ];

    private static readonly string[] CookieBrowserPatterns =
    [
        "could not copy chrome cookie database",
        "could not copy edge cookie database",
        "failed to decrypt with dpapi",
        "cookies database is locked",
        "could not find firefox cookies database",
        "could not find chrome cookies database",
    ];

    // yt-dlp's raise_login_required appends "Use --cookies-from-browser or --cookies for the
    // authentication", the most stable marker; the rest are its extractor-specific wordings.
    private static readonly string[] AuthPatterns =
    [
        "use --cookies-from-browser or --cookies for the authentication",
        "sign in to confirm your age",
        "private video",
        "members-only content",
        "only available to music premium members",
    ];

    private static readonly string[] GeoPatterns =
    [
        "not available in your country",
        "video available in your country",
        "geo restriction",
        "geo-restricted",
    ];

    private static readonly string[] NetworkPatterns =
    [
        "getaddrinfo failed",
        "name or service not known",
        "temporary failure in name resolution",
        "network is unreachable",
        "connection refused",
        "connection reset",
        "timed out",
        "failed to establish a new connection",
        "unable to download webpage",
    ];

    private static readonly string[] BadUrlPatterns =
    [
        "unsupported url",
        "is not a valid url",
        "incomplete youtube id",
        "video unavailable",
    ];

    /// <summary>Classifies the stderr of a failed resolve. Order matters: the specific causes first.</summary>
    public static ResolveFailureKind Classify(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
            return ResolveFailureKind.Unknown;

        if (CookieWarning(stderr) is not null)
            return ResolveFailureKind.CookieSource;
        if (ContainsAny(stderr, AuthPatterns))
            return ResolveFailureKind.AuthRequired;
        if (ContainsAny(stderr, GeoPatterns))
            return ResolveFailureKind.GeoRestricted;
        // Network text is checked before the bad-URL ones: an "Unable to download webpage"
        // wrapper carries the transport error that says which it was.
        if (ContainsAny(stderr, NetworkPatterns))
            return ResolveFailureKind.Network;
        if (ContainsAny(stderr, BadUrlPatterns))
            return ResolveFailureKind.BadUrl;

        return ResolveFailureKind.Unknown;
    }

    /// <summary>
    /// A plain description of a broken cookie source named anywhere in <paramref name="stderr"/>
    /// (a failed resolve's, or the warnings of one that succeeded), or null when it names none.
    /// </summary>
    public static string? CookieWarning(string? stderr)
    {
        if (string.IsNullOrEmpty(stderr))
            return null;
        if (ContainsAny(stderr, CookieFilePatterns))
        {
            return "The cookie file could not be read as Netscape cookies.txt (or has entries "
                + "yt-dlp skipped), so some or all cookies were not used. Export it again in "
                + "Netscape format.";
        }
        if (ContainsAny(stderr, CookieBrowserPatterns))
        {
            return "The browser's cookie database could not be read (it may be locked while the "
                + "browser is open, or encrypted), so cookies were not used.";
        }

        return null;
    }

    /// <summary>The plain message for a failure, or null for <see cref="ResolveFailureKind.Unknown"/>.</summary>
    public static string? Describe(ResolveFailureKind kind) =>
        kind switch
        {
            ResolveFailureKind.BadUrl => "That URL isn't supported, or the video no longer exists.",
            ResolveFailureKind.Network =>
                "Couldn't reach the site - check your network connection.",
            ResolveFailureKind.AuthRequired =>
                "This video needs you to be signed in (age-restricted, private or members-only). "
                    + "Set a cookie source in Settings.",
            ResolveFailureKind.GeoRestricted => "This video isn't available in your region.",
            ResolveFailureKind.CookieSource =>
                "The configured cookie source could not be used. Check the cookie file or browser setting.",
            _ => null,
        };

    private static bool ContainsAny(string text, string[] patterns) =>
        patterns.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
}
