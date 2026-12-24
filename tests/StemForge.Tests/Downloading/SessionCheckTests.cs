using StemForge.Cli.Commands;

namespace StemForge.Tests.Downloading;

/// <summary>
/// The session check (#115) against stubbed resolves: no network, no yt-dlp. Format ids and
/// bitrates are the real ones: 141 and 774 are Premium; 139, 249, 250, 140 and 251 are offered
/// without a session (250 since yt-dlp 2026.12.22, #116).
/// </summary>
public sealed class SessionCheckTests
{
    private static readonly AppSettings _withCookies = new()
    {
        YtdlpCookiesFromBrowser = "firefox",
    };

    private static readonly Dictionary<string, double> _bitrates = new()
    {
        ["139"] = 49,
        ["249"] = 46,
        ["250"] = 61,
        ["140"] = 130,
        ["251"] = 129,
        ["141"] = 258,
        ["774"] = 257,
    };

    private const string Reference = "dQw4w9WgXcQ";
    private const string Backup = "9bZkp7q19f0";

    // ── Outcomes ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoCookieSource_ResolvesNothing()
    {
        var stub = new Stub();
        var outcome = await new SessionCheck(stub.Resolve, new AppSettings()).RunAsync(
            TestContext.Current.CancellationToken
        );

        Assert.Equal(SessionOutcome.NoCookieSource, outcome);
        Assert.Empty(stub.Asked);
    }

    [Fact]
    public async Task ReferenceOffersPremium_IsPremium_AndNeverAsksForTheBackup()
    {
        var stub = new Stub { [Reference] = Premium("141", "774", "140") };
        var outcome = await new SessionCheck(stub.Resolve, _withCookies).RunAsync(
            TestContext.Current.CancellationToken
        );

        Assert.Equal(SessionOutcome.Premium, outcome);
        Assert.Equal([Reference], stub.Asked);
    }

    [Fact]
    public async Task ReferenceHasNoPremium_BackupDoes_IsPremium()
    {
        var stub = new Stub { [Reference] = Free("250", "140"), [Backup] = Premium("141", "140") };
        var outcome = await new SessionCheck(stub.Resolve, _withCookies).RunAsync(
            TestContext.Current.CancellationToken
        );

        Assert.Equal(SessionOutcome.Premium, outcome);
        Assert.Equal([Reference, Backup], stub.Asked);
    }

    [Fact]
    public async Task ReferenceCannotBeResolved_BackupDoes_IsPremium()
    {
        var stub = new Stub { [Backup] = Premium("774", "251") };
        var outcome = await new SessionCheck(stub.Resolve, _withCookies).RunAsync(
            TestContext.Current.CancellationToken
        );

        Assert.Equal(SessionOutcome.Premium, outcome);
        Assert.Equal([Reference, Backup], stub.Asked);
    }

    [Fact]
    public async Task PremiumFormatsWithoutTheBadge_AreStillPremium()
    {
        // The formats are what Premium buys; the logo only corroborates their absence.
        var stub = new Stub
        {
            [Reference] = Meta("141", "140") with { PageSession = new(true, null) },
        };
        Assert.Equal(SessionOutcome.Premium, await Run(stub));
    }

    [Fact]
    public async Task SignedInWithThePlainLogoAndNoPremium_IsAccountNotPremium()
    {
        var stub = new Stub { [Reference] = Free("250", "140"), [Backup] = Free("249", "140") };
        Assert.Equal(SessionOutcome.AccountNotPremium, await Run(stub));
        Assert.Equal([Reference, Backup], stub.Asked);
    }

    [Fact]
    public async Task PageSaysSignedOut_IsNotSignedIn_ThoughFormat250IsOffered()
    {
        // #116: with yt-dlp 2026.12.22 a signed-out request is offered 250, which used to pass
        // as proof of a session and turned a signed-out session into AccountNotPremium.
        var stub = new Stub { [Reference] = SignedOut("139", "249", "250", "140", "251") };
        Assert.Equal(SessionOutcome.NotSignedIn, await Run(stub));
        Assert.Equal([Reference], stub.Asked);
    }

