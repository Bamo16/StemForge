namespace StemForge.Tests.Downloading;

/// <summary>
/// The shortfall rule from ADR 0013. The format ids are the real ones: 141 and 774 are withheld
/// even from a signed-in free account, and 139/249/250/140/251 are offered to anyone (250 since
/// yt-dlp 2026.12.22, #116), so a resolve's formats no longer say whether it was signed in.
/// </summary>
public sealed class PremiumExpectationTests
{
    // ── Expectation ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("firefox")]
    [InlineData(@"C:\cookies.txt")]
    public void IsHeldBy_CookieSourceConfigured_ReturnsTrue(string cookies) =>
        Assert.True(
            PremiumExpectation.IsHeldBy(new AppSettings { YtdlpCookiesFromBrowser = cookies })
        );

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsHeldBy_NoCookieSource_ReturnsFalse(string? cookies) =>
        Assert.False(
            PremiumExpectation.IsHeldBy(new AppSettings { YtdlpCookiesFromBrowser = cookies })
        );

    // ── Evaluation ────────────────────────────────────────────────────────────

    [Fact]
    public void Evaluate_NoExpectation_IsNotApplicable()
    {
        // A user who never configured cookies is told nothing about premium formats, even
        // though this source plainly has none.
        var meta = Build("youtube", selected: "140", candidates: ["140", "251"]);
        Assert.Equal(
            PremiumStatus.NotApplicable,
            PremiumExpectation.Evaluate(meta, expectationHeld: false)
        );
    }

