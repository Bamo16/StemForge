using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Cli;
using StemForge.Cli.Json;

namespace StemForge.Cli.Commands;

/// <summary>
/// Metadata-only true-up of files StemForge downloaded: fetches each video's yt-dlp metadata (no
/// audio) and fills the tags that are empty. Never overwrites a tag, never touches the cover or the
/// audio. Exit codes: 0 done, 1 bad input, 2 some files could not be resolved or written.
/// </summary>
internal sealed class FillTagsCommand : AsyncCommand<FillTagsCommand.Settings>
{
    private static readonly string[] AudioExtensions =
    [
        ".flac",
        ".mp3",
        ".m4a",
        ".mp4",
        ".aac",
        ".ogg",
        ".opus",
        ".wav",
    ];

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<paths...>")]
        public string[] Paths { get; set; } = [];

        /// <summary>List per file what would be filled; write nothing.</summary>
        [CommandOption("--dry-run")]
        public bool DryRun { get; set; }

        [CommandOption("--cookies-from-browser")]
        public string? CookiesFromBrowser { get; set; }

        [CommandOption("--json")]
        public bool Json { get; set; }
    }

    internal sealed record Row(
        string Path,
        string Status,
        string? VideoId,
        IReadOnlyDictionary<string, string>? Fields,
        string? Reason
    );

    internal sealed record Summary(
        int FilesSeen,
        int WouldFill,
        int Filled,
        int AlreadyFull,
        int Offline,
        int NoVideoId,
        int Errors,
        IReadOnlyDictionary<string, int> ByField
    );

    internal sealed record Output(bool DryRun, Summary Summary, IReadOnlyList<Row> Files);

    internal static IEnumerable<string> ExpandPaths(IEnumerable<string> inputs)
    {
        foreach (var input in inputs)
        {
            if (Directory.Exists(input))
            {
                foreach (
                    var file in Directory
                        .EnumerateFiles(input, "*", SearchOption.AllDirectories)
                        .Where(f =>
                            AudioExtensions.Contains(
                                Path.GetExtension(f),
                                StringComparer.OrdinalIgnoreCase
                            )
                        )
                        .Order(StringComparer.OrdinalIgnoreCase)
                )
                    yield return file;
            }
            else
                yield return input;
        }
    }

    internal static Output Summarize(IReadOnlyList<TagFillRow> rows, bool dryRun)
    {
        var byField = rows.Where(r => r.Fields is not null)
            .SelectMany(r => r.Fields!)
            .GroupBy(f => f.Key)
            .ToDictionary(g => g.Key, g => g.Count());

        int Count(params TagFillStatus[] s) => rows.Count(r => s.Contains(r.Status));

        return new Output(
            dryRun,
            new Summary(
                rows.Count,
                Count(TagFillStatus.WouldFill),
                Count(TagFillStatus.Filled),
                Count(TagFillStatus.AlreadyFull),
                Count(TagFillStatus.Offline),
                Count(TagFillStatus.NoVideoId),
                Count(TagFillStatus.ResolveError, TagFillStatus.FileError),
                byField
            ),
            [
                .. rows.Select(r => new Row(
                    r.Path,
                    r.Status.ToString(),
                    r.VideoId,
                    r.Fields?.ToDictionary(f => f.Key, f => f.Value),
                    r.Reason
                )),
            ]
        );
    }

    protected override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken
    )
    {
        var missing = settings.Paths.FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p));
        if (missing is not null)
        {
            Console.Error.WriteLine($"Error: not found: {missing}");
            return 1;
        }

        var services = new ServiceCollection();
        services.AddStemForgeCore();
        await using var provider = services.BuildServiceProvider();

        var appSettings = provider.GetRequiredService<AppSettings>();
        if (!string.IsNullOrWhiteSpace(settings.CookiesFromBrowser))
            appSettings.YtdlpCookiesFromBrowser = settings.CookiesFromBrowser;

        var youTubeAudio = provider.GetRequiredService<YouTubeAudioService>();

        var rows = await TagFiller.RunAsync(
            ExpandPaths(settings.Paths),
            (id, ct) =>
                youTubeAudio.ResolveAsync(
                    $"https://music.youtube.com/watch?v={id}",
                    appSettings,
                    log: null,
                    ct
                ),
            settings.DryRun,
            cancellationToken
        );

        var output = Summarize(rows, settings.DryRun);

        if (settings.Json)
            CliJson.Write(output);
        else
        {
            foreach (
                var row in output.Files.Where(r => r.Status != nameof(TagFillStatus.NoVideoId))
            )
            {
                var detail = row.Fields is { Count: > 0 }
                    ? string.Join(", ", row.Fields.Select(f => $"{f.Key}={f.Value}"))
                    : row.Reason;
                Console.WriteLine($"{row.Status}\t{row.Path}\t{detail}");
            }

            var s = output.Summary;
            Console.Error.WriteLine(
                $"{s.FilesSeen} files: {s.WouldFill + s.Filled} {(settings.DryRun ? "would fill" : "filled")}, "
                    + $"{s.AlreadyFull} already full, {s.Offline} offline, {s.NoVideoId} without a video id, {s.Errors} errors"
            );
        }

        return output.Summary.Errors > 0 ? 2 : 0;
    }
}