    [Fact]
    public async Task OnlyTheBackupResolves_AndItsPageSaysSignedOut_IsNotSignedIn()
    {
        var stub = new Stub { [Backup] = SignedOut("249", "250", "140") };
        Assert.Equal(SessionOutcome.NotSignedIn, await Run(stub));
    }

    [Fact]
    public async Task PageSaysNothingAboutTheSession_IsUndetermined_NotNotPremium()
    {
        var stub = new Stub
        {
            [Reference] = Meta("249", "250", "140"),
            [Backup] = Meta("249", "250", "140"),
        };
        Assert.Equal(SessionOutcome.Undetermined, await Run(stub));
        Assert.Equal([Reference, Backup], stub.Asked);
    }

    [Fact]
    public async Task SignedInWithAnUnknownLogoAndNoPremium_IsUndetermined()
    {
        var stub = new Stub
        {
            [Reference] = Meta("250", "140") with { PageSession = new(true, null) },
        };
        Assert.Equal(SessionOutcome.Undetermined, await Run(stub));
    }

    [Fact]
    public async Task PremiumBadgeButNoPremiumFormatOnEither_IsUndetermined()
    {
        // A paying account whose Premium formats vanished: the format signal broke, so it must
        // not be reported as a missing subscription.
        var stub = new Stub
        {
            [Reference] = Meta("250", "140") with { PageSession = new(true, true) },
            [Backup] = Meta("250", "140") with { PageSession = new(true, true) },
        };
        Assert.Equal(SessionOutcome.Undetermined, await Run(stub));
    }

    [Fact]
    public async Task SignedOutPageWithPremiumFormats_IsUndetermined()
    {
        var stub = new Stub { [Reference] = SignedOut("141", "140") };
        Assert.Equal(SessionOutcome.Undetermined, await Run(stub));
    }

    [Fact]
    public async Task CookieWarningOnAResolve_IsCookiesUnreadable()
    {
        var stub = new Stub
        {
            [Reference] = SignedOut("249", "140") with
            {
                CookieWarnings = ["could not read cookies"],
            },
        };
        Assert.Equal(SessionOutcome.CookiesUnreadable, await Run(stub));
        Assert.Equal([Reference], stub.Asked);
    }

    [Fact]
    public async Task NeitherTrackResolves_IsUnknown()
    {
        var stub = new Stub();
        Assert.Equal(
            SessionOutcome.Unknown,
            await new SessionCheck(stub.Resolve, _withCookies).RunAsync(
                TestContext.Current.CancellationToken
            )
        );
        Assert.Equal([Reference, Backup], stub.Asked);
    }

