using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Cli;
using StemForge.Cli.Json;

namespace StemForge.Cli.Commands;

/// <summary>
/// Tests the configured cookie source against a track known to offer Premium audio, with no
/// download (#115). A metadata resolve takes about ten seconds. Exit code 0 means the session is
/// signed in to a Premium account; anything else exits 1, so a script can branch on it without
/// reading the JSON, which names the outcome.
/// </summary>
internal sealed class SessionCommand : AsyncCommand<SessionCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("--cookies-from-browser")]
        public string? CookiesFromBrowser { get; set; }

        [CommandOption("--json")]
        public bool Json { get; set; }
    }

    /// <summary>The <c>--json</c> payload: the outcome's name and what it means.</summary>
    internal sealed record SessionResult(string Outcome, string Message);

    protected override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken
    )
    {
        var services = new ServiceCollection();
        services.AddStemForgeCore();
        await using var provider = services.BuildServiceProvider();

        var appSettings = provider.GetRequiredService<AppSettings>();
        if (!string.IsNullOrWhiteSpace(settings.CookiesFromBrowser))
            appSettings.YtdlpCookiesFromBrowser = settings.CookiesFromBrowser;

        SessionOutcome outcome;
        try
        {
            outcome = await SessionCheck
                .For(provider.GetRequiredService<YouTubeAudioService>(), appSettings)
                .RunAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return 1;
        }

        var message = SessionMessages.For(outcome);
        if (settings.Json)
            CliJson.Write(new SessionResult(outcome.ToString(), message));
        else
            Console.WriteLine($"{outcome}: {message}");

        return outcome == SessionOutcome.Premium ? 0 : 1;
    }
}
