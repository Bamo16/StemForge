using Spectre.Console;

namespace StemForge.Cli.Progress;

/// <summary>
/// Selects a batch progress implementation. A live Spectre display is used when the session is
/// interactive and not redirected; otherwise plain line output is used so logs and CI stay clean.
/// </summary>
internal static class BatchProgressFactory
{
    /// <summary>
    /// Returns true when a live progress display is appropriate: the Spectre profile reports an
    /// interactive, ANSI-capable terminal and neither standard stream is redirected.
    /// </summary>
    internal static bool ShouldUseLiveDisplay(IAnsiConsole console)
    {
        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
            return false;

        var caps = console.Profile.Capabilities;
        return caps.Interactive && caps.Ansi;
    }

    /// <summary>
    /// Creates the appropriate <see cref="IBatchProgress"/> for the current session.
    ///
    /// Verbose forces the plain renderer even on an interactive terminal: high-rate driver logs are
    /// written from a background thread, and those writes tear Spectre's live region, leaving ghost
    /// progress-bar fragments. With no live region there is nothing to corrupt, so verbose output is
    /// milestone lines interleaved with the streamed logs.
    ///
    /// <paramref name="json"/> takes precedence over both: stdout must carry only the final JSON
    /// payload the command writes after the batch completes, so progress is dropped entirely.
    /// <paramref name="streamJson"/> (<c>--progress json</c>) streams typed NDJSON records instead.
    /// </summary>
    internal static IBatchProgress Create(
        IAnsiConsole console,
        bool verbose,
        bool json = false,
        bool streamJson = false
    ) =>
        streamJson ? new StreamingBatchProgress(Console.Out)
        : json ? new JsonBatchProgress()
        : !verbose && ShouldUseLiveDisplay(console) ? new LiveBatchProgress(console, verbose)
        : new PlainBatchProgress(Console.Out, Console.Error, verbose);
}