    [Fact]
    public async Task Cancellation_IsNotSwallowedAsUnknown()
    {
        var check = new SessionCheck(
            (_, _, _) => throw new OperationCanceledException(),
            _withCookies
        );
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            check.RunAsync(TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task TheCheckResolvesOnlyTheCookieSource_NotTheOtherSettings()
    {
        AppSettings? seen = null;
        var check = new SessionCheck(
            (_, s, _) =>
            {
                seen = s;
                return Task.FromResult(Premium("141"));
            },
            new AppSettings { YtdlpCookiesFromBrowser = "firefox", PreferEnglishNames = true }
        );
        await check.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("firefox", seen!.YtdlpCookiesFromBrowser);
        Assert.False(seen.PreferEnglishNames);
    }

    // ── Once per invocation ───────────────────────────────────────────────────

    [Fact]
    public async Task RunTwice_ResolvesOnce()
    {
        var stub = new Stub { [Reference] = Premium("141") };
        var check = new SessionCheck(stub.Resolve, _withCookies);

        await check.RunAsync(TestContext.Current.CancellationToken);
        await check.RunAsync(Meta("140"), TestContext.Current.CancellationToken);

        Assert.Equal([Reference], stub.Asked);
    }

    [Fact]
    public async Task ResolveThatAlreadyFoundUnreadableCookies_AnswersWithoutResolving()
    {
        var stub = new Stub { [Reference] = Premium("141") };
        var unreadable = Meta("140") with { CookieWarnings = ["could not read cookies"] };

        var outcome = await new SessionCheck(stub.Resolve, _withCookies).RunAsync(
            unreadable,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(SessionOutcome.CookiesUnreadable, outcome);
        Assert.Empty(stub.Asked);
    }

    // ── Folding the check into the status ─────────────────────────────────────

    [Theory]
    // The session is fine: the input's own verdict stands, whatever it was.
    [InlineData(
        PremiumStatus.SourceHasNoPremiumAudio,
        SessionOutcome.Premium,
        PremiumStatus.SourceHasNoPremiumAudio
    )]
    [InlineData(
        PremiumStatus.NoPremiumLadder,
        SessionOutcome.Premium,
        PremiumStatus.NoPremiumLadder
    )]
    // The session is Premium, so a music track's unconfirmed shortfall is the track's own (#116).
    [InlineData(
        PremiumStatus.Unconfirmed,
        SessionOutcome.Premium,
        PremiumStatus.SourceHasNoPremiumAudio
    )]
    // A bad session is reported whatever the metadata suggested: an upload without artist
    // metadata was blamed on the upload.
    [InlineData(
        PremiumStatus.NoPremiumLadder,
        SessionOutcome.NotSignedIn,
        PremiumStatus.NotSignedIn
    )]
    [InlineData(
        PremiumStatus.SourceHasNoPremiumAudio,
        SessionOutcome.AccountNotPremium,
        PremiumStatus.AccountNotPremium
    )]
    [InlineData(
        PremiumStatus.SourceHasNoPremiumAudio,
        SessionOutcome.CookiesUnreadable,
        PremiumStatus.CookiesUnreadable
    )]
    [InlineData(
        PremiumStatus.AccountNotPremium,
        SessionOutcome.NotSignedIn,
        PremiumStatus.NotSignedIn
    )]
    // Neither reference resolved: a session verdict stands, an upload verdict is not confirmed.
    [InlineData(
        PremiumStatus.AccountNotPremium,
        SessionOutcome.Unknown,
        PremiumStatus.AccountNotPremium
    )]
    [InlineData(PremiumStatus.NotSignedIn, SessionOutcome.Unknown, PremiumStatus.NotSignedIn)]
    [InlineData(
        PremiumStatus.CookiesUnreadable,
        SessionOutcome.Unknown,
        PremiumStatus.CookiesUnreadable
    )]
    [InlineData(
        PremiumStatus.SourceHasNoPremiumAudio,
        SessionOutcome.Unknown,
        PremiumStatus.Unconfirmed
    )]
    [InlineData(PremiumStatus.NoPremiumLadder, SessionOutcome.Unknown, PremiumStatus.Unconfirmed)]
    [InlineData(PremiumStatus.Unconfirmed, SessionOutcome.Unknown, PremiumStatus.Unconfirmed)]
    // The check could not tell the session state: said loudly, whatever the metadata suggested.
    [InlineData(
        PremiumStatus.NoPremiumLadder,
        SessionOutcome.Undetermined,
        PremiumStatus.SessionUndetermined
    )]
    [InlineData(
        PremiumStatus.Unconfirmed,
        SessionOutcome.Undetermined,
        PremiumStatus.SessionUndetermined
    )]
    public void Reconcile_FoldsTheCheckIntoTheStatus(
        PremiumStatus fromMetadata,
        SessionOutcome check,
        PremiumStatus expected
    ) => Assert.Equal(expected, PremiumExpectation.Reconcile(fromMetadata, check));

    [Theory]
    [InlineData(PremiumStatus.NoPremiumLadder)]
    [InlineData(PremiumStatus.Premium)]
    [InlineData(PremiumStatus.NotApplicable)]
    public void Reconcile_NoCheckRan_LeavesTheStatusAlone(PremiumStatus status) =>
        Assert.Equal(status, PremiumExpectation.Reconcile(status, null));

    // ── When it runs ──────────────────────────────────────────────────────────

    [Fact]
    public void NeedsSessionCheck_OnlyForAYouTubeInputWithoutPremiumAndWithACookieSource()
    {
        Assert.True(PremiumExpectation.NeedsSessionCheck(Meta("140", "251"), true));
        Assert.False(PremiumExpectation.NeedsSessionCheck(Meta("140", "141"), true));
        Assert.False(PremiumExpectation.NeedsSessionCheck(Meta("140", "251"), false));
        Assert.False(
            PremiumExpectation.NeedsSessionCheck(
                Meta("140") with
                {
                    Extractor = "soundcloud",
                },
                true
            )
        );
    }

    [Fact]
    public async Task Assess_VideoUploadWithABadSession_IsReportedAsASessionProblem()
    {
        // An upload without artist metadata: NoPremiumLadder on its own, but the reference track's
        // page says the session is signed out.
        var stub = new Stub { [Reference] = SignedOut("249", "250", "140") };
        var session = new SessionCheck(stub.Resolve, _withCookies);

        var (status, check) = await DownloadCommand.AssessAsync(
            Meta("139", "249", "140"),
            premiumExpected: true,
            session,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(PremiumStatus.NotSignedIn, status);
        Assert.Equal(SessionOutcome.NotSignedIn, check);
    }

    [Fact]
    public async Task Assess_UnreadableCookies_IsReportedWithoutAnyReferenceResolve()
    {
        var stub = new Stub();
        var meta = Meta("139", "140") with { CookieWarnings = ["could not read cookies"] };

        var (status, check) = await DownloadCommand.AssessAsync(
            meta,
            premiumExpected: true,
            new SessionCheck(stub.Resolve, _withCookies),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(PremiumStatus.CookiesUnreadable, status);
        Assert.Equal(SessionOutcome.CookiesUnreadable, check);
        Assert.Empty(stub.Asked);
    }

    [Fact]
    public async Task Assess_PremiumResolve_NeverRunsTheCheck()
    {
        var stub = new Stub();
        var (status, check) = await DownloadCommand.AssessAsync(
            Meta("141", "140"),
            premiumExpected: true,
            new SessionCheck(stub.Resolve, _withCookies),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(PremiumStatus.Premium, status);
        Assert.Null(check);
        Assert.Empty(stub.Asked);
    }

    [Fact]
    public async Task Assess_AnUploadWhenTheReferencesDoNotResolve_IsUnconfirmed()
    {
        var (status, check) = await DownloadCommand.AssessAsync(
            Meta("139", "140"),
            premiumExpected: true,
            new SessionCheck(new Stub().Resolve, _withCookies),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(PremiumStatus.Unconfirmed, status);
        Assert.Equal(SessionOutcome.Unknown, check);
    }

    [Fact]
    public async Task Assess_ManyShortfalls_RunTheCheckOnce()
    {
        var stub = new Stub { [Reference] = Premium("141") };
        var session = new SessionCheck(stub.Resolve, _withCookies);

        for (var i = 0; i < 3; i++)
        {
            await DownloadCommand.AssessAsync(
                Meta("139", "140"),
                premiumExpected: true,
                session,
                TestContext.Current.CancellationToken
            );
        }

        Assert.Single(stub.Asked);
    }

    [Fact]
    public void RefusalReason_NamesTheStatus_OrTheMissingCookieSource()
    {
        Assert.Contains(
            "(NotSignedIn)",
            DownloadCommand.RefusalReason(PremiumStatus.NotSignedIn, premiumExpected: true)
        );
        Assert.Contains(
            "no cookie source",
            DownloadCommand.RefusalReason(PremiumStatus.NotApplicable, premiumExpected: false)
        );
    }

    // ── --require-premium's pick ──────────────────────────────────────────────

    [Fact]
    public void TryPinPremium_PicksThe441KhzOfTheHighLabelledPair()
    {
        Assert.True(Meta("140", "251", "774", "141").TryPinPremium(out var pinned));
        Assert.Equal("141", pinned.FormatId);
        Assert.True(pinned.SelectedFormatIsPremium);
    }

    [Fact]
    public void TryPinPremium_OnlyThe774_PicksIt()
    {
        Assert.True(Meta("140", "774").TryPinPremium(out var pinned));
        Assert.Equal("774", pinned.FormatId);
    }

    [Fact]
    public void TryPinPremium_NoPremiumFormat_Fails()
    {
        Assert.False(Meta("139", "250", "140", "251").TryPinPremium(out var pinned));
        Assert.Null(pinned);
    }

    [Fact]
    public void TryPinPremium_APremiumFormatNotLabelledHigh_IsRefused()
    {
        // A lesser gated format YouTube might add: Premium by bitrate, but not the top tier.
        var meta = Meta("140", "141") with
        {
            AudioFormats = Meta("140", "141")
                .AudioFormats!.Select(f => f with { FormatNote = "medium" })
                .ToList(),
        };
        Assert.False(meta.TryPinPremium(out _));
    }

    [Fact]
    public void TryPinPremium_AnotherSite_Fails()
    {
        Assert.False((Meta("140", "141") with { Extractor = "soundcloud" }).TryPinPremium(out _));
    }

    private sealed class Stub : Dictionary<string, YtDlpMetadata>
    {
        public List<string> Asked { get; } = [];

        public Task<YtDlpMetadata> Resolve(string url, AppSettings _, CancellationToken __)
        {
            var id = url[(url.IndexOf("v=", StringComparison.Ordinal) + 2)..];
            Asked.Add(id);
            return TryGetValue(id, out var meta)
                ? Task.FromResult(meta)
                : throw new InvalidOperationException("Video unavailable");
        }
    }

    private static Task<SessionOutcome> Run(Stub stub) =>
        new SessionCheck(stub.Resolve, _withCookies).RunAsync(
            TestContext.Current.CancellationToken
        );

    // A reference resolve as the session probe returns it, with what the watch page said.
    private static YtDlpMetadata SignedOut(params string[] formatIds) =>
        Meta(formatIds) with
        {
            PageSession = new(false, false),
        };

    private static YtDlpMetadata Free(params string[] formatIds) =>
        Meta(formatIds) with
        {
            PageSession = new(true, false),
        };

    private static YtDlpMetadata Premium(params string[] formatIds) =>
        Meta(formatIds) with
        {
            PageSession = new(true, true),
        };

    private static YtDlpMetadata Meta(params string[] formatIds) =>
        new(
            SourceUrl: "https://www.youtube.com/watch?v=x",
            Title: "Track",
            Artists: null,
            Uploader: null,
            SourceCodec: null,
            SourceBitrateKbps: null,
            DurationSeconds: null,
            FormatId: formatIds[0],
            MediaUrl: "https://media.example.com/audio",
            AudioFormats: formatIds
                .Select(id => new YtDlpFormat
                {
                    FormatId = id,
                    AverageAudioBitrate = _bitrates[id],
                    AudioSampleRate = id is "140" or "141" ? 44100 : 48000,
                    FormatNote = id switch
                    {
                        "141" or "774" => "high",
                        "140" or "251" => "medium",
                        _ => "low",
                    },
                    Url = $"https://media.example.com/{id}",
                })
                .ToList(),
            Extractor: "youtube"
        );
}
