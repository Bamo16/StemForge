namespace StemForge.Core.Platform;

public interface IProcessRunner
{
    Task<ProcessRunner.Result> RunAsync(
        string fileName,
        IEnumerable<string> args,
        bool logRawLines = true,
        CancellationToken ct = default
    );

    Task<ProcessRunner.Result> RunCheckedAsync(
        string fileName,
        IEnumerable<string> args,
        bool logRawLines = true,
        CancellationToken ct = default
    );

    Task RunStreamingAsync(
        string fileName,
        IEnumerable<string> args,
        IProgress<string>? progress = null,
        bool logRawLines = true,
        CancellationToken ct = default
    );

    /// Captures stdout into the returned Result while streaming stderr lines live to
    /// <paramref name="stderrProgress"/>. Throws on non-zero exit.
    Task<ProcessRunner.Result> RunStreamingStderrAsync(
        string fileName,
        IEnumerable<string> args,
        IProgress<string>? stderrProgress = null,
        bool logRawLines = true,
        CancellationToken ct = default
    );

    /// As <see cref="RunStreamingStderrAsync"/>, started in <paramref name="workingDirectory"/>:
    /// for a tool that writes files there (yt-dlp's <c>--write-pages</c>).
    Task<ProcessRunner.Result> RunStreamingStderrInAsync(
        string workingDirectory,
        string fileName,
        IEnumerable<string> args,
        IProgress<string>? stderrProgress = null,
        CancellationToken ct = default
    ) => throw new NotSupportedException("This runner cannot set a working directory.");

    /// Feeds <paramref name="producer"/>'s stdout into <paramref name="consumer"/>'s stdin,
    /// streaming both stderrs to <paramref name="progress"/>. Throws if either fails.
    Task RunPipedAsync(
        string producer,
        IEnumerable<string> producerArgs,
        string consumer,
        IEnumerable<string> consumerArgs,
        IProgress<string>? progress = null,
        CancellationToken ct = default
    );
}
