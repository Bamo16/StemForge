using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace StemForge.Core.Platform;

/// <summary>
/// Unified helper for spawning external processes. Five entry points:
///   RunAsync              — capture stdout+stderr, no throw on non-zero exit
///   RunCheckedAsync       — same, but throws ProcessFailedException on non-zero exit
///   RunStreamingAsync     — stream all lines live via IProgress, throws on non-zero exit
///   RunStreamingStderrAsync — capture stdout silently, stream stderr live, throws on non-zero exit
///   RunPipedAsync         — feed one process's stdout into another's stdin, throws on failure
/// All overloads drain both stdout and stderr to prevent OS pipe-buffer deadlocks.
/// Cancellation kills the entire process tree; the token is checked after exit.
///
/// Orphan handling: on Windows and Linux we set <see cref="ProcessStartInfo.KillOnParentExit"/>
/// so the OS terminates the child if this app dies abruptly (crash, force-kill, SIGKILL) without
/// running our cooperative cancellation. That property is supported only on Windows/Linux/Android
/// (Linux uses prctl(PR_SET_PDEATHSIG)); macOS has no equivalent, so there the cancellation-driven
/// tree kill below remains the only cleanup path. The token-driven Kill(entireProcessTree: true)
/// handles cooperative cancellation on every platform regardless.
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    // ── Result ──────────────────────────────────────────────────────────────────

    public sealed record Result(int ExitCode, string Stdout, string Stderr)
    {
        public bool Success => ExitCode == 0;

        /// Stdout if non-empty, otherwise Stderr. Some CLIs (e.g. audio-separator)
        /// write version info to stderr via Python logging.
        public string Output => string.IsNullOrWhiteSpace(Stdout) ? Stderr : Stdout;
    }

    // ── Exception ───────────────────────────────────────────────────────────────

    public sealed class ProcessFailedException(string filePath, int exitCode, string stderr)
        : Exception(GetExceptionMessage(filePath, exitCode, stderr))
    {
        public int ExitCode { get; } = exitCode;
        public string Stderr { get; } = stderr;

        private static string GetExceptionMessage(string filePath, int exitCode, string stderr) =>
            string.Format(
                "'{0}' exited with code {1}{2}",
                Path.GetFileName(filePath),
                exitCode,
                string.IsNullOrWhiteSpace(stderr) ? string.Empty : $":\n{stderr}"
            );
    }

    // ── Public API ──────────────────────────────────────────────────────────────

    /// Run to completion and capture output. Returns the result regardless of exit code.
    public Task<Result> RunAsync(
        string fileName,
        IEnumerable<string> args,
        bool logRawLines = true,
        CancellationToken ct = default
    ) => CoreAsync(fileName, args, progress: null, throwOnFailure: false, logRawLines, ct);

    /// Run to completion and capture output. Throws <see cref="ProcessFailedException"/>
    /// if the process exits with a non-zero code.
    public Task<Result> RunCheckedAsync(
        string fileName,
        IEnumerable<string> args,
        bool logRawLines = true,
        CancellationToken ct = default
    ) => CoreAsync(fileName, args, progress: null, throwOnFailure: true, logRawLines, ct);

    /// Run and stream each line (stdout + stderr) to <paramref name="progress"/> as it arrives.
    /// Throws <see cref="ProcessFailedException"/> on non-zero exit.
    public async Task RunStreamingAsync(
        string fileName,
        IEnumerable<string> args,
        IProgress<string>? progress = null,
        bool logRawLines = true,
        CancellationToken ct = default
    ) => await CoreAsync(fileName, args, progress, throwOnFailure: true, logRawLines, ct);

    /// Captures stdout into the returned <see cref="Result"/> while streaming stderr lines live
    /// to <paramref name="stderrProgress"/>. Throws <see cref="ProcessFailedException"/> on non-zero exit.
    public Task<Result> RunStreamingStderrAsync(
        string fileName,
        IEnumerable<string> args,
        IProgress<string>? stderrProgress = null,
        bool logRawLines = true,
        CancellationToken ct = default
    ) =>
        CoreAsync(
            fileName,
            args,
            stderrProgress,
            throwOnFailure: true,
            logRawLines,
            ct,
            captureStdout: true
        );

    public Task<Result> RunStreamingStderrInAsync(
        string workingDirectory,
        string fileName,
        IEnumerable<string> args,
        IProgress<string>? stderrProgress = null,
        CancellationToken ct = default
    ) =>
        CoreAsync(
            fileName,
            args,
            stderrProgress,
            throwOnFailure: true,
            logRawLines: true,
            ct,
            captureStdout: true,
            workingDirectory
        );

    /// <summary>
    /// Runs <paramref name="producer"/> with its stdout feeding <paramref name="consumer"/>'s stdin,
    /// streaming both stderrs to <paramref name="progress"/>. Throws for the producer's failure
    /// first, since a consumer that loses its input fails only as a consequence.
    /// </summary>
    public async Task RunPipedAsync(
        string producer,
        IEnumerable<string> producerArgs,
        string consumer,
        IEnumerable<string> consumerArgs,
        IProgress<string>? progress = null,
        CancellationToken ct = default
    )
    {
        List<string> producerArgList = [.. producerArgs];
        List<string> consumerArgList = [.. consumerArgs];
        AppLogger.Debug(
            "Process",
            $"→ {Path.GetFileName(producer)} {string.Join(' ', producerArgList)} | "
                + $"{Path.GetFileName(consumer)} {string.Join(' ', consumerArgList)}"
        );

        using var to = StartPiped(consumer, consumerArgList, redirectInput: true);
        using var from = StartPiped(producer, producerArgList, redirectInput: false);
        using var _ = ct.Register(() =>
        {
            Kill(from);
            Kill(to);
        });

        var fromErrors = DrainStderrAsync(from, progress);
        var toErrors = DrainStderrAsync(to, progress);

        try
        {
            await from.StandardOutput.BaseStream.CopyToAsync(to.StandardInput.BaseStream, ct);
        }
        catch (IOException)
        {
            // The consumer stopped reading, so it has failed; its exit code says how.
            Kill(from);
        }
        finally
        {
            try
            {
                to.StandardInput.Close();
            }
            catch (IOException) { }
        }

        await Task.WhenAll(
            from.WaitForExitAsync(CancellationToken.None),
            to.WaitForExitAsync(CancellationToken.None)
        );
        ct.ThrowIfCancellationRequested();

        ThrowIfFailed(from, producer, await fromErrors);
        ThrowIfFailed(to, consumer, await toErrors);
    }

    private static void ThrowIfFailed(Process process, string filePath, string stderr)
    {
        AppLogger.Info("Process", $"← {Path.GetFileName(filePath)} exit {process.ExitCode}");
        if (process.ExitCode != 0)
            throw new ProcessFailedException(filePath, process.ExitCode, stderr);
    }

    private static Process StartPiped(
        string filePath,
        IReadOnlyList<string> args,
        bool redirectInput
    )
    {
        // Stdout stays bytes (no encoding): it is audio for the producer, unused for the consumer.
        var startInfo = new ProcessStartInfo(filePath, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = !redirectInput,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        }.WithEnvironmentVariables(("PYTHONIOENCODING", "utf-8"), ("PYTHONUTF8", "1"));

        // Same orphan handling as CoreAsync; see the class summary.
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            startInfo.KillOnParentExit = true;

        return Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                $"Failed to start '{Path.GetFileName(filePath)}'"
            );
    }

    private static async Task<string> DrainStderrAsync(Process process, IProgress<string>? progress)
    {
        List<string> lines = [];
        while (await process.StandardError.ReadLineAsync() is { } line)
        {
            progress?.Report(line);
            lines.Add(line);
        }

        return string.Join('\n', lines).Trim();
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }

    // ── Core ────────────────────────────────────────────────────────────────────

    private static async Task<Result> CoreAsync(
        string filePath,
        IEnumerable<string> args,
        IProgress<string>? progress,
        bool throwOnFailure,
        bool logRawLines,
        CancellationToken ct,
        bool captureStdout = false,
        string? workingDirectory = null
    )
    {
        var argList = args as IReadOnlyList<string> ?? [.. args];
        var binaryName = Path.GetFileName(filePath);

        AppLogger.Debug("Process", $"→ {binaryName} {string.Join(' ', argList)}");

        var startInfo = new ProcessStartInfo(filePath, argList)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? string.Empty,
        }.WithEnvironmentVariables(("PYTHONIOENCODING", "utf-8"), ("PYTHONUTF8", "1"));

        // Tie the child's lifetime to ours on platforms that support it, so a hard crash or
        // force-kill of this app (which never runs the cancellation callback below) still reaps
        // the child. macOS lacks the primitive, so it relies on the token-driven tree kill alone.
        // This uses OperatingSystem.Is*() rather than the injectable PlatformInfo on purpose:
        // KillOnParentExit is [SupportedOSPlatform]-attributed, so the real runtime OS (not a
        // pinned/fakeable abstraction) must gate it, and only these intrinsics are recognized as
        // guards by the CA1416 platform-compatibility analyzer.
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            startInfo.KillOnParentExit = true;

        using var p = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{binaryName}'");

        // Kill the entire tree when the token fires; reads below complete once streams close.
        using var _ = ct.Register(() =>
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch { }
        });

        string stdout,
            stderr;

        if (progress is not null)
        {
            if (captureStdout)
            {
                // Mixed mode: capture stdout silently, stream stderr live. Stderr is kept as well,
                // so a failure carries the tool's own explanation rather than only an exit code.
                List<string> stdoutLines = [];
                List<string> stderrLines = [];
                await foreach (var line in p.ReadAllLinesAsync(CancellationToken.None))
                {
                    if (line.StandardError)
                    {
                        progress.Report(line.Content);
                        stderrLines.Add(line.Content);
                        if (logRawLines)
                            AppLogger.Debug($"{binaryName}.err", line.Content);
                    }
                    else
                    {
                        stdoutLines.Add(line.Content);
                    }
                }
                stdout = string.Join('\n', stdoutLines).Trim();
                stderr = string.Join('\n', stderrLines).Trim();
            }
            else
            {
                // Stream mode: report all lines (stdout + stderr) as they arrive, keeping stderr for
                // a failure's message.
                List<string> stderrLines = [];
                await foreach (var line in p.ReadAllLinesAsync(CancellationToken.None))
                {
                    progress.Report(line.Content);
                    if (line.StandardError)
                        stderrLines.Add(line.Content);
                    if (logRawLines)
                        AppLogger.Debug(
                            line.StandardError ? $"{binaryName}.err" : $"{binaryName}.out",
                            line.Content
                        );
                }
                stdout = string.Empty;
                stderr = string.Join('\n', stderrLines).Trim();
            }
        }
        else
        {
            // Capture mode: ReadAllTextAsync drains both streams concurrently to avoid pipe deadlocks.
            (stdout, stderr) = await p.ReadAllTextAsync(CancellationToken.None);
            stdout = stdout.Trim();
            stderr = stderr.Trim();

            if (logRawLines)
            {
                // stdout captured for programmatic use (e.g. JSON blobs) is never raw-logged.
                if (!captureStdout)
                    foreach (
                        var line in stdout.Split(
                            '\n',
                            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                        )
                    )
                        AppLogger.Debug($"{binaryName}.out", line);
                foreach (
                    var line in stderr.Split(
                        '\n',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                    )
                )
                    AppLogger.Debug($"{binaryName}.err", line);
            }
        }

        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();

        var result = new Result(p.ExitCode, stdout, stderr);
        if (!result.Success)
            AppLogger.Error(
                "Process",
                $"← {binaryName} exit {p.ExitCode}"
                    + (string.IsNullOrWhiteSpace(stderr) ? "" : $"\n{stderr}")
            );
        else
            AppLogger.Info("Process", $"← {binaryName} exit 0");

        if (throwOnFailure && !result.Success)
            throw new ProcessFailedException(filePath, p.ExitCode, stderr);

        return result;
    }
}
