using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Cli;
using StemForge.Cli.Json;

namespace StemForge.Cli.Commands;

/// <summary>
/// Writes a video's cover picture to a file, with no audio (#117). The picture is the one
/// <c>download</c> would embed: the same resolve, thumbnail choice, retries and warning. The bytes
/// are written as served (JPEG, PNG or WebP), whatever the output path is called.
/// </summary>
internal sealed class CoverCommand : AsyncCommand<CoverCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<video>")]
        public string Video { get; set; } = string.Empty;

        [CommandArgument(1, "<path>")]
        public string OutputPath { get; set; } = string.Empty;

        [CommandOption("--cookies-from-browser")]
        public string? CookiesFromBrowser { get; set; }

        [CommandOption("--json")]
        public bool Json { get; set; }
    }

    /// <summary>
    /// The <c>--json</c> payload. <c>Source</c> is <c>music</c> for a square picture (the YouTube
    /// Music art) and <c>video</c> for any other shape. <c>Reason</c> is set on failure:
    /// <c>NoPicture</c> when the video has none to give, <c>Failed</c> when it could not be got,
    /// which may work on another try.
    /// </summary>
    internal sealed record CoverResult(
        bool Succeeded,
        string? Path = null,
        int? Width = null,
        int? Height = null,
        string? Source = null,
        string? Reason = null,
        string? Error = null
    );

    internal static async Task<CoverResult> SaveAsync(
        string video,
        string outputPath,
        Func<string, CancellationToken, Task<YtDlpMetadata>> resolve,
        IThumbnailFetcher fetcher,
        CancellationToken ct
    )
    {
        if (!YtUrlHelper.TryNormalize(video, out var url))
            return Failed($"not a recognized URL: {video}");

        string? workDir = null;
        try
        {
            var meta = await resolve(url, ct);
            if (string.IsNullOrWhiteSpace(meta.ThumbnailUrl))
                return new CoverResult(
                    false,
                    Reason: "NoPicture",
                    Error: "The video has no cover picture."
                );

            workDir = Directory.CreateTempSubdirectory("stemforge-cover-").FullName;
            if (await fetcher.DownloadAsync(meta.ThumbnailUrl, workDir, ct) is not { } picture)
                return Failed("The cover picture could not be downloaded.");

            (int Width, int Height)? size;
            await using (var stream = File.OpenRead(picture))
                size = ImageSize.Read(stream);
            if (size is not var (width, height) || height == 0)
                return Failed("The downloaded cover is not a JPEG, PNG or WebP picture.");

            var destination = System.IO.Path.GetFullPath(outputPath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
            File.Move(picture, destination, overwrite: true);

            var square = (double)width / height is >= 0.95 and <= 1.05;

            return new CoverResult(true, destination, width, height, square ? "music" : "video");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return Failed(ex.Message);
        }
        finally
        {
            if (workDir is not null)
                Directory.Delete(workDir, recursive: true);
        }
    }

    private static CoverResult Failed(string error) => new(false, Reason: "Failed", Error: error);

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
        // Only the picture is wanted, so the English-name lookup would be a wasted request.
        appSettings.PreferEnglishNames = false;

        var audio = provider.GetRequiredService<YouTubeAudioService>();

        CoverResult result;
        try
        {
            result = await SaveAsync(
                settings.Video,
                settings.OutputPath,
                (url, ct) => audio.ResolveAsync(url, appSettings, ct: ct),
                provider.GetRequiredService<IThumbnailFetcher>(),
                cancellationToken
            );
        }
        catch (OperationCanceledException)
        {
            return 1;
        }

        if (settings.Json)
            CliJson.Write(result);
        else if (result.Succeeded)
            Console.WriteLine(
                $"{result.Path} ({result.Width}x{result.Height}, from the {result.Source} thumbnail)"
            );
        else
            Console.Error.WriteLine($"Error: {result.Error}");

        return result.Succeeded ? 0 : 1;
    }
}