    [Fact]
    public void Evaluate_CookieSourceWasNotRead_IsCookiesUnreadable()
    {
        // The cookies never loaded, so nothing is known about the account: an advisory that
        // says "the browser session is signed in" would be false (#76). Named, not silent (#115).
        var meta = Build("youtube", selected: "140", candidates: ["140", "250", "251"]) with
        {
            CookieWarnings = ["could not read cookies"],
        };
        Assert.Equal(
            PremiumStatus.CookiesUnreadable,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    [Fact]
    public void Evaluate_CookieSourceWasNotReadOnAnotherSite_IsNotApplicable() =>
        Assert.Equal(
            PremiumStatus.NotApplicable,
            PremiumExpectation.Evaluate(
                Build("soundcloud", selected: "140", candidates: ["140"]) with
                {
                    CookieWarnings = ["could not read cookies"],
                },
                expectationHeld: true
            )
        );

    [Fact]
    public void Evaluate_SelectedFormatBeatsTheFreeOnes_IsPremium()
    {
        var meta = Build("youtube", selected: "141", candidates: ["140", "251", "141", "774"]);
        Assert.Equal(
            PremiumStatus.Premium,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    [Fact]
    public void Evaluate_MusicTrackWithoutPremium_IsUnconfirmed()
    {
        // A music track always has the ladder, so its absence is the session's doing, but the
        // formats cannot say whether it is signed out or a free account: the session check does.
        var meta = Build(
            "youtube",
            selected: "140",
            candidates: ["139", "249", "140", "251"],
            artist: "Nu:Tone"
        );
        Assert.Equal(
            PremiumStatus.Unconfirmed,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    [Fact]
    public void Evaluate_MusicTrackWith250ButNoPremium_IsUnconfirmed_NotAccountNotPremium()
    {
        // #116: 250 used to prove a session, so this read as a free account. A signed-out request
        // is offered 250 too now, so the formats prove nothing about the session.
        var meta = Build(
            "youtube",
            selected: "140",
            candidates: ["249", "250", "140", "251"],
            artist: "Nu:Tone"
        );
        Assert.Equal(
            PremiumStatus.Unconfirmed,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    [Fact]
    public void Evaluate_VideoUploadWithNoGatedFormat_IsNoPremiumLadder()
    {
        // The 7-in-72 case that made a blanket rule warn falsely. An ordinary video upload was
        // never provisioned a ladder, so nothing here implicates the user's cookies. Both of the
        // real examples were official artist/label channels, so "official" is not the predictor.
        var meta = Build("youtube", selected: "140", candidates: ["139", "249", "140", "251"]);
        Assert.Equal(
            PremiumStatus.NoPremiumLadder,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    // ── Premium offered but not taken ──────────────────────────────────────────

    [Fact]
    public void Evaluate_PremiumOfferedButLowerFormatSelected_IsPremiumNotSelected()
    {
        // The false-accusation case: a music track on a Premium account, pinned to 140. Every
        // signal the account-not-premium arm keys on is present (music track, session evidence,
        // selected format not premium), so without its own arm this told a paying user their
        // account has no Premium.
        var meta = Build(
            "youtube",
            selected: "140",
            candidates: ["140", "251", "141", "774"],
            artist: "Nu:Tone"
        );

        Assert.Equal(
            PremiumStatus.PremiumNotSelected,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
        Assert.False(meta.SelectedFormatIsPremium);
        Assert.True(meta.OffersPremiumFormat);
    }

    [Fact]
    public void Evaluate_SelectedFormatIdOverride_IsAboutTheOverriddenFormat()
    {
        // The GUI picker substitutes a format without touching the resolved metadata, so the
        // verdict has to be asked about the override rather than about what resolution chose.
        var meta = Build("youtube", selected: "141", candidates: ["140", "251", "141", "774"]);

        Assert.Equal(
            PremiumStatus.Premium,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
        Assert.Equal(
            PremiumStatus.PremiumNotSelected,
            PremiumExpectation.Evaluate(meta, expectationHeld: true, selectedFormatId: "140")
        );
    }

    [Fact]
    public void Evaluate_OverrideBackToAPremiumFormat_IsPremium()
    {
        var meta = Build("youtube", selected: "140", candidates: ["140", "251", "141", "774"]);

        Assert.Equal(
            PremiumStatus.Premium,
            PremiumExpectation.Evaluate(meta, expectationHeld: true, selectedFormatId: "774")
        );
    }

    [Fact]
    public void Evaluate_PremiumNotSelected_AdvisorySaysNothingAboutTheSession()
    {
        // Nothing is wrong here, so the wording must not borrow from the diagnostic outcomes.
        var advisory = PremiumExpectation.AdvisoryFor(PremiumStatus.PremiumNotSelected);

        Assert.NotNull(advisory);
        Assert.DoesNotContain("cookie", advisory, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("signed in", advisory, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("account", advisory, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Evaluate_NoPremiumOffered_StillDiagnosesTheSession()
    {
        // Guard on the new arm's placement: it must not swallow the outcomes below it. With no
        // premium format on offer, a music track is still the session's question.
        var meta = Build(
            "youtube",
            selected: "140",
            candidates: ["140", "250", "251"],
            artist: "Nu:Tone"
        );

        Assert.Equal(
            PremiumStatus.Unconfirmed,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    [Fact]
    public void IsMusicTrackEntity_KeysOnArtistMetadata()
    {
        Assert.True(Build("youtube", "140", ["140"], artist: "Nu:Tone").IsMusicTrackEntity);
        Assert.False(Build("youtube", "140", ["140"]).IsMusicTrackEntity);
        Assert.False(Build("youtube", "140", ["140"], artist: "  ").IsMusicTrackEntity);
    }

    [Fact]
    public void Evaluate_NonMusicSourceWith250ButNoPremium_IsNoPremiumLadder()
    {
        // The music-video case. 250 no longer proves a session (#116), so the upload is described
        // as an upload; the session check, not this, decides whether the session is to blame.
        var meta = Build("youtube", selected: "140", candidates: ["249", "250", "140", "251"]);
        Assert.Equal(
            PremiumStatus.NoPremiumLadder,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
        Assert.False(meta.SelectedFormatIsPremium);
        Assert.False(meta.OffersPremiumFormat);
    }

    [Theory]
    [InlineData("soundcloud")]
    [InlineData("bandcamp")]
    [InlineData(null)]
    public void Evaluate_NonYouTubeSource_IsNotApplicable(string? extractor)
    {
        // Format ids are per-extractor, so premium-ness is not inferable elsewhere. Holding a
        // premium expectation must not make every SoundCloud link look like a shortfall.
        var meta = Build(extractor, selected: "1", candidates: ["1", "2"]);
        Assert.Equal(
            PremiumStatus.NotApplicable,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    [Fact]
    public void Evaluate_ExtractorCasingIgnored()
    {
        var meta = Build("YouTube", selected: "140", candidates: ["140"], artist: "Nu:Tone");
        Assert.Equal(
            PremiumStatus.Unconfirmed,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    [Fact]
    public void Evaluate_NoCandidateList_IsUnconfirmed()
    {
        // A resolve that produced no candidate list cannot show evidence of authentication.
        // Reporting a shortfall is the honest outcome; it is also what a badly degraded
        // resolve looks like, which is exactly when the user wants to hear about it.
        var meta = Build("youtube", selected: "140", candidates: null, artist: "Nu:Tone");
        Assert.Equal(
            PremiumStatus.Unconfirmed,
            PremiumExpectation.Evaluate(meta, expectationHeld: true)
        );
    }

    /// <summary>
    /// Real bitrates for the ids observed on YouTube, so a candidate list built from ids alone
    /// reflects the actual quality ordering the premium rule depends on.
    /// </summary>
    private static readonly Dictionary<string, double> _bitrates = new()
    {
        ["139"] = 49,
        ["249"] = 46,
        ["250"] = 61, // offered without a session since yt-dlp 2026.12.22 (#116)
        ["140"] = 130,
        ["251"] = 129,
        ["141"] = 258,
        ["774"] = 257,
    };

    private static YtDlpMetadata Build(
        string? extractor,
        string selected,
        string[]? candidates,
        string? artist = null
    ) =>
        new(
            SourceUrl: "https://www.youtube.com/watch?v=x",
            Title: "Track",
            Artists: artist is null ? null : [artist],
            Uploader: null,
            SourceCodec: null,
            SourceBitrateKbps: null,
            DurationSeconds: null,
            FormatId: selected,
            MediaUrl: "https://media.example.com/audio",
            AudioFormats: candidates
                ?.Select(id => new YtDlpFormat
                {
                    FormatId = id,
                    AverageAudioBitrate = _bitrates.GetValueOrDefault(id, 100),
                })
                .ToList(),
            Extractor: extractor
        );
}
